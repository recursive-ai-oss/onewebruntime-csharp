using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

internal sealed partial class ProxyMapper
{
    private CsT Fb(string reason)
    {
        _fallbackCount++;
        _fallbackReasons.TryGetValue(reason, out int n);
        _fallbackReasons[reason] = n + 1;
        return new CsT { Text = JsValueText, Fallback = true };
    }

    private static CsT MakeNullable(CsT t)
    {
        if (t.Nullable || t.IsVoid || t.Text == JsValueText) return t;
        return new CsT { Text = t.Text + "?", Fallback = t.Fallback, StringEnum = t.StringEnum, Nullable = true };
    }

    private static string Join(IEnumerable<CsT> ts) => string.Join(", ", ts.Select(t => t.Text));

    /// <summary>Maps a type expression. <paramref name="top"/> is true only for the outermost type of a member, where string-literal unions may become enums.</summary>
    internal CsT MapType(TsType? t, TypeCtx ctx, bool top = false)
    {
        if (t == null) return Fb("implicit any");
        if (ctx.Depth > 48) return Fb("type nesting deeper than 48");
        ctx.Depth++;
        try { return MapTypeCore(t, ctx, top); }
        finally { ctx.Depth--; }
    }

    private CsT MapTypeCore(TsType t, TypeCtx ctx, bool top)
    {
        switch (t)
        {
            case KeywordType k: return MapKeyword(k.Name);
            case LiteralType l:
                return l.Kind == "string" ? CsT.Of("string") : l.Kind == "boolean" ? CsT.Of("bool") : l.Kind == "bigint" ? CsT.Of("global::System.Numerics.BigInteger") : CsT.Of("double");
            case TemplateLiteralType: return CsT.Of("string");
            case ThisTypeNode: return CsT.Of(ctx.ThisType.Length > 0 ? ctx.ThisType : JsValueText);
            case ArrayType a:
            {
                var e = MapType(a.Element, ctx);
                return new CsT { Text = "global::System.Collections.Generic.IReadOnlyList<" + e.Text + ">", Fallback = e.Fallback };
            }
            case TupleType tup: return MapTuple(tup, ctx);
            case UnionType u: return MapUnion(u, ctx, top);
            case IntersectionType x: return MapIntersection(x, ctx);
            case FunctionType f: return MapFunction(f, ctx);
            case ObjectType o: return MapObjectType(o, ctx);
            case TypeReference r: return MapReference(r, ctx, top);
            case TypeQuery q: return MapTypeQuery(q, ctx);
            case TypeOperator op:
                if (op.Operator == "keyof") return CsT.Of("string");
                if (op.Operator == "readonly") return MapType(op.Type, ctx, top);
                return Fb("unique symbol");
            case IndexedAccessType ia: return MapIndexedAccess(ia, ctx);
            case ConditionalType ct: return MapConditional(ct, ctx);
            case InferType: return Fb("infer");
            case MappedType m: return MapMapped(m, ctx);
            case ImportType it: return MapImportType(it, ctx, top);
            case TypePredicate: return CsT.Of("bool");
            default: return Fb("unsupported type syntax");
        }
    }

    private CsT MapKeyword(string name)
    {
        switch (name)
        {
            case "string": return CsT.Of("string");
            case "number": return CsT.Of("double");
            case "boolean": return CsT.Of("bool");
            case "bigint": return CsT.Of("global::System.Numerics.BigInteger");
            case "void": return new CsT { Text = JsValueText, IsNullish = true };
            case "undefined": case "null": return new CsT { Text = JsValueText, IsNullish = true };
            case "never": return Fb("never");
            case "symbol": return Fb("symbol");
            case "any": return Fb("any");
            case "unknown": return Fb("unknown");
            case "object": return Fb("object");
            default: return Fb(name);
        }
    }

    // ---- Unions, intersections, tuples ----

    private CsT MapUnion(UnionType u, TypeCtx ctx, bool top)
    {
        var flat = new List<TsType>();
        Flatten(u, flat);
        bool nullable = false;
        var rest = new List<TsType>();
        foreach (var m in flat)
        {
            if (m is KeywordType k && (k.Name == "undefined" || k.Name == "null")) nullable = true;
            else if (m is KeywordType v && v.Name == "void") nullable = true;
            else rest.Add(m);
        }
        if (rest.Count == 0) return new CsT { Text = JsValueText, IsNullish = true };
        CsT result = MapUnionMembers(rest, ctx, top);
        return nullable ? MakeNullable(result) : result;
    }

    private static void Flatten(UnionType u, List<TsType> into)
    {
        foreach (var m in u.Types)
        {
            if (m is UnionType inner) Flatten(inner, into);
            else into.Add(m);
        }
    }

    private CsT MapUnionMembers(List<TsType> members, TypeCtx ctx, bool top)
    {
        // Rule: a union of string literals is an enum at the top of a member and a string elsewhere; of number
        // literals a double; of true|false a bool.
        if (members.All(m => m is LiteralType l && l.Kind == "string"))
        {
            var values = members.Cast<LiteralType>().Select(l => l.Value).Distinct(StringComparer.Ordinal).ToList();
            if (top && values.Count <= 256) return EnumFromStrings(values, ctx);
            return CsT.Of("string");
        }
        // Rule: a union member that is a constructor type (a legacy class-component type next to its function form, Svelte's `ComponentType<…> |
        // Component<…>`) is left out of the C# signature when another member remains: C# cannot pass a constructor, and keeping it would make
        // the whole union JsValue.
        if (members.Count > 1)
        {
            var callable = members.Where(m => !IsConstructorShape(m, ctx, 0)).ToList();
            if (callable.Count > 0 && callable.Count < members.Count) members = callable;
        }
        var parts = new List<CsT>();
        foreach (var m in members)
        {
            var mapped = MapType(m, ctx);
            if (mapped.IsNullish) continue;
            if (!parts.Any(p => p.Text == mapped.Text)) parts.Add(mapped);
        }
        // Mapped members that collapse into one C# type (string literals and string) leave a single type.
        if (parts.Count == 0) return Fb("empty union");
        if (parts.Count == 1) return parts[0];
        bool fb = parts.Any(p => p.Fallback);
        if (parts.Any(p => p.Text == JsValueText)) return new CsT { Text = JsValueText, Fallback = true };
        // Rule: a member that is itself a union (an alias used inside a union) is spelled out in the outer one: C# does not chain the implicit
        // conversions of nested unions, so a plain string could not be assigned to Union<Union<string, X>, Y>.
        parts = FlattenUnionParts(parts);
        if (parts.Count == 1) return parts[0];
        if (parts.Count > 8)
        {
            // Union<…> has at most eight members.
            return Fb("union of more than eight distinct types");
        }
        // Optional members that already carry '?' are fine inside Union; keep the text.
        return new CsT { Text = "global::RecursiveAI.OneWebRuntime.Union<" + Join(parts) + ">", Fallback = fb };
    }

    private const string UnionPrefix = "global::RecursiveAI.OneWebRuntime.Union<";

    private static List<CsT> FlattenUnionParts(List<CsT> parts)
    {
        if (!parts.Any(p => p.Text.StartsWith(UnionPrefix, StringComparison.Ordinal) && p.Text.EndsWith(">", StringComparison.Ordinal))) return parts;
        var flat = new List<CsT>();
        foreach (var p in parts)
        {
            if (!p.Text.StartsWith(UnionPrefix, StringComparison.Ordinal) || !p.Text.EndsWith(">", StringComparison.Ordinal))
            {
                if (!flat.Any(f => f.Text == p.Text)) flat.Add(p);
                continue;
            }
            string inner = p.Text.Substring(UnionPrefix.Length, p.Text.Length - UnionPrefix.Length - 1);
            int depthCount = 0, start = 0;
            for (int i = 0; i <= inner.Length; i++)
            {
                char c = i < inner.Length ? inner[i] : ',';
                if (c == '<' || c == '(') depthCount++;
                else if (c == '>' || c == ')') depthCount--;
                else if (c == ',' && depthCount == 0)
                {
                    string piece = inner.Substring(start, i - start).Trim();
                    start = i + 1;
                    if (piece.Length > 0 && !flat.Any(f => f.Text == piece)) flat.Add(new CsT { Text = piece, Fallback = p.Fallback });
                }
            }
        }
        return flat;
    }

    private CsT EnumFromStrings(List<string> values, TypeCtx ctx)
    {
        string key = string.Join("\u0001", values.OrderBy(v => v, StringComparer.Ordinal));
        if (!_enumBySet.TryGetValue(key, out var decl))
        {
            decl = new CsDecl { Kind = CsKind.Enum, Name = AllocateTypeName(ctx.Hint.Length > 0 ? ctx.Hint : "Option"), EnumIsString = true, Doc = "The values of a string-literal union." };
            FillStringEnum(decl, values);
            _enumBySet[key] = decl;
            _result.Types.Add(decl);
        }
        return new CsT { Text = decl.Name, StringEnum = decl };
    }

    private static void FillStringEnum(CsDecl decl, List<string> values)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (string v in values)
        {
            string n = Names.EnumMember(v);
            string unique = n;
            int i = 2;
            while (!used.Add(unique)) unique = n + i++.ToString(CultureInfo.InvariantCulture);
            decl.EnumValues.Add(new KeyValuePair<string, string>(unique, v));
        }
    }

    private static bool IsNever(TsType? t) => t is KeywordType k && k.Name == "never";

    private CsT MapConditional(ConditionalType c, TypeCtx ctx)
    {
        // Rule: a conditional type is decided by the type arguments at each use, which a C# signature cannot express. When one branch is
        // `never` the result is the other branch; when the branches map to the same C# type that is the type; when both are typed, the
        // result is the union of the two (what the call may produce). A branch that mentions `infer` is JsValue.
        if (IsNever(c.False) && !IsNever(c.True)) return MapType(c.True, ctx);
        if (IsNever(c.True) && !IsNever(c.False)) return MapType(c.False, ctx);
        if (IsNever(c.True) && IsNever(c.False)) return Fb("conditional type");
        var t = MapType(c.True, ctx);
        var f = MapType(c.False, ctx);
        if (t.Fallback || f.Fallback) return Fb("conditional type");
        if (t.Text == f.Text) return t;
        if (t.IsVoid || f.IsVoid || t.IsNullish || f.IsNullish) return Fb("conditional type");
        return new CsT { Text = "global::RecursiveAI.OneWebRuntime.Union<" + t.Text + ", " + f.Text + ">" };
    }

    /// <summary>True for <c>new (…) =&gt; T</c>, an intersection that has one, and a reference to an alias of either.</summary>
    private bool IsConstructorShape(TsType t, TypeCtx ctx, int depth)
    {
        if (depth > 6) return false;
        switch (t)
        {
            case FunctionType f: return f.IsConstructor;
            case IntersectionType x: return x.Types.Any(p => IsConstructorShape(p, ctx, depth + 1));
            case TypeReference r when !(r.Name.Count == 1 && ctx.Env.ContainsKey(r.Name[0])):
            {
                var sym = ResolveTypeEntity(ctx.Scope, r.Name);
                return sym != null && sym.Declarations.Count > 0 && sym.Declarations.All(d => d.Node is TypeAliasDeclaration ta && IsConstructorShape(ta.Type, ctx, depth + 1));
            }
            default: return false;
        }
    }

    /// <summary>
    /// Rule: a conditional type that is one part of an intersection (Svelte's <c>MountOptions</c>: <c>(Renderer extends undefined ? A : B) &amp; {…} &amp;
    /// ({} extends Props ? {props?: Props} : {props: Props})</c>) is decided by type arguments a C# type cannot see, so it contributes the members of
    /// every branch. A member is required only when every branch has it and none marks it optional. Returns false when a branch is not object-like.
    /// </summary>
    private bool GatherConditionalSources(ConditionalType c, TypeCtx ctx, TypeCtx captured, List<MemberSource> into)
    {
        var leaves = new List<List<MemberSource>>();
        if (!CollectBranches(c, ctx, captured, leaves, 0)) return false;
        var required = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var leaf in leaves)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var src in leaf)
                foreach (var m in src.Members)
                    if (m.Name != null && (m.Kind == MemberKind.Property || m.Kind == MemberKind.Method))
                    {
                        names.Add(m.Name);
                        if (m.Optional) required[m.Name] = false;
                        else if (!required.ContainsKey(m.Name)) required[m.Name] = true;
                    }
            foreach (var n in required.Keys.ToList())
                if (!names.Contains(n)) required[n] = false;
        }
        // Added last-first so the first branch's type for a name is the one the intersection keeps (a later source replaces an earlier one).
        for (int i = leaves.Count - 1; i >= 0; i--)
            foreach (var src in leaves[i])
            {
                var copy = new MemberSource { Ctx = src.Ctx, Doc = src.Doc };
                foreach (var m in src.Members)
                {
                    if (m.Name != null && required.TryGetValue(m.Name, out bool req) && !req && !m.Optional)
                        copy.Members.Add(new Member { Kind = m.Kind, Name = m.Name, Computed = m.Computed, Optional = true, ReadOnly = m.ReadOnly, Static = m.Static, TypeParameters = m.TypeParameters, Parameters = m.Parameters, Type = m.Type, Doc = m.Doc, Line = m.Line, IndexParameter = m.IndexParameter });
                    else copy.Members.Add(m);
                }
                into.Add(copy);
            }
        return true;
    }

    private bool CollectBranches(TsType t, TypeCtx ctx, TypeCtx captured, List<List<MemberSource>> leaves, int depth)
    {
        if (depth > 8) return false;
        t = UnwrapOptionality(t, ctx);
        switch (t)
        {
            case ConditionalType c:
                return CollectBranches(c.True, ctx, captured, leaves, depth + 1) && CollectBranches(c.False, ctx, captured, leaves, depth + 1);
            case KeywordType k when k.Name == "never" || k.Name == "unknown" || k.Name == "any" || k.Name == "undefined" || k.Name == "null" || k.Name == "void":
                return true;
            case ObjectType o when !o.Members.Any(mm => mm.Kind == MemberKind.CallSignature || mm.Kind == MemberKind.Index || mm.Kind == MemberKind.Constructor):
                leaves.Add(new List<MemberSource> { new MemberSource { Members = o.Members, Ctx = captured } });
                return true;
            case IntersectionType x:
            {
                // The parts of an intersection add up to one set of members, whatever alternatives each part stands for.
                var leaf = new List<MemberSource>();
                foreach (var part in x.Types)
                {
                    var inner = new List<List<MemberSource>>();
                    if (!CollectBranches(part, ctx, captured, inner, depth + 1)) return false;
                    foreach (var l in inner) leaf.AddRange(l);
                }
                leaves.Add(leaf);
                return true;
            }
            case UnionType un:
            {
                var flat = new List<TsType>();
                Flatten(un, flat);
                bool any = false;
                foreach (var m in flat)
                {
                    if (m is KeywordType { Name: "undefined" or "null" or "void" }) continue;
                    if (!CollectBranches(m, ctx, captured, leaves, depth + 1)) return false;
                    any = true;
                }
                return any;
            }
            case IndexedAccessType ia:
            {
                var alts = ExpandAlternatives(ia, ctx, captured, 0);
                if (alts == null) return false;
                foreach (var alt in alts)
                    if (!CollectBranches(alt, ctx, captured, leaves, depth + 1)) return false;
                return true;
            }
            case TypeReference r when !(r.Name.Count == 1 && ctx.Env.ContainsKey(r.Name[0])):
            {
                var sym = ResolveTypeEntity(ctx.Scope, r.Name);
                // Rule: Omit, Pick and the other shape-preserving utility types keep the full shape of their first argument (as in TryBuiltin).
                if (sym == null && r.Name.Count == 1 && r.Arguments.Count > 0 && (r.Name[0] is "Omit" or "Pick" or "Partial" or "Required" or "Readonly"))
                    return CollectBranches(r.Arguments[0], ctx, captured, leaves, depth + 1);
                if (sym == null || sym.Declarations.Count == 0) return false;
                if (sym.Declarations.Count == 1 && sym.Declarations[0].Node is TypeAliasDeclaration alias && alias.Type is not ObjectType)
                    return CollectAliasBranches(alias, sym.Declarations[0], r.Arguments, ctx, captured, leaves, depth);
                if (!sym.Declarations.All(d => d.Node is InterfaceDeclaration || d.Node is ClassDeclaration || d.Node is TypeAliasDeclaration ta && ta.Type is ObjectType)) return false;
                var leaf = new List<MemberSource>();
                GatherSources(sym, r.Arguments, captured, leaf, 0);
                leaves.Add(leaf);
                return true;
            }
            default:
                return false;
        }
    }

    private CsT MapIntersection(IntersectionType x, TypeCtx ctx)
    {
        // An intersection with `{}`-style brand parts is its one real member.
        var real = new List<TsType>();
        foreach (var m in x.Types)
        {
            if (m is ObjectType o && o.Members.Count == 0) continue;
            if (m is KeywordType k && (k.Name == "unknown" || k.Name == "object")) continue;
            real.Add(m);
        }
        if (real.Count == 1) return MapType(real[0], ctx);
        if (real.Count == 0) return Fb("intersection type");
        // Rule: `Attributes & P` with P a type parameter is P: the other parts only add optional members (React's `key`, a ref) that the
        // caller's own type for P carries when it wants them.
        if (real.Count > 1)
        {
            var typeParams = real.Where(m => m is TypeReference tr && tr.Name.Count == 1 && ctx.Env.ContainsKey(tr.Name[0])).ToList();
            if (typeParams.Count == 1 && real.All(m => ReferenceEquals(m, typeParams[0]) || m is ObjectType || m is TypeReference)) return MapType(typeParams[0], ctx);
        }
        // Rule: an intersection of object-like parts (interfaces, classes, aliases of object types, inline object types) is one
        // C# type with the members of every part, in order; a later part's member of the same name replaces an earlier one's, as
        // TypeScript's property lookup over the intersection would find the first. Any other part (a primitive, a type parameter, an
        // unresolved name, a mapped or conditional type) leaves the whole intersection as JsValue.
        var sources = new List<MemberSource>();
        bool viaAlternatives = false;
        var used = new List<string>();
        foreach (var name in ctx.Env.Keys.OrderBy(n => n, StringComparer.Ordinal))
            if (UsesName(x, name)) used.Add(name);
        var captured = ctx.Clone();
        // Rule: the record is generic over the parameters it uses and its members are typed with those parameters; the arguments of this first use
        // (an exported alias is first mapped with its defaults) only make the text of this reference, built below from ctx.
        foreach (string n in used) captured.Env[n] = CsT.Of(n);
        if (!_declByKey.TryGetValue(x, out var decl))
        {
            foreach (var part0 in real)
            {
                var part = UnwrapOptionality(part0, ctx);
                if (part is ObjectType ot)
                {
                    if (ot.Members.Any(mm => mm.Kind == MemberKind.CallSignature || mm.Kind == MemberKind.Index || mm.Kind == MemberKind.Constructor)) return Fb("intersection type");
                    sources.Add(new MemberSource { Members = ot.Members, Ctx = captured });
                }
                else if (part is TypeReference r && !(r.Name.Count == 1 && ctx.Env.ContainsKey(r.Name[0])))
                {
                    var sym = ResolveTypeEntity(ctx.Scope, r.Name);
                    if (sym != null && sym.Declarations.Count == 1 && sym.Declarations[0].Node is TypeAliasDeclaration { Type: not ObjectType })
                    {
                        // An alias of a computed type is read as its alternatives; one that cannot be read is left out.
                        var more = new List<MemberSource>();
                        if (GatherAlternativeSources(part, ctx, captured, more)) { sources.AddRange(more); viaAlternatives = true; } else Fb("intersection part left out");
                        continue;
                    }
                    if (sym == null || !sym.Declarations.All(d => d.Node is InterfaceDeclaration || d.Node is ClassDeclaration || d.Node is TypeAliasDeclaration ta && ta.Type is ObjectType) || sym.Declarations.Count == 0) return Fb("intersection type");
                    GatherSources(sym, r.Arguments, captured, sources, 0);
                }
                else if (part is ConditionalType cp)
                {
                    if (!GatherConditionalSources(cp, ctx, captured, sources)) return Fb("intersection type");
                }
                else if (part is IndexedAccessType or MappedType)
                {
                    // Rule: a part that depends on a type parameter (an entry of a registry, a mapped type) adds the members of every alternative;
                    // one whose alternatives cannot be read (a mapped type whose property names are the keys) is left out and the rest stays typed.
                    var more = new List<MemberSource>();
                    if (GatherAlternativeSources(part, ctx, captured, more)) { sources.AddRange(more); viaAlternatives = true; } else Fb("intersection part left out");
                }
                else return Fb("intersection type");
            }
            if (sources.Count == 0) return Fb("intersection type");
            if (_result.Types.Count >= _options.MaxTypes) return Fb("type limit reached");
            decl = new CsDecl { Kind = CsKind.Record, Name = AllocateTypeName(viaAlternatives ? OptionsName(ctx) : ctx.Hint.Length > 0 ? ctx.Hint : "Options"), Doc = "The members of an intersection of object types." };
            foreach (string n in used) decl.TypeParams.Add(n);
            _declByKey[x] = decl;
            _result.Types.Add(decl);
            captured.Hint = decl.Name;
            captured.ThisType = decl.Name + (decl.TypeParams.Count > 0 ? "<" + string.Join(", ", decl.TypeParams) + ">" : "");
            var d2 = decl;
            _queue.Enqueue(() => BuildMembers(d2, sources, false, false));
        }
        string text = decl.Name + (used.Count > 0 ? "<" + string.Join(", ", used.Select(n => ctx.Env[n].Text)) + ">" : "");
        return new CsT { Text = text, Fallback = false };
    }

    private CsT MapTuple(TupleType tup, TypeCtx ctx)
    {
        if (tup.Elements.Count == 0) return Fb("empty tuple");
        if (tup.Elements.Count > 7 || tup.Elements.Any(e => e.Rest)) 
        {
            // A rest element makes the tuple a variable-length list of its element type when it is the only one.
            if (tup.Elements.Count == 1 && tup.Elements[0].Rest) return MapType(tup.Elements[0].Type, ctx);
            return Fb("tuple with rest or more than seven elements");
        }
        var parts = new List<CsT>();
        foreach (var e in tup.Elements)
        {
            var m = MapType(e.Type, ctx);
            parts.Add(e.Optional ? MakeNullable(m) : m);
        }
        if (parts.Count == 1) return new CsT { Text = "global::System.ValueTuple<" + parts[0].Text + ">", Fallback = parts[0].Fallback };
        return new CsT { Text = "(" + string.Join(", ", parts.Select(p => p.Text)) + ")", Fallback = parts.Any(p => p.Fallback) };
    }

    // ---- Functions ----

    private CsT MapFunction(FunctionType f, TypeCtx ctx)
    {
        if (f.IsConstructor) return Fb("constructor type");
        var local = ctx;
        if (f.TypeParameters.Count > 0)
        {
            // A delegate cannot be generic here; the function's own type parameters have no C# name, so they are JsValue.
            local = ctx.Clone();
            foreach (var tp in f.TypeParameters) local.Env[tp.Name] = new CsT { Text = JsValueText, Fallback = true };
            _fallbackCount++;
        }
        var ps = new List<CsT>();
        foreach (var p in f.Parameters)
        {
            var pt = p.Rest ? MapRestType(p.Type, local) : MapType(p.Type, local);
            // Rule: a callback parameter named `event` that has no C# type of its own (d3's `event: any`, or the conditional `EventOf<Source, GElement>`
            // that picks the DOM event interface by event name) is the platform's `Event`; a handler casts it to the interface it expects.
            // Rule: a callback parameter typed as a list or an array-like of one element type (d3's `nodes: ArrayLike<GElement>`) is the list: a script
            // array converts to a C# list of the platform's types, and the array-like proxy would add nothing a handler can use.
            if (pt.Text.StartsWith("global::RecursiveAI.OneWebRuntime.Union<global::System.Collections.Generic.IReadOnlyList<", StringComparison.Ordinal) && pt.Text.Contains(">, ArrayLike<", StringComparison.Ordinal) && pt.Text.EndsWith(">>", StringComparison.Ordinal))
            {
                int at = pt.Text.IndexOf(">, ArrayLike<", StringComparison.Ordinal);
                pt = new CsT { Text = pt.Text.Substring("global::RecursiveAI.OneWebRuntime.Union<".Length, at + 1 - "global::RecursiveAI.OneWebRuntime.Union<".Length), Fallback = pt.Fallback };
            }
            if (p.Name == "event" && pt.Text == JsValueText) pt = CsT.Of("global::RecursiveAI.OneWebRuntime.Dom.Event");
            ps.Add(pt);
        }
        CsT ret = f.Return == null ? new CsT { Text = "void", IsVoid = true } : MapReturn(f.Return, local);
        bool fb = ps.Any(p => p.Fallback) || ret.Fallback;
        if (ps.Count > 16) return Fb("callback with more than sixteen parameters");
        string text;
        if (ret.IsVoid) text = ps.Count == 0 ? "global::System.Action" : "global::System.Action<" + Join(ps) + ">";
        else text = "global::System.Func<" + (ps.Count == 0 ? "" : Join(ps) + ", ") + ret.Text + ">";
        return new CsT { Text = text, Fallback = fb };
    }

    private CsT MapRestType(TsType? t, TypeCtx ctx)
    {
        // `...args: T[]` is a list of T.
        return MapType(t, ctx);
    }

    /// <summary>A return type: <c>void</c> and <c>never</c> are void, a promise is a task, a type predicate is a bool.</summary>
    private CsT MapReturn(TsType t, TypeCtx ctx)
    {
        if (t is KeywordType k && (k.Name == "void" || k.Name == "never" || k.Name == "undefined")) return new CsT { Text = "void", IsVoid = true };
        if (t is TypePredicate tp) return tp.Asserts ? new CsT { Text = "void", IsVoid = true } : CsT.Of("bool");
        var r = MapType(t, ctx);
        return r;
    }

    // ---- Object types, queries, indexed access, mapped types ----

    private CsT MapObjectType(ObjectType o, TypeCtx ctx)
    {
        if (o.Members.Count == 0) return Fb("empty object type");
        if (o.Members.Count == 1)
        {
            var m = o.Members[0];
            if (m.Kind == MemberKind.Index && m.Type != null)
            {
                var key = MapType(m.IndexParameter?.Type, ctx);
                var value = MapType(m.Type, ctx);
                string k = key.Text == "double" ? "double" : "string";
                return new CsT { Text = "global::System.Collections.Generic.IReadOnlyDictionary<" + k + ", " + value.Text + ">", Fallback = value.Fallback };
            }
            if (m.Kind == MemberKind.CallSignature)
            {
                var fn = new FunctionType { TypeParameters = m.TypeParameters, Parameters = m.Parameters, Return = m.Type };
                return MapFunction(fn, ctx);
            }
        }
        return AnonymousRecord(o, ctx);
    }

    private CsT AnonymousRecord(ObjectType o, TypeCtx ctx)
    {
        var used = new List<string>();
        foreach (var name in ctx.Env.Keys.OrderBy(n => n, StringComparer.Ordinal))
            if (UsesName(o, name)) used.Add(name);
        if (!_declByKey.TryGetValue(o, out var decl))
        {
            if (_result.Types.Count >= _options.MaxTypes) return Fb("type limit reached");
            decl = new CsDecl { Kind = CsKind.Record, Name = AllocateTypeName(ctx.Hint.Length > 0 ? ctx.Hint : "Options"), Doc = "An object type written inline in a declaration." };
            foreach (string n in used) decl.TypeParams.Add(n);
            _declByKey[o] = decl;
            _result.Types.Add(decl);
            var captured = ctx.Clone();
            captured.Hint = decl.Name;
            captured.ThisType = decl.Name + (decl.TypeParams.Count > 0 ? "<" + string.Join(", ", decl.TypeParams) + ">" : "");
            var d = decl;
            _queue.Enqueue(() => BuildMembers(d, new List<MemberSource> { new MemberSource { Members = o.Members, Ctx = captured, Doc = null } }, false, false));
        }
        string text = decl.Name + (used.Count > 0 ? "<" + string.Join(", ", used.Select(n => ctx.Env[n].Text)) + ">" : "");
        return new CsT { Text = text, Fallback = false };
    }

    private static bool UsesName(TsType? t, string name)
    {
        switch (t)
        {
            case null: return false;
            case TypeReference r: return r.Name.Count == 1 && r.Name[0] == name || r.Arguments.Any(a => UsesName(a, name));
            case ArrayType a: return UsesName(a.Element, name);
            case TupleType tt: return tt.Elements.Any(e => UsesName(e.Type, name));
            case UnionType u: return u.Types.Any(x => UsesName(x, name));
            case IntersectionType i: return i.Types.Any(x => UsesName(x, name));
            case FunctionType f: return f.Parameters.Any(p => UsesName(p.Type, name)) || UsesName(f.Return, name);
            case ObjectType o: return o.Members.Any(m => UsesName(m.Type, name) || m.Parameters.Any(p => UsesName(p.Type, name)) || (m.IndexParameter != null && UsesName(m.IndexParameter.Type, name)));
            case TypeOperator op: return UsesName(op.Type, name);
            case IndexedAccessType ia: return UsesName(ia.Object, name) || UsesName(ia.Index, name);
            case ConditionalType c: return UsesName(c.Check, name) || UsesName(c.Extends, name) || UsesName(c.True, name) || UsesName(c.False, name);
            case MappedType m: return UsesName(m.Constraint, name) || UsesName(m.Value, name);
            case TypePredicate p: return UsesName(p.Type, name);
            default: return false;
        }
    }

    private CsT MapTypeQuery(TypeQuery q, TypeCtx ctx)
    {
        if (q.Import != null) return Fb("typeof import()");
        var sym = ResolveTypeEntity(ctx.Scope, q.Name);
        if (sym == null) return Fb("typeof of an unresolved name '" + string.Join(".", q.Name) + "'");
        foreach (var d in sym.Declarations)
        {
            if (d.Node is VariableDeclaration v && v.Type != null) return MapType(v.Type, ctx.With(d.Scope));
            if (d.Node is FunctionDeclaration f)
            {
                var fn = new FunctionType { TypeParameters = f.TypeParameters, Parameters = f.Parameters, Return = f.Return };
                return MapFunction(fn, ctx.With(d.Scope));
            }
        }
        return Fb("typeof a class, enum or namespace");
    }

    private CsT MapIndexedAccess(IndexedAccessType ia, TypeCtx ctx)
    {
        // X[keyof X] where every declaration of X is an interface with no members is `never`: an extension point that renderers fill in by
        // merging declarations (React's experimental node types). Nothing can be that type, so a union drops it.
        if (ia.Index is TypeOperator { Operator: "keyof" } ko && IsSameRef(ia.Object, ko.Type) && ia.Object is TypeReference er && er.Name.Count > 0 && !ctx.Env.ContainsKey(er.Name[0]))
        {
            var empty = ResolveTypeEntity(ctx.Scope, er.Name);
            if (empty != null && empty.Declarations.Count > 0 && empty.Declarations.All(d => d.Node is InterfaceDeclaration { Members.Count: 0, Extends.Count: 0 }))
            {
                return new CsT { Text = JsValueText, IsNullish = true };
            }
        }
        // X[number] on an array-like type is its element type; X["name"] on an object type is that member's type.
        if (ia.Index is KeywordType kn && kn.Name == "number")
        {
            if (ia.Object is ArrayType at) return MapType(at.Element, ctx);
            if (ia.Object is TupleType tup && tup.Elements.Count > 0) return MapType(tup.Elements[0].Type, ctx);
        }
        if (ia.Index is LiteralType lit && lit.Kind == "string" && ia.Object is TypeReference r && r.Name.Count > 0 && !ctx.Env.ContainsKey(r.Name[0]))
        {
            var sym = ResolveTypeEntity(ctx.Scope, r.Name);
            if (sym != null)
            {
                foreach (var d in sym.Declarations)
                {
                    IEnumerable<Member>? members = d.Node is InterfaceDeclaration i ? i.Members : d.Node is ClassDeclaration c ? c.Members : (d.Node is TypeAliasDeclaration ta && ta.Type is ObjectType ot ? ot.Members : null);
                    if (members == null) continue;
                    var m = members.FirstOrDefault(x => x.Name == lit.Value && x.Type != null);
                    if (m != null) return MapType(m.Type, ctx.With(d.Scope));
                }
            }
        }
        if (MapAlternativesRecord(ia, ctx) is { } alternatives) return alternatives;
        return Fb("indexed access type");
    }

    private CsT MapMapped(MappedType m, TypeCtx ctx)
    {
        // { [K in keyof T]: ... } keeps T's shape (Partial, Readonly and friends): map to T. { [K in "a" | "b"]: V } and
        // { [K in string]: V } are dictionaries.
        if (m.Constraint is TypeOperator op && op.Operator == "keyof" && m.NameType == null)
        {
            if (m.Value is IndexedAccessType ia && ia.Object is TsType baseT && IsSameRef(baseT, op.Type)) return MapType(op.Type, ctx);
            if (m.Value == null) return MapType(op.Type, ctx);
            return Fb("mapped type over keyof");
        }
        bool stringKeys = m.Constraint is KeywordType kt && (kt.Name == "string" || kt.Name == "number" || kt.Name == "symbol")
            || m.Constraint is UnionType || m.Constraint is LiteralType || m.Constraint is TemplateLiteralType
            || m.Constraint is TypeReference tr && (tr.Name.Count == 1 && tr.Name[0] == "PropertyKey");
        if (stringKeys && m.Value != null)
        {
            var local = ctx.Clone();
            local.Env[m.ParameterName] = CsT.Of("string");
            var v = MapType(m.Value, local);
            return new CsT { Text = "global::System.Collections.Generic.IReadOnlyDictionary<string, " + v.Text + ">", Fallback = v.Fallback };
        }
        return Fb("mapped type");
    }

    private static bool IsSameRef(TsType a, TsType b) => a is TypeReference ra && b is TypeReference rb && ra.Joined == rb.Joined;

    private CsT MapImportType(ImportType it, TypeCtx ctx, bool top)
    {
        var scope = _program.ResolveModuleScope(it.Specifier, ctx.Scope.File);
        if (scope == null) return Fb("import() of an unresolved module '" + it.Specifier + "'");
        Symbol? sym;
        if (it.Qualifier.Count == 0)
        {
            sym = scope.ExportEquals != null ? _program.Resolve(scope.ExportEquals) : null;
            if (sym == null) return Fb("import() type without a qualifier");
        }
        else
        {
            sym = _program.Resolve(_program.GetExport(scope, it.Qualifier[0]));
            for (int i = 1; i < it.Qualifier.Count && sym != null; i++) sym = _program.Resolve(_program.GetMember(sym, it.Qualifier[i]));
        }
        if (sym == null) return Fb("import() type that does not resolve");
        return MapSymbolType(sym, it.Arguments, ctx, top);
    }

    // ---- Type references ----

    private CsT MapReference(TypeReference r, TypeCtx ctx, bool top)
    {
        if (r.Name.Count == 1 && ctx.Env.TryGetValue(r.Name[0], out var bound)) return bound;
        if (UnwrapOptionality(r, ctx) is { } unwrapped && !ReferenceEquals(unwrapped, r)) return MapType(unwrapped, ctx, top);
        var sym = ResolveTypeEntity(ctx.Scope, r.Name);
        if (sym != null)
        {
            var mapped = MapSymbolType(sym, r.Arguments, ctx, top);
            return mapped;
        }
        string name = r.Name[r.Name.Count - 1];
        if (r.Name.Count == 1 && TryBuiltin(name, r.Arguments, ctx, top, out var b)) return b;
        if (r.Name.Count == 1 && DomNames.Types.TryGetValue(name, out string? group))
        {
            // CustomEvent<T> carries a typed detail; every other platform type is the generated one by name.
            if (name == "CustomEvent" && r.Arguments.Count == 1) return MapCustomEvent(r.Arguments[0], ctx);
            return CsT.Of("global::RecursiveAI.OneWebRuntime." + group + "." + name);
        }
        return Fb("unresolved type '" + r.Joined + "'");
    }

    private CsT MapCustomEvent(TsType detail, TypeCtx ctx)
    {
        bool empty = detail is KeywordType k && (k.Name == "never" || k.Name == "void" || k.Name == "undefined" || k.Name == "unknown" && false)
            || detail is TypeReference rr && rr.Joined == "Record" && rr.Arguments.Count == 2 && rr.Arguments[1] is KeywordType kv && kv.Name == "never"
            || detail is ObjectType o && o.Members.Count == 0;
        if (empty) return CsT.Of("global::RecursiveAI.OneWebRuntime.Dom.CustomEvent");
        var d = MapType(detail, ctx);
        return new CsT { Text = Proxies + ".CustomEvent<" + d.Text + ">", Fallback = d.Fallback };
    }

    private CsT MapSymbolType(Symbol sym, List<TsType> args, TypeCtx ctx, bool top)
    {
        sym = _program.Resolve(sym) ?? sym;
        ClassDeclaration? cls = null;
        TypeAliasDeclaration? alias = null;
        EnumDeclaration? enm = null;
        Declaration? aliasDecl = null;
        var ifaces = new List<Declaration>();
        foreach (var d in sym.Declarations)
        {
            switch (d.Node)
            {
                case ClassDeclaration c: cls ??= c; break;
                case InterfaceDeclaration: ifaces.Add(d); break;
                case TypeAliasDeclaration ta: if (alias == null) { alias = ta; aliasDecl = d; } break;
                case EnumDeclaration e: enm ??= e; break;
            }
        }
        if (enm != null) return EnumRef(sym, enm);
        if (cls != null || ifaces.Count > 0) return DeclRef(sym, args, ctx);
        if (alias != null) return MapAlias(sym, alias, aliasDecl!, args, ctx, top);
        if (sym.Namespaces.Count > 0 && sym.Declarations.Count == 0) return Fb("namespace used as a type");
        return Fb("'" + sym.Name + "' is a value, not a type");
    }

    private CsT MapAlias(Symbol sym, TypeAliasDeclaration alias, Declaration decl, List<TsType> args, TypeCtx ctx, bool top)
    {
        // A non-generic alias of an object type becomes a record named after the alias; an alias of string literals an enum
        // named after it; every other alias is expanded where it is used.
        if (alias.Type is ObjectType obj && obj.Members.Count > 0 && !(obj.Members.Count == 1 && (obj.Members[0].Kind == MemberKind.Index || obj.Members[0].Kind == MemberKind.CallSignature)))
            return DeclRef(sym, args, ctx);
        if (alias.TypeParameters.Count == 0 && alias.Type is UnionType u && IsStringUnion(u, out var values))
        {
            if (!_declByKey.TryGetValue(alias, out var enumDecl))
            {
                enumDecl = new CsDecl { Kind = CsKind.Enum, Name = AllocateTypeName(alias.Name), EnumIsString = true, Doc = Names.DocSummary(alias.Doc) ?? "String values of the " + alias.Name + " type." };
                FillStringEnum(enumDecl, values.Distinct(StringComparer.Ordinal).ToList());
                _declByKey[alias] = enumDecl;
                _result.Types.Add(enumDecl);
            }
            // Used below the top of a member the enum collapses to its string.
            return top ? new CsT { Text = enumDecl.Name, StringEnum = enumDecl } : CsT.Of("string");
        }
        if (alias.TypeParameters.Count == 0 && alias.Type is UnionType ua && HoldsArrayOfItself(ua, sym, decl.Scope))
            return Fb("recursive type alias '" + alias.Name + "'");
        if (!_aliasStack.Add(sym))
        {
            _recursiveAliases.Add(sym);
            return Fb("recursive type alias '" + alias.Name + "'");
        }
        try
        {
            var local = new TypeCtx { Scope = decl.Scope, Hint = ctx.Hint, ThisType = ctx.ThisType, Depth = ctx.Depth };
            for (int i = 0; i < alias.TypeParameters.Count; i++)
            {
                var tp = alias.TypeParameters[i];
                if (i < args.Count) local.Env[tp.Name] = MapType(args[i], ctx);
                else if (tp.Default != null) local.Env[tp.Name] = MapType(tp.Default, local);
                else local.Env[tp.Name] = Fb("missing type argument for alias '" + alias.Name + "'");
            }
            CsT body = MapType(alias.Type, local, top);
            // Rule: an alias that contains itself (React's ReactNode holds an iterable of ReactNode) is JsValue as a whole: a union that
            // is half spelled out and half JsValue accepts neither the derived record types a caller has nor a plain script value.
            if (_recursiveAliases.Remove(sym)) return Fb("recursive type alias '" + alias.Name + "'");
            return body;
        }
        finally { _aliasStack.Remove(sym); }
    }

    /// <summary>
    /// True when a member of the union is an interface that extends <c>Array&lt;the alias&gt;</c>: <c>type Element = Node | ArrayElement</c> with
    /// <c>interface ArrayElement extends Array&lt;Element&gt;</c> (the shape JSX element types use) contains itself through the interface.
    /// </summary>
    private bool HoldsArrayOfItself(UnionType u, Symbol self, Scope scope)
    {
        var flat = new List<TsType>();
        Flatten(u, flat);
        foreach (var member in flat)
        {
            if (member is not TypeReference r || ResolveTypeEntity(scope, r.Name) is not { } sym) continue;
            foreach (var d in sym.Declarations)
            {
                if (d.Node is not InterfaceDeclaration itf) continue;
                foreach (var e in itf.Extends)
                {
                    if ((e.Joined == "Array" || e.Joined == "ReadonlyArray") && e.Arguments.Count == 1 && e.Arguments[0] is TypeReference ar && ResolveTypeEntity(d.Scope, ar.Name) == self)
                        return true;
                }
            }
        }
        return false;
    }

    private static bool IsStringUnion(UnionType u, out List<string> values)
    {
        values = new List<string>();
        var flat = new List<TsType>();
        Flatten(u, flat);
        foreach (var m in flat)
        {
            if (m is LiteralType l && l.Kind == "string") values.Add(l.Value);
            else return false;
        }
        return values.Count > 0;
    }

    private CsT EnumRef(Symbol sym, EnumDeclaration enm)
    {
        if (!_declByKey.TryGetValue(sym, out var decl))
        {
            decl = new CsDecl { Kind = CsKind.Enum, Name = AllocateTypeName(sym.Name, sym), Doc = Names.DocSummary(enm.Doc) };
            _declByKey[sym] = decl;
            _result.Types.Add(decl);
            bool anyString = enm.Members.Any(m => m.StringValue != null);
            decl.EnumIsString = anyString;
            double next = 0;
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in enm.Members)
            {
                string n = Names.EnumMember(m.Name);
                string unique = n;
                int i = 2;
                while (!used.Add(unique)) unique = n + i++.ToString(CultureInfo.InvariantCulture);
                string js;
                if (m.StringValue != null) js = m.StringValue;
                else
                {
                    if (m.NumberValue.HasValue) next = m.NumberValue.Value;
                    js = next.ToString("R", CultureInfo.InvariantCulture);
                    next++;
                }
                decl.EnumValues.Add(new KeyValuePair<string, string>(unique, anyString && m.StringValue == null ? m.Name : js));
            }
        }
        return new CsT { Text = decl.Name, StringEnum = decl };
    }
}
