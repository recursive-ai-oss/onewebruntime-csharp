using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// All definitions of a set of IDL files with partial definitions merged into their primary definition and mixins
/// attached to the interfaces that include them (Web IDL §2.2 "partial", §2.3 "includes"). Immutable once built.
/// </summary>
internal sealed class IdlModel
{
    private static readonly HashSet<string> s_builtins = new(StringComparer.Ordinal)
    {
        "any", "undefined", "boolean", "byte", "octet", "short", "unsigned short", "long", "unsigned long", "long long",
        "unsigned long long", "float", "unrestricted float", "double", "unrestricted double", "bigint", "DOMString", "ByteString",
        "USVString", "object", "symbol", "ArrayBuffer", "SharedArrayBuffer", "DataView", "ArrayBufferView", "Int8Array", "Int16Array",
        "Int32Array", "Uint8Array", "Uint16Array", "Uint32Array", "Uint8ClampedArray", "BigInt64Array", "BigUint64Array",
        "Float16Array", "Float32Array", "Float64Array", "BufferSource", "AllowSharedBufferSource",
        // Defined by prose rather than IDL: CSSOM's string type and HTML's WindowProxy.
        "CSSOMString", "WindowProxy",
    };

    private readonly Dictionary<string, List<string>> _includesByTarget;

    private IdlModel(
        Dictionary<string, IdlInterface> interfaces,
        Dictionary<string, IdlInterface> mixins,
        Dictionary<string, IdlDictionary> dictionaries,
        Dictionary<string, IdlEnum> enums,
        Dictionary<string, IdlTypedef> typedefs,
        Dictionary<string, IdlCallback> callbacks,
        Dictionary<string, IdlNamespace> namespaces,
        List<IdlIncludes> includes,
        Dictionary<string, List<string>> includesByTarget,
        List<string> diagnostics)
    {
        Interfaces = interfaces;
        Mixins = mixins;
        Dictionaries = dictionaries;
        Enums = enums;
        Typedefs = typedefs;
        Callbacks = callbacks;
        Namespaces = namespaces;
        Includes = includes;
        _includesByTarget = includesByTarget;
        Diagnostics = diagnostics;
    }

    /// <summary>Interfaces and callback interfaces, partials merged. Members are the primary definition's followed by each partial's in file order.</summary>
    public IReadOnlyDictionary<string, IdlInterface> Interfaces { get; }

    /// <summary>Leaves an interface out of the model (a <c>!Name</c> line of the tier file): members that refer to it are dropped.</summary>
    public void Exclude(string name) => ((IDictionary<string, IdlInterface>)Interfaces).Remove(name);

    /// <summary>Interface mixins, partials merged.</summary>
    public IReadOnlyDictionary<string, IdlInterface> Mixins { get; }

    /// <summary>Dictionaries, partials merged.</summary>
    public IReadOnlyDictionary<string, IdlDictionary> Dictionaries { get; }

    /// <summary>Enumerations.</summary>
    public IReadOnlyDictionary<string, IdlEnum> Enums { get; }

    /// <summary>Typedefs.</summary>
    public IReadOnlyDictionary<string, IdlTypedef> Typedefs { get; }

    /// <summary>Callback functions.</summary>
    public IReadOnlyDictionary<string, IdlCallback> Callbacks { get; }

    /// <summary>Namespaces, partials merged.</summary>
    public IReadOnlyDictionary<string, IdlNamespace> Namespaces { get; }

    /// <summary>Every <c>includes</c> statement, in file order.</summary>
    public IReadOnlyList<IdlIncludes> Includes { get; }

    /// <summary>Problems found while parsing and merging: syntax errors, duplicate primary definitions, partials without a primary, unknown includes. Empty for a sound snapshot.</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>Reads every <c>*.idl</c> file in <paramref name="directory"/> in ordinal file-name order and builds the model.</summary>
    public static IdlModel LoadDirectory(string directory, IReadOnlyDictionary<string, HashSet<string>>? only = null)
    {
        var files = Directory.GetFiles(directory, "*.idl");
        Array.Sort(files, StringComparer.Ordinal);
        var diagnostics = new List<string>();
        var defs = new List<IdlDefinition>();
        foreach (var path in files)
        {
            string name = Path.GetFileName(path);
            try
            {
                string text = File.ReadAllText(path);
                var parsed = IdlParser.Parse(text, name).ToList();
                if (only is not null && only.TryGetValue(name, out var listed))
                {
                    // The definitions the tier does not name stay in the model under another source, so the tier leaves them out.
                    var rest = IdlParser.Parse(text, name + " (not in tier)").Where(d => !listed.Contains(d.Name));
                    parsed = [.. parsed.Where(d => listed.Contains(d.Name)), .. rest];
                }
                defs.AddRange(parsed);
            }
            catch (IdlParseException e)
            {
                diagnostics.Add(e.Message);
            }
        }
        // An interface written whole in a *-stand-in.idl file stands in for the extracts' definitions of that name, partial ones included.
        var replaced = defs.OfType<IdlInterface>().Where(d => !d.IsPartial && d.Source.EndsWith("-stand-in.idl", StringComparison.Ordinal)).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        defs.RemoveAll(d => d is IdlInterface && !d.Source.EndsWith("-stand-in.idl", StringComparison.Ordinal) && replaced.Contains(d.Name));
        // SVG 2 §4.? "SVG DOM" names the point, rectangle and matrix types of the Geometry Interfaces module SVGPoint, SVGRect and SVGMatrix.
        // The published IDL leaves the three typedefs to the prose, so they are added here; an IDL file that defines them wins.
        if (!defs.OfType<IdlTypedef>().Any(t => t.Name == "SVGRect"))
        {
            defs.AddRange(IdlParser.Parse("typedef DOMPoint SVGPoint; typedef DOMRect SVGRect; typedef DOMMatrix SVGMatrix;", "svg-typedefs"));
        }
        return Build(defs, diagnostics);
    }

    /// <summary>Builds a model from one or more IDL texts, given as (file name, text) pairs. Parse errors become diagnostics.</summary>
    public static IdlModel FromTexts(params (string File, string Text)[] files)
    {
        var diagnostics = new List<string>();
        var defs = new List<IdlDefinition>();
        foreach (var (file, text) in files)
        {
            try
            {
                defs.AddRange(IdlParser.Parse(text, file));
            }
            catch (IdlParseException e)
            {
                diagnostics.Add(e.Message);
            }
        }
        return Build(defs, diagnostics);
    }

    /// <summary>The members of <paramref name="iface"/> followed by the members of every mixin it includes, in include order (Web IDL §2.3 "includes").</summary>
    public IReadOnlyList<IdlMember> EffectiveMembers(IdlInterface iface)
    {
        var result = new List<IdlMember>(iface.Members);
        if (_includesByTarget.TryGetValue(iface.Name, out var mixinNames))
        {
            foreach (var m in mixinNames)
            {
                if (Mixins.TryGetValue(m, out var mixin))
                {
                    result.AddRange(mixin.Members);
                }
            }
        }
        return result;
    }

    /// <summary>The names of the mixins included by <paramref name="interfaceName"/>, in order.</summary>
    public IReadOnlyList<string> MixinsOf(string interfaceName) =>
        _includesByTarget.TryGetValue(interfaceName, out var l) ? l : [];

    /// <summary>Follows typedefs until a non-typedef type, keeping nullability and the first type's extended attributes. Cycles stop after a fixed number of steps.</summary>
    public IdlType ResolveTypedefs(IdlType type)
    {
        for (int guard = 0; guard < 32 && type.Kind == IdlTypeKind.Named && !IsBufferName(type.Name) && Typedefs.TryGetValue(type.Name, out var td); guard++)
        {
            var target = td.Type;
            type = target with
            {
                Nullable = type.Nullable || target.Nullable,
                ExtAttrs = type.ExtAttrs.Count == 0 ? target.ExtAttrs : [.. type.ExtAttrs, .. target.ExtAttrs],
            };
        }
        return type;
    }

    /// <summary>The buffer names that are one C# <c>Memory&lt;byte&gt;</c>. The typedef names (<c>BufferSource</c>, <c>ArrayBufferView</c>) still expand to their list of typed arrays, which is wider than a union and so is an <c>object</c>.</summary>
    public static bool IsBufferName(string name) => name is "ArrayBuffer" or "SharedArrayBuffer" or "DataView";

    /// <summary>Whether <paramref name="name"/> is a built-in type or a name defined in this model.</summary>
    public bool IsKnownType(string name) =>
        s_builtins.Contains(name) || Interfaces.ContainsKey(name) || Dictionaries.ContainsKey(name) || Enums.ContainsKey(name) ||
        Typedefs.ContainsKey(name) || Callbacks.ContainsKey(name);

    /// <summary>The type names referenced by <paramref name="type"/>, recursively through generics and unions.</summary>
    public static IEnumerable<string> ReferencedNames(IdlType type)
    {
        if (type.Kind == IdlTypeKind.Named)
        {
            yield return type.Name;
        }
        foreach (var a in type.Arguments)
        {
            foreach (var n in ReferencedNames(a))
            {
                yield return n;
            }
        }
    }

    private static IdlModel Build(List<IdlDefinition> defs, List<string> diagnostics)
    {
        var interfaces = new Dictionary<string, IdlInterface>(StringComparer.Ordinal);
        var mixins = new Dictionary<string, IdlInterface>(StringComparer.Ordinal);
        var dictionaries = new Dictionary<string, IdlDictionary>(StringComparer.Ordinal);
        var enums = new Dictionary<string, IdlEnum>(StringComparer.Ordinal);
        var typedefs = new Dictionary<string, IdlTypedef>(StringComparer.Ordinal);
        var callbacks = new Dictionary<string, IdlCallback>(StringComparer.Ordinal);
        var namespaces = new Dictionary<string, IdlNamespace>(StringComparer.Ordinal);
        var includes = new List<IdlIncludes>();

        // Primary definitions first, so a partial in an earlier file than its primary still merges (Web IDL §2.2: partial order does not matter).
        foreach (var d in defs)
        {
            switch (d)
            {
                case IdlInterface { IsPartial: false } i:
                    Add(i.IsMixin ? mixins : interfaces, i.Name, i, diagnostics, "interface");
                    break;
                case IdlDictionary { IsPartial: false } di:
                    Add(dictionaries, di.Name, di, diagnostics, "dictionary");
                    break;
                case IdlNamespace { IsPartial: false } n:
                    Add(namespaces, n.Name, n, diagnostics, "namespace");
                    break;
                case IdlEnum e:
                    Add(enums, e.Name, e, diagnostics, "enum");
                    break;
                case IdlTypedef t:
                    Add(typedefs, t.Name, t, diagnostics, "typedef");
                    break;
                case IdlCallback c:
                    Add(callbacks, c.Name, c, diagnostics, "callback");
                    break;
                case IdlIncludes inc:
                    includes.Add(inc);
                    break;
            }
        }

        foreach (var d in defs)
        {
            switch (d)
            {
                case IdlInterface { IsPartial: true } p:
                {
                    var table = p.IsMixin ? mixins : interfaces;
                    if (!table.TryGetValue(p.Name, out var primary))
                    {
                        diagnostics.Add($"{p.Source}: partial {(p.IsMixin ? "interface mixin" : "interface")} {p.Name} has no primary definition");
                        break;
                    }
                    // Web IDL §2.2: [LegacyOverrideBuiltIns] on a partial interface is an attribute of the interface (HTML puts it on its partial
                    // Document), so the named properties of the interface win over its prototype chain.
                    var interfaceAttrs = primary.ExtAttrs.Any(a => a.Name == "LegacyOverrideBuiltIns") ? primary.ExtAttrs : [.. primary.ExtAttrs, .. p.ExtAttrs.Where(a => a.Name == "LegacyOverrideBuiltIns")];
                    table[p.Name] = primary with
                    {
                        ExtAttrs = interfaceAttrs,
                        Members = [.. primary.Members, .. InheritPartialAttrs(p.Members, p.ExtAttrs, m => m.ExtAttrs, (m, e) => m with { ExtAttrs = e })],
                    };
                    break;
                }
                case IdlDictionary { IsPartial: true } p:
                {
                    if (!dictionaries.TryGetValue(p.Name, out var primary))
                    {
                        diagnostics.Add($"{p.Source}: partial dictionary {p.Name} has no primary definition");
                        break;
                    }
                    dictionaries[p.Name] = primary with { Members = [.. primary.Members, .. p.Members] };
                    break;
                }
                case IdlNamespace { IsPartial: true } p:
                {
                    if (!namespaces.TryGetValue(p.Name, out var primary))
                    {
                        diagnostics.Add($"{p.Source}: partial namespace {p.Name} has no primary definition");
                        break;
                    }
                    namespaces[p.Name] = primary with
                    {
                        Members = [.. primary.Members, .. InheritPartialAttrs(p.Members, p.ExtAttrs, m => m.ExtAttrs, (m, e) => m with { ExtAttrs = e })],
                    };
                    break;
                }
            }
        }

        var byTarget = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var inc in includes)
        {
            if (!interfaces.ContainsKey(inc.Target))
            {
                diagnostics.Add($"{inc.Source}: '{inc.Target} includes {inc.Mixin}' names an unknown interface");
                continue;
            }
            if (!mixins.ContainsKey(inc.Mixin))
            {
                diagnostics.Add($"{inc.Source}: '{inc.Target} includes {inc.Mixin}' names an unknown mixin");
                continue;
            }
            if (!byTarget.TryGetValue(inc.Target, out var list))
            {
                byTarget[inc.Target] = list = [];
            }
            if (!list.Contains(inc.Mixin))
            {
                list.Add(inc.Mixin);
            }
        }

        foreach (var i in interfaces.Values)
        {
            if (i.Parent is not null && !interfaces.ContainsKey(i.Parent))
            {
                diagnostics.Add($"{i.Source}: interface {i.Name} inherits from unknown interface {i.Parent}");
            }
        }
        foreach (var di in dictionaries.Values)
        {
            if (di.Parent is not null && !dictionaries.ContainsKey(di.Parent))
            {
                diagnostics.Add($"{di.Source}: dictionary {di.Name} inherits from unknown dictionary {di.Parent}");
            }
        }

        ApplyTypeOverrides(interfaces, dictionaries);
        return new IdlModel(interfaces, mixins, dictionaries, enums, typedefs, callbacks, namespaces, includes, byTarget, diagnostics);
    }

    // Where the published IDL snapshot lags what browsers ship, the one table of type overrides. The pointer and mouse coordinates are
    // `double` in current UI Events, CSSOM View and Pointer Events drafts and in Chrome (an untrusted event keeps its fractions: WPT
    // pointerevents/pointerevent_fractional_coordinates_untrusted.html), while the snapshot still says `long`.
    private static readonly string[] s_doubleCoordinates = ["screenX", "screenY", "clientX", "clientY"];

    private static void ApplyTypeOverrides(Dictionary<string, IdlInterface> interfaces, Dictionary<string, IdlDictionary> dictionaries)
    {
        // Web Animations 2 adds playbackRate to the timing dictionaries; Chrome 156 does not have it (getTiming() has no such member), and Web Animations 1,
        // which ships, does not define it. It is left out of the surface until browsers ship it.
        foreach (string name in new[] { "EffectTiming", "OptionalEffectTiming" })
        {
            if (dictionaries.TryGetValue(name, out var timing))
            {
                dictionaries[name] = timing with { Members = [.. timing.Members.Where(m => m.Name != "playbackRate")] };
            }
        }
        if (interfaces.TryGetValue("MouseEvent", out var mouse))
        {
            interfaces["MouseEvent"] = mouse with
            {
                Members = [.. mouse.Members.Select(m => m is IdlAttribute a && s_doubleCoordinates.Contains(a.Name) ? (IdlMember)(a with { Type = IdlType.Named("double") }) : m)],
            };
        }
        if (dictionaries.TryGetValue("MouseEventInit", out var init))
        {
            dictionaries["MouseEventInit"] = init with
            {
                Members = [.. init.Members.Select(m => s_doubleCoordinates.Contains(m.Name) ? m with { Type = IdlType.Named("double") } : m)],
            };
        }
    }

    // Web IDL §2.2: extended attributes written on a partial definition apply to each of its members; only the ones that
    // describe exposure carry over, because the rest (such as [Global]) are meaningful on the definition alone.
    private static List<TMember> InheritPartialAttrs<TMember>(
        IReadOnlyList<TMember> members,
        IReadOnlyList<IdlExtAttr> partialAttrs,
        Func<TMember, IReadOnlyList<IdlExtAttr>> get,
        Func<TMember, IReadOnlyList<IdlExtAttr>, TMember> set)
    {
        var inherited = partialAttrs.Where(a => a.Name is "Exposed" or "SecureContext").ToList();
        var result = new List<TMember>(members.Count);
        foreach (var m in members)
        {
            var own = get(m);
            var extra = inherited.Where(a => !own.Any(o => o.Name == a.Name)).ToList();
            result.Add(extra.Count == 0 ? m : set(m, [.. own, .. extra]));
        }
        return result;
    }

    private static void Add<T>(Dictionary<string, T> table, string name, T value, List<string> diagnostics, string what)
        where T : IdlDefinition
    {
        if (!table.TryAdd(name, value))
        {
            diagnostics.Add($"{value.Source}: duplicate {what} {name} (first declared in {table[name].Source})");
        }
    }
}
