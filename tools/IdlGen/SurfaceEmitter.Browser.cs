using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// The browser backend's face of the generator: the same public surface, with the bodies of attributes, operations and constructors
/// forwarding to the page's real objects through the runtime's <c>Js</c> class. A member whose types the forwarding cannot carry yet
/// keeps the not-implemented body, and a member the backend's hand-written code implements is left to it, exactly as for the engine's surface.
/// </summary>
internal sealed partial class SurfaceEmitter
{
    private const string JsClass = "global::RecursiveAI.OneWebRuntime.Js";

    private readonly bool _browser;
    private readonly SortedDictionary<string, List<(string Js, string Cs)>> _registry = new(StringComparer.Ordinal);

    private enum BKind
    {
        Void,
        String,
        Bool,
        Num,
        Obj,
        Enum,
        Any,
        ListString,
        ListObj,
        UnionObj,
        UnionObjString,
        ByteUnion,
        Unsupported,
    }

    private readonly record struct BType(BKind Kind, string Cs, bool Nullable);

    // Which forwarding applies to a type: Web IDL §3.2 conversions between ECMAScript values and IDL values are done by the page; what the
    // C# side needs is only the C# type of the result.
    private BType Classify(IdlType type)
    {
        var t = _model.ResolveTypedefs(type);
        switch (t.Kind)
        {
            case IdlTypeKind.Named:
                if (t.Name == "undefined")
                {
                    return new(BKind.Void, "void", false);
                }
                if (s_stringNames.Contains(t.Name))
                {
                    return new(BKind.String, "string", t.Nullable);
                }
                if (t.Name == "boolean")
                {
                    return new(BKind.Bool, "bool", t.Nullable);
                }
                if (s_numericNames.Contains(t.Name))
                {
                    return new(BKind.Num, _types.Map(t with { Nullable = false }), t.Nullable);
                }
                if (t.Name is "any" or "object")
                {
                    return new(BKind.Any, "object?", t.Name == "any" || t.Nullable);
                }
                if (t.Name == "WindowProxy")
                {
                    return new(BKind.Obj, Qualify("Window"), t.Nullable);
                }
                if (_model.Enums.ContainsKey(t.Name) && _typeNamespace.ContainsKey(t.Name))
                {
                    return new(BKind.Enum, Qualify(t.Name), t.Nullable);
                }
                if (_model.Interfaces.TryGetValue(t.Name, out var iface) && !iface.IsCallback && _typeNamespace.ContainsKey(t.Name))
                {
                    return new(BKind.Obj, Qualify(Naming.TypeName(t.Name)), t.Nullable);
                }
                return new(BKind.Unsupported, "", false);
            case IdlTypeKind.Generic when t.Name is "sequence" or "FrozenArray":
                var inner = Classify(t.Arguments[0]);
                if (inner.Nullable)
                {
                    return new(BKind.Unsupported, "", false);
                }
                return inner.Kind switch
                {
                    BKind.String => new(BKind.ListString, "string", t.Nullable),
                    BKind.Obj => new(BKind.ListObj, inner.Cs, t.Nullable),
                    _ => new(BKind.Unsupported, "", false),
                };
            case IdlTypeKind.Union:
                // A union that collapses to one C# type (Trusted Types leave only the string) is that type.
                var members = _types.UnionMemberTypes(t);
                if (members.Count == 1 && members[0] == "string")
                {
                    return new(BKind.String, "string", t.Nullable || t.Arguments.Any(a => a.Nullable));
                }
                // (Uint8ClampedArray or Float16Array), the pixels of an ImageData: read as the bytes the page holds.
                if (members.Count == 2 && members[0] == "System.Memory<byte>" && members[1] == "System.Memory<System.Half>")
                {
                    return new(BKind.ByteUnion, _types.Map(t with { Nullable = false }), false);
                }
                // A union of two interfaces is the one the page's object is (Web IDL 3.2.24: the value's platform object type picks the member).
                if (members.Count == 2 && t.Arguments.Count(a => { var m = Classify(a); return m.Kind == BKind.Obj && !m.Nullable; }) == 2)
                {
                    return new(BKind.UnionObj, _types.Map(t with { Nullable = false }), t.Nullable);
                }
                // A union of an interface and a string (FormDataEntryValue: a File or a string): a string is the page's string, an object the platform object it is.
                if (members.Count == 2 && !t.Nullable && !t.Arguments.Any(a => a.Nullable)
                    && t.Arguments.Count(a => Classify(a) is { Kind: BKind.String, Nullable: false }) == 1
                    && t.Arguments.Count(a => Classify(a) is { Kind: BKind.Obj, Nullable: false }) == 1)
                {
                    return new(BKind.UnionObjString, _types.Map(t with { Nullable = false }), false);
                }
                return new(BKind.Unsupported, "", false);
            default:
                return new(BKind.Unsupported, "", false);
        }
    }

    // The C# expression turning the raw script result `raw` into the declared type; null when the type has no forwarding.
    private static string? FromRaw(BType t, string raw)
    {
        switch (t.Kind)
        {
            case BKind.String:
                return t.Nullable ? JsClass + ".ToStringOrNull(" + raw + ")" : JsClass + ".ToStr(" + raw + ")";
            case BKind.Bool:
                return t.Nullable ? JsClass + ".ToBoolOrNull(" + raw + ")" : JsClass + ".ToBool(" + raw + ")";
            case BKind.Num:
                return t.Nullable
                    ? "(" + JsClass + ".ToDoubleOrNull(" + raw + ") is { } __d ? (" + t.Cs + "?)(" + t.Cs + ")__d : null)"
                    : "(" + t.Cs + ")" + JsClass + ".ToDouble(" + raw + ")";
            case BKind.Enum:
                string ext = t.Cs + "Extensions";
                return t.Nullable
                    ? "(" + JsClass + ".ToStringOrNull(" + raw + ") is { } __s && " + ext + ".TryParse(__s, out var __e) ? (" + t.Cs + "?)__e : null)"
                    : "(" + JsClass + ".ToStringOrNull(" + raw + ") is { } __s && " + ext + ".TryParse(__s, out var __e) ? __e : default)";
            case BKind.Obj:
                return t.Nullable ? JsClass + ".ToObject<" + t.Cs + ">(" + raw + ")" : JsClass + ".ToObjectNotNull<" + t.Cs + ">(" + raw + ")";
            case BKind.Any:
                return t.Nullable ? JsClass + ".ToAny(" + raw + ")" : JsClass + ".ToAny(" + raw + ")!";
            case BKind.UnionObj:
                // Both members are named in the generic call by the C# type of the union: Union<A, B> gives A and B.
                return JsClass + ".ToUnion<" + t.Cs[(t.Cs.IndexOf('<') + 1)..^1] + ">(" + raw + ")" + (t.Nullable ? "" : "!.Value");
            case BKind.UnionObjString:
                // Union<Interface, string> or Union<string, Interface>, by the order the C# type names them.
                string pair = t.Cs[(t.Cs.IndexOf('<') + 1)..^1];
                return pair.EndsWith(", string", StringComparison.Ordinal)
                    ? JsClass + ".ToObjectOrString<" + pair[..^8] + ">(" + raw + ")"
                    : JsClass + ".ToStringOrObject<" + pair[8..] + ">(" + raw + ")";
            case BKind.ByteUnion:
                return JsClass + ".ToByteUnion(" + raw + ")";
            default:
                return null;
        }
    }

    // The C# expression for an argument the call passes on; null when the argument's type cannot be passed.
    private string? ArgExpr(IdlType type, string name, string declaredType)
    {
        var t = _model.ResolveTypedefs(type);
        if (t.Kind == IdlTypeKind.Union)
        {
            return JsClass + ".Arg(" + name + ")";
        }
        // The runtime knows the first three, and a page function cannot stand for a constructor; every other callback is adapted here, so that a program carries the adapters of what it calls only.
        if (t.Kind == IdlTypeKind.Named && t.Name is not ("Function" or "VoidFunction" or "FrameRequestCallback" or "CustomElementConstructor")
            && _typeNamespace.ContainsKey(t.Name) && _model.Callbacks.TryGetValue(t.Name, out var callback))
        {
            return CallbackArg(callback, name);
        }
        var k = Classify(t);
        switch (k.Kind)
        {
            case BKind.String:
            case BKind.Bool:
            case BKind.Num:
            case BKind.Obj:
            case BKind.Any:
                return JsClass + ".Arg(" + name + ")";
            case BKind.Enum:
                string ext = Qualify(_model.ResolveTypedefs(type).Name) + "Extensions.ToIdlString";
                return declaredType.EndsWith('?') ? JsClass + ".Arg(" + name + " is { } __v" + name + " ? " + ext + "(__v" + name + ") : null)" : JsClass + ".Arg(" + ext + "(" + name + "))";
            case BKind.ListString:
            case BKind.ListObj:
                return JsClass + ".ArgList(" + name + ")";
            default:
                // A dictionary: the generated class writes its members (see EmitDictionary); anything else is not passed on.
                if (t.Kind == IdlTypeKind.Named && _typeNamespace.ContainsKey(t.Name)
                    && (_model.Dictionaries.ContainsKey(t.Name) || _model.Callbacks.ContainsKey(t.Name) || (_model.Interfaces.TryGetValue(t.Name, out var ci) && ci.IsCallback)))
                {
                    // A dictionary writes its members; a callback becomes a page function that calls back (the runtime knows which delegates).
                    return JsClass + ".Arg(" + name + ")";
                }
                return null;
        }
    }

    // A page function that converts the page's arguments to the delegate's and calls it; null when one of them cannot be read.
    private string? CallbackArg(IdlCallback callback, string name)
    {
        string local = "__c" + name.TrimStart('@'), raw = "__a" + name.TrimStart('@');
        var values = new List<string>();
        for (int i = 0; i < callback.Arguments.Count; i++)
        {
            var a = callback.Arguments[i];
            string at = JsClass + ".At(" + raw + ", " + i + ")";
            if (a.Variadic)
            {
                values.Add(JsClass + ".Rest(" + raw + ", " + i + ")");
                continue;
            }
            var type = _model.ResolveTypedefs(a.Type);
            var k = Classify(type);
            string? value = k.Kind switch
            {
                BKind.ListString => JsClass + ".ToStringList(" + at + ")",
                BKind.ListObj => JsClass + ".ToObjects<" + k.Cs + ">(" + at + ")",
                // A dictionary the page passes is not read; one the caller may leave out is left out.
                BKind.Unsupported when type.Kind == IdlTypeKind.Named && _model.Dictionaries.ContainsKey(type.Name) && a.Optional => "null",
                _ => FromRaw(k, at),
            };
            if (value is null)
            {
                return null;
            }
            values.Add(value);
        }
        return "(" + name + " is { } " + local + " ? " + JsClass + ".Callback(" + raw + " => " + local + "(" + string.Join(", ", values) + ")) : null)";
    }

    // The enumerator of a value iterator over strings or interfaces: the page's own iterator, read into a list (Web IDL 3.7.10: the iterable's values in order).
    private string? BrowserValueIterator(IdlType valueType)
    {
        var t = Classify(valueType);
        return t.Kind switch
        {
            BKind.String when !t.Nullable => JsClass + ".EnumerateStrings(this)",
            BKind.Obj when !t.Nullable => JsClass + ".EnumerateObjects<" + t.Cs + ">(this)",
            _ => null,
        };
    }

    // A pair iterator over strings (Headers, URLSearchParams): the page's entries as key and value pairs; with a value that is an interface or a string
    // (FormData), the page's values converted one by one.
    private string? BrowserPairIterator(IdlCollection col)
    {
        if (col.KeyType is null || Classify(col.KeyType) is not { Kind: BKind.String, Nullable: false })
        {
            return null;
        }
        var value = Classify(col.ValueType);
        if (value is { Kind: BKind.String, Nullable: false })
        {
            return JsClass + ".EnumerateStringPairs(this)";
        }
        return value.Kind == BKind.UnionObjString && FromRaw(value, "__r") is { } convert
            ? JsClass + ".EnumerateEntries<" + value.Cs + ">(this, static __r => " + convert + ")"
            : null;
    }

    private string? ArgsArray(IReadOnlyList<IdlArgument> args)
    {
        if (args.Count == 0)
        {
            return "global::System.Array.Empty<object?>()";
        }
        var parts = new List<string>();
        string? rest = null;
        foreach (var a in args)
        {
            string decl = ParamDecl(a, false, out _);
            string declaredType = decl[..decl.LastIndexOf(' ')];
            if (a.Variadic)
            {
                // Web IDL §3.2.5: the rest of the arguments follow the fixed ones, each converted like a single argument.
                rest = Naming.ParameterName(a.Name);
                continue;
            }
            string? e = ArgExpr(a.Type, Naming.ParameterName(a.Name), declaredType);
            if (e is null)
            {
                return null;
            }
            parts.Add(e);
        }
        string fixedArgs = "new object?[] { " + string.Join(", ", parts) + " }";
        return rest is null ? fixedArgs : JsClass + ".ArgsWithRest(" + fixedArgs + ", " + rest + ")";
    }

    private static string TargetOf(string iface, bool isStatic) => isStatic ? JsClass + ".Global(" + CsString(iface) + ")" : "this";

    // The body expression of a read of an attribute, or null.
    private string? BrowserGet(Ctx c, IdlAttribute a)
    {
        var t = Classify(a.Type);
        string target = TargetOf(c.Iface.Name, a.IsStatic);
        string name = CsString(a.Name);
        switch (t.Kind)
        {
            case BKind.ListString:
                return JsClass + ".GetStrings(" + target + ", " + name + ")";
            case BKind.ListObj:
                return JsClass + ".GetObjects<" + t.Cs + ">(" + target + ", " + name + ")";
            default:
                return FromRaw(t, JsClass + ".Get(" + target + ", " + name + ")");
        }
    }

    private string? BrowserSet(Ctx c, IdlAttribute a, string typeText)
    {
        string? arg = ArgExpr(a.Type, "value", typeText);
        if (arg is null || Classify(a.Type).Kind is BKind.ListString or BKind.ListObj)
        {
            return null;
        }
        return JsClass + ".Set(" + TargetOf(c.Iface.Name, a.IsStatic) + ", " + CsString(a.Name) + ", " + arg + ")";
    }

    // The body expression of an operation, or null.
    private string? BrowserCall(Ctx c, IdlOperation op, string ret)
    {
        if (op.Name is null)
        {
            return null;
        }
        string? args = ArgsArray(op.Arguments);
        if (args is null)
        {
            return null;
        }
        string target = TargetOf(c.Iface.Name, op.IsStatic);
        string name = CsString(op.Name);
        var rt = _model.ResolveTypedefs(op.ReturnType);
        if (rt.Kind == IdlTypeKind.Generic && rt.Name == "Promise")
        {
            var inner = Classify(rt.Arguments[0]);
            if (inner.Kind == BKind.Void)
            {
                return JsClass + ".InvokeVoidAsync(" + target + ", " + name + ", " + args + ")";
            }
            string? conv = FromRaw(inner, "__r");
            return conv is null ? null : JsClass + ".Then(" + JsClass + ".InvokeAsync(" + target + ", " + name + ", " + args + "), static __r => " + conv + ")";
        }
        var t = Classify(rt);
        switch (t.Kind)
        {
            case BKind.Void:
                return JsClass + ".InvokeVoid(" + target + ", " + name + ", " + args + ")";
            case BKind.ListString:
                return JsClass + ".InvokeStrings(" + target + ", " + name + ", " + args + ")";
            case BKind.ListObj:
                return JsClass + ".InvokeObjects<" + t.Cs + ">(" + target + ", " + name + ", " + args + ")";
            default:
                return FromRaw(t, JsClass + ".Invoke(" + target + ", " + name + ", " + args + ")");
        }
    }

    private string? BrowserConstruct(Ctx c, IdlConstructor ctor)
    {
        string? args = ArgsArray(ctor.Arguments);
        return args is null ? null : JsClass + ".Construct(this, " + CsString(c.Iface.Name) + ", " + args + ");";
    }

    // The factory the runtime registry calls to make the C# object for a page object of this interface (it does not run the IDL constructor).
    private string BrowserFactory(IdlInterface iface)
    {
        bool token = HasZeroArgConstructor(iface);
        return "    internal static global::RecursiveAI.OneWebRuntime.PlatformObject OwrCreate" + iface.Name + "() => new " + iface.Name + (token ? "(default(global::RecursiveAI.OneWebRuntime.InheritanceToken))" : "()") + ";\n\n";
    }

    private void RegisterBrowserType(string ns, IdlInterface iface) =>
        (_registry.TryGetValue(ns, out var l) ? l : _registry[ns] = []).Add((iface.Name, "global::" + ns + "." + Naming.TypeName(iface.Name) + ".OwrCreate" + iface.Name));

    // The members a dictionary writes into the object a call passes: every member whose type the runtime can pass.
    private string BrowserDictionaryMembers(IdlDictionary d, string parent)
    {
        var sb = new StringBuilder();
        sb.Append("\n    internal ").Append(parent.Length == 0 ? "virtual" : "override").Append(" void WriteMembers(global::RecursiveAI.OneWebRuntime.JsBag bag)\n    {\n");
        if (parent.Length != 0)
        {
            sb.Append("        base.WriteMembers(bag);\n");
        }
        if (_dictMembers.TryGetValue(d.Name, out var members))
        {
            foreach (var m in members)
            {
                string cs = _dictNames[d.Name][m];
                string typeText = m.Required ? _types.Map(m.Type) : TypeTextOf(m);
                string? arg = ArgExpr(m.Type, cs, typeText);
                if (arg is not null)
                {
                    sb.Append("        bag.Set(").Append(CsString(m.Name)).Append(", ").Append(arg).Append(");\n");
                }
            }
        }
        sb.Append("    }\n");
        if (parent.Length == 0)
        {
            sb.Append("\n    void global::RecursiveAI.OneWebRuntime.IJsDictionary.WriteTo(global::RecursiveAI.OneWebRuntime.JsBag bag) => WriteMembers(bag);\n");
        }
        return sb.ToString();
    }

    private string TypeTextOf(IdlDictionaryMember m)
    {
        ValueSpec(m.Type, m.Default, false, out string typeText, out _);
        return typeText;
    }

    // A group's bit in WebGroups is its place here. Programs keep these values as compiled constants, so the list only grows at its end.
    private static readonly string[] s_groupBits =
    [
        // Released in 1.0: together they are the value of WebGroups.All.
        "Animations", "Clipboard", "Crypto", "Cssom", "Dom", "Encoding", "Events", "Fetch", "Files", "Fonts",
        "Geometry", "Html", "IndexedDb", "Observers", "Permissions", "Storage", "Streams", "Svg", "Timing", "Url",
        // Added later.
        "CredentialManagement", "Csp", "Media", "Notifications", "Webauthn", "Webvtt", "Workers",
        "Platform", "UaClientHints",
    ];

    // An int has 32 bits and each released value stays, so small spec groups share one; a namespace not listed here is a group of its own.
    private static readonly string[] s_platformGroup = ["CookieStoreApi", "Device", "Locks", "Reporting", "Scheduling", "Speech", "TrustedTypes", "ViewTransitions"];

    private static string BrowserGroup(string ns)
    {
        string name = ns[(ns.LastIndexOf('.') + 1)..];
        return s_platformGroup.Contains(name) ? "Platform" : name;
    }

    private const int ReleasedAllCount = 20;

    private void EmitBrowserRegistry()
    {
        var byGroup = _registry.GroupBy(x => BrowserGroup(x.Key), x => x.Value, StringComparer.Ordinal).ToList();
        foreach (var members in byGroup)
        {
            string group = members.Key;
            var sb = new StringBuilder();
            sb.Append("// <auto-generated>\n// Generated by tools/IdlGen. Do not edit: change the IDL snapshot or the generator.\n// </auto-generated>\n#nullable enable\n\nnamespace RecursiveAI.OneWebRuntime;\n\n");
            sb.Append("/// <summary>The page object factories of the <c>").Append(group).Append("</c> spec group.</summary>\ninternal static partial class Registry\n{\n");
            sb.Append("    /// <summary>Tells the runtime how to make the C# object for each interface of the group.</summary>\n    internal static void Register").Append(group).Append("()\n    {\n");
            foreach (var (js, cs) in members.SelectMany(x => x).OrderBy(x => x.Js, StringComparer.Ordinal))
            {
                sb.Append("        ").Append(JsClass).Append(".Register(").Append(CsString(js)).Append(", ").Append(cs).Append(");\n");
            }
            sb.Append("    }\n}\n");
            Output[group + "/Registry." + group + ".g.cs"] = sb.ToString();
        }
        var present = byGroup.Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        if (!present.SetEquals(s_groupBits))
        {
            throw new InvalidOperationException("The spec groups differ from s_groupBits (append a new group at its end; never remove or reorder): "
                + string.Join(", ", present.Except(s_groupBits).Concat(s_groupBits.Except(present))));
        }
        var groups = s_groupBits;
        var all = new StringBuilder();
        all.Append("// <auto-generated>\n// Generated by tools/IdlGen. Do not edit: change the IDL snapshot or the generator.\n// </auto-generated>\n#nullable enable\n\nnamespace RecursiveAI.OneWebRuntime;\n\n");
        all.Append("/// <summary>The spec groups of the web API; <see cref=\"BrowserWeb.InitializeAsync(WebGroups)\"/> registers the ones a program asks for.</summary>\n[System.Flags]\npublic enum WebGroups\n{\n    /// <summary>No group.</summary>\n    None = 0,\n");
        for (int i = 0; i < groups.Length; i++)
        {
            string holds = groups[i] == "Platform" ? ": the specs too small for a bit each, " + string.Join(", ", s_platformGroup) : "";
            all.Append("    /// <summary>The <c>").Append(groups[i]).Append("</c> group").Append(holds).Append(".</summary>\n    ").Append(groups[i]).Append(" = ").Append(1 << i).Append(",\n");
        }
        all.Append("    /// <summary>Every group, those added after 1.0 too: registering it registers all. Its value stays that of 1.0, whose groups' bits it is, so it\n");
        all.Append("    /// has no bit of a later group; to leave a group out, name the groups to register instead of removing bits from this.</summary>\n");
        all.Append("    All = ").Append((1 << ReleasedAllCount) - 1).Append(",\n}\n\n");
        all.Append("internal static partial class Registry\n{\n    /// <summary>Registers the page object factories of the given spec groups.</summary>\n    internal static void Register(WebGroups groups)\n    {\n");
        all.Append("        if ((groups & WebGroups.All) == WebGroups.All)\n        {\n            groups = (WebGroups)(-1);\n        }\n");
        foreach (string g in groups)
        {
            all.Append("        if ((groups & WebGroups.").Append(g).Append(") != 0)\n        {\n            Register").Append(g).Append("();\n        }\n");
        }
        all.Append("    }\n}\n");
        Output["Registry.All.g.cs"] = all.ToString();
    }
}
