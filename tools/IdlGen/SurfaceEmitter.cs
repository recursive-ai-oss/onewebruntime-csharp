using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// Emits the public C# surface (<c>docs/naming.md</c>, <c>docs/generator.md</c>) for the definitions of the chosen IDL files: one file
/// per type, in the namespace of its spec group. Members that behaviour implements are <c>partial</c> declarations; the emitter adds a
/// not-implemented body for each one the hand-written code has not implemented yet.
/// </summary>
internal sealed partial class SurfaceEmitter
{
    private static readonly HashSet<string> s_objectMembers = new(StringComparer.Ordinal)
    {
        "GetType", "GetHashCode", "Equals", "Finalize", "MemberwiseClone", "ReferenceEquals", "ToString",
    };

    private readonly IdlModel _model;
    private readonly HashSet<string> _files;
    private readonly HashSet<string> _implemented;
    private readonly TypeMapper _types;
    private readonly Dictionary<string, string> _typeNamespace = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _occupied = new(StringComparer.Ordinal);
    private string _ns = "";
    private int _unsupportedDefaults;

    private readonly HandWritten _classes;

    public SurfaceEmitter(IdlModel model, IReadOnlySet<string> files, HashSet<string> implemented, bool browser, HandWritten classes)
    {
        _classes = classes;
        _browser = browser;
        _model = model;
        _files = new HashSet<string>(files, StringComparer.Ordinal);
        _implemented = implemented;
        _types = new TypeMapper(model) { Qualify = Qualify };
        foreach (var i in model.Interfaces.Values.Where(i => InTier(i.Source)))
        {
            _typeNamespace[i.Name] = Naming.GroupNamespace(i.Source);
        }
        foreach (var d in model.Dictionaries.Values.Where(d => InTier(d.Source)))
        {
            _typeNamespace[d.Name] = Naming.GroupNamespace(d.Source);
        }
        foreach (var e in model.Enums.Values.Where(e => InTier(e.Source)))
        {
            _typeNamespace[e.Name] = Naming.GroupNamespace(e.Source);
        }
        foreach (var c in model.Callbacks.Values.Where(c => InTier(c.Source)))
        {
            _typeNamespace[c.Name] = Naming.GroupNamespace(c.Source);
        }
        foreach (var n in model.Namespaces.Values.Where(n => InTier(n.Source)))
        {
            _typeNamespace[n.Name] = Naming.GroupNamespace(n.Source);
        }
        PruneCallbacks();
    }

    private void PruneCallbacks()
    {
        bool again = true;
        while (again)
        {
            again = false;
            foreach (var c in _model.Callbacks.Values.Where(c => _typeNamespace.ContainsKey(c.Name)).ToList())
            {
                if (!AvailableAll(c.Arguments.Select(a => a.Type).Append(c.ReturnType), out string missing))
                {
                    Dropped.Add(c.Name + ": callback not emitted, type " + missing + " is outside the generated groups");
                    _typeNamespace.Remove(c.Name);
                    again = true;
                }
            }
        }
    }

    /// <summary>Generated files by path relative to the output folder.</summary>
    public SortedDictionary<string, string> Output { get; } = new(StringComparer.Ordinal);

    /// <summary>Members that could not be emitted, as <c>Type.member: reason</c>.</summary>
    public List<string> Dropped { get; } = [];

    /// <summary>Counts per namespace: interfaces, dictionaries, enums, callbacks, namespaces, members, stubs.</summary>
    public SortedDictionary<string, int[]> Counts { get; } = new(StringComparer.Ordinal);

    /// <summary>How many default values the emitter could not express (the parameter or member became nullable instead).</summary>
    public int UnsupportedDefaults => _unsupportedDefaults;

    private bool InTier(string source) => _files.Contains(source);

    private string Qualify(string name) =>
        _typeNamespace.TryGetValue(name, out var ns) ? (ns == _ns ? name : "global::" + ns + "." + name) : name;

    private int[] Count(string ns)
    {
        if (!Counts.TryGetValue(ns, out var c))
        {
            Counts[ns] = c = new int[7];
        }
        return c;
    }

    public void Emit()
    {
        foreach (var d in _model.Dictionaries.Values)
        {
            _dictMembers[d.Name] = [];
        }
        foreach (var i in _model.Interfaces.Values.Where(i => InTier(i.Source)).OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            EmitInterface(i);
        }
        foreach (var d in _model.Dictionaries.Values.Where(d => InTier(d.Source)).OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            EmitDictionary(d);
        }
        foreach (var e in _model.Enums.Values.Where(e => InTier(e.Source)).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            EmitEnum(e);
        }
        foreach (var c in _model.Callbacks.Values.Where(c => _typeNamespace.ContainsKey(c.Name)).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            EmitCallback(c);
        }
        foreach (var n in _model.Namespaces.Values.Where(n => InTier(n.Source)).OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            EmitNamespace(n);
        }
        EmitGroupJs();
        if (_browser)
        {
            EmitBrowserRegistry();
        }
    }

    // ---- availability ----

    private bool Available(IdlType type, out string missing, bool inUnion = false)
    {
        missing = "";
        type = _model.ResolveTypedefs(type);
        switch (type.Kind)
        {
            case IdlTypeKind.Named:
                if (inUnion && TypeMapper.IsSkippedUnionMember(type.Name))
                {
                    return true;
                }
                if (TypeMapper.IsBuiltin(type.Name) || _typeNamespace.ContainsKey(type.Name))
                {
                    return true;
                }
                missing = type.Name;
                return false;
            default:
                foreach (var a in type.Arguments)
                {
                    if (!Available(a, out missing, type.Kind == IdlTypeKind.Union))
                    {
                        return false;
                    }
                }
                return true;
        }
    }

    private bool AvailableAll(IEnumerable<IdlType> types, out string missing)
    {
        foreach (var t in types)
        {
            if (!Available(t, out missing))
            {
                return false;
            }
        }
        missing = "";
        return true;
    }

    // ---- file framing ----

    private static string Header(string source) =>
        "// <auto-generated>\n// Generated by tools/IdlGen from idl/" + source + ". Do not edit: change the IDL snapshot or the generator.\n// </auto-generated>\n#nullable enable\n";

    private void Add(string ns, string name, string source, string body)
    {
        string group = ns.Substring(ns.LastIndexOf('.') + 1);
        string path = group + "/" + name + ".g.cs";
        Output[path] = Header(source) + "\nnamespace " + ns + ";\n\n" + body;
    }

    private static string Esc(string s) => s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static void Doc(StringBuilder sb, string indent, string text) =>
        sb.Append(indent).Append("/// <summary>").Append(text).Append("</summary>\n");

    // ---- enums, callbacks, dictionaries ----

    private static string[] EnumMemberNames(IdlEnum e)
    {
        var names = new string[e.Values.Count];
        var used = new HashSet<string>(StringComparer.Ordinal) { e.Name };
        for (int i = 0; i < names.Length; i++)
        {
            string n = Naming.EnumMemberName(e.Values[i]);
            string candidate = n;
            for (int k = 2; !used.Add(candidate); k++)
            {
                candidate = n + Naming.Invariant(k);
            }
            names[i] = candidate;
        }
        return names;
    }

    private static string CsString(string s)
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
                    if (c < ' ' || c > '~')
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    private void EmitEnum(IdlEnum e)
    {
        _ns = Naming.GroupNamespace(e.Source);
        Count(_ns)[2]++;
        var names = EnumMemberNames(e);
        var sb = new StringBuilder();
        Doc(sb, "", "The Web IDL enumeration <c>" + e.Name + "</c>; <see cref=\"" + e.Name + "Extensions\"/> maps its members to the spec strings.");
        sb.Append("public enum ").Append(e.Name).Append("\n{\n");
        for (int i = 0; i < names.Length; i++)
        {
            Doc(sb, "    ", "The string <c>" + Esc(e.Values[i]) + "</c>.");
            sb.Append("    ").Append(names[i]).Append(",\n");
        }
        sb.Append("}\n\n");
        Doc(sb, "", "Conversions between <see cref=\"" + e.Name + "\"/> and its spec strings.");
        sb.Append("public static class ").Append(e.Name).Append("Extensions\n{\n");
        Doc(sb, "    ", "The spec string of <paramref name=\"value\"/>.");
        sb.Append("    public static string ToIdlString(this ").Append(e.Name).Append(" value) => value switch\n    {\n");
        for (int i = 0; i < names.Length; i++)
        {
            sb.Append("        ").Append(e.Name).Append('.').Append(names[i]).Append(" => ").Append(CsString(e.Values[i])).Append(",\n");
        }
        sb.Append("        _ => throw new System.ArgumentOutOfRangeException(nameof(value)),\n    };\n\n");
        Doc(sb, "    ", "Parses a spec string; false when it is not one of the enumeration's values.");
        sb.Append("    public static bool TryParse(string? value, out ").Append(e.Name).Append(" result)\n    {\n        switch (value)\n        {\n");
        for (int i = 0; i < names.Length; i++)
        {
            sb.Append("            case ").Append(CsString(e.Values[i])).Append(":\n                result = ").Append(e.Name).Append('.').Append(names[i]).Append(";\n                return true;\n");
        }
        sb.Append("            default:\n                result = default;\n                return false;\n        }\n    }\n}\n");
        Add(_ns, e.Name, e.Source, sb.ToString());
    }

    private string ParamText(IReadOnlyList<IdlArgument> args, bool callback)
    {
        var parts = new List<string>();
        foreach (var a in args)
        {
            parts.Add(ParamDecl(a, callback, out _));
        }
        return string.Join(", ", parts);
    }

    private void EmitCallback(IdlCallback c)
    {
        _ns = Naming.GroupNamespace(c.Source);
        Count(_ns)[3]++;
        var sb = new StringBuilder();
        Doc(sb, "", "The Web IDL callback function <c>" + c.Name + "</c>.");
        sb.Append("public delegate ").Append(_types.Map(c.ReturnType)).Append(' ').Append(c.Name).Append('(').Append(ParamText(c.Arguments, true)).Append(");\n");
        Add(_ns, c.Name, c.Source, sb.ToString());
        AddJs(_ns, c.Name, c.Source, BuildCallbackJs(c));
    }

    private void EmitDictionary(IdlDictionary d)
    {
        _ns = Naming.GroupNamespace(d.Source);
        Count(_ns)[1]++;
        var sb = new StringBuilder();
        Doc(sb, "", "The Web IDL dictionary <c>" + d.Name + "</c>. Members are set when the object is created.");
        string parent = d.Parent is not null && _typeNamespace.ContainsKey(d.Parent) ? " : " + Qualify(d.Parent) : "";
        string dictBase = _browser && parent.Length == 0 ? " : global::RecursiveAI.OneWebRuntime.IJsDictionary" : parent;
        sb.Append("public partial class ").Append(d.Name).Append(dictBase).Append("\n{\n");
        var used = new HashSet<string>(StringComparer.Ordinal) { d.Name };
        foreach (var m in d.Members)
        {
            if (!Available(m.Type, out string missing))
            {
                Dropped.Add(d.Name + "." + m.Name + ": type " + missing + " is outside the generated groups");
                continue;
            }
            string name = Naming.MemberName(m.Name);
            while (!used.Add(name))
            {
                name += "_";
            }
            Count(_ns)[5]++;
            _dictMembers.TryAdd(d.Name, []);
            _dictMembers[d.Name].Add(m);
            _dictNames.TryAdd(d.Name, []);
            _dictNames[d.Name][m] = name;
            Doc(sb, "    ", "The dictionary member <c>" + m.Name + "</c>" + (m.Required ? " (required)" : "") + ".");
            if (m.Required)
            {
                sb.Append("    public required ").Append(_types.Map(m.Type)).Append(' ').Append(name).Append(" { get; init; }\n");
                continue;
            }
            ValueSpec(m.Type, m.Default, false, out string typeText, out string? expr);
            sb.Append("    public ").Append(typeText).Append(' ').Append(name).Append(" { get; init; }");
            if (expr is not null)
            {
                sb.Append(" = ").Append(expr).Append(';');
            }
            sb.Append('\n');
        }
        if (_browser)
        {
            sb.Append(BrowserDictionaryMembers(d, parent));
        }
        sb.Append("}\n");
        Add(_ns, d.Name, d.Source, sb.ToString());
    }

    // ---- values ----

    // The C# type and default expression for a dictionary member or an argument. A missing, unsupported or dictionary default makes
    // the type nullable (the default expression is then null / absent), because C# cannot express the IDL default.
    private void ValueSpec(IdlType type, IdlValue? def, bool forArgument, out string typeText, out string? expr)
    {
        typeText = _types.Map(type);
        expr = null;
        var resolved = _model.ResolveTypedefs(type);
        if (def is null)
        {
            if (!typeText.EndsWith('?'))
            {
                typeText += "?";
            }
            expr = forArgument ? "default(" + typeText + ")" : null;
            return;
        }
        if (def.Kind == IdlValueKind.EmptyDictionary)
        {
            if (!typeText.EndsWith('?'))
            {
                typeText += "?";
            }
            expr = forArgument ? "default(" + typeText + ")" : null;
            return;
        }
        string? e = DefaultExpr(resolved, def, typeText);
        if (e is null)
        {
            _unsupportedDefaults++;
            if (!typeText.EndsWith('?'))
            {
                typeText += "?";
            }
            expr = forArgument ? "default(" + typeText + ")" : null;
            return;
        }
        expr = e;
    }

    private static readonly HashSet<string> s_numeric = new(StringComparer.Ordinal)
    {
        "sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double",
    };

    private string? DefaultExpr(IdlType resolved, IdlValue def, string typeText)
    {
        string bare = typeText.TrimEnd('?');
        switch (def.Kind)
        {
            case IdlValueKind.Null:
                return "null";
            case IdlValueKind.EmptySequence:
                return resolved.Kind == IdlTypeKind.Generic ? "[]" : null;
            case IdlValueKind.Boolean:
                if (bare == "bool")
                {
                    return def.Text;
                }
                return resolved.Kind == IdlTypeKind.Union ? UnionDefault(resolved, bare, "bool", def.Text) : (bare == "object" ? "(object)" + def.Text : null);
            case IdlValueKind.Integer:
            case IdlValueKind.Decimal:
            case IdlValueKind.Infinity:
            case IdlValueKind.NegativeInfinity:
            case IdlValueKind.NaN:
                string literal = def.Kind switch
                {
                    IdlValueKind.Infinity => "double.PositiveInfinity",
                    IdlValueKind.NegativeInfinity => "double.NegativeInfinity",
                    IdlValueKind.NaN => "double.NaN",
                    _ => def.Text,
                };
                if (s_numeric.Contains(bare))
                {
                    return "(" + bare + ")" + literal;
                }
                if (resolved.Kind == IdlTypeKind.Union)
                {
                    foreach (string member in _types.UnionMemberTypes(resolved))
                    {
                        if (s_numeric.Contains(member))
                        {
                            return UnionDefault(resolved, bare, member, "(" + member + ")" + literal);
                        }
                    }
                }
                return null;
            case IdlValueKind.String:
                if (bare == "string")
                {
                    return CsString(def.Text);
                }
                if (resolved.Kind == IdlTypeKind.Named && _model.Enums.TryGetValue(resolved.Name, out var en))
                {
                    int ix = en.Values.ToList().IndexOf(def.Text);
                    return ix < 0 ? null : Qualify(en.Name) + "." + EnumMemberNames(en)[ix];
                }
                if (resolved.Kind == IdlTypeKind.Union)
                {
                    foreach (var arg in resolved.Arguments)
                    {
                        var r = _model.ResolveTypedefs(arg);
                        if (r.Kind == IdlTypeKind.Named && _model.Enums.TryGetValue(r.Name, out var en2))
                        {
                            int ix = en2.Values.ToList().IndexOf(def.Text);
                            if (ix >= 0)
                            {
                                return UnionDefault(resolved, bare, Qualify(en2.Name), Qualify(en2.Name) + "." + EnumMemberNames(en2)[ix]);
                            }
                        }
                    }
                    return UnionDefault(resolved, bare, "string", CsString(def.Text));
                }
                return bare == "object" ? CsString(def.Text) : null;
            default:
                return null;
        }
    }

    private string? UnionDefault(IdlType union, string unionText, string member, string value)
    {
        if (!unionText.StartsWith("RecursiveAI.OneWebRuntime.Union<", StringComparison.Ordinal) || !_types.UnionMemberTypes(union).Contains(member))
        {
            return null;
        }
        return "new " + unionText + "(" + value + ")";
    }

    private string ParamDecl(IdlArgument a, bool callback, out string? forward)
    {
        forward = null;
        string name = Naming.ParameterName(a.Name);
        if (a.Variadic)
        {
            return "params System.Collections.Generic.IReadOnlyList<" + _types.Map(a.Type) + "> " + name;
        }
        if (!a.Optional)
        {
            return _types.Map(a.Type) + " " + name;
        }
        ValueSpec(a.Type, a.Default, true, out string t, out forward);
        return t + " " + name;
    }

    // ---- interfaces ----

    private sealed class Ctx
    {
        public required string Type;
        public required IdlInterface Iface;
        public required Dictionary<string, HashSet<string>> Occupied;
        public required StringBuilder Body;
        public readonly List<string> Bases = [];
        public readonly List<(string Index, string Type, string Doc, string? Get, string? Set, bool Partial, string Name)> Indexers = [];
        public bool Callback;
        public readonly Dictionary<IdlMember, string> Names = new(ReferenceEqualityComparer.Instance);
        public readonly List<IdlConstructor> Ctors = [];
        public IdlCollection? Collection;
        public readonly HashSet<string> CtorKeys = [];
        public List<IdlMember> All = [];
        public int Members;
        public int Stubs;
        // Members (and constructors) that no code gives behaviour: script does not get them.
        public readonly HashSet<object> Unbound = new(ReferenceEqualityComparer.Instance);
        public int CollectionParts;
        public int CollectionStubs;
    }

    private Dictionary<string, HashSet<string>> EmitInterface(IdlInterface iface)
    {
        if (_occupied.TryGetValue(iface.Name, out var done))
        {
            return done;
        }
        string ns = Naming.GroupNamespace(iface.Source);
        Dictionary<string, HashSet<string>> occ = new(StringComparer.Ordinal);
        string? parentName = null;
        if (iface.Parent is not null && _model.Interfaces.TryGetValue(iface.Parent, out var parentIface) && _typeNamespace.ContainsKey(iface.Parent))
        {
            parentName = iface.Parent;
            foreach (var kv in EmitInterface(parentIface))
            {
                occ[kv.Key] = [.. kv.Value];
            }
        }
        else if (iface.Parent is not null)
        {
            Dropped.Add(iface.Name + ": parent " + iface.Parent + " is outside the generated groups; the class derives from PlatformObject");
        }
        _occupied[iface.Name] = occ;
        foreach (string n in s_objectMembers)
        {
            occ.TryAdd(n, ["object"]);
        }

        _ns = ns;
        var ctx = new Ctx { Type = iface.Name, Iface = iface, Occupied = occ, Body = new StringBuilder(), Callback = iface.IsCallback };
        var members = _model.EffectiveMembers(iface).Where(m => InTier(m.Source)).ToList();
        ctx.All = members;

        foreach (var m in members.OfType<IdlConst>())
        {
            EmitConst(ctx, m);
        }
        foreach (var m in members.OfType<IdlAttribute>())
        {
            EmitAttribute(ctx, m);
        }
        var ops = members.OfType<IdlOperation>().ToList();
        foreach (var m in ops)
        {
            EmitOperation(ctx, m);
        }
        foreach (var m in ops)
        {
            EmitConvenience(ctx, m);
        }
        EmitIndexers(ctx);
        foreach (var m in members.OfType<IdlCollection>())
        {
            EmitCollection(ctx, m);
        }
        var ctors = members.OfType<IdlConstructor>().Where(c => !c.HasExtAttr("HTMLConstructor")).ToList();
        foreach (var c in ctors)
        {
            EmitConstructor(ctx, c);
        }
        if (iface.GetExtAttr("LegacyFactoryFunction") is { Form: ExtAttrForm.NamedArgList } factory && AvailableAll(factory.Arguments.Select(a => a.Type), out _))
        {
            // The C# face of the legacy factory function (Web IDL 3.3.2, "new Option(...)" without the interface object): a static
            // partial method New<Name>, which the constructor-less IDL leaves to behaviour.
            string factoryName = "New" + factory.Value;
            string text = ParamText(factory.Arguments, false);
            string norm = ImplementedScanner.Normalize(text);
            string sig = "public static partial " + iface.Name + " " + factoryName + "(" + text + ")";
            Doc(ctx.Body, "    ", "The legacy factory function <c>" + factory.Value + "</c>: creates the object the way script's <c>" + factory.Value + "(...)</c> does.");
            ctx.Body.Append("    ").Append(sig).Append(";\n");
            if (!Implemented(ctx, factoryName, norm))
            {
                ctx.Stubs++;
                ctx.Body.Append("    ").Append(sig).Append(" => ").Append(Throw).Append(CsString(ctx.Type + "." + factoryName)).Append(");\n");
            }
            ctx.Body.Append('\n');
            ctx.Members++;
            var fargs = factory.Arguments;
            int ftotal = fargs.Count;
            int ffirst = ftotal;
            while (ffirst > 0 && (fargs[ffirst - 1].Optional || fargs[ffirst - 1].Variadic))
            {
                ffirst--;
            }
            for (int n = ffirst; n < ftotal; n++)
            {
                var call = new List<string>();
                for (int i = 0; i < ftotal; i++)
                {
                    if (i < n)
                    {
                        call.Add(Naming.ParameterName(fargs[i].Name));
                    }
                    else if (fargs[i].Variadic)
                    {
                        call.Add("[]");
                    }
                    else
                    {
                        ParamDecl(fargs[i], false, out string? fwd);
                        call.Add(fwd ?? "default");
                    }
                }
                Doc(ctx.Body, "    ", "The legacy factory function, leaving out the trailing optional arguments (they take their IDL defaults).");
                ctx.Body.Append("    public static ").Append(iface.Name).Append(' ').Append(factoryName).Append('(').Append(ParamText(fargs.Take(n).ToList(), false)).Append(") => ").Append(factoryName).Append('(').Append(string.Join(", ", call)).Append(");\n\n");
                ctx.Members++;
            }
        }

        var sb = new StringBuilder();
        string kind = iface.IsCallback ? "callback interface" : "interface";
        Doc(sb, "", "The Web IDL " + kind + " <c>" + iface.Name + "</c>.");
        if (!iface.IsCallback)
        {
            sb.Append("/// <remarks>\n/// Members are <c>virtual</c> and generated as <c>partial</c>: behaviour is written in the hand-written part of this class. A member\n/// without an implementation throws <see cref=\"RecursiveAI.OneWebRuntime.PlatformMemberNotImplementedException\"/>.\n/// Platform objects belong to one document and are used on its event-loop thread only.\n/// </remarks>\n");
        }
        var bases = new List<string>();
        if (iface.IsCallback)
        {
        }
        else
        {
            bases.Add(parentName is null ? "RecursiveAI.OneWebRuntime.PlatformObject" : Qualify(parentName));
        }
        bases.AddRange(ctx.Bases);
        sb.Append("public partial ").Append(iface.IsCallback ? "interface " : "class ").Append(iface.Name);
        if (bases.Count > 0)
        {
            sb.Append(" : ").Append(string.Join(", ", bases));
        }
        sb.Append("\n{\n");
        if (!iface.IsCallback)
        {
            bool tokenCtor = HasZeroArgConstructor(iface);
            string chain = parentName is not null && HasZeroArgConstructor(_model.Interfaces[parentName]) ? " : base(default(RecursiveAI.OneWebRuntime.InheritanceToken))" : "";
            sb.Append("    /// <summary>Creates the object; the hand-written part sets up its state. Hand-written constructors chain to this one with <c>: this()</c>.</summary>\n    protected ").Append(iface.Name).Append(tokenCtor ? "(RecursiveAI.OneWebRuntime.InheritanceToken token)" : "()").Append(chain).Append("\n    {\n").Append(tokenCtor ? "        _ = token;\n" : "").Append("    }\n\n");
        }
        if (_browser && !iface.IsCallback)
        {
            ctx.Body.Append("    /// <summary>Makes the object for a page object of this interface; the runtime attaches the page object.</summary>\n").Append(BrowserFactory(iface));
            RegisterBrowserType(ns, iface);
        }
        sb.Append(ctx.Body);
        if (sb[^1] == '\n' && sb.Length > 2 && sb[^2] == '\n')
        {
            sb.Length--;
        }
        sb.Append("}\n");
        Add(ns, iface.Name, iface.Source, sb.ToString());
        if (!iface.IsCallback)
        {
            AddJs(ns, iface.Name, iface.Source, BuildInterfaceJs(ctx, parentName));
        }
        else
        {
            AddJs(ns, iface.Name, iface.Source, BuildCallbackInterfaceJs(ctx));
        }
        var c0 = Count(ns);
        c0[0]++;
        c0[5] += ctx.Members;
        c0[6] += ctx.Stubs;
        return occ;
    }

    private string ChainThis(IdlInterface i) => HasZeroArgConstructor(i) ? "this(default(RecursiveAI.OneWebRuntime.InheritanceToken))" : "this()";

    private bool HasZeroArgConstructor(IdlInterface i) =>
        !i.IsCallback && _model.EffectiveMembers(i).OfType<IdlConstructor>().Any(c => !c.HasExtAttr("HTMLConstructor") && c.Arguments.All(a => a.Optional || a.Variadic) && AvailableAll(c.Arguments.Select(a => a.Type), out _));

    private void EmitNamespace(IdlNamespace n)
    {
        _ns = Naming.GroupNamespace(n.Source);
        var iface = new IdlInterface(n.Name, null, false, false, false, n.Members, n.ExtAttrs, n.Source);
        var occ = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string o in s_objectMembers)
        {
            occ[o] = ["object"];
        }
        var ctx = new Ctx { Type = n.Name, Iface = iface, Occupied = occ, Body = new StringBuilder() };
        // Namespace members are static. The copies made here are the keys of ctx.Names, so ctx.All holds the same instances for the script bindings.
        var members = n.Members.Where(m => InTier(m.Source)).Select(m => m switch
        {
            IdlAttribute a => (IdlMember)(a with { IsStatic = true }),
            IdlOperation o => o with { IsStatic = true },
            _ => m,
        }).ToList();
        ctx.All = members;
        foreach (var m in members.OfType<IdlConst>())
        {
            EmitConst(ctx, m);
        }
        foreach (var m in members.OfType<IdlAttribute>())
        {
            EmitAttribute(ctx, m);
        }
        foreach (var m in members.OfType<IdlOperation>())
        {
            EmitOperation(ctx, m);
        }
        var sb = new StringBuilder();
        Doc(sb, "", "The Web IDL namespace <c>" + n.Name + "</c>.");
        sb.Append("public static partial class ").Append(n.Name).Append("\n{\n").Append(ctx.Body).Append("}\n");
        Add(_ns, n.Name, n.Source, sb.ToString());
        AddJs(_ns, n.Name, n.Source, BuildNamespaceJs(ctx, n));
        var c0 = Count(_ns);
        c0[4]++;
        c0[5] += ctx.Members;
        c0[6] += ctx.Stubs;
    }

    // Chooses the C# name for a member, or null when an ancestor or an earlier declaration already provides it.
    private static string? Claim(Ctx c, string preferred, bool isMethod, string methodKey, string what)
    {
        // Override: Window.window is the browsing context's WindowProxy; C# cannot name a member after its type.
        string name = preferred == c.Type ? (c.Type == "Window" ? "WindowProxy" : preferred + "_") : preferred;
        string key = isMethod ? "m:" + methodKey : "-";
        while (true)
        {
            if (!c.Occupied.TryGetValue(name, out var keys))
            {
                c.Occupied[name] = [key];
                return name;
            }
            if (keys.Contains(key) && !keys.Contains("object"))
            {
                return null;
            }
            if (isMethod && keys.All(k => k.StartsWith("m:", StringComparison.Ordinal)))
            {
                keys.Add(key);
                return name;
            }
            name += "_";
        }
    }

    private static string Key(Ctx c, string member, string paramList) => ImplementedScanner.Key(c.Type, member, paramList);

    private bool Implemented(Ctx c, string member, string normalizedParams) => _implemented.Contains(Key(c, member, normalizedParams));

    private Dictionary<string, List<string>>? _derived;

    // Every class, generated or hand-written, that derives from the type, directly or not.
    private List<string> Derived(string type)
    {
        if (_derived is null)
        {
            var direct = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            void Add(string sub, string parent)
            {
                if (!direct.TryGetValue(parent, out var list))
                {
                    direct[parent] = list = [];
                }

                list.Add(sub);
            }

            foreach (var i in _model.Interfaces.Values)
            {
                if (i.Parent is not null)
                {
                    Add(i.Name, i.Parent);
                }
            }

            foreach (var (sub, parents) in _classes.Bases)
            {
                foreach (string parent in parents)
                {
                    Add(sub, parent);
                }
            }

            _derived = direct;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new List<string> { type };
        for (int i = 0; i < queue.Count; i++)
        {
            foreach (string sub in _derived.TryGetValue(queue[i], out var subs) ? subs : [])
            {
                if (seen.Add(sub))
                {
                    queue.Add(sub);
                }
            }
        }

        queue.RemoveAt(0);
        return queue;
    }

    // Members that run inside the custom element reactions bracket are overridden through their Core method.
    private bool OverriddenBelow(Ctx c, string member, string normalizedParams) =>
        Derived(c.Type).Exists(d => _implemented.Contains(ImplementedScanner.Key(d, member, normalizedParams))
            || _implemented.Contains(ImplementedScanner.Key(d, member + "Core", normalizedParams)));

    private static string Mod(Ctx c, bool isStatic) => c.Callback ? "" : isStatic ? "public static partial " : "public virtual partial ";

    private const string Throw = "throw global::RecursiveAI.OneWebRuntime.PlatformMemberNotImplementedException.For(";

    private void EmitConst(Ctx c, IdlConst k)
    {
        string? name = Claim(c, Naming.ConstantName(k.Name), false, "", "const");
        if (name is null)
        {
            return;
        }
        c.Names[k] = name;
        string type = _types.Map(k.Type);
        string value = k.Value.Kind switch
        {
            IdlValueKind.Boolean => k.Value.Text,
            IdlValueKind.Infinity => "double.PositiveInfinity",
            IdlValueKind.NegativeInfinity => "double.NegativeInfinity",
            IdlValueKind.NaN => "double.NaN",
            _ => "(" + type + ")" + k.Value.Text,
        };
        if (k.Value.Kind == IdlValueKind.Boolean)
        {
            value = k.Value.Text;
        }
        Doc(c.Body, "    ", "The constant <c>" + k.Name + "</c> of <c>" + c.Type + "</c>.");
        c.Body.Append(c.Callback ? "    public const " : "    public const ").Append(type).Append(' ').Append(name).Append(" = ").Append(value).Append(";\n\n");
        c.Members++;
    }

    private void EmitAttribute(Ctx c, IdlAttribute a)
    {
        string what = c.Type + "." + a.Name;
        if (a.Name.Contains('-', StringComparison.Ordinal))
        {
            // CSSOM "CSS declaration blocks": a dashed attribute is the dashed-attribute alias of the camel-cased one (same behaviour, other name); C# has the camel-cased member, script gets both names.
            Dropped.Add(what + ": dashed alias of the camel-cased attribute; reachable by name through GetPropertyValue and SetProperty");
            return;
        }
        if (!Available(a.Type, out string missing))
        {
            Dropped.Add(what + ": type " + missing + " is outside the generated groups");
            return;
        }
        if (Naming.IsEventHandlerAttribute(a))
        {
            EmitEventHandler(c, a);
            return;
        }
        if (a.IsInherit && !a.IsReadonly && !a.IsStatic && !c.Callback && c.Occupied.ContainsKey(Naming.MemberName(a.Name)))
        {
            // Web IDL "inherit attribute": the interface makes an inherited read-only attribute writable. C# cannot add a setter to an inherited
            // get-only property, so the member hides it, reads through the base and writes through the hand-written partial Set<Name>.
            string inheritedName = Naming.MemberName(a.Name);
            c.Names[a] = inheritedName;
            string inheritedType = _types.Map(a.Type);
            Doc(c.Body, "    ", "The IDL attribute <c>" + a.Name + "</c> (inherit attribute: writable here, read-only on the parent interface).");
            c.Members++;
            c.Body.Append("    public new ").Append(inheritedType).Append(' ').Append(inheritedName).Append(" { get => base.").Append(inheritedName).Append("; set => Set").Append(inheritedName).Append("(value); }\n\n");
            c.Body.Append("    /// <summary>The behaviour of the <c>").Append(a.Name).Append("</c> setter.</summary>\n    private partial void Set").Append(inheritedName).Append('(').Append(inheritedType).Append(" value);\n");
            if (!Implemented(c, "Set" + inheritedName, ImplementedScanner.Normalize(inheritedType)))
            {
                c.Stubs++;
                c.Body.Append("    private partial void Set").Append(inheritedName).Append('(').Append(inheritedType).Append(" value) => ").Append(Throw).Append(CsString(c.Type + "." + a.Name)).Append(");\n");
            }
            c.Body.Append('\n');
            return;
        }
        // Override: BeforeUnloadEvent.returnValue is a string where Event.returnValue is a boolean; the member hides the inherited one.
        bool hides = c.Type == "BeforeUnloadEvent" && a.Name == "returnValue";
        string? name = hides ? Naming.MemberName(a.Name) : Claim(c, Naming.MemberName(a.Name), false, "", "attribute");
        if (name is null)
        {
            return;
        }
        c.Names[a] = name;
        string type = _types.Map(a.Type);
        Doc(c.Body, "    ", "The IDL attribute <c>" + a.Name + "</c>" + (a.IsReadonly ? " (read-only)" : "") + ".");
        c.Members++;
        if (c.Callback)
        {
            c.Body.Append("    ").Append(a.IsStatic ? "static " : "").Append(type).Append(' ').Append(name).Append(a.IsReadonly ? " { get; }\n\n" : " { get; set; }\n\n");
            return;
        }
        string accessors = a.IsReadonly ? "{ get; }" : "{ get; set; }";
        if (a.HasExtAttr("CEReactions") && !a.IsReadonly && !a.IsStatic)
        {
            // The setter runs inside the custom element reactions bracket (HTML 4.13.6); the behaviour is the protected partial <Name>Core.
            string coreName = name + "Core";
            if (_browser)
            {
                // The page runs custom element reactions itself (HTML 4.13.6); there is no bracket to open.
                c.Body.Append("    public ").Append(type).Append(' ').Append(name).Append("\n    {\n        get => ").Append(coreName).Append(";\n        set => ").Append(coreName).Append(" = value;\n    }\n\n");
            }
            else
            c.Body.Append("    public ").Append(type).Append(' ').Append(name).Append("\n    {\n        get => ").Append(coreName).Append(";\n        set\n        {\n            var scope = ReactionHost?.EnterReactions();\n            try\n            {\n                ")
                .Append(coreName).Append(" = value;\n            }\n            finally\n            {\n                scope?.Dispose();\n            }\n        }\n    }\n\n");
            c.Body.Append("    /// <summary>The behaviour of <c>").Append(name).Append("</c>; its setter is called inside the custom element reactions bracket.</summary>\n");
            c.Body.Append("    protected virtual partial ").Append(type).Append(' ').Append(coreName).Append(" { get; set; }\n");
            if (!Implemented(c, coreName, "-"))
            {
                string? reflected = _browser ? null : Reflection.Accessors(c.Type, a, type);
                if (reflected is not null)
                {
                    c.Body.Append("    protected virtual partial ").Append(type).Append(' ').Append(coreName).Append(reflected).Append('\n');
                }
                else
                {
                    c.Body.Append("    protected virtual partial ").Append(type).Append(' ').Append(coreName).Append(AccessorBody(c, a, type, name, false)).Append('\n');
                }
            }
            c.Body.Append('\n');
        }
        else
        {
            string modifiers = hides ? "public new virtual partial " : Mod(c, a.IsStatic);
            c.Body.Append("    ").Append(modifiers).Append(type).Append(' ').Append(name).Append(' ').Append(accessors).Append('\n');
            if (!Implemented(c, name, "-"))
            {
                string? reflected = _browser ? null : Reflection.Accessors(c.Type, a, type);
                if (reflected is not null)
                {
                    c.Body.Append("    ").Append(Mod(c, a.IsStatic)).Append(type).Append(' ').Append(name).Append(reflected).Append('\n');
                }
                else
                {
                    c.Body.Append("    ").Append(modifiers).Append(type).Append(' ').Append(name).Append(AccessorBody(c, a, type, name, a.IsReadonly)).Append('\n');
                }
            }
            c.Body.Append('\n');
        }
        if (a.IsStringifier && type.TrimEnd('?') == "string")
        {
            if (c.Occupied["ToString"].Add("stringifier"))
            {
                c.Names[a] = name;
                c.Body.Append("    /// <summary>The stringifier: the value of <see cref=\"").Append(name).Append("\"/>.</summary>\n    public override string ToString() => ").Append(name).Append(" ?? string.Empty;\n\n");
            }
        }
    }

    // The text after a member's declaration: the accessors (or, read-only, the arrow body) of a generated attribute that no hand-written code implements.
    private string AccessorBody(Ctx c, IdlAttribute a, string type, string name, bool readOnly)
    {
        if (!_browser && !OverriddenBelow(c, name, "-"))
        {
            c.Unbound.Add(a);
        }

        string thrown = Throw + CsString(c.Type + "." + name) + ")";
        string? get = _browser ? BrowserGet(c, a) : null;
        string? set = _browser && !readOnly ? BrowserSet(c, a, type) : null;
        if (get is null || (!readOnly && set is null))
        {
            c.Stubs++;
        }
        return readOnly ? " => " + (get ?? thrown) + ";" : " { get => " + (get ?? thrown) + "; set => " + (set ?? thrown) + "; }";
    }

    // The expression body of an operation that no hand-written code implements.
    private string OperationBody(Ctx c, IdlOperation op, string ret, string name)
    {
        string? built = _browser ? BrowserCall(c, op, ret) : null;
        if (built is null)
        {
            c.Stubs++;
            if (!OverriddenBelow(c, name, ImplementedScanner.Normalize(ParamText(op.Arguments, c.Callback))))
            {
                c.Unbound.Add(op);
            }

            return Throw + CsString(c.Type + "." + name) + ")";
        }
        return built;
    }

    private void EmitEventHandler(Ctx c, IdlAttribute a)
    {
        // Only EventHandler becomes a C# event; the error and beforeunload handlers have other signatures and stay script-only.
        if (a.Type.Name != "EventHandler" && !c.Callback)
        {
            // HTML 8.1.8.1: OnErrorEventHandler and OnBeforeUnloadEventHandler take other arguments and results; script reaches them through the
            // event handler adapter with the handler kind, C# listens with AddEventListener.
            c.Names[a] = a.Name;
            return;
        }
        if (!_typeNamespace.TryGetValue("Event", out var eventNs))
        {
            Dropped.Add(c.Type + "." + a.Name + ": handler type " + a.Type.Name + " has no C# event");
            return;
        }
        string preferred = Naming.EventName(a.Name);
        // A handler never takes a plain name that an attribute or method of this type, of an inherited type or of a derived type uses: the
        // attribute or method keeps the plain name and the handler gets the Event suffix, whatever order the members are emitted in.
        if ((c.Occupied.TryGetValue(preferred, out var existing) && existing.Any(k => k.StartsWith("m:", StringComparison.Ordinal) || k == "object" || k == "-"))
            || HandlerNameIsUsedInTree(c.Type, preferred))
        {
            preferred += "Event";
        }
        string? name = Claim(c, preferred, false, "", "event");
        if (name is null || c.Callback)
        {
            return;
        }
        c.Names[a] = name;
        string eventType = Qualify("Event");
        _ = eventNs;
        string type = Naming.EventType(a.Name);
        Doc(c.Body, "    ", "Raised for the <c>" + type + "</c> event (the IDL attribute <c>" + a.Name + "</c>); a handler added here is an event listener for it.");
        c.Body.Append("    public event System.Action<").Append(eventType).Append(">? ").Append(name).Append("\n    {\n        add => global::RecursiveAI.OneWebRuntime.Dom.EventHandlerAdapter.Add(this, ")
            .Append(CsString(type)).Append(", value);\n        remove => global::RecursiveAI.OneWebRuntime.Dom.EventHandlerAdapter.Remove(this, ").Append(CsString(type)).Append(", value);\n    }\n\n");
        c.Members++;
    }

    private Dictionary<string, HashSet<string>>? _plainMemberNames;

    // The C# names of the non-handler attributes and the named operations of each interface, own and mixed in.
    private Dictionary<string, HashSet<string>> PlainMemberNames()
    {
        if (_plainMemberNames is { } cached)
        {
            return cached;
        }
        var all = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var iface in _model.Interfaces.Values)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in _model.EffectiveMembers(iface))
            {
                if (m is IdlAttribute at && !Naming.IsEventHandlerAttribute(at))
                {
                    names.Add(Naming.MemberName(at.Name));
                }
                else if (m is IdlOperation op && op.Name is not null)
                {
                    names.Add(Naming.MemberName(op.Name));
                }
            }
            all[iface.Name] = names;
        }
        return _plainMemberNames = all;
    }

    private bool HandlerNameIsUsedInTree(string typeName, string preferred)
    {
        var names = PlainMemberNames();
        foreach (var iface in _model.Interfaces.Values)
        {
            if (!names[iface.Name].Contains(preferred))
            {
                continue;
            }
            // iface or one of its ancestors is typeName: the member is on the type itself or on a derived type.
            string? cur = iface.Name;
            for (int guard = 0; cur is not null && guard < 64; guard++)
            {
                if (cur == typeName)
                {
                    return true;
                }
                cur = _model.Interfaces.TryGetValue(cur, out var i) ? i.Parent : null;
            }
        }
        return false;
    }

    private string? MethodName(IdlOperation op)
    {
        if (op.Name is not null)
        {
            return Naming.MemberName(op.Name);
        }
        if ((op.Special & IdlSpecial.Deleter) != 0)
        {
            return IndexKind(op) == "uint" ? "DeleteIndexed" : "DeleteNamed";
        }
        return null;
    }

    private string? IndexKind(IdlOperation op)
    {
        if (op.Arguments.Count == 0)
        {
            return null;
        }
        string t = _types.Map(op.Arguments[0].Type);
        return t is "uint" or "string" ? t : null;
    }

    private void EmitOperation(Ctx c, IdlOperation op)
    {
        string what = c.Type + "." + (op.Name ?? "(anonymous)");
        if (!AvailableAll(op.Arguments.Select(a => a.Type).Append(op.ReturnType), out string missing))
        {
            Dropped.Add(what + ": type " + missing + " is outside the generated groups");
            return;
        }
        if (op.Name is null && (op.Special & IdlSpecial.Stringifier) != 0 && op.Arguments.Count == 0)
        {
            if (c.Occupied["ToString"].Add("stringifier") && !c.Callback)
            {
                c.Names[op] = "ToString";
                Doc(c.Body, "    ", "The stringifier of <c>" + c.Type + "</c>.");
                c.Body.Append("    public override partial string ToString();\n");
                if (!Implemented(c, "ToString", ""))
                {
                    c.Stubs++;
                    c.Body.Append("    public override partial string ToString() => ").Append(Throw).Append(CsString(c.Type + ".ToString")).Append(");\n");
                }
                c.Body.Append('\n');
                c.Members++;
            }
            return;
        }
        string? name = MethodName(op);
        if (name is null)
        {
            // An anonymous getter or setter: becomes an indexer accessor.
            string? index = IndexKind(op);
            if (index is null)
            {
                Dropped.Add(what + ": special operation without an integer or string argument");
                return;
            }
            AddIndexerAccessor(c, op, index);
            return;
        }
        string paramText = ParamText(op.Arguments, c.Callback);
        string norm = ImplementedScanner.Normalize(paramText);
        string? claimed = Claim(c, name, true, norm, "operation");
        if (claimed is null)
        {
            // A static method the derived interface redeclares (DOMPoint.fromPoint, PublicKeyCredential.isConditionalMediationAvailable): the base's C# method
            // stays, a hand-written `new` method on the derived class may answer differently, and the script binding calls that one.
            if (op.IsStatic && (op.Arguments.Count == 0 || _model.ResolveTypedefs(op.ReturnType).Name == c.Type))
            {
                c.Names[op] = name;
            }
            else if (!op.IsStatic && op.Arguments.Count == 0)
            {
                // An overload the interface repeats from an inherited member (select.remove() is ChildNode's remove()): the C# method is the
                // inherited one, and the script binding still needs it in the overload set.
                c.Names[op] = name;
            }
            return;
        }
        name = claimed;
        c.Names[op] = name;
        string ret = _types.Map(op.ReturnType);
        Doc(c.Body, "    ", "The IDL operation <c>" + (op.Name ?? "") + "</c>" + (op.IsStatic ? " (static)" : "") + ".");
        c.Members++;
        if (c.Callback)
        {
            c.Body.Append("    ").Append(ret).Append(' ').Append(name).Append('(').Append(paramText).Append(");\n\n");
            return;
        }
        if (op.HasExtAttr("CEReactions") && !op.IsStatic && !c.Callback)
        {
            // HTML 4.13.6: the member runs inside the custom element reactions bracket for C# callers as for script. The public member is
            // generated; the behaviour is the protected partial <Name>Core beside it.
            string coreName = name + "Core";
            string argNames = string.Join(", ", op.Arguments.Select(a => Naming.ParameterName(a.Name)));
            bool isVoid = ret == "void";
            if (_browser)
            {
                c.Body.Append("    public ").Append(ret).Append(' ').Append(name).Append('(').Append(paramText).Append(") => ").Append(coreName).Append('(').Append(argNames).Append(");\n\n");
            }
            else
            c.Body.Append("    public ").Append(ret).Append(' ').Append(name).Append('(').Append(paramText).Append(")\n    {\n        var scope = ReactionHost?.EnterReactions();\n        try\n        {\n            ")
                .Append(isVoid ? "" : "return ").Append(coreName).Append('(').Append(argNames).Append(");\n        }\n        finally\n        {\n            scope?.Dispose();\n        }\n    }\n\n");
            string coreSig = "protected virtual partial " + ret + " " + coreName + "(" + paramText + ")";
            c.Body.Append("    /// <summary>The behaviour of <c>").Append(name).Append("</c>, called inside the custom element reactions bracket.</summary>\n");
            c.Body.Append("    ").Append(coreSig).Append(";\n");
            if (!Implemented(c, coreName, norm))
            {
                c.Body.Append("    ").Append(coreSig).Append(" => ").Append(OperationBody(c, op, ret, name)).Append(";\n");
            }
            c.Body.Append('\n');
        }
        else
        {
            string sig = Mod(c, op.IsStatic) + ret + " " + name + "(" + paramText + ")";
            c.Body.Append("    ").Append(sig).Append(";\n");
            if (!Implemented(c, name, norm))
            {
                c.Body.Append("    ").Append(sig).Append(" => ").Append(OperationBody(c, op, ret, name)).Append(";\n");
            }
            c.Body.Append('\n');
        }
        if (op.Name is not null && (op.Special & (IdlSpecial.Getter | IdlSpecial.Setter)) != 0)
        {
            string? index = IndexKind(op);
            if (index is not null)
            {
                AddIndexerAccessor(c, op, index, name);
            }
        }
    }

    private void AddIndexerAccessor(Ctx c, IdlOperation op, string index, string? namedMethod = null)
    {
        if ((op.Special & IdlSpecial.Getter) != 0)
        {
            string type = _types.Map(op.ReturnType);
            c.Indexers.Add((index, type, "get", namedMethod is null ? null : namedMethod + "(@I@)", null, namedMethod is null, namedMethod ?? ""));
        }
        else if ((op.Special & IdlSpecial.Setter) != 0 && op.Arguments.Count == 2)
        {
            string type = _types.Map(op.Arguments[1].Type);
            c.Indexers.Add((index, type, "set", null, namedMethod is null ? null : namedMethod + "(@I@, value!)", namedMethod is null, namedMethod ?? ""));
        }
    }

    private void EmitIndexers(Ctx c)
    {
        // A member called Item (IDL item()) would clash with the indexer's default name; then every indexer of the class is renamed.
        string attr = c.Occupied.ContainsKey("Item") ? "    [System.Runtime.CompilerServices.IndexerName(\"Indexer\")]\n" : "";
        foreach (var group in c.Indexers.GroupBy(i => i.Index))
        {
            var getter = group.FirstOrDefault(i => i.Doc == "get");
            var setter = group.FirstOrDefault(i => i.Doc == "set");
            string index = group.Key;
            string type = getter.Type ?? setter.Type;
            if (getter.Type is not null && setter.Type is not null && getter.Type.TrimEnd('?') != setter.Type.TrimEnd('?'))
            {
                // The setter takes a different type than the getter returns; keep the getter and the setter as separate members is not possible on one indexer.
                setter = default;
            }
            if (c.Occupied.TryGetValue("this[" + index + "]", out _))
            {
                continue;
            }
            c.Occupied["this[" + index + "]"] = ["-"];
            if (getter.Type is not null && setter.Type is not null && getter.Partial != setter.Partial)
            {
                setter = default;
            }
            bool partial = (getter.Type is not null ? getter.Partial : true) && (setter.Type is not null ? setter.Partial : true);
            string accessors;
            string param = index + " " + (index == "uint" ? "index" : "name");
            c.Members++;
            Doc(c.Body, "    ", "The " + (index == "uint" ? "indexed" : "named") + " property accessor.");
            if (c.Callback)
            {
                continue;
            }
            if (partial)
            {
                accessors = (getter.Type is not null ? "get; " : "") + (setter.Type is not null ? "set; " : "");
                string decl = "public virtual partial " + type + " this[" + param + "] { " + accessors + "}";
                c.Body.Append(attr).Append("    ").Append(decl).Append('\n');
                if (!Implemented(c, "this", index))
                {
                    c.Stubs++;
                    string t = Throw + CsString(c.Type + ".this") + ")";
                    c.Body.Append("    ").Append("public virtual partial ").Append(type).Append(" this[").Append(param).Append("] { ")
                        .Append(getter.Type is not null ? "get => " + t + "; " : "").Append(setter.Type is not null ? "set => " + t + "; " : "").Append("}\n");
                }
            }
            else
            {
                string nameArg = index == "uint" ? "index" : "name";
                var sb = new StringBuilder();
                if (getter.Type is not null)
                {
                    sb.Append("get => ").Append(getter.Get!.Replace("@I@", nameArg, StringComparison.Ordinal)).Append("; ");
                }
                if (setter.Type is not null)
                {
                    sb.Append("set => ").Append(setter.Set!.Replace("@I@", nameArg, StringComparison.Ordinal)).Append("; ");
                }
                c.Body.Append(attr).Append("    public ").Append(type).Append(" this[").Append(param).Append("] { ").Append(sb).Append("}\n");
            }
            c.Body.Append('\n');
        }
    }

    // Shorter overloads for trailing optional and variadic arguments, forwarding the IDL defaults.
    private void EmitConvenience(Ctx c, IdlOperation op)
    {
        string? name = MethodName(op);
        if (name is null || c.Callback || op.Arguments.Count == 0)
        {
            return;
        }
        if (!AvailableAll(op.Arguments.Select(a => a.Type).Append(op.ReturnType), out _))
        {
            return;
        }
        int total = op.Arguments.Count;
        int firstOptional = total;
        while (firstOptional > 0 && (op.Arguments[firstOptional - 1].Optional || op.Arguments[firstOptional - 1].Variadic))
        {
            firstOptional--;
        }
        if (firstOptional == total)
        {
            return;
        }
        string ret = _types.Map(op.ReturnType);
        // The emitted name may differ from the IDL name when the claim renamed it; find it again by the full signature.
        string fullNorm = ImplementedScanner.Normalize(ParamText(op.Arguments, false));
        string baseName = ResolveName(c, name, fullNorm);
        if (baseName.Length == 0)
        {
            return;
        }
        for (int n = firstOptional; n < total; n++)
        {
            var shown = op.Arguments.Take(n).ToList();
            string paramText = ParamText(shown, false);
            string norm = ImplementedScanner.Normalize(paramText);
            string? claimed = Claim(c, baseName, true, norm, "overload");
            if (claimed is null || claimed != baseName)
            {
                continue;
            }
            var call = new List<string>();
            for (int i = 0; i < total; i++)
            {
                var a = op.Arguments[i];
                if (i < n)
                {
                    call.Add(Naming.ParameterName(a.Name));
                }
                else if (a.Variadic)
                {
                    call.Add("[]");
                }
                else
                {
                    ParamDecl(a, false, out string? fwd);
                    call.Add(fwd ?? "default");
                }
            }
            Doc(c.Body, "    ", "Overload of <c>" + op.Name + "</c> that leaves out the trailing optional arguments (they take their IDL defaults).");
            string mod = op.IsStatic ? "public static " : "public ";
            c.Body.Append("    ").Append(mod).Append(ret).Append(' ').Append(baseName).Append('(').Append(paramText).Append(") => ").Append(baseName).Append('(').Append(string.Join(", ", call)).Append(");\n\n");
            c.Members++;
        }
    }

    private static string ResolveName(Ctx c, string name, string norm)
    {
        string probe = name;
        for (int guard = 0; guard < 4; guard++)
        {
            if (c.Occupied.TryGetValue(probe, out var keys) && keys.Contains("m:" + norm))
            {
                return probe;
            }
            probe += "_";
        }
        return "";
    }

    private void EmitCollection(Ctx c, IdlCollection col)
    {
        if (c.Callback)
        {
            return;
        }
        var all = new List<IdlType> { col.ValueType };
        if (col.KeyType is not null)
        {
            all.Add(col.KeyType);
        }
        if (!AvailableAll(all, out string missing))
        {
            Dropped.Add(c.Type + "." + col.Kind + ": type " + missing + " is outside the generated groups");
            return;
        }
        c.Collection = col;
        string self = c.Type;
        string v = _types.Map(col.ValueType);
        string k = col.KeyType is null ? "uint" : _types.Map(col.KeyType);
        string kvp = "System.Collections.Generic.KeyValuePair<" + k + ", " + v + ">";
        var b = c.Body;
        void Partial(string name, string sigTail, string retType, string norm, string doc, string? browserBody = null)
        {
            string? claimed = Claim(c, name, true, norm, "collection");
            if (claimed is null)
            {
                return;
            }
            string sig = "public virtual partial " + retType + " " + claimed + sigTail;
            Doc(b, "    ", doc);
            b.Append("    ").Append(sig).Append(";\n");
            c.CollectionParts++;
            if (!Implemented(c, claimed, norm))
            {
                if (!OverriddenBelow(c, claimed, norm))
                {
                    c.CollectionStubs++;
                }

                if (browserBody is not null)
                {
                    b.Append("    ").Append(sig).Append(" => ").Append(browserBody).Append(";\n");
                }
                else
                {
                    c.Stubs++;
                    b.Append("    ").Append(sig).Append(" => ").Append(Throw).Append(CsString(c.Type + "." + claimed)).Append(");\n");
                }
            }
            b.Append('\n');
            c.Members++;
        }
        void Plain(string name, string text, string norm, string doc)
        {
            string? claimed = Claim(c, name, true, norm, "collection");
            if (claimed is null)
            {
                return;
            }
            Doc(b, "    ", doc);
            b.Append("    ").Append(text.Replace("@NAME@", claimed, StringComparison.Ordinal)).Append("\n\n");
            c.Members++;
        }
        void Prop(string name, string type, string doc)
        {
            string? claimed = Claim(c, name, false, "", "collection");
            if (claimed is null)
            {
                return;
            }
            string sig = "public virtual partial " + type + " " + claimed + " { get; }";
            Doc(b, "    ", doc);
            b.Append("    ").Append(sig).Append('\n');
            if (!Implemented(c, claimed, "-"))
            {
                c.Stubs++;
                b.Append("    public virtual partial ").Append(type).Append(' ').Append(claimed).Append(" => ").Append(Throw).Append(CsString(c.Type + "." + claimed)).Append(");\n");
            }
            b.Append('\n');
            c.Members++;
        }
        string enumerable = "System.Collections.Generic.IEnumerable<";
        switch (col.Kind)
        {
            case IdlCollectionKind.Iterable when col.KeyType is null:
                c.Bases.Add(enumerable + v + ">");
                Partial("GetEnumerator", "()", "System.Collections.Generic.IEnumerator<" + v + ">", "", "Returns an enumerator over the values (the IDL value iterator).", _browser ? BrowserValueIterator(col.ValueType) : null);
                b.Append("    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();\n\n");
                Plain("Keys", "public " + enumerable + "uint> @NAME@()\n    {\n        uint index = 0;\n        foreach (var item in this)\n        {\n            _ = item;\n            yield return index++;\n        }\n    }", "", "The indices of the values (IDL <c>keys()</c>).");
                Plain("Values", "public " + enumerable + v + "> @NAME@() => this;", "", "The values (IDL <c>values()</c>).");
                Plain("Entries", "public " + enumerable + "System.Collections.Generic.KeyValuePair<uint, " + v + ">> @NAME@()\n    {\n        uint index = 0;\n        foreach (var item in this)\n        {\n            yield return new System.Collections.Generic.KeyValuePair<uint, " + v + ">(index++, item);\n        }\n    }", "", "The index and value pairs (IDL <c>entries()</c>).");
                Plain("ForEach", "public void @NAME@(System.Action<" + v + ", uint, " + self + "> callback)\n    {\n        System.ArgumentNullException.ThrowIfNull(callback);\n        uint index = 0;\n        foreach (var item in this)\n        {\n            callback(item, index++, this);\n        }\n    }", "Action<" + v + ",uint," + self + ">", "Calls <paramref name=\"callback\"/> for each value (IDL <c>forEach</c>).");
                break;
            case IdlCollectionKind.Iterable:
                c.Bases.Add(enumerable + kvp + ">");
                Partial("GetEnumerator", "()", "System.Collections.Generic.IEnumerator<" + kvp + ">", "", "Returns an enumerator over the key and value pairs (the IDL pair iterator).", _browser ? BrowserPairIterator(col) : null);
                b.Append("    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();\n\n");
                Plain("Keys", "public " + enumerable + k + "> @NAME@()\n    {\n        foreach (var pair in this)\n        {\n            yield return pair.Key;\n        }\n    }", "", "The keys (IDL <c>keys()</c>).");
                Plain("Values", "public " + enumerable + v + "> @NAME@()\n    {\n        foreach (var pair in this)\n        {\n            yield return pair.Value;\n        }\n    }", "", "The values (IDL <c>values()</c>).");
                Plain("Entries", "public " + enumerable + kvp + "> @NAME@() => this;", "", "The key and value pairs (IDL <c>entries()</c>).");
                Plain("ForEach", "public void @NAME@(System.Action<" + v + ", " + k + ", " + self + "> callback)\n    {\n        System.ArgumentNullException.ThrowIfNull(callback);\n        foreach (var pair in this)\n        {\n            callback(pair.Value, pair.Key, this);\n        }\n    }", "Action<" + v + "," + k + "," + self + ">", "Calls <paramref name=\"callback\"/> for each pair (IDL <c>forEach</c>).");
                break;
            case IdlCollectionKind.AsyncIterable:
                {
                    string item = col.KeyType is null ? v : kvp;
                    c.Bases.Add("System.Collections.Generic.IAsyncEnumerable<" + item + ">");
                    Partial("GetAsyncEnumerator", "(System.Threading.CancellationToken cancellationToken)", "System.Collections.Generic.IAsyncEnumerator<" + item + ">", "CancellationToken", "Returns an asynchronous enumerator (the IDL async iterator).");
                    break;
                }
            case IdlCollectionKind.Maplike:
                c.Bases.Add(enumerable + kvp + ">");
                Prop("Size", "uint", "The number of entries (IDL <c>size</c>).");
                Partial("Has", "(" + k + " key)", "bool", k, "Whether the map has the key (IDL <c>has</c>).");
                Partial("Get", "(" + k + " key)", v + (v.EndsWith('?') ? "" : "?"), k, "The value for the key, or null (IDL <c>get</c>).");
                Partial("Entries", "()", enumerable + kvp + ">", "", "The key and value pairs (IDL <c>entries()</c>).");
                Plain("Keys", "public " + enumerable + k + "> @NAME@()\n    {\n        foreach (var pair in Entries())\n        {\n            yield return pair.Key;\n        }\n    }", "", "The keys (IDL <c>keys()</c>).");
                Plain("Values", "public " + enumerable + v + "> @NAME@()\n    {\n        foreach (var pair in Entries())\n        {\n            yield return pair.Value;\n        }\n    }", "", "The values (IDL <c>values()</c>).");
                Plain("ForEach", "public void @NAME@(System.Action<" + v + ", " + k + ", " + self + "> callback)\n    {\n        System.ArgumentNullException.ThrowIfNull(callback);\n        foreach (var pair in Entries())\n        {\n            callback(pair.Value, pair.Key, this);\n        }\n    }", "Action<" + v + "," + k + "," + self + ">", "Calls <paramref name=\"callback\"/> for each pair (IDL <c>forEach</c>).");
                b.Append("    /// <summary>Enumerates the key and value pairs.</summary>\n    public System.Collections.Generic.IEnumerator<").Append(kvp).Append("> GetEnumerator() => Entries().GetEnumerator();\n\n    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();\n\n");
                if (!col.IsReadonly)
                {
                    Partial("Set", "(" + k + " key, " + v + " value)", self, k + "," + v, "Sets the value for the key (IDL <c>set</c>).");
                    Partial("Delete", "(" + k + " key)", "bool", k, "Removes the key (IDL <c>delete</c>).");
                    Partial("Clear", "()", "void", "", "Removes every entry (IDL <c>clear</c>).");
                }
                break;
            case IdlCollectionKind.Setlike:
                c.Bases.Add(enumerable + v + ">");
                Prop("Size", "uint", "The number of values (IDL <c>size</c>).");
                Partial("Has", "(" + v + " value)", "bool", v, "Whether the set has the value (IDL <c>has</c>).");
                Partial("Values", "()", enumerable + v + ">", "", "The values (IDL <c>values()</c>).");
                Plain("Keys", "public " + enumerable + v + "> @NAME@() => Values();", "", "The values (IDL <c>keys()</c>).");
                Plain("Entries", "public " + enumerable + "System.Collections.Generic.KeyValuePair<" + v + ", " + v + ">> @NAME@()\n    {\n        foreach (var item in Values())\n        {\n            yield return new System.Collections.Generic.KeyValuePair<" + v + ", " + v + ">(item, item);\n        }\n    }", "", "The value and value pairs (IDL <c>entries()</c>).");
                Plain("ForEach", "public void @NAME@(System.Action<" + v + ", " + v + ", " + self + "> callback)\n    {\n        System.ArgumentNullException.ThrowIfNull(callback);\n        foreach (var item in Values())\n        {\n            callback(item, item, this);\n        }\n    }", "Action<" + v + "," + v + "," + self + ">", "Calls <paramref name=\"callback\"/> for each value (IDL <c>forEach</c>).");
                b.Append("    /// <summary>Enumerates the values.</summary>\n    public System.Collections.Generic.IEnumerator<").Append(v).Append("> GetEnumerator() => Values().GetEnumerator();\n\n    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();\n\n");
                if (!col.IsReadonly)
                {
                    Partial("Add", "(" + v + " value)", self, v, "Adds the value (IDL <c>add</c>).");
                    Partial("Delete", "(" + v + " value)", "bool", v, "Removes the value (IDL <c>delete</c>).");
                    Partial("Clear", "()", "void", "", "Removes every value (IDL <c>clear</c>).");
                }
                break;
        }
    }

    private void EmitConstructor(Ctx c, IdlConstructor ctor)
    {
        if (c.Callback)
        {
            return;
        }
        if (!AvailableAll(ctor.Arguments.Select(a => a.Type), out string missing))
        {
            Dropped.Add(c.Type + ".constructor: type " + missing + " is outside the generated groups");
            return;
        }
        var args = ctor.Arguments;
        string full = ParamText(args, false);
        string norm = ImplementedScanner.Normalize(full);
        var keys = c.CtorKeys;
        if (!keys.Add(norm))
        {
            return;
        }
        c.Ctors.Add(ctor);
        Doc(c.Body, "    ", "Creates the object (the IDL constructor); the work is done by the partial method <c>Construct</c>.");
        string callArgs = string.Join(", ", args.Select(a => Naming.ParameterName(a.Name)));
        c.Body.Append("    public ").Append(c.Type).Append('(').Append(full).Append(") : ").Append(ChainThis(c.Iface)).Append("\n    {\n        Construct(").Append(callArgs).Append(");\n    }\n\n");
        string sig = "private partial void Construct(" + full + ")";
        c.Body.Append("    ").Append(sig).Append(";\n");
        if (!Implemented(c, "Construct", norm))
        {
            string? built = _browser ? BrowserConstruct(c, ctor) : null;
            if (built is null)
            {
                c.Stubs++;
                c.Unbound.Add(ctor);
            }
            c.Body.Append("    ").Append(sig).Append("\n    {\n        ").Append(built ?? Throw + CsString(c.Type + " constructor") + ");").Append("\n    }\n");
        }
        c.Body.Append('\n');
        c.Members++;
        // Shorter constructors for trailing optional arguments.
        int total = args.Count;
        int first = total;
        while (first > 0 && (args[first - 1].Optional || args[first - 1].Variadic))
        {
            first--;
        }
        for (int n = first; n < total; n++)
        {
            string shortText = ParamText(args.Take(n).ToList(), false);
            string shortNorm = ImplementedScanner.Normalize(shortText);
            if (!keys.Add(shortNorm))
            {
                continue;
            }
            var call = new List<string>();
            for (int i = 0; i < total; i++)
            {
                if (i < n)
                {
                    call.Add(Naming.ParameterName(args[i].Name));
                }
                else if (args[i].Variadic)
                {
                    call.Add("[]");
                }
                else
                {
                    ParamDecl(args[i], false, out string? fwd);
                    call.Add(fwd ?? "default");
                }
            }
            Doc(c.Body, "    ", "Creates the object, leaving out the trailing optional arguments (they take their IDL defaults).");
            c.Body.Append("    public ").Append(c.Type).Append('(').Append(shortText).Append(") : this(").Append(string.Join(", ", call)).Append(")\n    {\n    }\n\n");
            c.Members++;
        }
    }
}
