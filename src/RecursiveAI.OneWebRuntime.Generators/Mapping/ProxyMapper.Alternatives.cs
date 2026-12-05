using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

// Types that a library computes from a type parameter: Chart.js's `ChartTypeRegistry[TType]['chartOptions']` and
// `{ [key in ChartType]: { type: key } & ChartTypeRegistry[key]['datasetOptions'] }[TType]`. A C# class cannot choose its members by a type
// argument, so such a type maps to one record that holds the members of every alternative, each optional: what a caller may set for some
// value of the parameter. docs/proxies.md ("Types computed from a type parameter") states the rule.
internal sealed partial class ProxyMapper
{
    /// <summary>
    /// Rule: an alias such as <c>DeepPartial&lt;T&gt;</c> (one type parameter, a conditional type as its body, named for what it does to optionality)
    /// only makes members optional, which every member of a record already is: it maps to its argument.
    /// </summary>
    private TsType UnwrapOptionality(TsType t, TypeCtx ctx)
    {
        for (int i = 0; i < 8 && t is TypeReference r && r.Arguments.Count == 1 && r.Name.Count == 1 && !ctx.Env.ContainsKey(r.Name[0]); i++)
        {
            var sym = ResolveTypeEntity(ctx.Scope, r.Name);
            if (sym == null || sym.Declarations.Count != 1 || sym.Declarations[0].Node is not TypeAliasDeclaration { TypeParameters.Count: 1, Type: ConditionalType } alias
                || !alias.Name.StartsWith("Deep", StringComparison.Ordinal) || !(alias.Name.EndsWith("Partial", StringComparison.Ordinal) || alias.Name.EndsWith("Readonly", StringComparison.Ordinal) || alias.Name.EndsWith("Required", StringComparison.Ordinal)))
                break;
            t = r.Arguments[0];
        }
        return t;
    }

    /// <summary>
    /// The alternatives an indexed access stands for when its index is not one string literal: <c>Registry[K]</c> is the type of every property of
    /// the registry interface, <c>{ [k in K]: V }[X]</c> is <c>V</c>, and a literal index into alternatives picks that member of each. Null when the
    /// access is not of these shapes. A mapped type's key is bound to <c>string</c> in <paramref name="captured"/>.
    /// </summary>
    private List<TsType>? ExpandAlternatives(IndexedAccessType ia, TypeCtx ctx, TypeCtx captured, int depth)
    {
        if (depth > 6) return null;
        string? literal = ia.Index is LiteralType { Kind: "string" } lit ? lit.Value : null;
        var result = new List<TsType>();
        if (ia.Object is IndexedAccessType inner)
        {
            var objects = ExpandAlternatives(inner, ctx, captured, depth + 1);
            if (objects == null) return null;
            foreach (var o in objects)
                foreach (var m in MembersOf(o, ctx))
                    if (m.Type != null && (literal == null || m.Name == literal)) result.Add(m.Type);
            return result.Count > 0 ? result : null;
        }
        if (ia.Object is MappedType mapped && mapped.Value != null && literal == null)
        {
            captured.Env[mapped.ParameterName] = CsT.Of("string");
            ctx.Env[mapped.ParameterName] = CsT.Of("string");
            return [mapped.Value];
        }
        if (ia.Object is TypeReference r && r.Name.Count > 0 && !ctx.Env.ContainsKey(r.Name[0]) && literal == null)
        {
            // Only an interface that is a registry (every member an object type) qualifies: indexing it by a type parameter picks one entry.
            var sym = ResolveTypeEntity(ctx.Scope, r.Name);
            if (sym == null) return null;
            foreach (var m in InterfaceMembers(sym, 0))
                if (m.Type != null) result.Add(m.Type);
            return result.Count > 0 ? result : null;
        }
        return null;
    }

    /// <summary>Like <c>UsesName</c>, but a name that only selects an alternative (the index of an access, the key list of a mapped type) does not count: the record does not depend on it.</summary>
    private static bool UsesNameInValue(TsType? t, string name) => t switch
    {
        IndexedAccessType ia => UsesNameInValue(ia.Object, name),
        MappedType m => UsesNameInValue(m.Value, name),
        IntersectionType i => i.Types.Any(x => UsesNameInValue(x, name)),
        UnionType u => u.Types.Any(x => UsesNameInValue(x, name)),
        _ => UsesName(t, name),
    };

    /// <summary>The name of a record built from alternatives: the owner and member it belongs to, ending in <c>Options</c>, so it never takes the name of the owner itself.</summary>
    private static string OptionsName(TypeCtx ctx) => ctx.Hint.Length == 0 ? "Options" : ctx.Hint.EndsWith("Options", StringComparison.Ordinal) ? ctx.Hint : ctx.Hint + "Options";

    /// <summary>The members of an interface and of the interfaces it extends.</summary>
    private IEnumerable<Member> InterfaceMembers(Symbol sym, int depth)
    {
        if (depth > 8) yield break;
        foreach (var d in sym.Declarations)
        {
            if (d.Node is not InterfaceDeclaration iface) continue;
            foreach (var m in iface.Members) yield return m;
            foreach (var e in iface.Extends)
                if (ResolveTypeEntity(d.Scope, e.Name) is { } baseSym)
                    foreach (var m in InterfaceMembers(baseSym, depth + 1)) yield return m;
        }
    }

    private IEnumerable<Member> MembersOf(TsType t, TypeCtx ctx)
    {
        switch (t)
        {
            case ObjectType o: return o.Members;
            case TypeReference r when !(r.Name.Count == 1 && ctx.Env.ContainsKey(r.Name[0])):
            {
                var sym = ResolveTypeEntity(ctx.Scope, r.Name);
                return sym == null ? [] : sym.Declarations.Any(d => d.Node is InterfaceDeclaration) ? InterfaceMembers(sym, 0) : sym.Declarations.SelectMany(d => d.Node is TypeAliasDeclaration { Type: ObjectType ot } ? ot.Members : []);
            }
            default: return [];
        }
    }

    /// <summary>
    /// Gathers the members of every alternative of <paramref name="t"/> (an indexed access, a conditional type, an alias of one) as sources of one
    /// record, each member optional. False when no alternative could be read.
    /// </summary>
    private bool GatherAlternativeSources(TsType t, TypeCtx ctx, TypeCtx captured, List<MemberSource> into)
    {
        var leaves = new List<List<MemberSource>>();
        if (!CollectBranches(t, ctx, captured, leaves, 0) || leaves.Count == 0) return false;
        // Added last-first so the first alternative's type for a name is the one the record keeps (a later source replaces an earlier one).
        for (int i = leaves.Count - 1; i >= 0; i--)
            foreach (var src in leaves[i])
            {
                var copy = new MemberSource { Ctx = src.Ctx, Doc = src.Doc };
                foreach (var m in src.Members)
                    copy.Members.Add(m.Name != null && !m.Optional && (m.Kind == MemberKind.Property || m.Kind == MemberKind.Method)
                        ? new Member { Kind = m.Kind, Name = m.Name, Computed = m.Computed, Optional = true, ReadOnly = m.ReadOnly, Static = m.Static, TypeParameters = m.TypeParameters, Parameters = m.Parameters, Type = m.Type, Doc = m.Doc, Line = m.Line, IndexParameter = m.IndexParameter }
                        : m);
                into.Add(copy);
            }
        return into.Count > 0;
    }

    /// <summary>An alias of something other than an object type, read as the alternatives its body stands for, with its parameters bound.</summary>
    private bool CollectAliasBranches(TypeAliasDeclaration alias, Declaration decl, List<TsType> args, TypeCtx ctx, TypeCtx captured, List<List<MemberSource>> leaves, int depth)
    {
        if (alias.Type is ObjectType) return false;
        var local = captured.Clone();
        local.Scope = decl.Scope;
        for (int i = 0; i < alias.TypeParameters.Count; i++)
        {
            var tp = alias.TypeParameters[i];
            TsType? arg = i < args.Count ? args[i] : tp.Default;
            // An argument that only selects an alternative (an index, a key list) is not needed to read the members.
            local.Env[tp.Name] = arg == null || arg is IndexedAccessType || arg is TypeOperator || arg is LiteralType ? CsT.Of("string") : MapType(arg, i < args.Count ? ctx : local);
        }
        var inner = ctx.Clone();
        inner.Scope = decl.Scope;
        foreach (var kv in local.Env) inner.Env[kv.Key] = kv.Value;
        return CollectBranches(alias.Type, inner, local, leaves, depth + 1);
    }

    /// <summary>
    /// Maps an indexed access that stands for alternatives to one generated record that holds the members of all of them. Null when it does not.
    /// </summary>
    private CsT? MapAlternativesRecord(IndexedAccessType ia, TypeCtx ctx)
    {
        var probe = ctx.Clone();
        if (ExpandAlternatives(ia, probe, probe.Clone(), 0) == null) return null;
        var used = new List<string>();
        foreach (var name in ctx.Env.Keys.OrderBy(n => n, StringComparer.Ordinal))
            if (UsesNameInValue(ia, name)) used.Add(name);
        if (!_declByKey.TryGetValue(ia, out var decl))
        {
            if (_result.Types.Count >= _options.MaxTypes) return Fb("type limit reached");
            var captured = ctx.Clone();
            foreach (string n in used) captured.Env[n] = CsT.Of(n);
            var sources = new List<MemberSource>();
            if (!GatherAlternativeSources(ia, ctx, captured, sources)) return null;
            decl = new CsDecl { Kind = CsKind.Record, Name = AllocateTypeName(OptionsName(ctx)), Doc = "The members of every alternative of a type that depends on a type parameter." };
            foreach (string n in used) decl.TypeParams.Add(n);
            _declByKey[ia] = decl;
            _result.Types.Add(decl);
            captured.Hint = decl.Name;
            captured.ThisType = decl.Name + (decl.TypeParams.Count > 0 ? "<" + string.Join(", ", decl.TypeParams) + ">" : "");
            var d2 = decl;
            _queue.Enqueue(() => BuildMembers(d2, sources, false, false));
        }
        string text = decl.Name + (used.Count > 0 ? "<" + string.Join(", ", used.Select(n => ctx.Env[n].Text)) + ">" : "");
        return new CsT { Text = text, Fallback = false };
    }
}
