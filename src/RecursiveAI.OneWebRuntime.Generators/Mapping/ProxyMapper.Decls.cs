using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

/// <summary>A list of members to map together with the context their types resolve in.</summary>
internal sealed class MemberSource
{
    public List<Member> Members = new List<Member>();
    public TypeCtx Ctx = null!;
    public string? Doc;
}

internal sealed partial class ProxyMapper
{
    private static readonly HashSet<string> s_lifecycle = new HashSet<string>(StringComparer.Ordinal)
    {
        "render", "update", "updated", "firstUpdated", "willUpdate", "shouldUpdate", "performUpdate", "scheduleUpdate", "createRenderRoot",
        "getUpdateComplete", "enableUpdating", "constructor", "initialize", "requestUpdateInternal",
    };

    // ---- Built-in and platform generics ----

    private bool TryBuiltin(string name, List<TsType> args, TypeCtx ctx, bool top, out CsT result)
    {
        CsT Arg(int i) => i < args.Count ? MapType(args[i], ctx) : Fb("missing type argument for " + name);
        switch (name)
        {
            case "Array": case "ReadonlyArray": case "ArrayLike": case "NodeListOf": case "HTMLCollectionOf": case "Iterable": case "IterableIterator": case "Iterator": case "Generator": case "IteratorObject":
            {
                var e = Arg(0);
                string coll = name == "Iterable" || name == "IterableIterator" || name == "Iterator" || name == "Generator" || name == "IteratorObject" ? "IEnumerable" : "IReadOnlyList";
                result = new CsT { Text = "global::System.Collections.Generic." + coll + "<" + e.Text + ">", Fallback = e.Fallback };
                return true;
            }
            case "AsyncIterable": case "AsyncIterableIterator": case "AsyncIterator": case "AsyncGenerator":
            {
                var e = Arg(0);
                result = new CsT { Text = "global::System.Collections.Generic.IAsyncEnumerable<" + e.Text + ">", Fallback = e.Fallback };
                return true;
            }
            case "Set": case "ReadonlySet":
            {
                var e = Arg(0);
                result = new CsT { Text = "global::System.Collections.Generic.IReadOnlySet<" + e.Text + ">", Fallback = e.Fallback };
                return true;
            }
            case "Map": case "ReadonlyMap":
            {
                var k = Arg(0);
                var v = Arg(1);
                result = new CsT { Text = "global::System.Collections.Generic.IReadOnlyDictionary<" + k.Text + ", " + v.Text + ">", Fallback = k.Fallback || v.Fallback };
                return true;
            }
            case "Record":
            {
                var k = Arg(0);
                var v = Arg(1);
                string key = k.Text == "double" ? "double" : "string";
                result = new CsT { Text = "global::System.Collections.Generic.IReadOnlyDictionary<" + key + ", " + v.Text + ">", Fallback = v.Fallback };
                return true;
            }
            case "Promise": case "PromiseLike":
            {
                if (args.Count == 0 || args[0] is KeywordType kv && (kv.Name == "void" || kv.Name == "undefined"))
                {
                    result = CsT.Of("global::System.Threading.Tasks.Task");
                    return true;
                }
                var e = Arg(0);
                result = new CsT { Text = "global::System.Threading.Tasks.Task<" + (e.IsVoid ? JsValueText : e.Text) + ">", Fallback = e.Fallback };
                return true;
            }
            case "Awaited":
            {
                var e = Arg(0);
                string t = e.Text;
                const string task = "global::System.Threading.Tasks.Task<";
                if (t.StartsWith(task, StringComparison.Ordinal) && t.EndsWith(">", StringComparison.Ordinal)) t = t.Substring(task.Length, t.Length - task.Length - 1);
                result = new CsT { Text = t, Fallback = e.Fallback };
                return true;
            }
            case "ReturnType":
            {
                // Rule: the return type of a function type or of `typeof fn`; anything else is decided by the type argument at the use.
                if (args.Count == 1 && args[0] is FunctionType ft && ft.Return != null) { result = MapReturn(ft.Return, ctx); return true; }
                if (args.Count == 1 && args[0] is TypeQuery tq && ResolveTypeEntity(ctx.Scope, tq.Name) is { } fs)
                    foreach (var d in fs.Declarations)
                        if (d.Node is FunctionDeclaration fd && fd.Return != null) { result = MapReturn(fd.Return, ctx.With(d.Scope)); return true; }
                result = Fb("'ReturnType'"); return true;
            }
            case "Extract":
            {
                // Rule: Extract<T, U> keeps the members of T that are assignable to U, so U is the better bound when it is concrete.
                int saved = _fallbackCount;
                var u = args.Count > 1 ? MapType(args[1], ctx) : Fb("missing type argument for Extract");
                if (u.Fallback) _fallbackCount = saved; // a bound that did not map is not a fallback of the use; the first argument is tried instead
                result = u.Fallback ? Arg(0) : u;
                return true;
            }
            case "TemplateStringsArray": result = CsT.Of("global::System.Collections.Generic.IReadOnlyList<string>"); return true;
            case "Partial": case "Required": case "Readonly": case "Pick": case "Omit": case "ThisType": case "Exclude":
            {
                // Rule: shape-preserving utility types map to their first argument. Pick and Omit keep the full shape, a
                // superset of what the TypeScript type allows.
                result = Arg(0);
                return true;
            }
            case "NonNullable":
            {
                var e = Arg(0);
                result = e.Nullable ? new CsT { Text = e.Text.Substring(0, e.Text.Length - 1), Fallback = e.Fallback, StringEnum = e.StringEnum } : e;
                return true;
            }
            case "Date": result = CsT.Of("global::System.DateTimeOffset"); return true;
            case "Error": case "TypeError": case "RangeError": result = CsT.Of("global::System.Exception"); return true;
            case "String": result = CsT.Of("string"); return true;
            case "Number": result = CsT.Of("double"); return true;
            case "Boolean": result = CsT.Of("bool"); return true;
            case "BigInt": result = CsT.Of("global::System.Numerics.BigInteger"); return true;
            case "PropertyKey": result = CsT.Of("string"); return true;
            case "ArrayBuffer": case "SharedArrayBuffer": case "ArrayBufferLike": case "ArrayBufferView": case "BufferSource": case "DataView": case "Uint8Array": case "Uint8ClampedArray":
                result = CsT.Of("global::System.Memory<byte>"); return true;
            case "Int8Array": result = CsT.Of("global::System.Memory<sbyte>"); return true;
            case "Int16Array": result = CsT.Of("global::System.Memory<short>"); return true;
            case "Uint16Array": result = CsT.Of("global::System.Memory<ushort>"); return true;
            case "Int32Array": result = CsT.Of("global::System.Memory<int>"); return true;
            case "Uint32Array": result = CsT.Of("global::System.Memory<uint>"); return true;
            case "Float32Array": result = CsT.Of("global::System.Memory<float>"); return true;
            case "Float64Array": result = CsT.Of("global::System.Memory<double>"); return true;
            case "BigInt64Array": result = CsT.Of("global::System.Memory<long>"); return true;
            case "BigUint64Array": result = CsT.Of("global::System.Memory<ulong>"); return true;
            case "Function": case "Object": case "Symbol": case "RegExp": case "WeakMap": case "WeakSet": case "WeakRef": case "Parameters": case "InstanceType": case "ConstructorParameters":
                result = Fb("'" + name + "'"); return true;
            default: result = null!; return false;
        }
    }

    // ---- Declarations referenced by name ----

    private static List<TypeParameter> TypeParametersOf(Symbol sym)
    {
        List<TypeParameter> best = new List<TypeParameter>();
        foreach (var d in sym.Declarations)
        {
            List<TypeParameter>? tps = d.Node is ClassDeclaration c ? c.TypeParameters : d.Node is InterfaceDeclaration i ? i.TypeParameters : d.Node is TypeAliasDeclaration a ? a.TypeParameters : null;
            if (tps != null && tps.Count > best.Count) best = tps;
        }
        return best;
    }

    private static string GenericName(string name) => Names.IsKeyword(name) ? name + "_" : name;

    /// <summary>A type parameter's C# name; one that would collide with a member of the same type gets an Arg suffix (CS0102).</summary>
    private static string GenericNameFor(Symbol sym, string name)
    {
        string g = GenericName(name);
        foreach (var d in sym.Declarations)
        {
            IEnumerable<Member>? members = d.Node is ClassDeclaration c ? c.Members : d.Node is InterfaceDeclaration i ? i.Members : d.Node is TypeAliasDeclaration a && a.Type is ObjectType o ? o.Members : null;
            if (members == null) continue;
            foreach (var m in members) if (m.Name != null && Names.Pascal(m.Name) == g || m.Name == g) return g + "Arg";
        }
        return g;
    }

    // Rule: a type parameter whose default is `never` (d3's `ScaleLinear<Range, Output, Unknown = never>`) is not a C# type parameter. Where it
    // is used it stands for "nothing, or absent": in a union with other types it becomes nullability, which is what such a parameter means
    // (a scale returns undefined for what it does not know). An explicit argument for it is ignored.
    private static bool IsErased(TypeParameter tp) => tp.Default is KeywordType { Name: "never" };

    private static CsT ErasedParameter() => new CsT { Text = JsValueText, IsNullish = true };

    private CsT DeclRef(Symbol sym, List<TsType> args, TypeCtx ctx)
    {
        var tps = TypeParametersOf(sym);
        var texts = new List<CsT>();
        bool fb = false;
        for (int i = 0; i < tps.Count; i++)
        {
            CsT t;
            if (i < args.Count) t = MapType(args[i], ctx);
            else if (tps[i].Default != null)
            {
                var dctx = new TypeCtx { Scope = sym.Declarations.Count > 0 ? sym.Declarations[0].Scope : ctx.Scope, Depth = ctx.Depth, Hint = ctx.Hint };
                for (int j = 0; j < i; j++) dctx.Env[tps[j].Name] = texts[j];
                t = MapType(tps[i].Default, dctx);
            }
            else t = Fb("missing type argument for '" + sym.Name + "'");
            texts.Add(t);
            fb |= t.Fallback && !IsErased(tps[i]);
        }
        if (!_declByKey.TryGetValue(sym, out var decl))
        {
            if (_result.Types.Count >= _options.MaxTypes) return Fb("type limit reached");
            decl = new CsDecl { Name = AllocateTypeName(sym.Name, sym) };
            foreach (var tp in tps) if (!IsErased(tp)) decl.TypeParams.Add(GenericNameFor(sym, tp.Name));
            _declByKey[sym] = decl;
            _result.Types.Add(decl);
            var d2 = decl;
            _queue.Enqueue(() => BuildSymbolDecl(d2, sym));
        }
        var shown = new List<CsT>();
        for (int i = 0; i < texts.Count; i++) if (!IsErased(tps[i])) shown.Add(texts[i]);
        string text = decl.Name + (shown.Count > 0 ? "<" + Join(shown) + ">" : "");
        return new CsT { Text = text, Fallback = fb };
    }

    // ---- Classification ----

    private readonly Dictionary<Symbol, CsKind> _kindCache = new Dictionary<Symbol, CsKind>();

    private CsKind ClassifyKind(Symbol sym, int depth = 0)
    {
        if (_kindCache.TryGetValue(sym, out var cached)) return cached;
        CsKind kind;
        if (_elementSymbols.Contains(sym) || IsElementClass(sym, 0)) kind = CsKind.Element;
        else if (sym.Declarations.Any(d => d.Node is ClassDeclaration)) kind = CsKind.Proxy;
        else kind = IsDataOnly(sym, depth) ? CsKind.Record : CsKind.Proxy;
        _kindCache[sym] = kind;
        return kind;
    }

    private bool IsDataOnly(Symbol sym, int depth)
    {
        if (depth > 16) return false;
        foreach (var d in sym.Declarations)
        {
            IEnumerable<Member>? members = null;
            List<TypeReference>? extends = null;
            if (d.Node is InterfaceDeclaration i) { members = i.Members; extends = i.Extends; }
            else if (d.Node is TypeAliasDeclaration a && a.Type is ObjectType o) members = o.Members;
            if (members == null) return false;
            foreach (var m in members)
                if (m.Kind != MemberKind.Property && m.Kind != MemberKind.Index) return false;
            if (extends != null)
            {
                foreach (var e in extends)
                {
                    var b = ResolveTypeEntity(d.Scope, e.Name);
                    if (b == null) return false; // extends a platform type, e.g. Event
                    if (!IsDataOnly(b, depth + 1)) return false;
                }
            }
        }
        return sym.Declarations.Count > 0;
    }

    private bool IsElementClass(Symbol sym, int depth)
    {
        if (depth > 24) return false;
        foreach (var d in sym.Declarations)
        {
            if (!(d.Node is ClassDeclaration c) || c.Extends == null) continue;
            var b = ResolveTypeEntity(d.Scope, c.Extends.Name);
            if (b != null)
            {
                if (IsElementClass(b, depth + 1)) return true;
                if (ReadMixinBase(b) is { Class: { } mixinClass } && IsElementClass(mixinClass, depth + 1)) return true;
                continue;
            }
            string n = c.Extends.Name[c.Extends.Name.Count - 1];
            if (n == "HTMLElement" || n == "Element" || (n.StartsWith("HTML", StringComparison.Ordinal) && n.EndsWith("Element", StringComparison.Ordinal))) return true;
        }
        return false;
    }

    // ---- Building a type from its declarations ----

    private void BuildSymbolDecl(CsDecl decl, Symbol sym)
    {
        var kind = ClassifyKind(sym);
        decl.Kind = kind;
        ClassDeclaration? cls = null;
        TypeAliasDeclaration? alias = null;
        var sources = new List<MemberSource>();
        var tps = TypeParametersOf(sym);
        var env = new Dictionary<string, CsT>(StringComparer.Ordinal);
        foreach (var tp in tps) env[tp.Name] = IsErased(tp) ? ErasedParameter() : CsT.Of(GenericNameFor(sym, tp.Name));
        string thisText = decl.Name + (decl.TypeParams.Count > 0 ? "<" + string.Join(", ", decl.TypeParams) + ">" : "");
        Declaration? firstDecl = sym.Declarations.Count > 0 ? sym.Declarations[0] : null;
        var interfaceBases = new List<KeyValuePair<TypeReference, Declaration>>();
        foreach (var d in sym.Declarations)
        {
            var ctx = new TypeCtx { Scope = d.Scope, Hint = decl.Name, ThisType = thisText };
            // Each declaration names its own type parameters; bind them positionally to the type's parameter names.
            List<TypeParameter>? own = d.Node is ClassDeclaration cc ? cc.TypeParameters : d.Node is InterfaceDeclaration ii ? ii.TypeParameters : d.Node is TypeAliasDeclaration aa ? aa.TypeParameters : null;
            if (own != null)
            {
                int next = 0;
                for (int i = 0; i < own.Count; i++)
                {
                    if (IsErased(own[i])) ctx.Env[own[i].Name] = ErasedParameter();
                    else if (next < decl.TypeParams.Count) ctx.Env[own[i].Name] = CsT.Of(decl.TypeParams[next++]);
                }
            }
            switch (d.Node)
            {
                case ClassDeclaration c:
                    cls ??= c;
                    sources.Add(new MemberSource { Members = c.Members, Ctx = ctx, Doc = c.Doc });
                    break;
                case InterfaceDeclaration iface:
                    sources.Add(new MemberSource { Members = iface.Members, Ctx = ctx, Doc = iface.Doc });
                    foreach (var e in iface.Extends) interfaceBases.Add(new KeyValuePair<TypeReference, Declaration>(e, d));
                    break;
                case TypeAliasDeclaration ta when ta.Type is ObjectType ot:
                    alias = ta;
                    sources.Add(new MemberSource { Members = ot.Members, Ctx = ctx, Doc = ta.Doc });
                    break;
            }
        }
        decl.Doc = Names.DocSummary(sources.Select(s => s.Doc).FirstOrDefault(x => x != null));
        decl.Abstract = cls != null && cls.Abstract;
        if (_exportPaths.TryGetValue(sym, out var path) || TryFindPackageExport(sym, out path)) { decl.JsModule = path.Key; decl.JsExport = path.Value; }

        // Heritage.
        if (cls?.Extends != null)
        {
            var d0 = sym.Declarations.First(x => x.Node == cls);
            var ctx0 = new TypeCtx { Scope = d0.Scope, Hint = decl.Name, ThisType = thisText };
            foreach (var kv in sources[0].Ctx.Env) ctx0.Env[kv.Key] = kv.Value;
            var b = ResolveTypeEntity(d0.Scope, cls.Extends.Name);
            if (b != null && b.Declarations.Any(x => x.Node is ClassDeclaration || x.Node is InterfaceDeclaration))
            {
                var baseRef = DeclRef(b, cls.Extends.Arguments, ctx0);
                decl.BaseType = baseRef.Text;
                _declByKey.TryGetValue(b, out var bd);
                decl.Base = bd;
            }
            else if (b != null && ReadMixinBase(b) is { } mixin)
            {
                // The base is a constant typed as mixin applications: its `typeof` class is the base class and the instance types it adds are members here.
                if (mixin.Class != null)
                {
                    decl.BaseType = DeclRef(mixin.Class, new List<TsType>(), ctx0).Text;
                    _declByKey.TryGetValue(mixin.Class, out var mbd);
                    decl.Base = mbd;
                }
                foreach (var inst in mixin.Instances) GatherSources(inst, new List<TsType>(), ctx0, sources, 0);
            }
            else if (kind == CsKind.Element)
            {
                string n = cls.Extends.Name[cls.Extends.Name.Count - 1];
                decl.BaseType = DomNames.Types.TryGetValue(n, out string? grp) ? "global::RecursiveAI.OneWebRuntime." + grp + "." + n : null;
            }
        }
        foreach (var kv in interfaceBases)
        {
            var bsym = ResolveTypeEntity(kv.Value.Scope, kv.Key.Name);
            if (bsym == null) { Skipped("base '" + kv.Key.Joined + "' of " + decl.Name, "it is a platform type this generator does not flatten"); continue; }
            var ctxb = new TypeCtx { Scope = kv.Value.Scope, Hint = decl.Name, ThisType = thisText };
            foreach (var e in sources[0].Ctx.Env) ctxb.Env[e.Key] = e.Value;
            if (decl.BaseType == null && bsym.Declarations.Any(x => x.Node is InterfaceDeclaration || x.Node is ClassDeclaration) && ClassifyKind(bsym) == kind && !(bsym.Declarations.Any(x => x.Node is TypeAliasDeclaration)))
            {
                var baseRef = DeclRef(bsym, kv.Key.Arguments, ctxb);
                decl.BaseType = baseRef.Text;
                _declByKey.TryGetValue(bsym, out var bd);
                decl.Base = bd;
            }
            else GatherSources(bsym, kv.Key.Arguments, ctxb, sources, 0);
        }

        bool isElement = kind == CsKind.Element;
        bool constructible = !decl.Abstract && decl.JsModule != null && kind == CsKind.Proxy;
        if (kind == CsKind.Proxy && firstDecl != null) AddCompanionConstructs(decl, sym, sources);
        BuildMembers(decl, sources, isElement, constructible);
        if (kind == CsKind.Element) _result.Stats.Elements++;
        if (decl.Kind == CsKind.Element && decl.Tag == null) decl.Abstract = true;
    }

    private void GatherSources(Symbol sym, List<TsType> args, TypeCtx ctx, List<MemberSource> into, int depth)
    {
        if (depth > 12) return;
        var tps = TypeParametersOf(sym);
        foreach (var d in sym.Declarations)
        {
            var local = new TypeCtx { Scope = d.Scope, Hint = ctx.Hint, ThisType = ctx.ThisType, Depth = ctx.Depth };
            for (int i = 0; i < tps.Count; i++)
                local.Env[tps[i].Name] = i < args.Count ? MapType(args[i], ctx) : (tps[i].Default != null ? MapType(tps[i].Default, local) : Fb("missing type argument for '" + sym.Name + "'"));
            switch (d.Node)
            {
                case InterfaceDeclaration iface:
                    into.Add(new MemberSource { Members = iface.Members, Ctx = local });
                    foreach (var e in iface.Extends)
                    {
                        var b = ResolveTypeEntity(d.Scope, e.Name);
                        if (b != null) GatherSources(b, e.Arguments, local, into, depth + 1);
                    }
                    break;
                case ClassDeclaration c:
                    into.Add(new MemberSource { Members = c.Members, Ctx = local });
                    break;
                case TypeAliasDeclaration ta when ta.Type is ObjectType ot:
                    into.Add(new MemberSource { Members = ot.Members, Ctx = local });
                    break;
                case TypeAliasDeclaration { Type: MappedType { Constraint: TypeOperator { Operator: "keyof", Type: TypeReference keyed }, NameType: null, Value: not null } mapped } alias when keyed.Name.Count == 1 && alias.TypeParameters.Any(p => p.Name == keyed.Name[0]):
                    GatherMappedSources(alias, mapped, keyed.Name[0], d, args, ctx, local, into, depth);
                    break;
            }
        }
    }

    /// <summary>
    /// Rule: an interface that extends <c>{ [P in keyof T]: V }</c> (Chart.js's <c>ScriptableAndArrayOptions&lt;Options, Context&gt;</c>) has the members of
    /// <c>T</c>, each typed as <c>V</c> with <c>T[P]</c> replaced by the member's own type.
    /// </summary>
    private void GatherMappedSources(TypeAliasDeclaration alias, MappedType mapped, string subject, Declaration decl, List<TsType> args, TypeCtx callerCtx, TypeCtx local, List<MemberSource> into, int depth)
    {
        int index = alias.TypeParameters.FindIndex(p => p.Name == subject);
        if (index < 0 || index >= args.Count || depth > 12) return;
        // The arguments name the options type the way a use does: through Omit, Pick or Partial (shape-preserving) to an interface.
        TsType subjectType = args[index];
        for (int i = 0; i < 6 && subjectType is TypeReference wrapper && wrapper.Arguments.Count > 0 && ResolveTypeEntity(callerCtx.Scope, wrapper.Name) == null; i++) subjectType = wrapper.Arguments[0];
        if (subjectType is not TypeReference target) return;
        var sym = ResolveTypeEntity(callerCtx.Scope, target.Name);
        if (sym == null) return;
        var inner = new List<MemberSource>();
        GatherSources(sym, target.Arguments, callerCtx, inner, depth + 1);
        var env = new TypeCtx { Scope = decl.Scope, Hint = local.Hint, ThisType = local.ThisType, Depth = local.Depth };
        for (int i = 0; i < alias.TypeParameters.Count; i++)
            if (i != index) env.Env[alias.TypeParameters[i].Name] = i < args.Count ? MapType(args[i], callerCtx) : (alias.TypeParameters[i].Default != null ? MapType(alias.TypeParameters[i].Default, env) : Fb("missing type argument for '" + alias.Name + "'"));
        var members = new List<Member>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in inner)
            foreach (var m in source.Members)
                if (m.Name != null && m.Kind == MemberKind.Property && m.Type != null && !m.Static && seen.Add(m.Name))
                    members.Add(new Member { Kind = MemberKind.Property, Name = m.Name, Optional = m.Optional, ReadOnly = m.ReadOnly, Type = SubstituteIndexed(mapped.Value!, subject, mapped.ParameterName, m.Type), Doc = m.Doc, Line = m.Line });
        if (members.Count > 0) into.Add(new MemberSource { Members = members, Ctx = env });
    }

    /// <summary>Replaces <c>subject[key]</c> in a type with <paramref name="replacement"/>.</summary>
    private static TsType SubstituteIndexed(TsType t, string subject, string key, TsType replacement)
    {
        switch (t)
        {
            case IndexedAccessType { Object: TypeReference o, Index: TypeReference i } when o.Name.Count == 1 && o.Name[0] == subject && i.Name.Count == 1 && i.Name[0] == key:
                return replacement;
            case TypeReference r when r.Arguments.Count > 0:
                return new TypeReference { Name = r.Name, Arguments = r.Arguments.Select(a => SubstituteIndexed(a, subject, key, replacement)).ToList() };
            case UnionType u:
                return new UnionType { Types = u.Types.Select(x => SubstituteIndexed(x, subject, key, replacement)).ToList() };
            case IntersectionType x:
                return new IntersectionType { Types = x.Types.Select(y => SubstituteIndexed(y, subject, key, replacement)).ToList() };
            case ArrayType a:
                return new ArrayType { Element = SubstituteIndexed(a.Element, subject, key, replacement) };
            case TypeOperator op:
                return new TypeOperator { Operator = op.Operator, Type = SubstituteIndexed(op.Type, subject, key, replacement) };
            default:
                return t;
        }
    }

    /// <summary>The companion pattern <c>interface Foo {}</c> plus <c>declare var Foo: FooConstructor</c> gives the interface its constructors.</summary>
    private void AddCompanionConstructs(CsDecl decl, Symbol sym, List<MemberSource> sources)
    {
        foreach (var d in sym.Declarations)
        {
            if (!(d.Node is VariableDeclaration v) || v.Type == null) continue;
            var ctx = new TypeCtx { Scope = d.Scope, Hint = decl.Name, ThisType = decl.Name };
            IEnumerable<Member>? members = null;
            if (v.Type is ObjectType o) members = o.Members;
            else if (v.Type is TypeReference r)
            {
                var s = ResolveTypeEntity(d.Scope, r.Name);
                var id = s?.Declarations.FirstOrDefault(x => x.Node is InterfaceDeclaration);
                if (id != null) { members = ((InterfaceDeclaration)id.Node).Members; ctx.Scope = id.Scope; }
            }
            if (members != null) sources.Add(new MemberSource { Members = members.Where(m => m.Kind == MemberKind.ConstructSignature || m.Static || m.Kind == MemberKind.Property || m.Kind == MemberKind.Method).Select(m => ToStatic(m)).ToList(), Ctx = ctx });
        }
    }

    private static Member ToStatic(Member m)
    {
        if (m.Kind == MemberKind.ConstructSignature) return new Member { Kind = MemberKind.Constructor, TypeParameters = m.TypeParameters, Parameters = m.Parameters, Doc = m.Doc, Line = m.Line };
        return new Member { Kind = m.Kind, Name = m.Name, Computed = m.Computed, Optional = m.Optional, ReadOnly = m.ReadOnly, Static = true, TypeParameters = m.TypeParameters, Parameters = m.Parameters, Type = m.Type, Doc = m.Doc, Line = m.Line, IndexParameter = m.IndexParameter };
    }

    // ---- Members ----

    private void BuildMembers(CsDecl decl, List<MemberSource> sources, bool isElement, bool constructible)
    {
        // Accessor pairs first: a getter and a setter of one name are one property.
        var getters = new Dictionary<string, Member>(StringComparer.Ordinal);
        var setters = new Dictionary<string, Member>(StringComparer.Ordinal);
        foreach (var s in sources)
            foreach (var m in s.Members)
            {
                if (m.Name == null) continue;
                string key = (m.Static ? "s:" : "i:") + m.Name;
                if (m.Kind == MemberKind.Getter) getters[key] = m;
                else if (m.Kind == MemberKind.Setter) setters[key] = m;
            }
        var seenAccessors = new HashSet<string>(StringComparer.Ordinal);
        bool sawCtor = false;
        foreach (var s in sources)
        {
            foreach (var m in s.Members)
            {
                if (m.Accessibility == "private" || m.Accessibility == "protected") continue;
                if (m.Name != null && (m.Name.StartsWith("#", StringComparison.Ordinal) || (isElement && m.Name.StartsWith("_", StringComparison.Ordinal)))) continue;
                if (isElement && (m.Static || m.Kind == MemberKind.Constructor)) continue;
                if (isElement && m.Name != null && (s_lifecycle.Contains(m.Name) || m.Name.EndsWith("Callback", StringComparison.Ordinal))) continue;
                if (m.Computed) { Skipped("member " + m.Name + " of " + decl.Name, "computed or symbol-keyed names have no C# member"); continue; }
                var ctx = s.Ctx;
                string what = "member '" + m.Name + "' of " + decl.Name;
                switch (m.Kind)
                {
                    case MemberKind.Property:
                    case MemberKind.Getter:
                    case MemberKind.Setter:
                    {
                        string key = (m.Static ? "s:" : "i:") + m.Name;
                        if (m.Kind != MemberKind.Property)
                        {
                            if (!seenAccessors.Add(key)) break;
                            getters.TryGetValue(key, out var g);
                            setters.TryGetValue(key, out var st);
                            TsType? type = g?.Type ?? st?.Parameters.FirstOrDefault()?.Type;
                            ctx = (g != null ? s.Ctx : s.Ctx);
                            AddProperty(decl, m.Name!, type, false, g == null ? false : st == null, m.Static, g?.Doc ?? st?.Doc, ctx, what, false);
                        }
                        else AddProperty(decl, m.Name!, m.Type, m.Optional, m.ReadOnly, m.Static, m.Doc, ctx, what, m.Optional);
                        break;
                    }
                    case MemberKind.Method when decl.Kind == CsKind.Record && !m.Static && m.TypeParameters.Count == 0:
                    {
                        // Rule: a method of a record (an options object that script reads and calls: Chart.js's onClick) is a callback the caller
                        // supplies, so it is a delegate property; a record has no script object whose method C# could call.
                        var fn = new FunctionType { Parameters = m.Parameters, Return = m.Type };
                        AddProperty(decl, m.Name!, fn, true, false, false, m.Doc, ctx, what, true);
                        break;
                    }
                    case MemberKind.Method:
                    {
                        var cm = BuildMethod(decl, m.Name!, m.TypeParameters, m.Parameters, m.Type, ctx, m.Doc, m);
                        if (cm == null) break;
                        cm.Static = m.Static;
                        AddMember(decl, cm, what);
                        break;
                    }
                    case MemberKind.Constructor:
                    {
                        if (!constructible) break;
                        sawCtor = true;
                        var cm = BuildMethod(decl, "", m.TypeParameters, m.Parameters, null, ctx, m.Doc, m);
                        if (cm == null) break;
                        cm.Kind = CsMemberKind.Constructor;
                        cm.Name = decl.Name;
                        AddMember(decl, cm, "constructor of " + decl.Name);
                        break;
                    }
                    case MemberKind.Index:
                    {
                        if (m.Type == null || m.IndexParameter == null) break;
                        int before = _fallbackCount;
                        var key = MapType(m.IndexParameter.Type, ctx);
                        var value = MapType(m.Type, ctx, true);
                        string keyType = key.Text == "double" ? "double" : "string";
                        AddMember(decl, new CsMember { Kind = CsMemberKind.Indexer, Name = "this", JsName = "", Type = MakeNullable(value), ReadOnly = m.ReadOnly, Params = { new CsParam { Name = "key", Type = CsT.Of(keyType) } }, Fallback = _fallbackCount != before }, "index signature of " + decl.Name);
                        break;
                    }
                    case MemberKind.CallSignature:
                    {
                        if (isElement) break;
                        var cm = BuildMethod(decl, "Invoke", m.TypeParameters, m.Parameters, m.Type, ctx, m.Doc, m);
                        if (cm == null) break;
                        cm.JsName = "";
                        AddMember(decl, cm, "call signature of " + decl.Name);
                        break;
                    }
                    case MemberKind.ConstructSignature:
                        Skipped("construct signature of " + decl.Name, "an interface's construct signature has no C# constructor");
                        break;
                }
            }
        }
        if (constructible && !sawCtor && decl.Kind == CsKind.Proxy && decl.JsModule != null && !decl.Members.Any(x => x.Kind == CsMemberKind.Constructor))
        {
            // A class with no declared constructor can still be constructed without arguments.
            AddMember(decl, new CsMember { Kind = CsMemberKind.Constructor, Name = decl.Name, Type = new CsT { Text = "void", IsVoid = true } }, "default constructor of " + decl.Name);
        }
    }

    private void AddProperty(CsDecl decl, string name, TsType? type, bool optional, bool readOnly, bool isStatic, string? doc, TypeCtx ctx, string what, bool nullable)
    {
        int before = _fallbackCount;
        string savedHint = ctx.Hint;
        ctx.Hint = decl.Name + Names.Pascal(name);
        var t = MapType(type, ctx, true);
        ctx.Hint = savedHint;
        if (t.IsVoid || t.IsNullish) t = Fb("property of type void or null");
        if (nullable || type is UnionType) { /* optional marks nullability; unions already carry it */ }
        if (optional) t = MakeNullable(t);
        if (decl.Kind == CsKind.Element && isStatic) return;
        var m = new CsMember
        {
            Kind = CsMemberKind.Property,
            Name = Names.Pascal(name),
            JsName = name,
            Type = t,
            ReadOnly = readOnly,
            Static = isStatic,
            Doc = Names.DocSummary(doc),
            Fallback = _fallbackCount != before,
        };
        AddMember(decl, m, what);
    }

    /// <summary>Maps a function signature to a method; null when the signature cannot be a C# method at all.</summary>
    private CsMember? BuildMethod(CsDecl owner, string name, List<TypeParameter> typeParams, List<Parameter> parameters, TsType? returnType, TypeCtx ctx, string? doc, Member? source)
    {
        int before = _fallbackCount;
        var local = ctx;
        var tpNames = new List<string>();
        if (typeParams.Count > 0)
        {
            local = ctx.Clone();
            int tpIndex = 0;
            foreach (var tp in typeParams)
            {
                // Rule: a type parameter whose constraint is `string` (d3's `on<Source extends string>(typenames: Source, ...)`) only carries a string
                // literal for the types that follow it, which C# cannot use; the parameter is a plain string.
                if (tp.Constraint is KeywordType { Name: "string" })
                {
                    local.Env[tp.Name] = CsT.Of("string");
                    continue;
                }
                if (IsErased(tp))
                {
                    local.Env[tp.Name] = ErasedParameter();
                    continue;
                }
                string g = GenericName(tp.Name);
                if (source != null && source.Kind == MemberKind.Constructor)
                {
                    // A C# constructor has no type parameters: the ones a `new <T>(...)` signature declares stand for the class's own, by name or else by position.
                    string own = owner.TypeParams.Contains(g) ? g : tpIndex < owner.TypeParams.Count ? owner.TypeParams[tpIndex] : JsValueText;
                    local.Env[tp.Name] = CsT.Of(own);
                    tpIndex++;
                    continue;
                }
                // A method type parameter must not shadow a type parameter of the owner.
                if (owner.TypeParams.Contains(g)) g += "M";
                tpNames.Add(g);
                local.Env[tp.Name] = CsT.Of(g);
            }
        }
        var m = new CsMember { Kind = CsMemberKind.Method, Name = Names.Pascal(name), JsName = name, TypeParams = tpNames, Doc = Names.DocSummary(doc) };
        bool sawOptional = false;
        foreach (var p in parameters)
        {
            string savedHint = local.Hint;
            local.Hint = owner.Name + Names.Pascal(name) + Names.Pascal(p.Name);
            // Rule: `any` given as a type argument of a generic class or interface in a parameter's type (Svelte's `Component<Props, Exports, any>`)
            // accepts every argument. C# generics are invariant, so it becomes a type parameter of the method that the caller's argument infers.
            TsType? ptype = p.Type == null ? null : LiftAnyArguments(p.Type, local, owner, tpNames, ref local, ctx);
            var pt = MapType(ptype, local, true);
            local.Hint = savedHint;
            if (pt.IsVoid || pt.IsNullish) pt = Fb("parameter of type void or null");
            // Rule: a parameter of type `Record<string, any>` stands for any object (Svelte's `unmount(component: Record<string, any>)` takes what
            // `mount` returned), so a script object is accepted as well as a dictionary.
            if (pt.Text == s_anyRecordText) pt = new CsT { Text = "global::RecursiveAI.OneWebRuntime.Union<" + s_anyRecordText + ", " + JsValueText + ">" };
            bool optional = p.Optional;
            if (optional) sawOptional = true;
            else if (sawOptional && !p.Rest) { optional = true; } // C# requires optional parameters last
            if (optional) pt = MakeNullable(pt);
            if (p.Rest && !pt.Text.StartsWith("global::System.Collections.Generic.IReadOnlyList<", StringComparison.Ordinal))
                pt = new CsT { Text = "global::System.Collections.Generic.IReadOnlyList<" + pt.Text + ">", Fallback = pt.Fallback };
            m.Params.Add(new CsParam { Name = Names.Parameter(p.Name), Type = pt, Optional = optional, Rest = p.Rest });
        }
        // A rest parameter cannot follow an optional one in C#; drop optionality of earlier parameters is not possible, so drop the rest flag.
        for (int i = 0; i < m.Params.Count - 1; i++) if (m.Params[i].Rest) m.Params[i].Rest = false;
        if (returnType == null) m.Type = source != null && source.Kind == MemberKind.Constructor ? new CsT { Text = "void", IsVoid = true } : Fb("method without a return type");
        else m.Type = MapReturn(returnType, local);
        if (m.Type.IsNullish) m.Type = new CsT { Text = "void", IsVoid = true };
        m.AsTask = m.Type.Text.StartsWith("global::System.Threading.Tasks.Task", StringComparison.Ordinal);
        m.Fallback = _fallbackCount != before;
        // Unique parameter names.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in m.Params)
        {
            string n = p.Name;
            int i = 2;
            while (!names.Add(n)) n = p.Name + i++.ToString(CultureInfo.InvariantCulture);
            p.Name = n;
        }
        return m;
    }

    private static readonly string s_anyRecordText = "global::System.Collections.Generic.IReadOnlyDictionary<string, " + JsValueText + ">";

    private TsType LiftAnyArguments(TsType t, TypeCtx scopeCtx, CsDecl owner, List<string> tpNames, ref TypeCtx local, TypeCtx original)
    {
        switch (t)
        {
            case UnionType u when u.Types.Any(x => x is TypeReference || x is UnionType):
            {
                var copy = new UnionType();
                foreach (var x in u.Types) copy.Types.Add(LiftAnyArguments(x, scopeCtx, owner, tpNames, ref local, original));
                return copy;
            }
            case TypeReference r when r.Arguments.Any(a => a is KeywordType k && k.Name == "any"):
            {
                var sym = ResolveTypeEntity(scopeCtx.Scope, r.Name);
                if (sym == null || sym.Declarations.Count == 0 || !sym.Declarations.All(d => d.Node is InterfaceDeclaration || d.Node is ClassDeclaration)) return t;
                var copy = new TypeReference { Name = r.Name };
                foreach (var a in r.Arguments)
                {
                    if (a is KeywordType k && k.Name == "any")
                    {
                        string g = "TAny" + (tpNames.Count(n => n.StartsWith("TAny", StringComparison.Ordinal)) + 1).ToString(CultureInfo.InvariantCulture);
                        if (ReferenceEquals(local, original)) local = original.Clone();
                        tpNames.Add(g);
                        local.Env[g] = CsT.Of(g);
                        copy.Arguments.Add(new TypeReference { Name = new List<string> { g } });
                    }
                    else copy.Arguments.Add(a);
                }
                return copy;
            }
            default:
                return t;
        }
    }

    private void AddMember(CsDecl d, CsMember m, string what)
    {
        string desired = m.Name;
        if (m.Kind != CsMemberKind.Indexer && m.Kind != CsMemberKind.Constructor)
        {
            if (desired == d.Name) desired += "_";
            // A static member (or any member of a static facade) would hide System.Object's.
            if ((m.Static || d.Kind == CsKind.Facade) && Names.HidesObjectMember(desired) && m.Params.Count == 0) desired += "_";
            if (Names.IsReserved(desired)) desired += "_";
            m.Name = desired;
        }
        string sig = SignatureKey(m);
        foreach (var e in d.Members)
        {
            if (e.Name != m.Name || e.Kind == CsMemberKind.Constructor && m.Kind != CsMemberKind.Constructor) continue;
            if (e.Kind == CsMemberKind.Constructor || m.Kind == CsMemberKind.Constructor || e.Kind == CsMemberKind.Indexer || m.Kind == CsMemberKind.Indexer)
            {
                if (e.Kind == m.Kind && SignatureKey(e) == sig) return;
                continue;
            }
            if (e.Kind == CsMemberKind.Method && m.Kind == CsMemberKind.Method)
            {
                if (SignatureKey(e) == sig) return; // duplicate overload after mapping
                continue;
            }
            if (e.Kind == m.Kind && e.Static == m.Static) return; // same property twice (merged declarations)
            // A property and a method of one name, or an instance and a static member: keep both, rename the later.
            string n = m.Name + "_";
            while (d.Members.Any(x => x.Name == n)) n += "_";
            m.Name = n;
        }
        d.Members.Add(m);
        _result.Stats.Members++;
        if (m.Fallback || m.Type != null && m.Type.Fallback || m.Params.Any(p => p.Type.Fallback)) _result.Stats.Fallback++;
        else _result.Stats.Typed++;
        AddCallbackOverload(d, m, what);
    }

    // Rule: a C# lambda converts to a delegate type but not to a union that has a delegate among its members, so a method whose parameter is such a
    // union (d3's `attr(name, value: string | number | ((d, i, nodes) => string | number))`) also gets an overload that takes the delegate alone.
    private void AddCallbackOverload(CsDecl d, CsMember m, string what)
    {
        if (m.Kind != CsMemberKind.Method) return;
        for (int i = 0; i < m.Params.Count; i++)
        {
            // An optional parameter would make the overload ambiguous with the union one at a call that leaves it out.
            if (m.Params[i].Optional) continue;
            string text = m.Params[i].Type.Text.TrimEnd('?');
            if (!text.StartsWith(UnionPrefix, StringComparison.Ordinal) || !text.EndsWith(">", StringComparison.Ordinal)) continue;
            string inner = text.Substring(UnionPrefix.Length, text.Length - UnionPrefix.Length - 1);
            string? func = null;
            int depth = 0, start = 0;
            for (int k = 0; k <= inner.Length && func == null; k++)
            {
                if (k < inner.Length && inner[k] == '<') depth++;
                else if (k < inner.Length && inner[k] == '>') depth--;
                else if (k == inner.Length || inner[k] == ',' && depth == 0)
                {
                    string part = inner.Substring(start, k - start).Trim();
                    if (part.StartsWith("global::System.Func<", StringComparison.Ordinal) || part.StartsWith("global::System.Action<", StringComparison.Ordinal)) func = part;
                    start = k + 1;
                }
            }
            if (func == null) continue;
            var clone = new CsMember
            {
                Kind = m.Kind, Name = m.Name, JsName = m.JsName, Type = m.Type, TypeParams = new List<string>(m.TypeParams), Static = m.Static, ReadOnly = m.ReadOnly,
                HidesInherited = m.HidesInherited, AsTask = m.AsTask, Doc = m.Doc, Fallback = m.Fallback, Deprecated = m.Deprecated, Module = m.Module, JsClass = m.JsClass,
            };
            for (int j = 0; j < m.Params.Count; j++)
            {
                var p = m.Params[j];
                clone.Params.Add(new CsParam { Name = p.Name, Type = j == i ? new CsT { Text = p.Type.Text.EndsWith("?", StringComparison.Ordinal) ? func + "?" : func, Fallback = p.Type.Fallback, Nullable = p.Type.Text.EndsWith("?", StringComparison.Ordinal) } : p.Type, Optional = p.Optional, Rest = p.Rest });
            }
            AddMember(d, clone, what);
            return;
        }
    }

    /// <summary>What C# overload resolution tells apart: static-ness, method type-parameter count and parameter types, with method type parameters renumbered.</summary>
    private static readonly HashSet<string> s_valueTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "double", "bool", "int", "long", "float", "byte", "global::System.DateTimeOffset", "global::System.Numerics.BigInteger",
    };

    private static bool IsValueTypeText(string t) =>
        s_valueTypes.Contains(t) || t.StartsWith("global::RecursiveAI.OneWebRuntime.Union<", StringComparison.Ordinal) || t.StartsWith("global::System.Memory<", StringComparison.Ordinal);

    private static string SignatureKey(CsMember m)
    {
        var parts = new List<string>();
        foreach (var p in m.Params)
        {
            string t = p.Type.Text;
            // A `?` on a reference type is an annotation, not part of the signature (C# overriding and hiding ignore it); on a value type it is Nullable<T>.
            if (t.EndsWith("?", StringComparison.Ordinal) && p.Type.StringEnum == null && !IsValueTypeText(t.Substring(0, t.Length - 1))) t = t.Substring(0, t.Length - 1);
            for (int i = 0; i < m.TypeParams.Count; i++) t = ReplaceWord(t, m.TypeParams[i], "!" + i.ToString(CultureInfo.InvariantCulture));
            parts.Add(t);
        }
        return m.Static + "|" + m.TypeParams.Count.ToString(CultureInfo.InvariantCulture) + "|" + string.Join(",", parts);
    }

    private static string ReplaceWord(string text, string word, string with)
    {
        var sb = new System.Text.StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            int j = text.IndexOf(word, i, StringComparison.Ordinal);
            if (j < 0) { sb.Append(text, i, text.Length - i); break; }
            bool leftOk = j == 0 || !(char.IsLetterOrDigit(text[j - 1]) || text[j - 1] == '_' || text[j - 1] == '.');
            int end = j + word.Length;
            bool rightOk = end >= text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] == '_');
            sb.Append(text, i, j - i);
            sb.Append(leftOk && rightOk ? with : word);
            i = end;
        }
        return sb.ToString();
    }

    // ---- Hiding ----

    /// <summary>A member hides an inherited one when the names match and, for two methods, the signatures match too; otherwise it overloads.</summary>
    private static bool HidesMember(CsMember m, CsMember inherited)
    {
        if (inherited.Name != m.Name || inherited.Kind == CsMemberKind.Constructor || inherited.Kind == CsMemberKind.Indexer) return false;
        if (m.Kind == CsMemberKind.Method && inherited.Kind == CsMemberKind.Method) return SignatureKey(inherited) == SignatureKey(m) || m.Static != inherited.Static && false;
        return true;
    }

    private static bool OverloadsAncestorMethod(CsDecl d, CsMember m)
    {
        bool sameName = false;
        int guard = 0;
        for (CsDecl? b = d.Base; b != null && guard++ < 64; b = b.Base)
        {
            foreach (CsMember x in b.Members)
            {
                if (x.Kind != CsMemberKind.Method || x.Name != m.Name || x.Static) continue;
                if (SignatureKey(x) == SignatureKey(m)) return false;
                sameName = true;
            }
        }
        return sameName;
    }

    private HashSet<string> ElementMembers => _options.ElementMembers ?? DomNames.ElementMembers;

    private void FinishHiding()
    {
        foreach (var d in _result.Types)
        {
            if (d.Kind == CsKind.Enum || d.Kind == CsKind.Facade) continue;
            foreach (var m in d.Members)
            {
                if (m.Kind == CsMemberKind.Constructor) continue;
                if (m.Kind == CsMemberKind.Indexer)
                {
                    // An indexer over the same key type as an inherited one hides it (CS0108).
                    for (var bi = d.Base; bi != null; bi = bi.Base)
                    {
                        if (bi.Members.Any(x => x.Kind == CsMemberKind.Indexer && x.Params.Count == m.Params.Count && x.Params[0].Type.Text == m.Params[0].Type.Text)) { m.HidesInherited = true; break; }
                    }
                    continue;
                }
                if (!m.Static && Names.HidesObjectMember(m.Name) && m.Params.Count == 0) { m.HidesInherited = true; continue; }
                if (!m.Static && d.Kind == CsKind.Element && ElementMembers.Contains(m.Name))
                {
                    // A method that only overloads a generated ancestor's method of the same name (an intersection-typed `focus(options)`
                    // beside the ancestor's `focus(options?: FocusOptions)`) hides nothing: `new` there is warning CS0109.
                    if (m.Kind == CsMemberKind.Method && OverloadsAncestorMethod(d, m)) continue;
                    m.HidesInherited = true;
                    continue;
                }
                var b = d.Base;
                int guard = 0;
                while (b != null && guard++ < 64)
                {
                    if (b.Members.Any(x => HidesMember(m, x))) { m.HidesInherited = true; break; }
                    if (!m.Static && b.Kind == CsKind.Element && ElementMembers.Contains(m.Name) && b.Base == null) { m.HidesInherited = true; break; }
                    b = b.Base;
                }
            }
        }
    }
}

internal sealed partial class ProxyMapper
{
    // A class that this package only reaches through an import (a state class that a view's declarations name) is exported by the package that
    // declares it, not by this one. Script reaches its statics and constructor through that package's entry module, so find the name that module exports it under.
    private bool TryFindPackageExport(Symbol sym, out KeyValuePair<string, string> path)
    {
        path = default;
        if (sym.Declarations.Count == 0) return false;
        string file = sym.Declarations[0].Scope.File.Path.Replace('\\', '/');
        int at = file.LastIndexOf("node_modules/", StringComparison.Ordinal);
        if (at < 0) return false;
        string[] parts = file.Substring(at + "node_modules/".Length).Split('/');
        string package = parts.Length > 1 && parts[0].StartsWith("@", StringComparison.Ordinal) ? parts[0] + "/" + parts[1] : parts[0];
        if (package.Length == 0 || package == _options.Package) return false;
        var module = _program.ResolveModuleScope(package, new SourceFile { Path = _options.AnchorFile });
        if (module == null) return false;
        foreach (string name in _program.GetExportNames(module))
        {
            if (_program.Resolve(_program.GetExport(module, name)) == sym)
            {
                path = new KeyValuePair<string, string>(package, name);
                _exportPaths[sym] = path;
                return true;
            }
        }
        return false;
    }
}
