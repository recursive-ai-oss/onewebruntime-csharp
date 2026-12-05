using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

/// <summary>Writes a <see cref="MappingResult"/> as C# source. Output is deterministic: types sort by name, members keep declaration order.</summary>
internal sealed class CSharpWriter
{
    private const string P = "global::RecursiveAI.OneWebRuntime.Proxies";
    private readonly StringBuilder _sb = new StringBuilder();
    private int _indent;

    public static string Write(MappingResult result, string package)
    {
        var w = new CSharpWriter();
        w.Run(result, package);
        return w._sb.ToString();
    }

    private void Line(string text = "")
    {
        if (text.Length > 0) _sb.Append(' ', _indent * 4).Append(text);
        _sb.Append('\n');
    }

    private void Doc(string? summary, params string[] remarks)
    {
        if (summary == null && remarks.Length == 0) return;
        if (summary != null) Line("/// <summary>" + Names.Xml(summary.Replace("\r", " ").Replace("\n", " ")) + "</summary>");
        foreach (string r in remarks) Line("/// <remarks>" + Names.Xml(r) + "</remarks>");
    }

    // The generated proxy and record classes that can be made from a script object (not abstract): their names, for the result conversions.
    private readonly HashSet<string> _madeClasses = new HashSet<string>(StringComparer.Ordinal);

    // The class a mapped type names when it is one of the package's own proxy or record classes: "Foo", "Foo<T>" and "Foo?" give "Foo<T>" / "Foo".
    // The type parameters of the class and method being written: a bare name that is one of them is not the class of the same name.
    private HashSet<string> _typeParamsInScope = new HashSet<string>(StringComparer.Ordinal);

    private string? MadeClass(string text)
    {
        string t = text.EndsWith("?", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1) : text;
        int lt = t.IndexOf('<');
        string name = lt < 0 ? t : t.Substring(0, lt);
        return _madeClasses.Contains(name) && (lt < 0 || t.EndsWith(">", StringComparison.Ordinal)) ? t : null;
    }

    /// <summary>
    /// The registrations a result of this type needs before the proxy host can convert it: delegates and value tuples, whose type arguments only
    /// the generated code knows, and the package's own generic classes inside them (see <c>JsConversions</c>).
    /// </summary>
    private string ConversionCalls(string type)
    {
        var calls = new List<string>();
        WalkConversions(type, calls);
        return string.Concat(calls.Distinct(StringComparer.Ordinal).Select(c => c + " "));
    }

    private void WalkConversions(string text, List<string> calls)
    {
        string t = text.Trim();
        if (t.EndsWith("?", StringComparison.Ordinal)) t = t.Substring(0, t.Length - 1);
        if (t.Length == 0) return;
        if (t[0] == '(' && t[t.Length - 1] == ')')
        {
            var parts = SplitTopLevel(t.Substring(1, t.Length - 2));
            foreach (var part in parts) WalkConversions(part, calls);
            if (parts.Count >= 2 && parts.Count <= 7) calls.Add(P + ".JsConversions.Tuple<" + string.Join(", ", parts) + ">();");
            return;
        }
        int lt = t.IndexOf('<');
        if (lt < 0 || !t.EndsWith(">", StringComparison.Ordinal))
        {
            if (t == "global::System.Action") calls.Add(P + ".JsConversions.Action();");
            // A class named on its own (a parameter of a callback, an item of a list) is registered so script objects of it convert.
            else if (!_typeParamsInScope.Contains(t) && MadeClass(t) is { } plain) calls.Add(P + ".JsConversions.Class<" + plain + ">();");
            return;
        }
        string name = t.Substring(0, lt);
        var args = SplitTopLevel(t.Substring(lt + 1, t.Length - lt - 2));
        foreach (var a in args) WalkConversions(a, calls);
        if (name == "global::System.Func" && args.Count <= 9) calls.Add(P + ".JsConversions.Func<" + string.Join(", ", args) + ">();");
        else if (name == "global::System.Action" && args.Count <= 8) calls.Add(P + ".JsConversions.Action<" + string.Join(", ", args) + ">();");
        else if (name == "global::System.Collections.Generic.IReadOnlyDictionary" && args.Count == 2 && args[0] == "string" && args[1] != "global::RecursiveAI.OneEcma.JsValue") calls.Add(P + ".JsConversions.Dictionary<" + args[1] + ">();");
        else if (name == "global::System.Collections.Generic.IReadOnlyList" && args.Count == 1 && !s_builtinListItems.Contains(args[0])) calls.Add(P + ".JsConversions.List<" + args[0] + ">();");
        else if (MadeClass(t) is { } made) calls.Add(P + ".JsConversions.Class<" + made + ">();");
    }

    // The item types the proxy host converts lists of without a registration.
    private static readonly HashSet<string> s_builtinListItems = new HashSet<string>(StringComparer.Ordinal)
    {
        "string", "double", "bool", "global::RecursiveAI.OneEcma.JsValue", "global::RecursiveAI.OneWebRuntime.Dom.Element", "global::RecursiveAI.OneWebRuntime.Html.HTMLElement", "global::RecursiveAI.OneWebRuntime.Dom.Node",
    };

    private static List<string> SplitTopLevel(string text)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '<' || c == '(') depth++;
            else if (c == '>' || c == ')') depth--;
            else if (c == ',' && depth == 0)
            {
                parts.Add(text.Substring(start, i - start).Trim());
                start = i + 1;
            }
        }
        parts.Add(text.Substring(start).Trim());
        return parts;
    }

    private static bool IsDelegateText(string text)
    {
        string t = text.EndsWith("?", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1) : text;
        return t == "global::System.Action" || t.StartsWith("global::System.Action<", StringComparison.Ordinal) || t.StartsWith("global::System.Func<", StringComparison.Ordinal);
    }

    private void Run(MappingResult r, string package)
    {
        foreach (var t in r.Types)
            if ((t.Kind == CsKind.Proxy || t.Kind == CsKind.Record) && Instantiable(t)) _madeClasses.Add(t.Name);
        Line("// <auto-generated>");
        Line("// Typed proxies for the JavaScript package \"" + package + "\", generated from its declarations.");
        Line("// </auto-generated>");
        Line("#nullable enable");
        Line();
        Line("namespace " + r.Namespace + ";");
        Line();
        foreach (var d in r.Types.OrderBy(t => t.Kind == CsKind.Facade ? 0 : 1).ThenBy(t => t.Name, StringComparer.Ordinal))
        {
            if (d.Skip) continue;
            WriteDecl(d);
            Line();
        }
        WriteElementRegistration(r, package);
    }

    // Tells the runtime which C# class stands for each tag and how to make each record class, so the element made from markup, createElement or a script constructor is
    // the typed proxy itself (one object, two languages). A module initializer runs once when the assembly is first used; no reflection.
    private void WriteElementRegistration(MappingResult r, string package)
    {
        var elements = r.Types.Where(t => t.Kind == CsKind.Element && !t.Skip && t.Tag != null && !t.Abstract && t.TypeParams.Count == 0).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        var records = r.Types.Where(t => t.Kind == CsKind.Record && !t.Skip && !t.Abstract && t.TypeParams.Count == 0).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        if (elements.Count == 0 && records.Count == 0) return;
        var id = new StringBuilder();
        foreach (char c in package) id.Append(char.IsLetterOrDigit(c) && c < 128 ? c : '_');
        Line("/// <summary>Registers the custom element classes of " + Names.Xml(package) + " with the runtime.</summary>");
        Line("internal static class OwrElementRegistration_" + id);
        Line("{");
        _indent++;
        Line("#pragma warning disable CA2255 // Generated registration: runs when the assembly is first used, before any document asks for the element.");
        Line("[global::System.Runtime.CompilerServices.ModuleInitializer]");
        Line("#pragma warning restore CA2255");
        Line("internal static void Register()");
        Line("{");
        _indent++;
        foreach (var e in elements)
            Line(P + ".JsElementRegistry.Register(" + Quote(e.Tag!) + ", static () => new " + e.Name + "());");
        var proxyNames = new HashSet<string>(r.Types.Where(t => t.Kind == CsKind.Proxy && Instantiable(t) && t.TypeParams.Count == 0).Select(t => t.Name), StringComparer.Ordinal);
        var eventArgs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var e in r.Types.Where(t => t.Kind == CsKind.Element))
            foreach (var m in e.Members)
                if (m.Kind == CsMemberKind.Event && m.EventArgsType is { } a && (a.StartsWith(P + ".CustomEvent<", StringComparison.Ordinal) || proxyNames.Contains(a)))
                    eventArgs.Add(a);
        foreach (string a in eventArgs)
            Line(P + ".JsEventArgs.Register<" + a + ">(static handle => new " + a + "(handle));");
        foreach (var rec in records)
            Line(P + ".JsRecordFactory.Register<" + rec.Name + ">(static () => new " + rec.Name + "());");
        _indent--;
        Line("}");
        _indent--;
        Line("}");
        Line();
    }

    private void WriteDecl(CsDecl d)
    {
        switch (d.Kind)
        {
            case CsKind.Enum: WriteEnum(d); break;
            case CsKind.Facade: WriteFacade(d, false); break;
            default: WriteClass(d); break;
        }
    }

    // ---- Enums ----

    private void WriteEnum(CsDecl d)
    {
        Doc(d.Doc ?? "Values of " + d.Name + ".");
        Line("public enum " + d.Name);
        Line("{");
        _indent++;
        var names = new List<string>();
        int auto = 0;
        foreach (var kv in d.EnumValues)
        {
            string n = kv.Key == d.Name ? kv.Key + "_" : kv.Key;
            names.Add(n);
            if (!d.EnumIsString && double.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v == Math.Floor(v) && Math.Abs(v) < 1e9) Line(n + " = " + ((int)v).ToString(CultureInfo.InvariantCulture) + ",");
            else Line(n + " = " + (auto++).ToString(CultureInfo.InvariantCulture) + ",");
        }
        _indent--;
        Line("}");
        Line();
        Line("/// <summary>Conversions between <see cref=\"" + d.Name + "\"/> and the JavaScript values it stands for.</summary>");
        Line("public static class " + d.Name + "Js");
        Line("{");
        _indent++;
        Line("/// <summary>The JavaScript value for <paramref name=\"value\"/>.</summary>");
        Line("public static object ToJs(" + d.Name + " value) => value switch");
        Line("{");
        _indent++;
        for (int i = 0; i < d.EnumValues.Count; i++)
            Line(d.Name + "." + names[i] + " => " + JsLiteral(d, d.EnumValues[i].Value) + ",");
        Line("_ => throw new global::System.ArgumentOutOfRangeException(nameof(value)),");
        _indent--;
        Line("};");
        Line();
        Line("/// <summary>The member for a JavaScript value, or null when the value is not one of the declared ones.</summary>");
        Line("public static " + d.Name + "? FromJs(object? raw)");
        Line("{");
        _indent++;
        if (d.EnumIsString)
        {
            Line("if (raw is not string s) return null;");
            Line("return s switch");
            Line("{");
            _indent++;
            for (int i = 0; i < d.EnumValues.Count; i++)
                Line(Quote(d.EnumValues[i].Value) + " => " + d.Name + "." + names[i] + ",");
            Line("_ => null,");
            _indent--;
            Line("};");
        }
        else
        {
            Line("if (raw is not double n) return null;");
            for (int i = 0; i < d.EnumValues.Count; i++)
                Line("if (n == " + NumberLiteral(d.EnumValues[i].Value) + ") return " + d.Name + "." + names[i] + ";");
            Line("return null;");
        }
        _indent--;
        Line("}");
        if (d.EnumIsString)
        {
            // A text form (a markup attribute, a property set from a host that only has text) is the script value or the C# member name.
            Line();
            Line("/// <summary>The member for a text form: a declared script value, or the name of a member without regard to case; null when the text is neither.</summary>");
            Line("public static " + d.Name + "? FromText(string? text)");
            Line("{");
            _indent++;
            Line("if (text is null) return null;");
            Line("if (FromJs(text) is { } known) return known;");
            for (int i = 0; i < d.EnumValues.Count; i++)
                Line("if (string.Equals(text, " + Quote(names[i]) + ", global::System.StringComparison.OrdinalIgnoreCase)) return " + d.Name + "." + names[i] + ";");
            Line("return null;");
            _indent--;
            Line("}");
        }
        _indent--;
        Line("}");
    }

    private static string JsLiteral(CsDecl d, string value) => d.EnumIsString ? Quote(value) : NumberLiteral(value) + " ";

    private static string NumberLiteral(string v) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ? x.ToString("R", CultureInfo.InvariantCulture) + "d" : "0d";

    // An abstract TypeScript class has no constructor to call, but script hands out instances of its subclasses, so its proxy must be constructible to wrap them.
    private static bool Instantiable(CsDecl t) => !t.Abstract || t.Kind == CsKind.Proxy;

    private static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ' || c > '~') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    // ---- Classes ----

    private static bool AncestorHas(CsDecl d, Func<CsDecl, bool> test)
    {
        var b = d.Base;
        int guard = 0;
        while (b != null && guard++ < 64)
        {
            if (test(b)) return true;
            b = b.Base;
        }
        return false;
    }

    private void WriteClass(CsDecl d)
    {
        bool element = d.Kind == CsKind.Element;
        bool record = d.Kind == CsKind.Record;
        string generics = d.TypeParams.Count > 0 ? "<" + string.Join(", ", d.TypeParams) + ">" : "";
        var outerParams = _typeParamsInScope;
        _typeParamsInScope = new HashSet<string>(outerParams.Concat(d.TypeParams), StringComparer.Ordinal);
        try
        {
            WriteClassBody(d, element, record, generics);
        }
        finally
        {
            _typeParamsInScope = outerParams;
        }
    }

    private void WriteClassBody(CsDecl d, bool element, bool record, string generics)
    {
        string baseType = d.BaseType ?? (element ? "global::RecursiveAI.OneWebRuntime.Html.HTMLElement" : record ? P + ".JsRecord" : P + ".JsProxy");
        Doc(d.Doc ?? ("Typed proxy for " + d.Name + "."), element && d.Tag != null ? new[] { "Custom element <" + d.Tag + ">; created from markup or by tag name." } : Array.Empty<string>());
        if (element && d.Tag != null)
            Line("[" + P + ".JsElement(" + Quote(d.Tag) + (d.ElementModule != null ? ", Module = " + Quote(d.ElementModule) : "") + ")]");
        if (element)
            foreach (var slot in d.Slots)
                if (slot.Key.Length > 0) Line("[" + P + ".JsSlot(" + Quote(slot.Key) + ")]");
        string mods = "public " + (d.Abstract && d.Kind != CsKind.Proxy ? "abstract " : "") + "partial class ";
        bool factory = d.Kind == CsKind.Proxy;
        bool made = (factory || record && !d.Abstract);
        Line(mods + d.Name + generics + " : " + baseType + (factory ? ", " + P + ".IJsProxyFactory<" + d.Name + generics + ">" : "") + (made ? ", " + P + ".IJsRegistered<" + d.Name + generics + ">" : "") + (element && !AncestorHas(d, b => b.Kind == CsKind.Element) ? ", " + P + ".IJsTextProperties" : ""));
        Line("{");
        _indent++;
        bool first = true;
        void Gap() { if (!first) Line(); first = false; }

        if (element && d.Tag != null)
        {
            Gap();
            Line("/// <summary>The tag name this element is registered under.</summary>");
            Line((AncestorHas(d, b => b.Tag != null) ? "public new" : "public") + " const string Tag = " + Quote(d.Tag) + ";");
        }
        if (d.Kind == CsKind.Proxy)
        {
            Gap();
            Line("/// <summary>Wraps an existing JavaScript object of this type.</summary>");
            Line("public " + d.Name + "(" + P + ".JsHandle handle) : base(handle)");
            Line("{");
            Line("}");
            if (factory)
            {
                Line();
                Line("static " + d.Name + generics + " " + P + ".IJsProxyFactory<" + d.Name + generics + ">.Wrap(" + P + ".JsHandle handle) => new " + d.Name + generics + "(handle);");
            }
        }
        if (made)
        {
            Gap();
            Line("static void " + P + ".IJsRegistered<" + d.Name + generics + ">.RegisterSelf() => " + (record
                ? P + ".JsRecordFactory.Register<" + d.Name + generics + ">(static () => new " + d.Name + generics + "());"
                : P + ".JsBridge.RegisterProxy<" + d.Name + generics + ">(static handle => new " + d.Name + generics + "(handle));"));
        }
        foreach (var m in d.Members)
        {
            Gap();
            WriteMember(d, m, record);
        }
        if (element)
        {
            Gap();
            WriteTextProperties(d);
        }
        WriteNamedConstants(d, "Slots", d.Slots, "Slot names", b => b.Slots.Count > 0, ref first);
        WriteNamedConstants(d, "Parts", d.Parts, "CSS part names", b => b.Parts.Count > 0, ref first);
        WriteNamedConstants(d, "CssProperties", d.CssProperties, "CSS custom property names", b => b.CssProperties.Count > 0, ref first);
        _indent--;
        Line("}");
    }

    private void WriteNamedConstants(CsDecl d, string holder, List<KeyValuePair<string, string?>> items, string what, Func<CsDecl, bool> ancestorTest, ref bool first)
    {
        if (items.Count == 0) return;
        if (!first) Line();
        first = false;
        Line("/// <summary>" + what + " of this element.</summary>");
        // The nested class must not share a name with a member of the element (a `parts` property, say).
        string holderName = holder;
        while (d.Members.Any(m => m.Name == holderName)) holderName += "Names";
        Line((AncestorHas(d, ancestorTest) ? "public new" : "public") + " static class " + holderName);
        Line("{");
        _indent++;
        var used = new HashSet<string>(StringComparer.Ordinal) { holderName };
        foreach (var kv in items)
        {
            string n = kv.Key.Length == 0 ? "Default" : Names.Pascal(kv.Key.StartsWith("--", StringComparison.Ordinal) ? kv.Key.Substring(2) : kv.Key);
            string unique = n;
            int i = 2;
            while (!used.Add(unique)) unique = n + i++.ToString(CultureInfo.InvariantCulture);
            if (kv.Value != null) Line("/// <summary>" + Names.Xml(kv.Value.Replace("\n", " ")) + "</summary>");
            Line("public const string " + unique + " = " + Quote(kv.Key) + ";");
        }
        _indent--;
        Line("}");
    }

    // ---- Members ----

    private static string ParamList(CsMember m)
    {
        return string.Join(", ", m.Params.Select(p => (p.Rest ? "params " : "") + p.Type.Text + " " + p.Name + (p.Optional && !p.Rest ? " = default" : "")));
    }

    private static string ArgValue(CsParam p)
    {
        var e = p.Type.StringEnum;
        string v = p.Name;
        if (p.Rest) return P + ".JsBridge.Rest(" + v + ")";
        if (IsDelegateText(p.Type.Text)) return P + ".ProxyCallback.From(" + v + ")";
        if (e == null) return v;
        string conv = e.Name + "Js.ToJs";
        return p.Type.Nullable || p.Optional ? v + " is { } __" + p.Name.TrimStart('@') + " ? " + conv + "(__" + p.Name.TrimStart('@') + ") : null" : conv + "(" + v + ")";
    }

    private static string ArgArray(CsMember m)
    {
        if (m.Params.Count == 0) return "global::System.Array.Empty<object?>()";
        return "new object?[] { " + string.Join(", ", m.Params.Select(ArgValue)) + " }";
    }

    private static string StripTask(string text)
    {
        const string prefix = "global::System.Threading.Tasks.Task<";
        return text.StartsWith(prefix, StringComparison.Ordinal) && text.EndsWith(">", StringComparison.Ordinal) ? text.Substring(prefix.Length, text.Length - prefix.Length - 1) : "";
    }

    private static void Modifiers(CsMember m, StringBuilder sb)
    {
        sb.Append("public ");
        if (m.HidesInherited) sb.Append("new ");
        if (m.Static) sb.Append("static ");
    }

    // What a host that holds property values as text (a markup template) sets through: the same conversions, no reflection.
    private void WriteTextProperties(CsDecl d)
    {
        bool root = !AncestorHas(d, b => b.Kind == CsKind.Element);
        Line("/// <summary>Sets a property from its text form (strings as is, <c>true</c>/<c>false</c>, invariant-culture numbers, enum member names); false when this element has no such settable property of a text-convertible type or the text does not parse.</summary>");
        Line("/// <param name=\"name\">The script property name.</param>");
        Line("/// <param name=\"text\">The value as text; null sets null.</param>");
        Line("public " + (root ? "virtual" : "override") + " bool TrySetPropertyFromText(string name, string? text)");
        Line("{");
        _indent++;
        var cases = new List<KeyValuePair<string, string>>();
        foreach (var m in d.Members)
        {
            if (m.Kind != CsMemberKind.Property || m.Static || m.ReadOnly || m.JsName.Length == 0) continue;
            string t = m.Type.Text;
            bool nullable = t.EndsWith("?", StringComparison.Ordinal);
            string core = nullable ? t.Substring(0, t.Length - 1) : t;
            string inv = "global::System.Globalization.CultureInfo.InvariantCulture";
            string? body = null;
            if (m.Type.StringEnum is { } e)
                body = "{ var __v = " + e.Name + "Js.FromText(text); " + (nullable ? "if (text is not null && __v is null) return false; " : "if (text is null || __v is null) return false; ") + m.Name + " = " + (nullable ? "__v" : "__v.Value") + "; return true; }";
            else if (core == "string")
                body = "{ " + m.Name + " = text" + (nullable ? "" : "!") + "; return true; }";
            else if (core == "bool")
                body = "{ " + m.Name + " = " + (nullable ? "text is null ? null : text == \"true\"" : "text == \"true\"") + "; return true; }";
            else if (core is "double" or "int" or "long" or "float")
                body = "{ if (text is null) { " + (nullable ? m.Name + " = null; return true; " : "return false; ") + "} if (!" + core + ".TryParse(text, global::System.Globalization.NumberStyles.Float, " + inv + ", out var __n)) return false; " + m.Name + " = __n; return true; }";
            if (body == null) continue;
            if (!cases.Exists(c => c.Key == m.JsName)) cases.Add(new KeyValuePair<string, string>(m.JsName, body));
        }
        if (cases.Count > 0)
        {
            Line("switch (name)");
            Line("{");
            _indent++;
            foreach (var c in cases)
            {
                Line("case " + Quote(c.Key) + ":");
                _indent++;
                Line(c.Value);
                _indent--;
            }
            _indent--;
            Line("}");
        }

        Line(root ? "return false;" : "return base.TrySetPropertyFromText(name, text);");
        _indent--;
        Line("}");
    }

    private void WriteMember(CsDecl d, CsMember m, bool record)
    {
        string module = m.Module ?? d.JsModule ?? "";
        string path = m.JsClass != null ? m.JsClass + "." + m.JsName : m.JsName;
        string cls = d.JsExport ?? "";
        bool facade = d.Kind == CsKind.Facade;
        // How to reach the JavaScript object: this instance, a class's static side, or a module export.
        string Target() => m.Static ? (facade ? Quote(module) + ", " + Quote(path) : Quote(d.JsModule ?? "") + ", " + Quote(cls) + ", " + Quote(m.JsName)) : "this, " + Quote(m.JsName);
        string GetCall(string type)
        {
            // A result that is one of the package's own classes registers the class first (see IJsRegistered).
            string? made = MadeClass(type);
            string r = made != null ? "R" : "";
            string t = made ?? type;
            return record && !m.Static ? "Get" + r + "<" + t + ">(" + Quote(m.JsName) + ")" : P + ".JsBridge." + (m.Static ? (facade ? "GetExport" : "GetStatic") : "Get") + r + "<" + t + ">(" + Target() + ")";
        }
        string SetCall(string valueExpr, string type)
        {
            if (IsDelegateText(type))
            {
                valueExpr = P + ".ProxyCallback.From(" + valueExpr + ")";
                type = P + ".ProxyCallback?";
            }
            return record && !m.Static ? "Set<" + type + ">(" + Quote(m.JsName) + ", " + valueExpr + ")" : P + ".JsBridge." + (m.Static ? (facade ? "SetExport" : "SetStatic") : "Set") + "<" + type + ">(" + Target() + ", " + valueExpr + ")";
        }
        Doc(m.Doc);
        if (m.Kind is CsMemberKind.Property or CsMemberKind.Method or CsMemberKind.Event && m.JsName.Length > 0)
            Line("[" + P + ".JsName(" + Quote(m.JsName) + ")]");
        var sb = new StringBuilder();
        switch (m.Kind)
        {
            case CsMemberKind.Property:
            {
                Modifiers(m, sb);
                var e = m.Type.StringEnum;
                string type = m.Type.Text;
                Line(sb + type + " " + m.Name);
                Line("{");
                _indent++;
                if (e == null)
                {
                    string prep = ConversionCalls(type);
                    Line(prep.Length == 0 ? "get => " + GetCall(type) + ";" : "get { " + prep + "return " + GetCall(type) + "; }");
                    // A callback script calls back gets its arguments converted: the classes and lists they use are registered before it is handed over.
                    string setPrep = IsDelegateText(type) ? ConversionCalls(type) : "";
                    if (!m.ReadOnly) Line(setPrep.Length == 0 ? "set => " + SetCall("value", type) + ";" : "set { " + setPrep + SetCall("value", type) + "; }");
                }
                else
                {
                    string raw = GetCall("object?");
                    Line("get => " + e.Name + "Js.FromJs(" + raw + ")" + (m.Type.Nullable ? "" : " ?? default") + ";");
                    if (!m.ReadOnly)
                        Line("set => " + SetCall(m.Type.Nullable ? "value is { } __v ? " + e.Name + "Js.ToJs(__v) : null" : e.Name + "Js.ToJs(value)", "object?") + ";");
                }
                _indent--;
                Line("}");
                break;
            }
            case CsMemberKind.Method:
            {
                Modifiers(m, sb);
                string generics = m.TypeParams.Count > 0 ? "<" + string.Join(", ", m.TypeParams) + ">" : "";
                var outerMethodParams = _typeParamsInScope;
                _typeParamsInScope = new HashSet<string>(outerMethodParams.Concat(m.TypeParams), StringComparer.Ordinal);
                string ret = m.Type.Text;
                string nameJs = Quote(m.JsName);
                string call;
                string argArray = ArgArray(m);
                string where = m.Static ? (facade ? Quote(module) + ", " + Quote(path) : Quote(d.JsModule ?? "") + ", " + Quote(cls) + ", " + nameJs) : "this, " + nameJs;
                string verb = m.Static ? (facade ? "InvokeExport" : "InvokeStatic") : (m.JsName.Length == 0 ? "Call" : "Invoke");
                if (m.JsName.Length == 0 && !m.Static) where = "this";
                if (m.AsTask)
                {
                    string inner = StripTask(ret.EndsWith("?", StringComparison.Ordinal) ? ret.Substring(0, ret.Length - 1) : ret);
                    call = P + ".JsBridge." + verb + "Async" + (inner.Length > 0 ? "<" + inner + ">" : "") + "(" + where + ", " + argArray + ")";
                }
                else if (m.Type.IsVoid) call = P + ".JsBridge." + verb + "(" + where + ", " + argArray + ")";
                else if (MadeClass(ret) is { } madeRet) call = P + ".JsBridge." + verb + "R<" + madeRet + ">(" + where + ", " + argArray + ")";
                else call = P + ".JsBridge." + verb + "<" + ret + ">(" + where + ", " + argArray + ")";
                string prepare = (m.Type.IsVoid ? "" : ConversionCalls(ret)) + string.Concat(m.Params.Where(p => IsDelegateText(p.Type.Text)).Select(p => ConversionCalls(p.Type.Text)));
                string returns = m.Type.IsVoid ? "" : "return ";
                Line(sb + ret + " " + m.Name + generics + "(" + ParamList(m) + ")" + (prepare.Length == 0 ? " => " + call + ";" : " { " + prepare + returns + call + "; }"));
                _typeParamsInScope = outerMethodParams;
                break;
            }
            case CsMemberKind.Constructor:
            {
                string args = ArgArray(m);
                Line("public " + d.Name + "(" + ParamList(m) + ") : base(" + P + ".JsBridge.Construct(" + Quote(d.JsModule ?? "") + ", " + Quote(d.JsExport ?? "") + ", " + args + "))");
                Line("{");
                Line("}");
                break;
            }
            case CsMemberKind.Indexer:
            {
                string kt = m.Params[0].Type.Text;
                string t = m.Type.Text;
                if (d.Members.Any(x => x.Name == "Item" && x.Kind != CsMemberKind.Indexer)) Line("[global::System.Runtime.CompilerServices.IndexerName(\"ItemAt\")]");
                Line("public " + (m.HidesInherited ? "new " : "") + t + " this[" + kt + " key]");
                Line("{");
                _indent++;
                if (record) { Line("get => Get<" + t + ">(key.ToString()!);"); if (!m.ReadOnly) Line("set => Set<" + t + ">(key.ToString()!, value);"); }
                else { string prep = ConversionCalls(t); Line(prep.Length == 0 ? "get => " + P + ".JsBridge.GetItem<" + t + ">(this, key);" : "get { " + prep + "return " + P + ".JsBridge.GetItem<" + t + ">(this, key); }"); if (!m.ReadOnly) Line("set => " + P + ".JsBridge.SetItem<" + t + ">(this, key, value);"); }
                _indent--;
                Line("}");
                break;
            }
            case CsMemberKind.Event:
            {
                string args = m.EventArgsType ?? "global::RecursiveAI.OneWebRuntime.Dom.Event";
                Line("public " + (m.HidesInherited ? "new " : "") + "event global::System.EventHandler<" + args + ">? " + m.Name);
                Line("{");
                _indent++;
                Line("add => " + P + ".JsBridge.AddListener<" + args + ">(this, " + Quote(m.JsName) + ", value);");
                Line("remove => " + P + ".JsBridge.RemoveListener<" + args + ">(this, " + Quote(m.JsName) + ", value);");
                _indent--;
                Line("}");
                break;
            }
        }
    }

    private void WriteFacade(CsDecl d, bool nested)
    {
        Doc(d.Doc);
        Line(nested ? "public static class " + d.Name : "public static partial class " + d.Name);
        Line("{");
        _indent++;
        bool first = true;
        foreach (var m in d.Members)
        {
            if (!first) Line();
            first = false;
            WriteMember(d, m, false);
        }
        foreach (var n in d.Nested)
        {
            if (!first) Line();
            first = false;
            WriteFacade(n, true);
        }
        _indent--;
        Line("}");
    }
}
