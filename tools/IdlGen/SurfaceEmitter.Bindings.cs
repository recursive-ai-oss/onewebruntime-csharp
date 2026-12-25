using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IdlGen;

// The script bindings of the generated surface (Web IDL 3: "ECMAScript binding"). Every interface gets a static class <Name>Js beside its
// C# type; it builds the interface in a realm on the engine's platform-object layer and calls the public C# members.
internal sealed partial class SurfaceEmitter
{
    // Interfaces whose named getter script asks on every property read, with the C# method that answers null for an unsupported name.
    private static readonly Dictionary<string, string> NonThrowingNamedGetters = new(StringComparer.Ordinal) { ["HTMLFormElement"] = "FindNamed" };

    private readonly Dictionary<string, List<IdlDictionaryMember>> _dictMembers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<IdlDictionaryMember, string>> _dictNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Name, string Source, IdlInterface? Iface, string? Parent)>> _groupInterfaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _groupGlobals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, (int Id, IdlType Type)>> _unions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _handlerOf = new(StringComparer.Ordinal);

    // Typed-array IDL types and the C# element type each one's Memory<T> carries.
    private static readonly Dictionary<string, (string Cs, int Size)> s_typedArrays = new(StringComparer.Ordinal)
    {
        ["Int8Array"] = ("sbyte", 1), ["Uint8Array"] = ("byte", 1), ["Uint8ClampedArray"] = ("byte", 1), ["Int16Array"] = ("short", 2),
        ["Uint16Array"] = ("ushort", 2), ["Int32Array"] = ("int", 4), ["Uint32Array"] = ("uint", 4), ["BigInt64Array"] = ("long", 8),
        ["BigUint64Array"] = ("ulong", 8), ["Float16Array"] = ("System.Half", 2), ["Float32Array"] = ("float", 4), ["Float64Array"] = ("double", 8),
    };

    private readonly Dictionary<string, string> _groupSource = new(StringComparer.Ordinal);

    // Interfaces none of whose members or constructors does anything.
    private readonly HashSet<string> _withoutBehaviour = new(StringComparer.Ordinal);

    /// <summary>
    /// Members and interfaces script does not get because nothing implements them: a page's own feature test (<c>'x' in window</c>,
    /// <c>if (element.method)</c>) then takes its fallback path instead of calling something that throws.
    /// </summary>
    public List<string> Omitted { get; } = [];

    /// <summary>What the bindings cannot do yet, as <c>Type.member: reason</c>; each entry throws a TypeError from script.</summary>
    public List<string> BindingGaps { get; } = [];

    private const string Usings = "using RecursiveAI.OneEcma;\nusing RecursiveAI.OneWebRuntime.Bindings;\nusing RecursiveAI.OneWebRuntime.Hosting;\n";

    private void AddJs(string ns, string name, string source, string body)
    {
        if (_browser)
        {
            return;
        }
        string group = ns.Substring(ns.LastIndexOf('.') + 1);
        _groupSource.TryAdd(ns, source);
        Output[group + "/" + name + ".js.g.cs"] = Header(source) + Usings + "\nnamespace " + ns + ";\n\n" + body;
    }

    private string QualifyJs(string typeName) => Qualify(typeName) + "Js";

    // ---- type classification ----

    private static readonly HashSet<string> s_numericNames = new(StringComparer.Ordinal)
    {
        "byte", "octet", "short", "unsigned short", "long", "unsigned long", "long long", "unsigned long long", "float", "unrestricted float", "double", "unrestricted double",
    };

    private static readonly HashSet<string> s_stringNames = new(StringComparer.Ordinal) { "DOMString", "USVString", "ByteString", "CSSOMString" };

    // Operations whose `any` arguments are cloned or stored, so script's undefined must reach C# as itself (UndefinedValue) rather than as null:
    // structuredClone(undefined) is undefined, a message or a record may be undefined. Every other `any` argument reads undefined as null.
    private static readonly HashSet<string> s_keepUndefinedMembers = new(StringComparer.Ordinal)
    {
        "Window.StructuredClone", "WorkerGlobalScope.StructuredClone", "Window.PostMessage", "MessagePort.PostMessage", "BroadcastChannel.PostMessage",
        "DedicatedWorkerGlobalScope.PostMessage", "Worker.PostMessage", "History.PushState", "History.ReplaceState",
        "IDBObjectStore.Put", "IDBObjectStore.Add", "IDBCursor.Update",
        // Streams: an error, reason or chunk of undefined is a value of its own (Streams §4).
        "ReadableStream.Cancel", "ReadableStreamDefaultReader.Cancel", "ReadableStreamBYOBReader.Cancel", "ReadableStreamDefaultController.Enqueue",
        "ReadableStreamDefaultController.Error", "ReadableByteStreamController.Error", "WritableStream.Abort", "WritableStreamDefaultWriter.Abort",
        "WritableStreamDefaultWriter.Write", "WritableStreamDefaultController.Error", "TransformStreamDefaultController.Enqueue",
        "TransformStreamDefaultController.Error",
    };

    // Operations where script's null differs from an absent argument: abort(null) aborts with the reason null, abort() with an AbortError.
    // The C# side receives NullKey for the former.
    private static readonly HashSet<string> s_keepNullMembers = new(StringComparer.Ordinal) { "AbortController.Abort", "AbortSignal.Abort" };

    // Dictionaries whose callbacks the spec invokes with the dictionary object as this (Streams: underlying source, sink and transformer).
    private static readonly HashSet<string> s_thisBoundDictionaries = new(StringComparer.Ordinal) { "UnderlyingSource", "UnderlyingSink", "Transformer" };

    private bool _keepUndefined;
    private bool _keepNull;

    // Interfaces whose members are defined the first time the realm wraps an object of them (see InterfaceBinding.OnFirstInstance): the property
    // attributes of CSSStyleProperties number in the thousands and are not in the IDL, so a table of hand-written code defines them on demand.
    private static readonly Dictionary<string, string> s_firstInstance = new(StringComparer.Ordinal)
    {
        ["CSSStyleProperties"] = "static realm => global::RecursiveAI.OneWebRuntime.Cssom.CssStyleAccessors.Define(realm)",
    };

    // Interfaces and attributes a realm has only when the host and the document allow them: a hand-written condition on the realm.
    private static readonly Dictionary<string, string> s_offeredInterfaces = new(StringComparer.Ordinal)
    {
        ["NavigatorUAData"] = "global::RecursiveAI.OneWebRuntime.UaClientHints.NavigatorUAData.IsOffered",
    };

    private static readonly Dictionary<string, string> s_offeredAttributes = new(StringComparer.Ordinal)
    {
        ["Navigator.userAgentData"] = "global::RecursiveAI.OneWebRuntime.UaClientHints.NavigatorUAData.IsExposed",
        ["WorkerNavigator.userAgentData"] = "global::RecursiveAI.OneWebRuntime.UaClientHints.NavigatorUAData.IsExposed",
    };

    private (string Kind, string? Brand) KindOf(IdlType t)
    {
        t = _model.ResolveTypedefs(t);
        if (t.Kind == IdlTypeKind.Generic)
        {
            return t.Name == "record" ? ("Record", null) : t.Name is "sequence" or "FrozenArray" or "ObservableArray" or "async_sequence" ? ("Sequence", null) : ("Object", null);
        }
        string n = t.Name;
        if (s_numericNames.Contains(n))
        {
            return ("Numeric", null);
        }
        if (s_stringNames.Contains(n) || _model.Enums.ContainsKey(n))
        {
            return ("String", null);
        }
        return n switch
        {
            "boolean" => ("Boolean", null),
            "bigint" => ("BigInt", null),
            "any" => ("Any", null),
            "WindowProxy" => ("Interface", QualifyJs("Window") + ".Brand"),
            _ when IdlModel.IsBufferName(n) || s_typedArrays.ContainsKey(n) => ("Buffer", null),
            _ when _model.Callbacks.ContainsKey(n) => ("CallbackFunction", null),
            _ when _model.Dictionaries.ContainsKey(n) => ("Dictionary", null),
            _ when _model.Interfaces.TryGetValue(n, out var i) => i.IsCallback ? ("CallbackInterface", null) : ("Interface", QualifyJs(n) + ".Brand"),
            _ => ("Object", null),
        };
    }

    private string TestFor(IdlType t)
    {
        var (kind, brand) = KindOf(t);
        bool nullable = t.Nullable || _model.ResolveTypedefs(t).Nullable;
        return "new TypeTest(TypeKind." + kind + ", " + (brand ?? "null") + ", " + (nullable ? "true" : "false") + ")";
    }

    // ---- conversions: script value to C# ----

    private static string IntFlagsText(IdlType t) =>
        t.HasExtAttr("EnforceRange") ? ", IntFlags.EnforceRange" : t.HasExtAttr("Clamp") ? ", IntFlags.Clamp" : "";

    // The C# expression that converts script value <v> (an expression) to the IDL type, reporting errors through <a> (an Arg expression).
    private string C(IdlType type, string v, string a)
    {
        if (type.Kind == IdlTypeKind.Named && type.Name == "BlobPart" && !type.Nullable)
        {
            // (BufferSource or Blob or USVString): the order of the union steps (Web IDL 3.2.23) matters, so it has its own conversion.
            return "Conv.BlobPart(" + a + ", " + v + ")";
        }

        var t = _model.ResolveTypedefs(type);
        string inner = CInner(t with { Nullable = false }, v, a, t);
        if (!t.Nullable || t.Name == "any" && t.Kind == IdlTypeKind.Named)
        {
            return inner;
        }
        string cs = _types.Map(t);
        return "(" + v + ".IsNullish ? default(" + cs + ") : (" + cs + ")" + inner + ")";
    }

    private string CInner(IdlType t, string v, string a, IdlType original)
    {
        if (t.Kind == IdlTypeKind.Generic)
        {
            switch (t.Name)
            {
                case "sequence" or "FrozenArray" or "ObservableArray":
                    return "Conv.Sequence(" + a + ", " + v + ", static (Arg ea, JsValue ev) => " + C(t.Arguments[0], "ev", "ea") + ")";
                case "record":
                    return "Conv.Record(" + a + ", " + v + ", static (Arg ea, JsValue ev) => " + C(t.Arguments[1], "ev", "ea") + ")";
                case "Promise" when t.Arguments.Count == 1 && t.Arguments[0].Name is not ("undefined" or "void"):
                    // Web IDL "converting an ECMAScript value to a Promise<T>": the value is resolved as a promise, and its result converted.
                    return "Conv.Promise(" + a + ", " + v + ", static (Arg ea, JsValue ev) => " + C(t.Arguments[0], "ev", "ea") + ")";
                default:
                    return "Conv.Unsupported<" + _types.Map(t) + ">(" + a + ", " + v + ", " + CsString(t.Name) + ")";
            }
        }
        if (t.Kind == IdlTypeKind.Union)
        {
            return UnionConv(t, v, a);
        }
        string n = t.Name;
        string flags = IntFlagsText(original);
        switch (n)
        {
            case "boolean": return "Conv.Boolean(" + v + ")";
            case "byte": return "Conv.Byte(" + a + ", " + v + flags + ")";
            case "octet": return "Conv.Octet(" + a + ", " + v + flags + ")";
            case "short": return "Conv.Short(" + a + ", " + v + flags + ")";
            case "unsigned short": return "Conv.UShort(" + a + ", " + v + flags + ")";
            case "long": return "Conv.Long(" + a + ", " + v + flags + ")";
            case "unsigned long": return "Conv.ULong(" + a + ", " + v + flags + ")";
            case "long long": return "Conv.LongLong(" + a + ", " + v + flags + ")";
            case "unsigned long long": return "Conv.ULongLong(" + a + ", " + v + flags + ")";
            case "float": return "Conv.Float(" + a + ", " + v + ")";
            case "unrestricted float": return "Conv.UnrestrictedFloat(" + a + ", " + v + ")";
            case "double": return "Conv.Double(" + a + ", " + v + ")";
            case "unrestricted double": return "Conv.UnrestrictedDouble(" + a + ", " + v + ")";
            case "bigint": return "Conv.BigInt(" + a + ", " + v + ")";
            case "DOMString" or "CSSOMString":
                return original.HasExtAttr("LegacyNullToEmptyString") ? "Conv.NullToEmptyString(" + a + ", " + v + ")" : "Conv.DomString(" + a + ", " + v + ")";
            case "USVString": return "Conv.UsvString(" + a + ", " + v + ")";
            case "ByteString": return "Conv.ByteString(" + a + ", " + v + ")";
            case "any" or "symbol": return (_keepUndefined && n == "any" ? "Conv.AnyKeepUndefined(" : _keepNull && n == "any" ? "Conv.AnyKeepNull(" : "Conv.Any(") + a + ", " + v + ")";
            case "object": return "Conv.Object(" + a + ", " + v + ")";
            case "ArrayBuffer": return "Buffers.ToArrayBuffer(" + a + ", " + v + ")";
            case "SharedArrayBuffer": return "Buffers.ToSharedArrayBuffer(" + a + ", " + v + ")";
            case "DataView": return "Buffers.ToDataView(" + a + ", " + v + ")";
            case var typed when s_typedArrays.ContainsKey(typed): return "Buffers.ToTyped<" + s_typedArrays[typed].Cs + ">(" + a + ", " + v + ", JsTypedArrayKind." + typed + ")";
            case "WindowProxy": return "Conv.Interface<" + Qualify("Window") + ">(" + a + ", " + v + ", " + QualifyJs("Window") + ".Brand)";
        }
        if (_model.Enums.ContainsKey(n))
        {
            return "Conv.Enum<" + Qualify(n) + ">(" + a + ", " + v + ", " + Qualify(n) + "Extensions.TryParse, " + CsString(n) + ")";
        }
        if (_model.Dictionaries.ContainsKey(n))
        {
            return QualifyJs(n) + ".FromJs(" + a + ", " + v + ")";
        }
        if (_model.Callbacks.ContainsKey(n))
        {
            return QualifyJs(n) + ".FromJs(" + a + ", " + v + ", " + "false" + ")!";
        }
        if (_model.Interfaces.TryGetValue(n, out var iface))
        {
            if (iface.IsCallback)
            {
                return QualifyJs(n) + ".FromJs(" + a + ", " + v + ", false)!";
            }
            return "Conv.Interface<" + Qualify(n) + ">(" + a + ", " + v + ", " + QualifyJs(n) + ".Brand)";
        }
        return "Conv.Unsupported<" + _types.Map(t) + ">(" + a + ", " + v + ", " + CsString(n) + ")";
    }

    private List<IdlType> FlattenUnion(IdlType union, ref bool nullable)
    {
        var result = new List<IdlType>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool any = nullable;
        void Walk(IdlType u)
        {
            any |= u.Nullable;
            foreach (var raw in u.Arguments)
            {
                var m = _model.ResolveTypedefs(raw);
                if (m.Kind == IdlTypeKind.Union)
                {
                    Walk(m);
                    continue;
                }
                any |= m.Nullable;
                if (m.Kind == IdlTypeKind.Named && TypeMapper.IsSkippedUnionMember(m.Name))
                {
                    continue;
                }
                var bare = m with { Nullable = false };
                string text = _types.Map(bare);
                if (text == "void")
                {
                    any = true;
                    continue;
                }
                if (text == "object?")
                {
                    any = true;
                }
                if (seen.Add(text))
                {
                    result.Add(bare);
                }
            }
        }
        Walk(union);
        nullable = any;
        return result;
    }

    private (int Id, string Text, List<IdlType> Members) RegisterUnion(IdlType u)
    {
        bool nullable = false;
        var members = FlattenUnion(u, ref nullable);
        string key = _types.Map(u with { Nullable = false }).TrimEnd('?');
        if (!_unions.TryGetValue(_ns, out var table))
        {
            _unions[_ns] = table = new Dictionary<string, (int, IdlType)>(StringComparer.Ordinal);
        }
        if (!table.TryGetValue(key, out var entry))
        {
            entry = (table.Count + 1, u);
            table[key] = entry;
        }
        return (entry.Id, key, members);
    }

    private string UnionConv(IdlType u, string v, string a)
    {
        bool nullable = false;
        var members = FlattenUnion(u, ref nullable);
        if (members.Count == 0)
        {
            return "default";
        }
        if (members.Count == 1)
        {
            return C(members[0], v, a);
        }
        if (members.Count > 8)
        {
            return "Conv.WideUnion(" + a + ", " + v + ")";
        }
        var (id, _, _) = RegisterUnion(u);
        return "JsUnions.U" + Naming.Invariant(id) + "(" + a + ", " + v + ")";
    }

    // ---- conversions: C# value to script ----

    private int _tmp;

    private string OutExpr(IdlType type, string e, string realm)
    {
        var t = _model.ResolveTypedefs(type);
        if (t.Nullable && !(t.Kind == IdlTypeKind.Named && t.Name == "any"))
        {
            string x = "x" + Naming.Invariant(++_tmp);
            return "(" + e + " is { } " + x + " ? " + OutInner(t with { Nullable = false }, x, realm) + " : JsValue.Null)";
        }
        return OutInner(t with { Nullable = false }, e, realm);
    }

    private string OutInner(IdlType t, string e, string realm)
    {
        if (t.Kind == IdlTypeKind.Generic)
        {
            switch (t.Name)
            {
                case "sequence" or "FrozenArray" or "ObservableArray":
                    return "Out.Array(" + realm + ", " + e + ", static (WebRealm r, " + _types.Map(t.Arguments[0]) + " x) => " + OutExpr(t.Arguments[0], "x", "r") + ")";
                case "record":
                    return "Out.Record(" + realm + ", " + e + ", static (WebRealm r, " + _types.Map(t.Arguments[1]) + " x) => " + OutExpr(t.Arguments[1], "x", "r") + ")";
                case "Promise":
                    {
                        var inner = _model.ResolveTypedefs(t.Arguments[0]);
                        if (inner.Is("undefined"))
                        {
                            return "Out.Promise(" + realm + ", " + e + ")";
                        }
                        return "Out.Promise(" + realm + ", " + e + ", static (WebRealm r, " + _types.Map(inner) + " x) => " + OutExpr(inner, "x", "r") + ")";
                    }
                default:
                    return "Out.Unsupported(" + CsString(t.Name) + ")";
            }
        }
        if (t.Kind == IdlTypeKind.Union)
        {
            bool nullable = false;
            var members = FlattenUnion(t, ref nullable);
            if (members.Count == 0)
            {
                return "JsValue.Undefined";
            }
            if (members.Count == 1)
            {
                if (nullable && !_model.ResolveTypedefs(members[0]).Nullable)
                {
                    string x = "x" + Naming.Invariant(++_tmp);
                    return "(" + e + " is { } " + x + " ? " + OutExpr(members[0], x, realm) + " : JsValue.Undefined)";
                }
                return OutExpr(members[0], e, realm);
            }
            if (members.Count > 8)
            {
                return "Out.Any(" + realm + ", " + e + ")";
            }
            var (id, _, _) = RegisterUnion(t);
            return "JsUnions.O" + Naming.Invariant(id) + "(" + realm + ", " + e + ")";
        }
        string n = t.Name;
        if (n == "undefined")
        {
            return "JsValue.Undefined";
        }
        if (n == "boolean")
        {
            return "Out.Bool(" + e + ")";
        }
        if (s_numericNames.Contains(n))
        {
            return "Out.Number(" + e + ")";
        }
        if (n == "bigint")
        {
            return "JsValue.FromBigInt(" + e + ")";
        }
        if (s_stringNames.Contains(n))
        {
            return "Out.Str(" + e + ")";
        }
        if (IdlModel.IsBufferName(n))
        {
            return "Buffers.FromBytes(" + realm + ", " + e + ", " + (n is "DataView" ? "true" : "false") + ")";
        }
        if (s_typedArrays.TryGetValue(n, out var typedOut))
        {
            return "Buffers.FromTyped<" + typedOut.Cs + ">(" + realm + ", " + e + ", JsTypedArrayKind." + n + ")";
        }
        if (n is "any" or "object" or "symbol")
        {
            return "Out.Any(" + realm + ", " + e + ")";
        }
        if (_model.Enums.ContainsKey(n))
        {
            return "Out.Str(" + Qualify(n) + "Extensions.ToIdlString(" + e + "))";
        }
        if (n == "WindowProxy" || (_model.Interfaces.TryGetValue(n, out var i) && !i.IsCallback))
        {
            return "Out.Platform(" + realm + ", " + e + ")";
        }
        if (_model.Dictionaries.ContainsKey(n) || _model.Callbacks.ContainsKey(n) || (_model.Interfaces.TryGetValue(n, out var ci) && ci.IsCallback))
        {
            return QualifyJs(n) + ".ToJs(" + realm + ", " + e + ")";
        }
        return "Out.Unsupported(" + CsString(n) + ")";
    }

    // ---- interfaces ----

    private static string ExposureText(IdlDefinition d, bool isNamespaceOrCallback = false)
    {
        var attr = d.GetExtAttr("Exposed");
        if (attr is null)
        {
            return isNamespaceOrCallback ? "Exposure.Window" : "Exposure.Window";
        }
        var parts = new List<string>();
        IEnumerable<string> values = attr.Form == ExtAttrForm.Wildcard ? ["*"] : attr.Values;
        foreach (string v in values)
        {
            parts.Add(v switch
            {
                "*" => "Exposure.All",
                "Window" => "Exposure.Window",
                "Worker" => "Exposure.Worker",
                "DedicatedWorker" => "Exposure.DedicatedWorker",
                "SharedWorker" => "Exposure.SharedWorker",
                "ServiceWorker" => "Exposure.ServiceWorker",
                "ShadowRealm" => "Exposure.ShadowRealm",
                _ => "Exposure.Worklet",
            });
        }
        return parts.Count == 0 ? "Exposure.Window" : string.Join(" | ", parts.Distinct());
    }

    private static string FlagsText(IdlMember m, bool unforgeable = true)
    {
        var f = new List<string>();
        if (unforgeable && m.HasExtAttr("LegacyUnforgeable"))
        {
            f.Add("JsExtendedAttributes.Unforgeable");
        }
        if (m.HasExtAttr("Replaceable"))
        {
            f.Add("JsExtendedAttributes.Replaceable");
        }
        if (m.HasExtAttr("Unscopable"))
        {
            f.Add("JsExtendedAttributes.Unscopable");
        }
        if (m.HasExtAttr("LegacyLenientThis"))
        {
            f.Add("JsExtendedAttributes.LenientThis");
        }
        if (m.HasExtAttr("LegacyLenientSetter"))
        {
            f.Add("JsExtendedAttributes.LenientSetter");
        }
        return f.Count == 0 ? "JsExtendedAttributes.None" : string.Join(" | ", f);
    }

    private sealed record Ov(IdlOperation Op, string CsName, IReadOnlyList<IdlArgument> Args, int Required, bool Variadic)
    {
        public int Total => Args.Count;
    }

    private static int RequiredCount(IReadOnlyList<IdlArgument> args)
    {
        int first = args.Count;
        while (first > 0 && (args[first - 1].Optional || args[first - 1].Variadic))
        {
            first--;
        }
        return first;
    }

    private string SigText(string csName, IReadOnlyList<IdlArgument> args) => csName + "(" + ParamText(args, false) + ")";

    private static string ArgVar(string memberText, string sig, IdlArgument a, int i) =>
        "var a" + Naming.Invariant(i) + " = new Arg(realm, " + CsString(memberText) + ", " + CsString(sig) + ", " + CsString(a.Name) + ");";

    // The statements that convert the first n arguments and the call expression's argument list.
    private string CallArgs(StringBuilder pre, string indent, string memberText, string sig, Ov ov, int n)
    {
        var list = new List<string>();
        _keepUndefined = s_keepUndefinedMembers.Contains(memberText);
        _keepNull = s_keepNullMembers.Contains(memberText);
        for (int i = 0; i < ov.Total; i++)
        {
            var a = ov.Args[i];
            if (a.Variadic)
            {
                string vt = _types.Map(a.Type);
                pre.Append(indent).Append("var rest = new System.Collections.Generic.List<").Append(vt).Append(">();\n");
                pre.Append(indent).Append("for (int i = ").Append(Naming.Invariant(i)).Append("; i < args.Length; i++)\n").Append(indent).Append("{\n");
                pre.Append(indent).Append("    rest.Add(").Append(C(a.Type, "args[i]", "new Arg(realm, " + CsString(memberText) + ", " + CsString(sig) + ", " + CsString(a.Name) + ").Item(i - " + Naming.Invariant(i) + ")")).Append(");\n").Append(indent).Append("}\n");
                list.Add("rest");
                continue;
            }
            // IndexedDB keys: an omitted key means "use the store's key generator or key path", not the key undefined.
            bool optionalAny = _keepUndefined && a.Optional && a.Name != "key" && _model.ResolveTypedefs(a.Type) is { Kind: IdlTypeKind.Named, Name: "any" };
            if (i >= n)
            {
                if (optionalAny)
                {
                    // An omitted `any` is undefined, which these members tell apart from null.
                    list.Add("RecursiveAI.OneWebRuntime.Html.UndefinedValue.Instance");
                    continue;
                }

                break;
            }
            pre.Append(indent).Append(ArgVar(memberText, sig, a, i)).Append('\n');
            string conv = C(a.Type, "args[" + Naming.Invariant(i) + "]", "a" + Naming.Invariant(i));
            if (optionalAny)
            {
                list.Add("(args[" + Naming.Invariant(i) + "].IsUndefined ? RecursiveAI.OneWebRuntime.Html.UndefinedValue.Instance : " + conv + ")");
            }
            else if (a.Optional)
            {
                ParamDecl(a, false, out string? fwd);
                list.Add("args[" + Naming.Invariant(i) + "].IsUndefined ? " + (fwd ?? "default") + " : " + conv);
                list[^1] = "(" + list[^1] + ")";
            }
            else
            {
                list.Add(conv);
            }
        }
        _keepUndefined = false;
        _keepNull = false;
        return string.Join(", ", list);
    }

    // Overload resolution (Web IDL 3.7.7): the switch over the argument count, and over the runtime type where overloads share a count.
    private void EmitDispatch(StringBuilder sb, string indent, List<Ov> ovs, string memberText, Func<Ov, int, string> invoke)
    {
        int min = ovs.Min(o => o.Required);
        bool anyVariadic = ovs.Any(o => o.Variadic);
        int max = ovs.Max(o => o.Total);
        sb.Append(indent).Append("int n = args.Length;\n");
        if (!anyVariadic)
        {
            sb.Append(indent).Append("if (n > ").Append(Naming.Invariant(max)).Append(") { n = ").Append(Naming.Invariant(max)).Append("; }\n");
        }
        string firstSig = SigText(ovs[0].CsName, ovs[0].Args);
        if (min > 0)
        {
            sb.Append(indent).Append("if (n < ").Append(Naming.Invariant(min)).Append(") { throw Binder.TooFew(").Append(CsString(memberText)).Append(", ").Append(CsString(firstSig)).Append(", ").Append(Naming.Invariant(min)).Append(", n); }\n");
        }
        sb.Append(indent).Append("switch (n)\n").Append(indent).Append("{\n");
        for (int k = min; k <= max; k++)
        {
            var cands = ovs.Where(o => o.Required <= k && (k <= o.Total || o.Variadic)).ToList();
            if (cands.Count == 0)
            {
                continue;
            }
            bool open = k == max && anyVariadic;
            sb.Append(indent).Append("    case ").Append(open ? ">= " : "").Append(Naming.Invariant(k)).Append(":\n").Append(indent).Append("    {\n");
            string inner = indent + "        ";
            if (cands.Count == 1)
            {
                sb.Append(invoke(cands[0], k)).Append('\n');
            }
            else
            {
                int d = -1;
                for (int i = 0; i < k && d < 0; i++)
                {
                    var keys = cands.Select(o => i < o.Total ? TestFor(o.Args[i].Type) : "").Distinct().Count();
                    if (keys > 1)
                    {
                        d = i;
                    }
                }
                if (d < 0)
                {
                    sb.Append(invoke(cands[0], k)).Append('\n');
                }
                else
                {
                    sb.Append(inner).Append("switch (Overload.Pick(realm, args[").Append(Naming.Invariant(d)).Append("], ").Append(string.Join(", ", cands.Select(o => TestFor(o.Args[Math.Min(d, o.Total - 1)].Type)))).Append("))\n").Append(inner).Append("{\n");
                    for (int ci = 0; ci < cands.Count; ci++)
                    {
                        sb.Append(inner).Append("    case ").Append(Naming.Invariant(ci)).Append(":\n").Append(inner).Append("    {\n");
                        sb.Append(invoke(cands[ci], k)).Append('\n');
                        sb.Append(inner).Append("    }\n");
                    }
                    sb.Append(inner).Append("    default:\n").Append(inner).Append("        throw new Arg(realm, ").Append(CsString(memberText)).Append(", ").Append(CsString(firstSig)).Append(", ").Append(CsString(cands[0].Args[d].Name)).Append(").Fail(\"a value of one of the overloaded types\", args[").Append(Naming.Invariant(d)).Append("]);\n");
                    sb.Append(inner).Append("}\n");
                }
            }
            sb.Append(indent).Append("    }\n");
        }
        sb.Append(indent).Append("    default:\n").Append(indent).Append("        throw Binder.TooFew(").Append(CsString(memberText)).Append(", ").Append(CsString(firstSig)).Append(", ").Append(Naming.Invariant(min)).Append(", n);\n");
        sb.Append(indent).Append("}\n");
    }

    private string BuildInterfaceJs(Ctx c, string? parentName)
    {
        var iface = c.Iface;
        string ns = Naming.GroupNamespace(iface.Source);
        _ns = ns;
        _tmp = 0;
        string T = iface.Name;
        string cls = iface.Name + "Js";
        var methods = new StringBuilder();
        var body = new StringBuilder();
        bool isGlobal = iface.HasExtAttr("Global");
        var attrs = c.All.OfType<IdlAttribute>().Where(a => c.Names.ContainsKey(a)).ToList();
        var ops = c.All.OfType<IdlOperation>().Where(o => c.Names.ContainsKey(o) && o.Name is not null).ToList();
        NoteBehaviour(c, attrs, ops);
        attrs = Bound(c, attrs);
        ops = BoundOperations(c, ops);
        var handler = BuildLegacyHandler(c, methods);
        if (handler is null && parentName is not null && _handlerOf.TryGetValue(parentName, out var inheritedHandler))
        {
            handler = inheritedHandler;
        }
        if (handler is not null)
        {
            _handlerOf[iface.Name] = handler;
        }

        string ctorText = BuildConstructor(c, methods);
        body.Append("        JsInterface? created = null;\n");
        body.Append("        var js = realm.Js;\n");
        body.Append("        var iface = js.DefineInterface(new JsInterfaceDefinition(").Append(CsString(iface.Name)).Append(", Brand)\n        {\n            Parent = parent,\n");
        if (ctorText.Length > 0)
        {
            body.Append("            Constructor = (args, newTarget) => Binder.Construct(realm, created!, args, newTarget, ConstructCore),\n            ConstructorLength = ").Append(Naming.Invariant(c.Ctors.Where(k => !c.Unbound.Contains(k)).Min(k => RequiredCount(k.Arguments)))).Append(",\n");
        }
        else if (c.All.OfType<IdlConstructor>().Any(k => k.HasExtAttr("HTMLConstructor")))
        {
            body.Append("            Constructor = (args, newTarget) => Binder.HtmlConstructor(realm, created!, newTarget),\n");
        }
        if (isGlobal)
        {
            body.Append("            IsGlobal = true,\n");
        }
        if (iface.HasExtAttr("LegacyNoInterfaceObject"))
        {
            body.Append("            ExposeOnGlobal = false,\n");
        }
        if (iface.Name == "DOMException")
        {
            body.Append("            PrototypeParent = realm.Js.Get(realm.Js.Global, \"Error\").AsObject is { } errorCtor ? realm.Js.Get(errorCtor, \"prototype\").AsObject : null,\n");
        }
        if (iface.Name == "HTMLAllCollection")
        {
            // HTML: the [[IsHTMLDDA]] internal slot and a [[Call]] that is item(), neither of which the IDL can express.
            body.Append("            IsHtmlDda = true,\n            LegacyCaller = (self, args) => Op_item(realm, default, self, args),\n");
        }
        if (handler is not null)
        {
            body.Append("            LegacyHandler = new ").Append(handler).Append("(realm),\n");
        }
        body.Append("        });\n        created = iface;\n");

        foreach (var k in c.All.OfType<IdlConst>().Where(k => c.Names.ContainsKey(k)))
        {
            string value = k.Value.Kind == IdlValueKind.Boolean ? "JsValue.FromBoolean(" + k.Value.Text + ")" : "JsValue.FromNumber(" + (k.Value.Kind is IdlValueKind.Infinity ? "double.PositiveInfinity" : k.Value.Kind is IdlValueKind.NegativeInfinity ? "double.NegativeInfinity" : k.Value.Kind is IdlValueKind.NaN ? "double.NaN" : k.Value.Text) + ")";
            body.Append("        iface.Constant(").Append(CsString(k.Name)).Append(", ").Append(value).Append(");\n");
        }

        foreach (var a in attrs)
        {
            BuildAttribute(c, a, c.Names[a], body, methods);
        }

        foreach (var group in ops.GroupBy(o => (o.Name, o.IsStatic)))
        {
            BuildOperation(c, group.Key.Name!, group.Key.IsStatic, group.ToList(), body, methods);
        }


        // Stringifier: toString() over the generated ToString().
        if (c.All.OfType<IdlAttribute>().Any(a => a.IsStringifier && c.Names.ContainsKey(a)) || c.All.OfType<IdlOperation>().Any(o => (o.Special & IdlSpecial.Stringifier) != 0 && o.Name is null && c.Names.ContainsKey(o)))
        {
            body.Append("        Binder.Operation(realm, iface, \"toString\", 0, (self, args) => Out.Str(((").Append(T).Append(")self.Target).ToString()));\n");
        }

        if (c.CollectionParts == 0 || c.CollectionStubs < c.CollectionParts)
        {
            BuildCollection(c, body);
        }

        if (iface.GetExtAttr("LegacyFactoryFunction") is { } factory && factory.Form == ExtAttrForm.NamedArgList && AvailableAll(factory.Arguments.Select(a => a.Type), out _))
        {
            // Web IDL 3.7.2: a function that creates the object, with the prototype of new.target when called with new.
            var fov = new Ov(new IdlOperation(null, IdlType.Named("undefined"), factory.Arguments, IdlSpecial.None, false, [], ""), "New" + factory.Value, factory.Arguments, RequiredCount(factory.Arguments), factory.Arguments.Count > 0 && factory.Arguments[^1].Variadic);
            var fm = new StringBuilder();
            fm.Append("\n    private static JsValue Factory(WebRealm realm, JsInterface iface, System.ReadOnlySpan<JsValue> args, JsObject newTarget)\n    {\n");
            EmitDispatch(fm, "        ", [fov], T + "." + fov.CsName, (ov, n) =>
            {
                var pre = new StringBuilder();
                string sig = fov.CsName + "(" + ParamText(ov.Args, false) + ")";
                string callArgs = CallArgs(pre, "            ", T + "." + ov.CsName, sig, ov, n);
                return pre + "            return JsValue.FromObject(iface.NewObject(" + T + "." + fov.CsName + "(" + callArgs + "), newTarget));";
            });
            fm.Append("    }\n");
            methods.Append(fm);
            body.Append("        iface.LegacyFactoryFunction(").Append(CsString(factory.Value!)).Append(", ").Append(Naming.Invariant(RequiredCount(factory.Arguments))).Append(", (args, newTarget) => Binder.Construct(realm, iface, args, newTarget, Factory));\n");
        }

        body.Append("        return iface;\n");

        var sb = new StringBuilder();
        sb.Append("internal static class ").Append(cls).Append("\n{\n");
        string parentBrand = parentName is null ? "null" : QualifyJs(parentName) + ".Brand";
        string parentBinding = parentName is null ? "null" : QualifyJs(parentName) + ".Binding";
        sb.Append("    internal static readonly JsBrand Brand = new(").Append(CsString(iface.Name)).Append(", ").Append(parentBrand).Append(");\n\n");
        sb.Append("    internal static readonly InterfaceBinding Binding = new(typeof(").Append(T).Append("), ").Append(CsString(iface.Name)).Append(", Brand, ").Append(parentBinding).Append(", ").Append(ExposureText(iface)).Append(", Install)").Append(s_firstInstance.TryGetValue(iface.Name, out string? first) ? " { OnFirstInstance = " + first + " }" : "").Append(s_offeredInterfaces.TryGetValue(iface.Name, out string? offered) ? " { IsOffered = " + offered + " }" : "").Append(";\n\n");
        sb.Append("    private static JsInterface Install(WebRealm realm, JsInterface? parent)\n    {\n").Append(body).Append("    }\n");
        sb.Append(methods);
        sb.Append("}\n");
        if (!_groupInterfaces.TryGetValue(ns, out var list))
        {
            _groupInterfaces[ns] = list = [];
        }
        list.Add((iface.Name, iface.Source, iface, parentName));
        return sb.ToString();
    }

    private List<IdlAttribute> Bound(Ctx c, List<IdlAttribute> attrs)
    {
        Omitted.AddRange(attrs.Where(c.Unbound.Contains).Select(a => c.Type + "." + a.Name));
        return attrs.Where(a => !c.Unbound.Contains(a)).ToList();
    }

    // An operation stays when any of its overloads does something; the others keep throwing their not-implemented error.
    private List<IdlOperation> BoundOperations(Ctx c, List<IdlOperation> ops)
    {
        var kept = ops.Where(o => !c.Unbound.Contains(o)).Select(o => (o.Name, o.IsStatic)).ToHashSet();
        Omitted.AddRange(ops.Where(o => !kept.Contains((o.Name, o.IsStatic))).Select(o => c.Type + "." + o.Name + "()"));
        return ops.Where(o => kept.Contains((o.Name, o.IsStatic))).ToList();
    }

    // An interface has behaviour unless it declares something and all of it is unimplemented. Event handler attributes do not
    // count either way (nothing fires the events of an interface that does nothing), and constants are usable as they are.
    private void NoteBehaviour(Ctx c, List<IdlAttribute> attrs, List<IdlOperation> ops)
    {
        var declared = attrs.Where(a => !Naming.IsEventHandlerAttribute(a)).Cast<object>().Concat(ops).Concat(c.Ctors).ToList();
        bool something = declared.Count > 0 || c.CollectionParts > 0;
        if (something && declared.TrueForAll(c.Unbound.Contains) && c.CollectionStubs == c.CollectionParts
            && !c.All.OfType<IdlConst>().Any() && !c.All.OfType<IdlConstructor>().Any(k => k.HasExtAttr("HTMLConstructor")))
        {
            _withoutBehaviour.Add(c.Type);
        }
    }

    // Of the interfaces without behaviour, the ones script can do without: no hand-written code creates or derives from them,
    // and the same is true of every interface that inherits from them.
    private HashSet<string> OmittedInterfaces()
    {
        var omitted = _withoutBehaviour.Where(n => !_classes.Constructed.Contains(n) && !_classes.Bases.Values.Any(b => b.Contains(n))).ToHashSet(StringComparer.Ordinal);
        var bound = _groupInterfaces.Values.SelectMany(l => l).ToList();
        while (omitted.RemoveWhere(n => bound.Exists(i => i.Parent == n && !omitted.Contains(i.Name))) > 0)
        {
        }

        return omitted;
    }

    // The script arguments of a callback call: a variadic last parameter is spread, one script argument per element.
    private string OutArgs(IReadOnlyList<IdlArgument> ps)
    {
        string Out1(IdlArgument p) => OutExpr(p.Optional ? p.Type with { Nullable = true } : p.Type, Naming.ParameterName(p.Name), "realm");
        if (ps.Count > 0 && ps[^1].Variadic)
        {
            var last = ps[^1];
            string element = OutExpr(last.Type, "element", "realm");
            string spread = "..System.Linq.Enumerable.Select(" + Naming.ParameterName(last.Name) + ", element => " + element + ")";
            return "[" + string.Join(", ", ps.Take(ps.Count - 1).Select(Out1).Append(spread)) + "]";
        }
        return string.Join(", ", ps.Select(Out1));
    }

    private static string HandlerKind(IdlAttribute a) => a.Type.Name switch
    {
        "OnErrorEventHandler" => ", global::RecursiveAI.OneWebRuntime.Dom.EventHandlerKind.Error",
        "OnBeforeUnloadEventHandler" => ", global::RecursiveAI.OneWebRuntime.Dom.EventHandlerKind.BeforeUnload",
        _ => "",
    };

    private void BuildAttribute(Ctx c, IdlAttribute a, string csName, StringBuilder body, StringBuilder methods)
    {
        string T = c.Type;
        string member = T + "." + csName;
        // [CEReactions] members bracket themselves on the C# side (the public member), so script needs no bracket of its own.
        bool reactions = false;
        bool isStatic = a.IsStatic;
        string recv = isStatic ? T : "((" + T + ")self.Target)";
        string flags = FlagsText(a);
        if (Naming.IsEventHandlerAttribute(a))
        {
            string evType = CsString(Naming.EventType(a.Name));
            body.Append("        Binder.Attribute(realm, iface, ").Append(CsString(a.Name)).Append(", self => global::RecursiveAI.OneWebRuntime.Dom.EventHandlerAdapter.GetAttribute(realm, (global::RecursiveAI.OneWebRuntime.Dom.EventTarget)self.Target, ").Append(evType).Append(HandlerKind(a))
                .Append("), (self, value) => global::RecursiveAI.OneWebRuntime.Dom.EventHandlerAdapter.SetAttribute(realm, (global::RecursiveAI.OneWebRuntime.Dom.EventTarget)self.Target, ").Append(evType).Append(", value").Append(HandlerKind(a)).Append("));\n");
            return;
        }
        string get = OutExpr(a.Type, recv + "." + csName, "realm");
        var attrType = _model.ResolveTypedefs(a.Type);
        if (!isStatic && !attrType.Nullable && attrType is { Kind: IdlTypeKind.Generic, Name: "ObservableArray" })
        {
            // Web IDL 3.2.28 and 3.7.6: the getter returns the attribute's backing observable array exotic object, the same one every time, over the list the C# member returns.
            var element = attrType.Arguments[0];
            string elementType = _types.Map(element);
            get = "ObservableArrays.Get(realm, self.Target, " + CsString(a.Name) + ", " + CsString(member) + ", " + CsString(csName + "[]") + ", () => " + recv + "." + csName
                + ", static (WebRealm r, " + elementType + " x) => " + OutExpr(element, "x", "r")
                + ", static (Arg ea, JsValue ev) => " + C(element, "ev", "ea") + ")";
        }
        if (!isStatic && attrType is { Kind: IdlTypeKind.Generic, Name: "FrozenArray" })
        {
            var element = attrType.Arguments[0];
            get = "Out.FrozenArray(realm, self.Target, " + CsString(a.Name) + ", " + recv + "." + csName + ", static (WebRealm r, " + _types.Map(element) + " x) => " + OutExpr(element, "x", "r") + ")";
        }

        if (member == "AbortSignal.Reason")
        {
            // DOM §3.2: the reason is undefined until the signal aborts.
            get = "(" + recv + ".Aborted ? " + get + " : JsValue.Undefined)";
        }
        bool promise = _model.ResolveTypedefs(a.Type).Name == "Promise";
        if (promise && !isStatic && a.IsReadonly && get.StartsWith("Out.Promise(realm, ", StringComparison.Ordinal))
        {
            // Web IDL 3.7.6: a readonly promise attribute returns the same object on every read until the platform replaces its promise.
            get = "Out.CachedPromise(realm, self.Target, " + CsString(a.Name) + ", " + get["Out.Promise(realm, ".Length..];
        }
        string setter = "null";
        if (!a.IsReadonly)
        {
            string conv = C(a.Type, "value", "new Arg(realm, " + CsString(member) + ", " + CsString(csName + " { set; }") + ", " + CsString(a.Name) + ")");
            setter = isStatic ? "null" : "(self, value) => " + recv + "." + csName + " = " + conv;
            if (!isStatic && _model.Enums.ContainsKey(_model.ResolveTypedefs(a.Type).Name))
            {
                // Web IDL 3.7.6: setting an enumeration attribute to a string that is not one of its values does nothing.
                string en = Qualify(_model.ResolveTypedefs(a.Type).Name);
                string arg = "new Arg(realm, " + CsString(member) + ", " + CsString(csName + " { set; }") + ", " + CsString(a.Name) + ")";
                setter = "(self, value) => { if (Conv.TryEnum<" + en + ">(" + arg + ", value, " + en + "Extensions.TryParse, out var parsed)) { " + recv + "." + csName + " = parsed; } }";
            }
        }
        else if (a.GetExtAttr("PutForwards") is { Value: { } forwarded })
        {
            setter = "(self, value) => { var target = " + get + "; if (target.AsObject is { } forwardTo) { realm.Js.Set(forwardTo, " + CsString(forwarded) + ", value); } }";
        }
        if (isStatic)
        {
            body.Append("        iface.StaticAttribute(").Append(CsString(a.Name)).Append(", (self, args) => ").Append(get).Append(");\n");
            return;
        }
        if (s_offeredAttributes.TryGetValue(c.Iface.Name + "." + a.Name, out string? condition))
        {
            body.Append("        if (").Append(condition).Append("(realm))\n    ");
        }
        body.Append("        Binder.Attribute(realm, iface, ").Append(CsString(a.Name)).Append(", self => ").Append(get).Append(", ").Append(setter).Append(", ").Append(flags);
        if (reactions)
        {
            body.Append(", reactions: true");
        }
        if (promise)
        {
            body.Append(", promise: true");
        }
        body.Append(");\n");
        _ = methods;
    }

    private void BuildOperation(Ctx c, string idlName, bool isStatic, List<IdlOperation> group, StringBuilder body, StringBuilder methods)
    {
        string T = c.Type;
        var ovs = group.Select(o => new Ov(o, c.Names[o], o.Arguments, RequiredCount(o.Arguments), o.Arguments.Count > 0 && o.Arguments[^1].Variadic)).ToList();
        string csName = ovs[0].CsName;
        string member = T + "." + csName;
        string method = "Op_" + (isStatic ? "static_" : "") + idlName.Replace('-', '_');
        bool reactions = isStatic && group.Any(o => o.HasExtAttr("CEReactions"));
        bool promise = group.All(o => _model.ResolveTypedefs(o.ReturnType).Name == "Promise");
        string flags = FlagsText(group[0]);
        int length = ovs.Min(o => o.Required);
        var m = new StringBuilder();
        m.Append("\n    private static JsValue ").Append(method).Append("(WebRealm realm, JsValue thisValue, JsHostObject? self, System.ReadOnlySpan<JsValue> args)\n    {\n");
        if (!isStatic)
        {
            m.Append("        var target = (").Append(T).Append(")self!.Target;\n");
        }
        EmitDispatch(m, "        ", ovs, member, (ov, n) =>
        {
            var pre = new StringBuilder();
            string sig = SigText(ov.CsName, ov.Args);
            string callArgs = CallArgs(pre, "            ", T + "." + ov.CsName, sig, ov, n);
            string call = (isStatic ? T : "target") + "." + ov.CsName + "(" + callArgs + ")";
            var ret = _model.ResolveTypedefs(ov.Op.ReturnType);
            if (ret.Is("undefined"))
            {
                return pre + "            " + call + ";\n            return JsValue.Undefined;";
            }
            return pre + "            return " + OutExpr(ov.Op.ReturnType, call, "realm") + ";";
        });
        m.Append("    }\n");
        methods.Append(m);
        string extras = (reactions ? ", reactions: true" : "") + (promise ? ", promise: true" : "");
        if (isStatic)
        {
            body.Append("        Binder.StaticOperation(realm, iface, ").Append(CsString(idlName)).Append(", ").Append(Naming.Invariant(length)).Append(", (thisValue, args) => ").Append(method).Append("(realm, thisValue, null, args)").Append(extras).Append(");\n");
        }
        else
        {
            body.Append("        Binder.Operation(realm, iface, ").Append(CsString(idlName)).Append(", ").Append(Naming.Invariant(length)).Append(", (self, args) => ").Append(method).Append("(realm, JsValue.Undefined, self, args), ").Append(flags).Append(extras).Append(");\n");
        }
    }

    private string BuildConstructor(Ctx c, StringBuilder methods)
    {
        var bound = c.Ctors.Where(k => !c.Unbound.Contains(k)).ToList();
        if (bound.Count == 0)
        {
            return "";
        }
        string T = c.Type;
        var ovs = bound.Select(k => new Ov(new IdlOperation(null, IdlType.Named("undefined"), k.Arguments, IdlSpecial.None, false, [], ""), T, k.Arguments, RequiredCount(k.Arguments), k.Arguments.Count > 0 && k.Arguments[^1].Variadic)).ToList();
        var m = new StringBuilder();
        m.Append("\n    private static JsValue ConstructCore(WebRealm realm, JsInterface iface, System.ReadOnlySpan<JsValue> args, JsObject newTarget)\n    {\n        // Web IDL 3.7.1: the object is created from the arguments, with the prototype of new.target.\n");
        var inner = new StringBuilder();
        EmitDispatch(inner, "        ", ovs, T + " constructor", (ov, n) =>
        {
            var pre = new StringBuilder();
            string sig = T + "(" + ParamText(ov.Args, false) + ")";
            string callArgs = CallArgs(pre, "            ", T + " constructor", sig, ov, n);
            return pre + "            return JsValue.FromObject(iface.NewObject(new " + T + "(" + callArgs + "), newTarget));";
        });
        m.Append(inner).Append("    }\n");
        methods.Append(m);
        return "x";
    }

    private string? BuildLegacyHandler(Ctx c, StringBuilder methods)
    {
        string T = c.Type;
        var ops = c.All.OfType<IdlOperation>().Where(o => (o.Special & (IdlSpecial.Getter | IdlSpecial.Setter | IdlSpecial.Deleter)) != 0).ToList();
        if (ops.Count == 0 || c.Callback)
        {
            return null;
        }
        IdlOperation? Find(IdlSpecial kind, string index) => ops.FirstOrDefault(o => (o.Special & kind) != 0 && o.Arguments.Count > 0 && IndexKind(o) == index);
        var ig = Find(IdlSpecial.Getter, "uint");
        var ng = Find(IdlSpecial.Getter, "string");
        var iset = Find(IdlSpecial.Setter, "uint");
        var nset = Find(IdlSpecial.Setter, "string");
        var ndel = Find(IdlSpecial.Deleter, "string");
        // A getter the C# surface inherited (the interface only redeclares it) is served by the inherited handler.
        if ((ig is not null && !c.Names.ContainsKey(ig) && ig.Name is not null) || (ng is not null && !c.Names.ContainsKey(ng) && ng.Name is not null))
        {
            return null;
        }
        if (ig is null && ng is null)
        {
            return null;
        }
        // A setter is only on the C# indexer when it is written the same way as the getter (both anonymous, or both named).
        if (iset is not null && (ig is null || (ig.Name is null) != (iset.Name is null)))
        {
            iset = null;
        }
        if (nset is not null && (ng is null || (ng.Name is null) != (nset.Name is null)))
        {
            nset = null;
        }
        var sb = new StringBuilder();
        sb.Append("\n    internal sealed class Handler(WebRealm realm) : JsLegacyPlatformHandler\n    {\n        internal WebRealm Realm => realm;\n\n");
        if (ig is not null)
        {
            bool hasLength = c.Names.Any(kv => kv.Key is IdlAttribute { Name: "length" });
            sb.Append("        public override bool SupportsIndexed => true;\n");
            if (iset is not null)
            {
                sb.Append("        public override bool HasIndexedSetter => true;\n");
            }
            if (hasLength)
            {
                sb.Append("        public override uint IndexedLength(JsHostObject self) => ((").Append(T).Append(")self.Target).Length;\n");
            }
            else
            {
                sb.Append("        public override bool IsSupportedIndex(JsHostObject self, uint index) => ((").Append(T).Append(")self.Target)[index] is not null;\n");
            }
            sb.Append("        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)\n        {\n            // A getter with a non-nullable result reports a missing index by throwing; script sees no property.\n            try\n            {\n                var item = ((").Append(T).Append(")self.Target)[index];\n                value = ").Append(OutExpr(ig.ReturnType, "item", "realm")).Append(";\n            }\n            catch (System.ArgumentOutOfRangeException)\n            {\n                value = default;\n                return false;\n            }\n            if (value.IsNull)\n            {\n                value = default;\n                return false;\n            }\n            return true;\n        }\n");
            if (iset is not null)
            {
                string conv = C(iset.Arguments[1].Type, "value", "new Arg(realm, " + CsString(T + ".this") + ", " + CsString("this[uint index]") + ", " + CsString(iset.Arguments[1].Name) + ")");
                sb.Append("        public override void SetIndexed(JsHostObject self, uint index, JsValue value, bool creating) => ((").Append(T).Append(")self.Target)[index] = ").Append(conv).Append(";\n");
            }
        }
        if (ng is not null)
        {
            sb.Append("        public override bool SupportsNamed => true;\n");
            if (nset is not null)
            {
                sb.Append("        public override bool HasNamedSetter => true;\n");
            }
            if (ndel is not null)
            {
                sb.Append("        public override bool HasNamedDeleter => true;\n");
            }
            if (c.Iface.HasExtAttr("LegacyOverrideBuiltIns"))
            {
                sb.Append("        public override bool OverrideBuiltIns => true;\n");
            }
            if (c.Iface.HasExtAttr("LegacyUnenumerableNamedProperties"))
            {
                sb.Append("        public override bool UnenumerableNamed => true;\n");
            }
            // Not the global: its named properties object is itself on the prototype chain.
            bool shadowable = !c.Iface.HasExtAttr("LegacyOverrideBuiltIns") && !c.Iface.HasExtAttr("Global");
            if (shadowable)
            {
                sb.Append("        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)\n        {\n            // Web IDL 3.9.7: a name the prototype chain has is not visible, so it is not searched for (a read of \"length\" asks here).\n            if (Binder.PrototypeHas(realm, self, name))\n            {\n                value = default;\n                return false;\n            }\n            return TryGetSupported(self, name, out value);\n        }\n");
                sb.Append("        public override bool IsSupportedName(JsHostObject self, string name) => TryGetSupported(self, name, out _);\n");
            }
            if (NonThrowingNamedGetters.TryGetValue(T, out var find))
            {
                sb.Append("        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)\n        {\n            // Every property read asks here, so a miss answers null instead of throwing.\n            if (((").Append(T).Append(")self.Target).").Append(find).Append("(name) is not { } item)\n            {\n                value = default;\n                return false;\n            }\n            value = ").Append(OutExpr(ng.ReturnType, "item", "realm")).Append(";\n            return !value.IsNull;\n        }\n");
            }
            else
            sb.Append(shadowable ? "        private bool TryGetSupported" : "        public override bool TryGetNamed").Append("(JsHostObject self, string name, out JsValue value)\n        {\n            // A getter with a non-nullable result reports an unsupported name by throwing; script sees no property.\n            try\n            {\n                var item = ((").Append(T).Append(")self.Target)[name];\n                value = ").Append(OutExpr(ng.ReturnType, "item", "realm")).Append(";\n            }\n            catch (System.Collections.Generic.KeyNotFoundException)\n            {\n                value = default;\n                return false;\n            }\n            if (value.IsNull)\n            {\n                value = default;\n                return false;\n            }\n            return true;\n        }\n");
            sb.Append("        public override void GetSupportedNames(JsHostObject self, System.Collections.Generic.List<string> names) => names.AddRange(((").Append(T).Append(")self.Target).SupportedPropertyNames);\n");
            if (nset is not null)
            {
                string sconv = C(nset.Arguments[1].Type, "value", "new Arg(realm, " + CsString(T + ".this") + ", " + CsString("this[string name]") + ", " + CsString(nset.Arguments[1].Name) + ")");
                sb.Append("        public override void SetNamed(JsHostObject self, string name, JsValue value, bool creating) => ((").Append(T).Append(")self.Target)[name] = ").Append(sconv).Append(";\n");
            }
            if (ndel is not null && c.Names.TryGetValue(ndel, out var delName))
            {
                sb.Append("        public override bool DeleteNamed(JsHostObject self, string name)\n        {\n            ((").Append(T).Append(")self.Target).").Append(delName).Append("(name);\n            return true;\n        }\n");
            }
            else if (ndel is not null)
            {
                sb.Append("        public override bool DeleteNamed(JsHostObject self, string name)\n        {\n            ((").Append(T).Append(")self.Target).DeleteNamed(name);\n            return true;\n        }\n");
            }
        }
        sb.Append("    }\n");
        methods.Append(sb);
        return "global::" + Naming.GroupNamespace(c.Iface.Source) + "." + c.Type + "Js.Handler";
    }

    private void BuildCollection(Ctx c, StringBuilder body)
    {
        var col = c.Collection;
        if (col is null)
        {
            // Web IDL 3.7.6: an indexed property getter and an integer length attribute, without iterable, give @@iterator = %Array.prototype.values%.
            if (c.All.OfType<IdlOperation>().Any(o => (o.Special & IdlSpecial.Getter) != 0 && IndexKind(o) == "uint")
                && c.All.OfType<IdlAttribute>().Any(a => a.Name == "length" && !a.IsStatic && _model.ResolveTypedefs(a.Type).Name is "unsigned long" or "long" or "unsigned short" or "short" or "long long" or "unsigned long long"))
            {
                body.Append("        ScriptValues.ArrayIterator(realm, iface.Prototype);\n");
            }
            return;
        }
        string T = c.Type;
        switch (col.Kind)
        {
            case IdlCollectionKind.Iterable when col.KeyType is null:
                if (c.All.OfType<IdlOperation>().Any(o => (o.Special & IdlSpecial.Getter) != 0 && IndexKind(o) == "uint"))
                {
                    body.Append("        iface.ValueIterable();\n");
                }
                else
                {
                    BindingGaps.Add(T + ".iterable<" + col.ValueType + ">: no indexed getter, script iteration not generated yet");
                }
                break;
            case IdlCollectionKind.Iterable:
                {
                    string k = _types.Map(col.KeyType!);
                    string v = _types.Map(col.ValueType);
                    body.Append("        iface.PairIterable((JsHostObject self, int index, out JsValue key, out JsValue value) =>\n        {\n            if (PairCursor<").Append(k).Append(", ").Append(v).Append(">.At((").Append(T).Append(")self.Target, index, out var pair))\n            {\n                key = ").Append(OutExpr(col.KeyType!, "pair.Key", "realm")).Append(";\n                value = ").Append(OutExpr(col.ValueType, "pair.Value", "realm")).Append(";\n                return true;\n            }\n            key = default;\n            value = default;\n            return false;\n        });\n");
                }
                break;
            case IdlCollectionKind.AsyncIterable when col.KeyType is null:
                {
                    string v = _types.Map(col.ValueType);
                    body.Append("        iface.AsyncIterable(new JsAsyncIterableDefinition(async (self, state) =>\n        {\n            var e = (System.Collections.Generic.IAsyncEnumerator<").Append(v).Append(">)state!;\n            return await e.MoveNextAsync() ? JsAsyncItem.Of(").Append(OutExpr(col.ValueType, "e.Current", "realm")).Append(") : JsAsyncItem.End;\n        })\n        {\n            Initialize = (self, args) => ((").Append(T).Append(")self.Target).GetAsyncEnumerator(default),\n            Return = async (self, state, reason) => await ((System.Collections.Generic.IAsyncEnumerator<").Append(v).Append(">)state!).DisposeAsync(),\n        });\n");
                }
                break;
            case IdlCollectionKind.Setlike:
                {
                    string v = _types.Map(col.ValueType);
                    string target = "((" + T + ")self.Target)";
                    string argOf = "args.Length > 0 ? args[0] : JsValue.Undefined";
                    string conv = C(col.ValueType, "(" + argOf + ")", "new Arg(realm, " + CsString(T + ".Has") + ", \"Has(" + v + " value)\", \"value\")");
                    string array = "Out.Array(realm, " + target + ".Values(), static (WebRealm r, " + v + " x) => " + OutExpr(col.ValueType, "x", "r") + ")";
                    body.Append("        Binder.Attribute(realm, iface, \"size\", self => Out.Number(").Append(target).Append(".Size), null, JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"has\", 1, (self, args) => Out.Bool(").Append(target).Append(".Has(").Append(conv).Append(")), JsExtendedAttributes.None);\n");
                    if (!col.IsReadonly)
                    {
                        body.Append("        Binder.Operation(realm, iface, \"add\", 1, (self, args) =>\n        {\n            ").Append(target).Append(".Add(").Append(conv.Replace(T + ".Has", T + ".Add").Replace("Has(" + v, "Add(" + v)).Append(");\n            return JsValue.FromObject(self);\n        }, JsExtendedAttributes.None);\n");
                        body.Append("        Binder.Operation(realm, iface, \"delete\", 1, (self, args) => Out.Bool(").Append(target).Append(".Delete(").Append(conv.Replace(T + ".Has", T + ".Delete").Replace("Has(" + v, "Delete(" + v)).Append(")), JsExtendedAttributes.None);\n");
                        body.Append("        Binder.Operation(realm, iface, \"clear\", 0, (self, args) =>\n        {\n            ").Append(target).Append(".Clear();\n            return JsValue.Undefined;\n        }, JsExtendedAttributes.None);\n");
                    }
                    // Web IDL 3.7.12: entries, keys, values and forEach work over the values as of the call; keys, values and @@iterator are one function.
                    body.Append("        Binder.Operation(realm, iface, \"values\", 0, (self, args) => Setlike.Values(realm, ").Append(array).Append("), JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"entries\", 0, (self, args) => Setlike.Entries(realm, ").Append(array).Append("), JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"forEach\", 1, (self, args) => Setlike.ForEach(realm, self, ").Append(array).Append(", args), JsExtendedAttributes.None);\n");
                    body.Append("        Setlike.DefineAliases(realm, iface);\n");
                }
                break;
            case IdlCollectionKind.Maplike:
                {
                    string k = _types.Map(col.KeyType!);
                    string v = _types.Map(col.ValueType);
                    string target = "((" + T + ")self.Target)";
                    string KeyArg(string member) => C(col.KeyType!, "(args.Length > 0 ? args[0] : JsValue.Undefined)", "new Arg(realm, " + CsString(T + "." + member) + ", \"" + member + "(" + k + " key)\", \"key\")");
                    string ValueArg(string member) => C(col.ValueType, "(args.Length > 1 ? args[1] : JsValue.Undefined)", "new Arg(realm, " + CsString(T + "." + member) + ", \"" + member + "(" + k + " key, " + v + " value)\", \"value\")");
                    string flat = "Out.Pairs(realm, " + target + ".Entries(), static (WebRealm r, " + k + " x) => " + OutExpr(col.KeyType!, "x", "r") + ", static (WebRealm r, " + v + " x) => " + OutExpr(col.ValueType, "x", "r") + ")";
                    body.Append("        Binder.Attribute(realm, iface, \"size\", self => Out.Number(").Append(target).Append(".Size), null, JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"has\", 1, (self, args) => Out.Bool(").Append(target).Append(".Has(").Append(KeyArg("Has")).Append(")), JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"get\", 1, (self, args) => ").Append(target).Append(".Get(").Append(KeyArg("Get")).Append(") is { } got ? ").Append(OutExpr(col.ValueType, "got", "realm")).Append(" : JsValue.Undefined, JsExtendedAttributes.None);\n");
                    if (!col.IsReadonly)
                    {
                        body.Append("        Binder.Operation(realm, iface, \"set\", 2, (self, args) =>\n        {\n            ").Append(target).Append(".Set(").Append(KeyArg("Set")).Append(", ").Append(ValueArg("Set")).Append(");\n            return JsValue.FromObject(self);\n        }, JsExtendedAttributes.None);\n");
                        body.Append("        Binder.Operation(realm, iface, \"delete\", 1, (self, args) => Out.Bool(").Append(target).Append(".Delete(").Append(KeyArg("Delete")).Append(")), JsExtendedAttributes.None);\n");
                        body.Append("        Binder.Operation(realm, iface, \"clear\", 0, (self, args) =>\n        {\n            ").Append(target).Append(".Clear();\n            return JsValue.Undefined;\n        }, JsExtendedAttributes.None);\n");
                    }
                    // Web IDL 3.7.11: entries, keys, values and forEach work over the entries as of the call; @@iterator is entries.
                    body.Append("        Binder.Operation(realm, iface, \"entries\", 0, (self, args) => Maplike.Entries(realm, ").Append(flat).Append("), JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"keys\", 0, (self, args) => Maplike.Keys(realm, ").Append(flat).Append("), JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"values\", 0, (self, args) => Maplike.Values(realm, ").Append(flat).Append("), JsExtendedAttributes.None);\n");
                    body.Append("        Binder.Operation(realm, iface, \"forEach\", 1, (self, args) => Maplike.ForEach(realm, self, ").Append(flat).Append(", args), JsExtendedAttributes.None);\n");
                    body.Append("        Maplike.DefineAliases(realm, iface);\n");
                }
                break;
            default:
                BindingGaps.Add(T + "." + col.Kind + ": script side not generated yet");
                break;
        }
    }

    // ---- callback interfaces, callbacks, dictionaries, namespaces ----

    private string BuildCallbackInterfaceJs(Ctx c)
    {
        var iface = c.Iface;
        _ns = Naming.GroupNamespace(iface.Source);
        _tmp = 0;
        string T = iface.Name;
        var ops = c.All.OfType<IdlOperation>().Where(o => c.Names.ContainsKey(o) && o.Name is not null).ToList();
        var consts = c.All.OfType<IdlConst>().Where(k => c.Names.ContainsKey(k)).ToList();
        var sb = new StringBuilder();
        sb.Append("internal static class ").Append(T).Append("Js\n{\n");
        if (consts.Count > 0)
        {
            sb.Append("    internal static void Install(WebRealm realm)\n    {\n        realm.Js.DefineCallbackInterface(").Append(CsString(T)).Append(", [\n");
            foreach (var k in consts)
            {
                sb.Append("            new System.Collections.Generic.KeyValuePair<string, JsValue>(").Append(CsString(k.Name)).Append(", JsValue.FromNumber(").Append(k.Value.Text).Append(")),\n");
            }
            sb.Append("        ]);\n    }\n\n");
            if (!_groupGlobals.TryGetValue(_ns, out var g))
            {
                _groupGlobals[_ns] = g = [];
            }
            g.Add(T + "Js.Install(realm)");
        }
        if (ops.Count != 1)
        {
            BindingGaps.Add(T + ": a callback interface with " + ops.Count + " operations has no script adapter");
            sb.Append("    internal static ").Append(T).Append("? FromJs(in Arg a, JsValue v, bool nullable) => throw a.Fail(\"a ").Append(T).Append(" (not supported yet)\", v);\n}\n");
            return sb.ToString();
        }
        var op = ops[0];
        string opName = c.Names[op];
        var ps = op.Arguments;
        string paramDecl = string.Join(", ", ps.Select(p => _types.Map(p.Type) + " " + Naming.ParameterName(p.Name)));
        string outs = OutArgs(ps);
        var ret = _model.ResolveTypedefs(op.ReturnType);
        // DOM 2.10 "inner invoke", step 2.10: a listener that is a function is called with the event's currentTarget as its this value.
        string thisValue = T == "EventListener" && ps.Count == 1 ? "realm.Wrap(" + Naming.ParameterName(ps[0].Name) + ".CurrentTarget)" : "JsValue.Undefined";
        string call = "realm.InvokeCallback(callback, " + thisValue + (ps.Count > 0 ? ", " + outs : "") + ")";
        sb.Append("    internal static ").Append(T).Append("? FromJs(in Arg a, JsValue v, bool nullable)\n    {\n        var callback = Conv.CallbackInterface(a, v, ").Append(CsString(op.Name!)).Append(", nullable);\n        if (callback is null)\n        {\n            return null;\n        }\n        var realm = a.Realm;\n        return realm.CallbackAdapter(callback.ScriptObject, ").Append(CsString(T)).Append(", () => new Adapter(realm, callback));\n    }\n\n");
        sb.Append("    internal static JsValue ToJs(WebRealm realm, ").Append(T).Append(" value) => value is IScriptCallable adapter && adapter.Realm == realm\n        ? JsValue.FromObject(adapter.ScriptObject)\n        : throw new System.NotSupportedException(\"A C# implementation of ").Append(T).Append(" cannot be handed to script yet.\");\n\n");
        sb.Append("    private sealed class Adapter(WebRealm realm, JsCallback callback) : IScriptCallable, ").Append(T).Append("\n    {\n        public WebRealm Realm => realm;\n\n        public JsObject ScriptObject => callback.ScriptObject;\n\n        public ").Append(_types.Map(op.ReturnType)).Append(' ').Append(opName).Append('(').Append(paramDecl).Append(")\n        {\n");
        if (ret.Is("undefined"))
        {
            sb.Append("            ").Append(call).Append(";\n");
        }
        else if (ret.Name == "Promise")
        {
            sb.Append(PromiseCallbackBody(ret, call, CsString(T + "." + opName)));
        }
        else
        {
            sb.Append("            var result = ").Append(call).Append(";\n            return ").Append(C(op.ReturnType, "result", "new Arg(realm, " + CsString(T + "." + opName) + ", \"\", \"return value\")")).Append(";\n");
        }
        sb.Append("        }\n    }\n}\n");
        return sb.ToString();
    }

    // A promise-returning callback: the script result is followed as a promise (Web IDL 3.2.19 "invoke a callback function": an abrupt
    // completion becomes a rejected promise).
    private string PromiseCallbackBody(IdlType ret, string call, string member)
    {
        var inner = _model.ResolveTypedefs(ret.Arguments[0]);
        var sb = new StringBuilder();
        // The scope is held until the result is being followed: its end runs microtasks, which would report a rejection as unhandled.
        sb.Append("            try\n            {\n                using System.IDisposable? scope = realm.EnterScript?.Invoke();\n                var result = ").Append(call).Append(";\n");
        if (inner.Is("undefined"))
        {
            sb.Append("                return Conv.PromiseTask(realm, result);\n            }\n            catch (System.Exception e) when (e is not System.OutOfMemoryException)\n            {\n                return System.Threading.Tasks.Task.FromException(e);\n            }\n");
        }
        else
        {
            string cs = _types.Map(inner);
            sb.Append("                return Conv.PromiseTask(realm, result, resolved => ").Append(C(inner, "resolved", "new Arg(realm, " + member + ", \"\", \"return value\")")).Append(");\n            }\n            catch (System.Exception e) when (e is not System.OutOfMemoryException)\n            {\n                return System.Threading.Tasks.Task.FromException<").Append(cs).Append(">(e);\n            }\n");
        }
        return sb.ToString();
    }

    private string BuildCallbackJs(IdlCallback cb)
    {
        _ns = Naming.GroupNamespace(cb.Source);
        _tmp = 0;
        string name = cb.Name;
        var ps = cb.Arguments;
        string paramDecl = string.Join(", ", ps.Select(p => ParamDecl(p, true, out _)));
        string outs = OutArgs(ps);
        var ret = _model.ResolveTypedefs(cb.ReturnType);
        string call = "realm.InvokeCallback(callback, thisValue" + (ps.Count > 0 ? ", " + outs : "") + ")";
        var sb = new StringBuilder();
        sb.Append("internal static class ").Append(name).Append("Js\n{\n");
        sb.Append("    internal static ").Append(name).Append("? FromJs(in Arg a, JsValue v, bool nullable, JsValue? thisValue = null)\n    {\n        var callback = Conv.CallbackFunction(a, v, nullable").Append(cb.HasExtAttr("LegacyTreatNonObjectAsNull") ? ", true" : "").Append(");\n        if (callback is null)\n        {\n            return null;\n        }\n        var realm = a.Realm;\n        // A callback read from a dictionary the spec says to invoke with that dictionary as this (Streams) is not shared between objects.\n        if (thisValue is { } boundThis)\n        {\n            return new Adapter(realm, callback, boundThis).Invoke;\n        }\n        return realm.CallbackAdapter(callback.ScriptObject, ").Append(CsString(name)).Append(", () => new Adapter(realm, callback, JsValue.Undefined)).Invoke;\n    }\n\n");
        sb.Append(CallbackToJs(cb));
        sb.Append("    private sealed class Adapter(WebRealm realm, JsCallback callback, JsValue thisValue) : IScriptCallable\n    {\n        public WebRealm Realm => realm;\n\n        public JsObject ScriptObject => callback.ScriptObject;\n\n        public ").Append(_types.Map(cb.ReturnType)).Append(" Invoke(").Append(paramDecl).Append(")\n        {\n");
        if (ret.Is("undefined"))
        {
            sb.Append("            ").Append(call).Append(";\n");
        }
        else if (ret.Name == "Promise")
        {
            sb.Append(PromiseCallbackBody(ret, call, CsString(name)));
        }
        else
        {
            sb.Append("            var result = ").Append(call).Append(";\n            return ").Append(C(cb.ReturnType, "result", "new Arg(realm, " + CsString(name) + ", \"\", \"return value\")")).Append(";\n");
        }
        sb.Append("        }\n    }\n}\n");
        return sb.ToString();
    }

    // A callback handed to script: the script function it came from when it is one of ours, else a function that converts the arguments,
    // calls the delegate and converts the result.
    private string CallbackToJs(IdlCallback cb)
    {
        string name = cb.Name;
        var ps = cb.Arguments;
        var ret = _model.ResolveTypedefs(cb.ReturnType);
        var sb = new StringBuilder();
        sb.Append("    internal static JsValue ToJs(WebRealm realm, ").Append(name).Append(" value)\n    {\n        if (value.Target is IScriptCallable adapter && adapter.Realm == realm)\n        {\n            return JsValue.FromObject(adapter.ScriptObject);\n        }\n\n");
        if (ps.Any(p => p.Variadic && p != ps[^1]))
        {
            sb.Append("        throw new System.NotSupportedException(\"A C# ").Append(name).Append(" cannot be handed to script yet.\");\n    }\n\n");
            return sb.ToString();
        }
        sb.Append("        // One script function per delegate and realm, so `strategy.size === strategy.size` and two strategies share it.\n        return realm.NativeCallback(value, () => JsValue.FromObject(realm.Js.NewFunction(").Append(CsString(name)).Append(", ").Append(Naming.Invariant(ps.Count(p => !p.Optional))).Append(", (thisValue, args) =>\n        {\n");
        var callArgs = new List<string>();
        int i = 0;
        foreach (var p in ps)
        {
            if (p.Variadic)
            {
                callArgs.Add("Conv.Variadic(args, " + Naming.Invariant(i) + ", rest => " + C(p.Type, "rest", "new Arg(realm, " + CsString(name) + ", \"\", " + CsString(p.Name) + ")") + ")");
                i++;
                continue;
            }

            string v = "(args.Length > " + Naming.Invariant(i) + " ? args[" + Naming.Invariant(i) + "] : JsValue.Undefined)";
            callArgs.Add(C(p.Type, v, "new Arg(realm, " + CsString(name) + ", \"\", " + CsString(p.Name) + ")"));
            i++;
        }
        string call = "value(" + string.Join(", ", callArgs) + ")";
        if (ret.Is("undefined"))
        {
            sb.Append("            ").Append(call).Append(";\n            return JsValue.Undefined;\n");
        }
        else
        {
            sb.Append("            return ").Append(OutExpr(cb.ReturnType, call, "realm")).Append(";\n");
        }
        sb.Append("        })));\n    }\n\n");
        return sb.ToString();
    }

    private string BuildDictionaryJs(IdlDictionary d)
    {
        _ns = Naming.GroupNamespace(d.Source);
        _tmp = 0;
        var chain = new List<IdlDictionary>();
        for (var cur = d; cur is not null; cur = cur.Parent is not null && _model.Dictionaries.TryGetValue(cur.Parent, out var p) && _typeNamespace.ContainsKey(p.Name) ? p : null)
        {
            chain.Insert(0, cur);
        }
        var sb = new StringBuilder();
        sb.Append("internal static class ").Append(d.Name).Append("Js\n{\n    internal static ").Append(d.Name).Append(" FromJs(in Arg a, JsValue v)\n    {\n        Conv.CheckDictionary(a, v);\n");
        var inits = new List<string>();
        int i = 0;
        foreach (var dict in chain)
        {
            if (!_dictMembers.TryGetValue(dict.Name, out var members) || !_dictNames.TryGetValue(dict.Name, out var names))
            {
                continue;
            }
            foreach (var m in members.OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                string mv = "m" + Naming.Invariant(i++);
                string arg = "a.Sub(" + CsString(m.Name) + ")";
                sb.Append("        var ").Append(mv).Append(" = Conv.Member(a, v, ").Append(CsString(m.Name)).Append(");\n");
                string conv = C(m.Type, mv, arg);
                if (s_thisBoundDictionaries.Contains(d.Name) && conv.Contains("CallbackJs.FromJs(", StringComparison.Ordinal))
                {
                    conv = conv.Replace(", false)", ", false, v)", StringComparison.Ordinal);
                }

                string cs = _types.Map(m.Type);
                if (m.Required)
                {
                    inits.Add(names[m] + " = " + mv + ".IsUndefined ? throw " + arg + ".Missing(" + CsString(cs) + ") : " + conv);
                    continue;
                }
                ValueSpec(m.Type, m.Default, false, out string typeText, out string? expr);
                string absent = expr ?? "default(" + typeText + ")";
                if (m.Default is { Kind: IdlValueKind.EmptyDictionary } || expr is null)
                {
                    absent = "default(" + typeText + ")";
                }
                inits.Add(names[m] + " = " + mv + ".IsUndefined ? " + absent + " : " + (typeText.EndsWith('?') && !cs.EndsWith('?') ? "(" + typeText + ")" : "") + conv);
            }
        }
        sb.Append("        return new ").Append(d.Name).Append("\n        {\n");
        foreach (string init in inits)
        {
            sb.Append("            ").Append(init).Append(",\n");
        }
        sb.Append("        };\n    }\n\n");
        sb.Append("    internal static JsValue ToJs(WebRealm realm, ").Append(d.Name).Append(" value)\n    {\n        var obj = realm.Js.NewObject();\n");
        if (d.Name == "ReadableStreamReadResult")
        {
            // Streams §4.2: a read result always has both properties, value first; the value of a finished read is undefined.
            sb.Append("        realm.Js.DefineData(obj, \"value\", value.Value is { } v ? Out.Any(realm, v) : value.Done == true ? JsValue.Undefined : JsValue.Null);\n");
            sb.Append("        realm.Js.DefineData(obj, \"done\", Out.Bool(value.Done ?? false));\n");
            sb.Append("        return JsValue.FromObject(obj);\n    }\n}\n");
            return sb.ToString();
        }

        int k = 0;
        foreach (var dict in chain)
        {
            if (!_dictMembers.TryGetValue(dict.Name, out var members) || !_dictNames.TryGetValue(dict.Name, out var names))
            {
                continue;
            }
            foreach (var m in members.OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                ValueSpec(m.Type, m.Default, false, out string typeText, out _);
                string access = "value." + names[m];
                var plain = _model.ResolveTypedefs(m.Type) with { Nullable = false };
                if (typeText.EndsWith('?'))
                {
                    string tmp = "m" + Naming.Invariant(k++);
                    sb.Append("        if (").Append(access).Append(" is { } ").Append(tmp).Append(")\n        {\n            realm.Js.DefineData(obj, ").Append(CsString(m.Name)).Append(", ").Append(OutExpr(plain, tmp, "realm")).Append(");\n        }\n");
                    // A member of nullable IDL type is present as null; one that is merely optional is left out when the C# value is absent.
                    if (m.Type.Nullable || _model.ResolveTypedefs(m.Type).Nullable)
                    {
                        sb.Append("        else\n        {\n            realm.Js.DefineData(obj, ").Append(CsString(m.Name)).Append(", JsValue.Null);\n        }\n");
                    }
                }
                else
                {
                    sb.Append("        realm.Js.DefineData(obj, ").Append(CsString(m.Name)).Append(", ").Append(OutExpr(plain, access, "realm")).Append(");\n");
                }
            }
        }
        sb.Append("        return JsValue.FromObject(obj);\n    }\n}\n");
        return sb.ToString();
    }

    private string BuildNamespaceJs(Ctx c, IdlNamespace n)
    {
        _ns = Naming.GroupNamespace(n.Source);
        _tmp = 0;
        string T = n.Name;
        var sb = new StringBuilder();
        var methods = new StringBuilder();
        sb.Append("internal static class ").Append(T).Append("Js\n{\n    internal static void Install(WebRealm realm)\n    {\n        var ns = realm.Js.DefineNamespace(").Append(CsString(T)).Append(");\n");
        foreach (var k in c.All.OfType<IdlConst>().Where(k => c.Names.ContainsKey(k)))
        {
            sb.Append("        ns.Constant(").Append(CsString(k.Name)).Append(", JsValue.FromNumber(").Append(k.Value.Text).Append("));\n");
        }
        foreach (var a in Bound(c, c.All.OfType<IdlAttribute>().Where(a => c.Names.ContainsKey(a)).ToList()))
        {
            sb.Append("        ns.Attribute(").Append(CsString(a.Name)).Append(", (self, args) => ").Append(OutExpr(a.Type, T + "." + c.Names[a], "realm")).Append(");\n");
        }
        foreach (var group in BoundOperations(c, c.All.OfType<IdlOperation>().Where(o => c.Names.ContainsKey(o) && o.Name is not null).ToList()).GroupBy(o => o.Name!))
        {
            var ovs = group.Select(o => new Ov(o, c.Names[o], o.Arguments, RequiredCount(o.Arguments), o.Arguments.Count > 0 && o.Arguments[^1].Variadic)).ToList();
            string method = "Op_" + group.Key.Replace('-', '_');
            string member = T + "." + ovs[0].CsName;
            var m = new StringBuilder();
            m.Append("\n    private static JsValue ").Append(method).Append("(WebRealm realm, System.ReadOnlySpan<JsValue> args)\n    {\n");
            EmitDispatch(m, "        ", ovs, member, (ov, nn) =>
            {
                var pre = new StringBuilder();
                string sig = SigText(ov.CsName, ov.Args);
                string callArgs = CallArgs(pre, "            ", T + "." + ov.CsName, sig, ov, nn);
                string call = T + "." + ov.CsName + "(" + callArgs + ")";
                var ret = _model.ResolveTypedefs(ov.Op.ReturnType);
                return ret.Is("undefined") ? pre + "            " + call + ";\n            return JsValue.Undefined;" : pre + "            return " + OutExpr(ov.Op.ReturnType, call, "realm") + ";";
            });
            m.Append("    }\n");
            methods.Append(m);
            bool promise = group.All(o => _model.ResolveTypedefs(o.ReturnType).Name == "Promise");
            sb.Append("        Binder.NamespaceOperation(realm, ns, ").Append(CsString(group.Key)).Append(", ").Append(Naming.Invariant(ovs.Min(o => o.Required))).Append(", (self, args) => ").Append(method).Append("(realm, args)").Append(promise ? ", promise: true" : "").Append(");\n");
        }
        sb.Append("    }\n").Append(methods).Append("}\n");
        if (!_groupGlobals.TryGetValue(_ns, out var g))
        {
            _groupGlobals[_ns] = g = [];
        }
        g.Add(T + "Js.Install(realm)");
        return sb.ToString();
    }

    // ---- per group ----

    private void EmitGroupJs()
    {
        foreach (var d in _model.Dictionaries.Values.Where(d => _typeNamespace.ContainsKey(d.Name)).OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            AddJs(Naming.GroupNamespace(d.Source), d.Name + "Dictionary", d.Source, BuildDictionaryJs(d));
        }
        // Unions come last: building the other classes registered the ones they use, and building a union can register more.
        var union = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        var emitted = new HashSet<(string, string)>();
        bool progress = true;
        while (progress)
        {
            progress = false;
            foreach (string ns in _unions.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
            {
                foreach (var kv in _unions[ns].OrderBy(k => k.Value.Id).ToList())
                {
                    if (emitted.Add((ns, kv.Key)))
                    {
                        progress = true;
                        _ns = ns;
                        if (!union.TryGetValue(ns, out var ub))
                        {
                            union[ns] = ub = new StringBuilder();
                        }
                        ub.Append(UnionMethods(kv.Value.Id, kv.Key, kv.Value.Type));
                    }
                }
            }
        }
        foreach (var (ns, ub) in union.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            AddJs(ns, "JsUnions", _groupSource.GetValueOrDefault(ns, "dom.idl"), "internal static class JsUnions\n{\n" + ub + "}\n");
        }
        var omittedInterfaces = OmittedInterfaces();
        Omitted.AddRange(omittedInterfaces.Select(n => "interface " + n));
        foreach (var (ns, list) in _groupInterfaces.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            string group = ns.Substring(ns.LastIndexOf('.') + 1);
            var sorted = list.Where(i => !omittedInterfaces.Contains(i.Name)).OrderBy(i => Depth(i.Iface!)).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
            var deps = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var i in sorted)
            {
                if (i.Parent is not null && _typeNamespace.TryGetValue(i.Parent, out var pns) && pns != ns)
                {
                    deps.Add("global::" + pns + "." + pns.Substring(pns.LastIndexOf('.') + 1) + "Bindings.Group");
                }
            }
            var sb = new StringBuilder();
            sb.Append("/// <summary>The script bindings of the <c>").Append(group).Append("</c> spec group: its interfaces, its namespaces and callback interface objects. Register it with a <see cref=\"BindingRegistry\"/> to expose the group to documents that run script.</summary>\n");
            sb.Append("public static class ").Append(group).Append("Bindings\n{\n    private static BindingGroup? s_group;\n\n    /// <summary>The group's bindings, created on first use; a group nothing refers to is removed by the trimmer.</summary>\n    public static BindingGroup Group => s_group ??= new BindingGroup(").Append(CsString(group)).Append(",\n        [");
            sb.Append(string.Join(",\n         ", sorted.Select(i => i.Name + "Js.Binding")));
            sb.Append("],\n        [").Append(string.Join(", ", deps)).Append("],\n        InstallGlobals);\n\n    private static void InstallGlobals(WebRealm realm)\n    {\n");
            // Web IDL, [LegacyWindowAlias]: a Window has the interface object under these names too.
            foreach (var i in sorted)
            {
                foreach (string alias in i.Iface!.GetExtAttr("LegacyWindowAlias")?.Values ?? [])
                {
                    sb.Append("        realm.DefineLegacyWindowAlias(").Append(CsString(i.Name)).Append(", ").Append(CsString(alias)).Append(");\n");
                }
            }
            if (_groupGlobals.TryGetValue(ns, out var globals))
            {
                foreach (string g in globals.Order(StringComparer.Ordinal))
                {
                    sb.Append("        ").Append(g).Append(";\n");
                }
            }
            sb.Append("    }\n}\n");
            AddJs(ns, group + "Bindings", _groupSource.GetValueOrDefault(ns, "dom.idl"), sb.ToString());
        }
    }

    private int Depth(IdlInterface i)
    {
        int d = 0;
        for (var cur = i; cur.Parent is not null && _model.Interfaces.TryGetValue(cur.Parent, out var p) && _typeNamespace.ContainsKey(p.Name); cur = p)
        {
            d++;
        }
        return d;
    }

    private string UnionMethods(int id, string key, IdlType union)
    {
        bool nullable = false;
        var members = FlattenUnion(union, ref nullable);
        string idn = Naming.Invariant(id);
        var sb = new StringBuilder();
        string tests = string.Join(", ", members.Select(TestFor));
        sb.Append("    internal static ").Append(key).Append(" U").Append(idn).Append("(in Arg a, JsValue v)\n    {\n        switch (Overload.Pick(a.Realm, v, ").Append(tests).Append("))\n        {\n");
        for (int i = 0; i < members.Count; i++)
        {
            string mt = _types.Map(members[i]);
            sb.Append("            case ").Append(Naming.Invariant(i)).Append(": return new ").Append(key).Append("((").Append(mt).Append(")").Append(C(members[i], "v", "a")).Append(");\n");
        }
        sb.Append("            default: throw a.Fail(").Append(CsString("one of: " + string.Join(", ", members.Select(m => m.ToString())))).Append(", v);\n        }\n    }\n\n");
        sb.Append("    internal static JsValue O").Append(idn).Append("(WebRealm realm, ").Append(key).Append(" u)\n    {\n");
        for (int i = 0; i < members.Count; i++)
        {
            string num = Naming.Invariant(i + 1);
            sb.Append("        if (u.Is").Append(num).Append(") { return ").Append(OutExpr(members[i], "u.As" + num + "()", "realm")).Append("; }\n");
        }
        sb.Append("        return JsValue.Undefined;\n    }\n\n");
        return sb.ToString();
    }
}
