using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

internal sealed partial class ProxyMapper
{
    private const int MaxMixinDepth = 24;

    /// <summary>What a class gets from a base that is a declared constant whose type is built from mixin applications.</summary>
    private sealed class MixinBase
    {
        /// <summary>The class named by a <c>typeof Class</c> part: the real base class.</summary>
        public Symbol? Class;
        /// <summary>The instance types the constructor parts return; their members become members of the class.</summary>
        public List<Symbol> Instances = new List<Symbol>();
    }

    /// <summary>
    /// A declaration file can write <c>class A extends base</c> where <c>declare const base: Mixin&lt;Mixin&lt;typeof Lit, X&gt;, Y&gt;</c> and
    /// <c>type Mixin&lt;B, I&gt; = (abstract new (...args: any[]) =&gt; I) &amp; B</c>. This reads such a type the way TypeScript does for a base
    /// class expression: the intersection's <c>typeof</c> parts are the static side (the first class among them is the base class) and the
    /// constructor parts' return types are the instance side. Type aliases are expanded with their arguments; anything else (an interface
    /// that describes the static side, a conditional type) is ignored. Returns null when <paramref name="sym"/> is not such a constant.
    /// </summary>
    private MixinBase? ReadMixinBase(Symbol sym)
    {
        VariableDeclaration? v = null;
        Declaration? vd = null;
        foreach (var d in sym.Declarations)
        {
            if (d.Node is ClassDeclaration || d.Node is InterfaceDeclaration) return null;
            if (d.Node is VariableDeclaration x && x.Type != null) { v = x; vd = d; }
        }
        if (v == null || vd == null) return null;
        var result = new MixinBase();
        WalkMixin(v.Type!, vd.Scope, new Dictionary<string, KeyValuePair<TsType, Scope>>(StringComparer.Ordinal), 0, false, result);
        return result.Class != null || result.Instances.Count > 0 ? result : null;
    }

    private void WalkMixin(TsType t, Scope scope, Dictionary<string, KeyValuePair<TsType, Scope>> env, int depth, bool instance, MixinBase into)
    {
        if (depth > MaxMixinDepth) return;
        switch (t)
        {
            case IntersectionType it:
                foreach (var part in it.Types) WalkMixin(part, scope, env, depth + 1, instance, into);
                return;
            case FunctionType ft when ft.IsConstructor:
                if (ft.Return != null) WalkMixin(ft.Return, scope, env, depth + 1, true, into);
                return;
            case TypeQuery q:
            {
                var sym = q.Import != null ? ResolveImportSymbol(q.Import, scope) : ResolveTypeEntity(scope, q.Name);
                if (sym == null) return;
                if (sym.Declarations.Any(d => d.Node is ClassDeclaration)) { into.Class ??= sym; return; }
                var inner = sym.Declarations.FirstOrDefault(d => d.Node is VariableDeclaration vv && vv.Type != null);
                if (inner != null) WalkMixin(((VariableDeclaration)inner.Node).Type!, inner.Scope, new Dictionary<string, KeyValuePair<TsType, Scope>>(StringComparer.Ordinal), depth + 1, false, into);
                return;
            }
            case TypeReference r:
            {
                if (r.Name.Count == 1 && env.TryGetValue(r.Name[0], out var bound)) { WalkMixin(bound.Key, bound.Value, new Dictionary<string, KeyValuePair<TsType, Scope>>(StringComparer.Ordinal), depth + 1, instance, into); return; }
                WalkMixinSymbol(ResolveTypeEntity(scope, r.Name), r.Arguments, scope, depth, instance, into);
                return;
            }
            case ImportType i:
                WalkMixinSymbol(ResolveImportSymbol(i, scope), i.Arguments, scope, depth, instance, into);
                return;
        }
    }

    private void WalkMixinSymbol(Symbol? sym, List<TsType> args, Scope argScope, int depth, bool instance, MixinBase into)
    {
        if (sym == null) return;
        var alias = sym.Declarations.FirstOrDefault(d => d.Node is TypeAliasDeclaration);
        if (alias != null)
        {
            var ta = (TypeAliasDeclaration)alias.Node;
            var local = new Dictionary<string, KeyValuePair<TsType, Scope>>(StringComparer.Ordinal);
            for (int k = 0; k < ta.TypeParameters.Count && k < args.Count; k++) local[ta.TypeParameters[k].Name] = new KeyValuePair<TsType, Scope>(args[k], argScope);
            WalkMixin(ta.Type, alias.Scope, local, depth + 1, instance, into);
            return;
        }
        // An interface or class on the static side describes constructors' extra statics (a marker such as `formAssociated: true`): not members of the instance.
        if (instance && sym.Declarations.Any(d => d.Node is InterfaceDeclaration || d.Node is ClassDeclaration) && !into.Instances.Contains(sym)) into.Instances.Add(sym);
    }

    private Symbol? ResolveImportSymbol(ImportType it, Scope scope)
    {
        var target = _program.ResolveModuleScope(it.Specifier, scope.File);
        if (target == null) return null;
        if (it.Qualifier.Count == 0) return target.ExportEquals != null ? _program.Resolve(target.ExportEquals) : null;
        var sym = _program.Resolve(_program.GetExport(target, it.Qualifier[0]));
        for (int i = 1; i < it.Qualifier.Count && sym != null; i++) sym = _program.Resolve(_program.GetMember(sym, it.Qualifier[i]));
        return sym;
    }
}
