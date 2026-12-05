using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.Manifest;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

/// <summary>What to map: one package's entry points and where its types go.</summary>
internal sealed class MapperOptions
{
    /// <summary>The npm package name, used for the facade class and the JS module specifiers.</summary>
    public string Package = "";
    /// <summary>The C# namespace of the generated types.</summary>
    public string Namespace = "";
    /// <summary>Module specifiers whose exports are mapped (the package name when empty).</summary>
    public List<string> Entries = new List<string>();
    /// <summary>A path inside the package (its package.json) that anchors module resolution.</summary>
    public string AnchorFile = "";
    /// <summary>The static facade's class name; derived from the package name when empty.</summary>
    public string FacadeName = "";
    /// <summary>The custom elements manifest, when the package ships one.</summary>
    public CustomElementsManifest? Manifest;
    /// <summary>
    /// Member names the platform element type really has, read from the compilation; null falls back to the table derived from the
    /// Web IDL. Decides which element members need the <c>new</c> modifier.
    /// </summary>
    public HashSet<string>? ElementMembers;
    /// <summary>An upper bound on generated types, so a hostile or enormous declaration set cannot exhaust memory.</summary>
    public int MaxTypes = 4000;
    /// <summary>Type names shared with the other packages that generate into the same namespace; null for a package on its own.</summary>
    public SharedTypeNames? Shared;
}

/// <summary>
/// What packages generating into one namespace agree on: each declaration (by its file and name) keeps the C# name the first package gave it,
/// and a name another declaration holds is never reused, so a type two packages both reach is one type.
/// </summary>
internal sealed class SharedTypeNames
{
    public readonly Dictionary<string, string> Owners = new Dictionary<string, string>(StringComparer.Ordinal);
    public readonly HashSet<string> Used = new HashSet<string>(StringComparer.Ordinal);
    public readonly HashSet<string> Written = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>A message from the mapper; the source generator turns these into OWR diagnostics.</summary>
internal sealed class MapDiagnostic
{
    public string Id = "";
    public string Message = "";
    public bool Warning;
}

/// <summary>The outcome of mapping one package.</summary>
internal sealed class MappingResult
{
    public List<CsDecl> Types = new List<CsDecl>();
    public CsDecl Facade = null!;
    public MappingStats Stats = new MappingStats();
    public List<MapDiagnostic> Diagnostics = new List<MapDiagnostic>();
    public string Namespace = "";
}

/// <summary>Where type names are looked up while one type expression is mapped.</summary>
internal sealed class TypeCtx
{
    public Scope Scope = null!;
    public Dictionary<string, CsT> Env = new Dictionary<string, CsT>(StringComparer.Ordinal);
    /// <summary>A readable name for synthetic types (owner type plus member).</summary>
    public string Hint = "";
    /// <summary>The C# text of <c>this</c>.</summary>
    public string ThisType = "";
    public int Depth;

    public TypeCtx With(Scope scope) => new TypeCtx { Scope = scope, Env = Env, Hint = Hint, ThisType = ThisType, Depth = Depth };

    public TypeCtx Clone() => new TypeCtx { Scope = Scope, Env = new Dictionary<string, CsT>(Env, StringComparer.Ordinal), Hint = Hint, ThisType = ThisType, Depth = Depth };
}

/// <summary>
/// Maps a package's TypeScript declarations (and custom elements manifest) to a C# proxy model.
/// The rules are written down in docs/proxies.md; each branch below names the rule it implements.
/// </summary>
internal sealed partial class ProxyMapper
{
    internal const string JsValueText = "global::RecursiveAI.OneEcma.JsValue";
    internal const string Proxies = "global::RecursiveAI.OneWebRuntime.Proxies";

    private readonly DeclarationProgram _program;
    private readonly MapperOptions _options;
    private readonly MappingResult _result = new MappingResult();
    private readonly Dictionary<object, CsDecl> _declByKey = new Dictionary<object, CsDecl>();
    private readonly Dictionary<CsDecl, Action> _pending = new Dictionary<CsDecl, Action>();
    private readonly Queue<Action> _queue = new Queue<Action>();
    private readonly HashSet<string> _usedTypeNames = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<Symbol, KeyValuePair<string, string>> _exportPaths = new Dictionary<Symbol, KeyValuePair<string, string>>();
    private readonly HashSet<Symbol> _aliasStack = new HashSet<Symbol>();
    private readonly HashSet<Symbol> _recursiveAliases = new HashSet<Symbol>();
    private readonly Dictionary<string, int> _fallbackReasons = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly Dictionary<string, CsDecl> _enumBySet = new Dictionary<string, CsDecl>(StringComparer.Ordinal);
    private readonly HashSet<Symbol> _elementSymbols = new HashSet<Symbol>();
    private readonly Dictionary<string, KeyValuePair<TsType, Scope>> _eventMap = new Dictionary<string, KeyValuePair<TsType, Scope>>(StringComparer.Ordinal);
    private int _fallbackCount;
    private int _skippedReported;

    public ProxyMapper(DeclarationProgram program, MapperOptions options)
    {
        _program = program;
        _options = options;
    }

    private void Diag(string id, string message, bool warning = false)
    {
        _result.Diagnostics.Add(new MapDiagnostic { Id = id, Message = message, Warning = warning });
    }

    private void Skipped(string what, string reason)
    {
        _result.Stats.Skipped++;
        if (++_skippedReported <= 100) Diag("OWR004", what + " was skipped: " + reason);
        else if (_skippedReported == 101) Diag("OWR004", "further skipped declarations are not listed individually");
    }

    /// <summary>
    /// What identifies a declaration across packages: its enclosing namespaces and its name as written (<c>_ZodType</c> and <c>ZodType</c> are two,
    /// both read as <c>ZodType</c> in C#). The file is left out: two packages that each declare an interface of one name in one namespace are
    /// taken to mean the same type, as they were before names were tracked per declaration.
    /// </summary>
    private static string SymbolKey(Symbol symbol)
    {
        var scope = symbol.Declarations[0].Scope;
        string path = symbol.Name;
        for (var s = scope; s != null; s = s.Parent) if (s.Name.Length > 0) path = s.Name + "." + path;
        return path;
    }

    private string AllocateTypeName(string desired, Symbol? symbol = null)
    {
        string baseName = Names.Pascal(desired);
        string? key = symbol != null && symbol.Declarations.Count > 0 ? SymbolKey(symbol) : null;
        var shared = _options.Shared;
        if (shared != null && key != null && shared.Owners.TryGetValue(_options.Namespace + "|" + key, out string? owned))
        {
            // Another package in this namespace already named this declaration: use its name, so both agree on one type.
            _usedTypeNames.Add(owned);
            return owned;
        }
        string name = baseName;
        int n = 2;
        // A name another package gave to a different declaration is taken; synthetic types (no declaration to compare) keep sharing by name.
        while (key != null && shared != null && shared.Used.Contains(_options.Namespace + "." + name) || !_usedTypeNames.Add(name)) name = baseName + n++.ToString(CultureInfo.InvariantCulture);
        if (shared != null && key != null)
        {
            shared.Used.Add(_options.Namespace + "." + name);
            shared.Owners[_options.Namespace + "|" + key] = name;
        }
        return name;
    }

    /// <summary>Maps every export of the configured entries and everything they reference.</summary>
    public MappingResult Map()
    {
        string facadeName = _options.FacadeName.Length > 0 ? _options.FacadeName : Names.FacadeNameFor(_options.Package);
        _usedTypeNames.Add(facadeName);
        var facade = new CsDecl { Kind = CsKind.Facade, Name = facadeName, Doc = "Exported functions and values of the " + _options.Package + " module." };
        _result.Facade = facade;
        _result.Namespace = _options.Namespace;

        var entries = _options.Entries.Count > 0 ? _options.Entries : new List<string> { _options.Package };
        var anchor = new SourceFile { Path = _options.AnchorFile };
        var scopes = new List<KeyValuePair<string, Scope>>();
        if ((_options.Entries.Count == 0 || _options.Entries.Count == 1 && _options.Entries[0] == _options.Package) && _options.Manifest != null && _program.ResolveModuleScope(_options.Package, anchor) == null)
        {
            // A package with no root declaration (no `types`, `main` or index file) but a manifest: its elements' own modules are the entries,
            // so each element is read from its module's declaration file.
            var fromManifest = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var el in _options.Manifest.Elements)
            {
                string path = el.ModulePath.Replace('\\', '/');
                while (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
                if (path.Length == 0 || path.StartsWith("/", StringComparison.Ordinal) || path.Contains("..")) continue;
                string spec = _options.Package + "/" + path;
                if (seen.Add(spec) && _program.ResolveModuleScope(spec, anchor) != null) fromManifest.Add(spec);
            }
            if (fromManifest.Count > 0) entries = fromManifest;
        }
        foreach (string spec in entries)
        {
            var scope = _program.ResolveModuleScope(spec, anchor);
            if (scope == null) { Diag("OWR007", "entry '" + spec + "' of package " + _options.Package + " has no declaration file", true); continue; }
            scopes.Add(new KeyValuePair<string, Scope>(spec, scope));
        }

        // Load everything the entries reach first, so the global tag and event maps are complete before any type is classified.
        foreach (var kv in scopes)
            foreach (string name in _program.GetExportNames(kv.Value)) _program.Resolve(_program.GetExport(kv.Value, name));
        CollectGlobalMaps();
        DiscoverElements(scopes);
        foreach (var kv in scopes) MapEntry(kv.Key, kv.Value, facade);
        ApplyElements(scopes);

        while (_queue.Count > 0) _queue.Dequeue()();
        FinishHiding();
        foreach (var kv in _fallbackReasons.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal))
            Diag("OWR003", kv.Key + " (" + kv.Value.ToString(CultureInfo.InvariantCulture) + " uses) mapped to JsValue");
        foreach (string d in _program.Unresolved.Distinct().Take(50)) Diag("OWR002", d);
        foreach (string e in _program.Errors.Take(50)) Diag("OWR001", "declaration syntax not understood: " + e, true);
        _result.Stats.Types = _result.Types.Count;
        RenameHolderClashes(facade);
        foreach (var t in _result.Types) FixTypeParameterClashes(t);
        var typeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in _result.Types) CollectTypeNames(t, typeNames);
        CollectTypeNames(facade, typeNames);
        foreach (var t in _result.Types) FixMethodTypeParameterClashes(t, typeNames);
        FixMethodTypeParameterClashes(facade, typeNames);
        if (facade.Members.Count > 0 || facade.Nested.Count > 0) _result.Types.Insert(0, facade);
        return _result;
    }

    /// <summary>
    /// Resolves a name to its declaration like <see cref="DeclarationProgram.ResolveEntity"/>, except that a global declaration
    /// that shares its name with a web platform type (a server-side shim declaring its own HTMLElement) does not shadow the platform type.
    /// </summary>
    private Symbol? ResolveTypeEntity(Scope scope, List<string> parts)
    {
        var sym = _program.ResolveEntity(scope, parts);
        if (sym != null && parts.Count == 1 && DomNames.Types.ContainsKey(parts[0]) && _program.Global.Locals.TryGetValue(parts[0], out var g) && ReferenceEquals(g, sym)) return null;
        if (sym != null && parts.Count == 1 && DomNames.Types.ContainsKey(parts[0]) && !HasLocal(scope, parts[0]) && sym.Declarations.Count > 0 && ModuleResolver.PackageNameOf(sym.Declarations[0].Scope.File.Path) != _options.Package && sym.Declarations[0].Scope.IsGlobal) return null;
        return sym;
    }

    private static bool HasLocal(Scope scope, string name)
    {
        for (var s = scope; s != null; s = s.Parent) if (s.Locals.ContainsKey(name)) return true;
        return false;
    }

    // ---- Global maps (HTMLElementTagNameMap and the event maps) ----

    private void CollectGlobalMaps()
    {
        foreach (string mapName in new[] { "HTMLElementEventMap", "GlobalEventHandlersEventMap", "ElementEventMap", "DocumentEventMap", "WindowEventMap", "HTMLElementTagNameMap" })
        {
            if (!_program.Global.Locals.TryGetValue(mapName, out var sym)) continue;
            foreach (var d in sym.Declarations)
            {
                if (!(d.Node is InterfaceDeclaration iface)) continue;
                foreach (var m in iface.Members)
                {
                    if (m.Kind != MemberKind.Property || m.Name == null || m.Type == null) continue;
                    if (mapName == "HTMLElementTagNameMap")
                    {
                        _tagMap[m.Name] = new KeyValuePair<TsType, Scope>(m.Type, d.Scope);
                    }
                    else if (!_eventMap.ContainsKey(m.Name)) _eventMap[m.Name] = new KeyValuePair<TsType, Scope>(m.Type, d.Scope);
                }
            }
        }
    }

    private readonly Dictionary<string, KeyValuePair<TsType, Scope>> _tagMap = new Dictionary<string, KeyValuePair<TsType, Scope>>(StringComparer.Ordinal);

    /// <summary>A namespace holder shares its name with a function or value of the same export name (a function with properties); the holder gets a Members suffix.</summary>
    private void RenameHolderClashes(CsDecl facade)
    {
        foreach (var n in facade.Nested)
        {
            string before = n.Name;
            while (facade.Members.Any(m => m.Name == n.Name) || facade.Nested.Any(o => !ReferenceEquals(o, n) && o.Name == n.Name)) n.Name += "Members";
            if (n.Name != before) Diag("OWR005", "name collision in " + facade.Name + ": the namespace " + before + " was renamed " + n.Name + " because a member has the same name");
        }
    }

    /// <summary>A type parameter named like one of the type's members (CS0102) is renamed everywhere it is used in the type.</summary>
    private void FixTypeParameterClashes(CsDecl d)
    {
        for (int i = 0; i < d.TypeParams.Count; i++)
        {
            string tp = d.TypeParams[i];
            if (!d.Members.Any(m => m.Name == tp)) continue;
            string renamed = tp + "Arg";
            Diag("OWR005", "name collision in " + d.Name + ": the type parameter " + tp + " was renamed " + renamed + " because a member has the same name");
            d.TypeParams[i] = renamed;
            if (d.BaseType != null) d.BaseType = ReplaceWord(d.BaseType, tp, renamed);
            foreach (var m in d.Members)
            {
                m.Type = RetypeWord(m.Type, tp, renamed);
                foreach (var p in m.Params) p.Type = RetypeWord(p.Type, tp, renamed);
                if (m.EventArgsType != null) m.EventArgsType = ReplaceWord(m.EventArgsType, tp, renamed);
            }
        }
    }

    private static void CollectTypeNames(CsDecl d, HashSet<string> names)
    {
        names.Add(d.Name);
        foreach (var n in d.Nested) CollectTypeNames(n, names);
    }

    /// <summary>
    /// A method's type parameter named like a generated type (a TypeScript <c>useOutletContext&lt;Context&gt;()</c> beside an interface <c>Context</c>) hides
    /// that type inside the method, so the result would be read as the class and not as the parameter; the parameter gets an <c>Arg</c> suffix.
    /// </summary>
    private void FixMethodTypeParameterClashes(CsDecl d, HashSet<string> typeNames)
    {
        foreach (var m in d.Members)
        {
            for (int i = 0; i < m.TypeParams.Count; i++)
            {
                string tp = m.TypeParams[i];
                if (!typeNames.Contains(tp)) continue;
                string renamed = tp + "Arg";
                Diag("OWR005", "name collision in " + d.Name + "." + m.Name + ": the type parameter " + tp + " was renamed " + renamed + " because a type has the same name");
                m.TypeParams[i] = renamed;
                m.Type = RetypeWord(m.Type, tp, renamed);
                foreach (var p in m.Params) p.Type = RetypeWord(p.Type, tp, renamed);
                if (m.EventArgsType != null) m.EventArgsType = ReplaceWord(m.EventArgsType, tp, renamed);
            }
        }
        foreach (var n in d.Nested) FixMethodTypeParameterClashes(n, typeNames);
    }

    private static CsT RetypeWord(CsT t, string from, string to) => new CsT { Text = ReplaceWord(t.Text, from, to), Fallback = t.Fallback, IsVoid = t.IsVoid, StringEnum = t.StringEnum, IsNullish = t.IsNullish, Nullable = t.Nullable };

    // ---- Entry exports ----

    private void MapEntry(string spec, Scope module, CsDecl facade)
    {
        foreach (string name in _program.GetExportNames(module))
        {
            var raw = _program.GetExport(module, name);
            var sym = _program.Resolve(raw);
            if (sym == null) { Skipped("export '" + name + "' of " + spec, "its target could not be resolved"); continue; }
            MapExport(spec, name, sym, facade);
        }
    }

    private void MapExport(string spec, string exportName, Symbol sym, CsDecl facade)
    {
        var ctx = new TypeCtx { Scope = sym.Declarations.Count > 0 ? sym.Declarations[0].Scope : _program.Global, Hint = Names.Pascal(sym.Name) };
        bool hasClass = false, hasInterface = false, hasType = false;
        var functions = new List<Declaration>();
        Declaration? variable = null;
        foreach (var d in sym.Declarations)
        {
            switch (d.Node)
            {
                case ClassDeclaration: hasClass = true; break;
                case InterfaceDeclaration: hasInterface = true; break;
                case TypeAliasDeclaration: case EnumDeclaration: hasType = true; break;
                case FunctionDeclaration: functions.Add(d); break;
                case VariableDeclaration: variable ??= d; break;
            }
        }
        if (hasClass || hasInterface || hasType || variable != null && (hasInterface || hasClass))
        {
            if (!_exportPaths.ContainsKey(sym)) _exportPaths[sym] = new KeyValuePair<string, string>(spec, exportName);
            var t = MapSymbolType(sym, new List<TsType>(), ctx, true);
            if (hasClass || hasInterface) { /* the type carries its own statics and constructors */ }
            else if (t.Fallback && !(sym.Declarations[0].Node is TypeAliasDeclaration)) Skipped("type '" + exportName + "'", "it could not be mapped");
        }
        foreach (var f in functions)
            AddFacadeFunction(facade, spec, exportName, (FunctionDeclaration)f.Node, f.Scope);
        if (variable != null && !hasClass && !hasInterface && !TryAddFacadeCallable(facade, spec, exportName, (VariableDeclaration)variable.Node, variable.Scope))
            AddFacadeVariable(facade, spec, exportName, (VariableDeclaration)variable.Node, variable.Scope);
        if (sym.Namespaces.Count > 0 && !hasClass && !hasInterface && !hasType)
            AddFacadeNamespace(facade, spec, exportName, sym);
    }

    private void AddFacadeFunction(CsDecl facade, string spec, string exportName, FunctionDeclaration f, Scope scope)
    {
        var ctx = new TypeCtx { Scope = scope, Hint = facade.Name + Names.Pascal(f.Name), ThisType = JsValueText };
        var m = BuildMethod(facade, f.Name, f.TypeParameters, f.Parameters, f.Return, ctx, f.Doc, null);
        if (m == null) return;
        m.Static = true;
        m.JsName = exportName == "default" ? "default" : exportName;
        m.Module = spec;
        AddMember(facade, m, "function '" + f.Name + "'");
    }

    /// <summary>
    /// A constant whose type is a function type, or an interface that has nothing but call signatures (<c>declare const createApp: CreateAppFunction&lt;Element&gt;</c>),
    /// is a function of the module: it becomes static methods of the facade, one per signature, named after the export, with the interface's type
    /// parameters bound to the arguments written at the declaration. A script function cannot be converted to a delegate, so a delegate-typed property would fail to read.
    /// </summary>
    private bool TryAddFacadeCallable(CsDecl facade, string spec, string exportName, VariableDeclaration v, Scope scope)
    {
        var ctx = new TypeCtx { Scope = scope, Hint = facade.Name + Names.Pascal(v.Name), ThisType = JsValueText };
        var signatures = new List<(List<TypeParameter> TypeParameters, List<Parameter> Parameters, TsType? Return, string? Doc, TypeCtx Context)>();
        if (v.Type is FunctionType ft && !ft.IsConstructor)
        {
            signatures.Add((ft.TypeParameters, ft.Parameters, ft.Return, v.Doc, ctx));
        }
        else if (v.Type is TypeReference r && !(r.Name.Count == 1 && ctx.Env.ContainsKey(r.Name[0])))
        {
            var sym = ResolveTypeEntity(scope, r.Name);
            Declaration? decl = sym is null ? null : sym.Declarations.Count == 1 ? sym.Declarations[0] : null;
            List<TypeParameter> declared;
            List<(List<TypeParameter>, List<Parameter>, TsType?, string?)> found = new();
            if (decl?.Node is InterfaceDeclaration iface && iface.Extends.Count == 0 && iface.Members.Count > 0 && iface.Members.All(m => m.Kind == MemberKind.CallSignature))
            {
                declared = iface.TypeParameters;
                foreach (var m in iface.Members) found.Add((m.TypeParameters, m.Parameters, m.Type, m.Doc));
            }
            else if (decl?.Node is TypeAliasDeclaration { Type: FunctionType { IsConstructor: false } fn } alias)
            {
                declared = alias.TypeParameters;
                found.Add((fn.TypeParameters, fn.Parameters, fn.Return, alias.Doc));
            }
            else
            {
                return false;
            }
            var local = new TypeCtx { Scope = decl!.Scope, Hint = ctx.Hint, ThisType = JsValueText, Depth = ctx.Depth };
            for (int i = 0; i < declared.Count; i++)
            {
                var tp = declared[i];
                if (i < r.Arguments.Count) local.Env[tp.Name] = MapType(r.Arguments[i], ctx);
                else if (tp.Default != null) local.Env[tp.Name] = MapType(tp.Default, local);
                else return false;
            }
            foreach (var (typeParameters, parameters, ret, doc) in found)
            {
                signatures.Add((typeParameters, parameters, ret, doc ?? v.Doc, local));
            }
        }
        else
        {
            return false;
        }
        foreach (var (typeParameters, parameters, ret, doc, context) in signatures)
        {
            var m = BuildMethod(facade, exportName == "default" ? v.Name : exportName, typeParameters, parameters, ret, context, doc, null);
            if (m == null) continue;
            m.Static = true;
            m.JsName = exportName;
            m.Module = spec;
            AddMember(facade, m, "function '" + v.Name + "'");
        }
        return true;
    }

    private void AddFacadeVariable(CsDecl facade, string spec, string exportName, VariableDeclaration v, Scope scope)
    {
        var ctx = new TypeCtx { Scope = scope, Hint = facade.Name + Names.Pascal(v.Name), ThisType = JsValueText };
        int before = _fallbackCount;
        var type = MapType(v.Type, ctx, true);
        var m = new CsMember
        {
            Kind = CsMemberKind.Property,
            Name = Names.Pascal(exportName == "default" ? v.Name : exportName),
            JsName = exportName,
            Type = type,
            Static = true,
            ReadOnly = v.Const,
            Doc = Names.DocSummary(v.Doc),
            Module = spec,
            Fallback = _fallbackCount != before,
        };
        AddMember(facade, m, "variable '" + v.Name + "'");
    }

    private void AddFacadeNamespace(CsDecl facade, string spec, string exportName, Symbol ns)
    {
        var holder = new CsDecl { Kind = CsKind.Facade, Name = Names.Pascal(exportName), JsExport = exportName, JsModule = spec, Doc = "Members of the " + exportName + " namespace." };
        foreach (var scope in ns.Namespaces)
        {
            foreach (var kv in scope.Exports)
            {
                var sym = _program.Resolve(kv.Value);
                if (sym == null) continue;
                foreach (var d in sym.Declarations)
                {
                    if (d.Node is FunctionDeclaration f)
                    {
                        var ctx = new TypeCtx { Scope = d.Scope, Hint = holder.Name + Names.Pascal(f.Name), ThisType = JsValueText };
                        var m = BuildMethod(holder, f.Name, f.TypeParameters, f.Parameters, f.Return, ctx, f.Doc, null);
                        if (m == null) continue;
                        m.Static = true;
                        m.JsName = f.Name;
                        m.Module = spec;
                        m.JsClass = exportName;
                        AddMember(holder, m, "function '" + exportName + "." + f.Name + "'");
                    }
                    else if (d.Node is VariableDeclaration v)
                    {
                        var ctx = new TypeCtx { Scope = d.Scope, Hint = holder.Name + Names.Pascal(v.Name), ThisType = JsValueText };
                        int before = _fallbackCount;
                        var type = MapType(v.Type, ctx, true);
                        AddMember(holder, new CsMember { Kind = CsMemberKind.Property, Name = Names.Pascal(v.Name), JsName = v.Name, Type = type, Static = true, ReadOnly = v.Const, Module = spec, JsClass = exportName, Fallback = _fallbackCount != before, Doc = Names.DocSummary(v.Doc) }, "variable '" + exportName + "." + v.Name + "'");
                    }
                    else if (d.Node is ClassDeclaration || d.Node is InterfaceDeclaration || d.Node is EnumDeclaration || d.Node is TypeAliasDeclaration)
                    {
                        if (!_exportPaths.ContainsKey(sym)) _exportPaths[sym] = new KeyValuePair<string, string>(spec, exportName + "." + sym.Name);
                        MapSymbolType(sym, new List<TsType>(), new TypeCtx { Scope = d.Scope, Hint = Names.Pascal(sym.Name) }, true);
                        break;
                    }
                }
            }
        }
        if (holder.Members.Count > 0) facade.Nested.Add(holder);
    }
}
