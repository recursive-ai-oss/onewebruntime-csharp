using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Generators.TypeScript;

/// <summary>One declaration of a symbol, with the lexical scope its names resolve in.</summary>
internal sealed class Declaration
{
    public Statement Node = null!;
    public Scope Scope = null!;
}

/// <summary>How an alias symbol finds its target.</summary>
internal sealed class AliasTarget
{
    /// <summary>For imports and re-exports: the module specifier; null for an alias of a local entity.</summary>
    public string? Specifier;
    /// <summary>The imported export name, "default", or "*" for a namespace import. For local aliases the first part of <see cref="Path"/>.</summary>
    public string Name = "";
    public List<string> Path = new List<string>();
    public Scope Scope = null!;
    public bool Resolving;
    public bool Resolved;
    public Symbol? Result;
}

/// <summary>A named thing with all its merged declarations (interface merging, class + namespace, function overloads).</summary>
internal sealed class Symbol
{
    public string Name = "";
    public List<Declaration> Declarations = new List<Declaration>();
    /// <summary>Scopes of the namespaces (or module bodies) that contribute members to this symbol.</summary>
    public List<Scope> Namespaces = new List<Scope>();
    public AliasTarget? Alias;

    public bool IsAlias => Alias != null;
}

/// <summary>A lexical scope: the global scope, a module file, or a namespace body.</summary>
internal sealed class Scope
{
    public Scope? Parent;
    public SourceFile File = null!;
    public bool IsGlobal;
    public bool IsModule;
    public string Name = "";
    public Dictionary<string, Symbol> Locals = new Dictionary<string, Symbol>();
    public Dictionary<string, Symbol> Exports = new Dictionary<string, Symbol>();
    public List<string> Stars = new List<string>();
    public Symbol? ExportEquals;
    public bool Complete;
}

/// <summary>
/// A set of declaration files bound into symbols: modules, namespaces, global augmentations and module
/// augmentations (TypeScript handbook: "Modules", "Namespaces", "Declaration Merging", "Declaration Files").
/// Files load lazily as imports are followed.
/// </summary>
internal sealed class DeclarationProgram
{
    private readonly IFileProvider _files;
    private readonly Dictionary<string, SourceFile> _parsed = new Dictionary<string, SourceFile>();
    private readonly Dictionary<string, Scope> _modules = new Dictionary<string, Scope>();
    private readonly Dictionary<string, Scope> _ambient = new Dictionary<string, Scope>();
    private readonly List<KeyValuePair<ModuleDeclaration, Scope>> _augmentations = new List<KeyValuePair<ModuleDeclaration, Scope>>();
    private int _loadDepth;
    private const int MaxFiles = 20000;

    public ModuleResolver Resolver { get; }
    public Scope Global { get; }

    /// <summary>Parse errors and unresolved references, by file; the generator reports these.</summary>
    public List<string> Errors { get; } = new List<string>();
    public List<string> Unresolved { get; } = new List<string>();
    public int FilesParsed => _parsed.Count;

    public DeclarationProgram(IFileProvider files)
    {
        _files = files;
        Resolver = new ModuleResolver(files);
        Global = new Scope { IsGlobal = true, File = new SourceFile { Path = "<global>" }, Name = "global" };
    }

    /// <summary>Every parsed file, for reporting.</summary>
    public IEnumerable<SourceFile> ParsedFiles => _parsed.Values;

    /// <summary>Parses (once) and returns the file, or null when it does not exist.</summary>
    public SourceFile? GetFile(string path)
    {
        if (_parsed.TryGetValue(path, out var f)) return f;
        string? text = _files.ReadFile(path);
        if (text == null) return null;
        if (_parsed.Count >= MaxFiles) { Errors.Add(path + ": too many files"); return null; }
        f = Parser.ParseFile(path, text);
        _parsed[path] = f;
        Errors.AddRange(f.Errors);
        return f;
    }

    /// <summary>Loads and binds a file as a module (or as globals when it is a script) and returns its scope.</summary>
    public Scope? LoadModule(string path)
    {
        if (_modules.TryGetValue(path, out var existing)) return existing;
        var file = GetFile(path);
        if (file == null) return null;
        Scope scope;
        if (file.IsModule)
        {
            scope = new Scope { IsModule = true, File = file, Name = path };
            _modules[path] = scope;
        }
        else
        {
            scope = Global;
            _modules[path] = Global;
        }
        _loadDepth++;
        try
        {
            Bind(scope, file.Statements, false);
            foreach (var r in file.References)
            {
                if (r.Kind == "path") { var p = ModuleResolver.Combine(ModuleResolver.Dir(path), r.Value); if (_files.FileExists(p)) LoadModule(p); }
                else if (r.Kind == "types")
                {
                    string? target = Resolver.Resolve(r.Value, path);
                    if (target != null) LoadModule(target);
                }
            }
        }
        finally { _loadDepth--; }
        if (_loadDepth == 0) DrainAugmentations();
        return scope;
    }

    private void DrainAugmentations()
    {
        _loadDepth++;
        try
        {
            // Applying an augmentation can load files that carry more augmentations, so loop until none remain.
            while (_augmentations.Count > 0)
            {
                var item = _augmentations[0];
                _augmentations.RemoveAt(0);
                var decl = item.Key;
                var fromScope = item.Value;
                var target = ResolveModuleScope(decl.Name, fromScope.File);
                if (target == null) { Unresolved.Add(fromScope.File.Path + ": augmented module '" + decl.Name + "' not found"); continue; }
                Bind(target, decl.Body, false, fromScope);
            }
        }
        finally { _loadDepth--; }
    }

    // ---- Binding ----

    // In a declaration file a declaration without the export modifier is still exported (a namespace or module body with an
    // "export function" next to a plain "function" exports both) until the body holds an export declaration or an export assignment.
    private static bool HasExportSyntax(List<Statement> body)
    {
        foreach (var s in body)
        {
            if (s is ExportNamedDeclaration || s is ExportStarDeclaration || s is ExportAssignment) return true;
        }
        return false;
    }

    private void Bind(Scope scope, List<Statement> body, bool isNamespace, Scope? lexical = null)
    {
        bool implicitExport = !HasExportSyntax(body) && (isNamespace || scope.IsModule || scope.IsGlobal);
        // A namespace body or a module without any export syntax exports everything it declares.
        if (scope.IsGlobal) implicitExport = true;
        foreach (var s in body) BindStatement(scope, s, implicitExport, lexical);
    }

    private static Symbol GetOrAdd(Dictionary<string, Symbol> table, string name)
    {
        if (!table.TryGetValue(name, out var sym)) { sym = new Symbol { Name = name }; table[name] = sym; }
        return sym;
    }

    private static void Declare(Scope scope, string name, Statement node, bool export, Scope? lexical, bool isDefault = false)
    {
        // Imports can be shadowed by merged declarations of the same name only in odd files; keep the declaration list.
        var sym = GetOrAdd(scope.Locals, name);
        sym.Declarations.Add(new Declaration { Node = node, Scope = lexical ?? scope });
        if (export)
        {
            if (!scope.Exports.ContainsKey(name)) scope.Exports[name] = sym;
        }
        if (isDefault) scope.Exports["default"] = sym;
    }

    private void BindStatement(Scope scope, Statement s, bool implicitExport, Scope? lexical)
    {
        bool export = s.Exported || implicitExport;
        // Names inside a global or module augmentation resolve where the augmentation is written, not where it lands.
        var lex = lexical ?? scope;
        switch (s)
        {
            case ClassDeclaration c: Declare(scope, c.Name, c, export, lexical, c.Default); break;
            case InterfaceDeclaration i: Declare(scope, i.Name, i, export, lexical); break;
            case TypeAliasDeclaration t: Declare(scope, t.Name, t, export, lexical); break;
            case EnumDeclaration e: Declare(scope, e.Name, e, export, lexical); break;
            case FunctionDeclaration f: Declare(scope, f.Name, f, export, lexical, f.Default); break;
            case VariableDeclaration v: Declare(scope, v.Name, v, export, lexical); break;
            case VariableGroup g:
                foreach (var inner in g.Variables) { inner.Exported = g.Exported; BindStatement(scope, inner, implicitExport, lexical); }
                break;
            case ModuleDeclaration m: BindModule(scope, m, export, lexical); break;
            case ImportDeclaration imp: BindImport(lex, imp); break;
            case ImportEqualsDeclaration ie:
            {
                var sym = GetOrAdd(scope.Locals, ie.Name);
                sym.Alias = ie.RequireSpecifier != null
                    ? new AliasTarget { Specifier = ie.RequireSpecifier, Name = "=", Scope = lex }
                    : new AliasTarget { Name = ie.EntityName[0], Path = ie.EntityName, Scope = lex };
                if (export) scope.Exports[ie.Name] = sym;
                break;
            }
            case ExportNamedDeclaration en:
                foreach (var spec in en.Specifiers)
                {
                    var sym = new Symbol { Name = spec.Local };
                    sym.Alias = en.From != null
                        ? new AliasTarget { Specifier = en.From, Name = spec.Imported, Scope = lex }
                        : new AliasTarget { Name = spec.Imported, Path = new List<string> { spec.Imported }, Scope = lex };
                    scope.Exports[spec.Local] = sym;
                }
                break;
            case ExportStarDeclaration es:
                if (es.As != null)
                    scope.Exports[es.As] = new Symbol { Name = es.As, Alias = new AliasTarget { Specifier = es.From, Name = "*", Scope = lex } };
                else scope.Stars.Add(es.From);
                break;
            case ExportAssignment ea:
                if (ea.IsEntity && ea.Name.Count > 0)
                {
                    var sym = new Symbol { Name = ea.IsExportEquals ? "=" : "default", Alias = new AliasTarget { Name = ea.Name[0], Path = ea.Name, Scope = lex } };
                    if (ea.IsExportEquals) scope.ExportEquals = sym;
                    else scope.Exports["default"] = sym;
                }
                break;
            case NamespaceExport:
                break;
        }
    }

    private static void BindImport(Scope scope, ImportDeclaration imp)
    {
        if (imp.DefaultName != null)
            scope.Locals[imp.DefaultName] = new Symbol { Name = imp.DefaultName, Alias = new AliasTarget { Specifier = imp.Specifier, Name = "default", Scope = scope } };
        if (imp.Namespace != null)
            scope.Locals[imp.Namespace] = new Symbol { Name = imp.Namespace, Alias = new AliasTarget { Specifier = imp.Specifier, Name = "*", Scope = scope } };
        foreach (var n in imp.Named)
            scope.Locals[n.Local] = new Symbol { Name = n.Local, Alias = new AliasTarget { Specifier = imp.Specifier, Name = n.Imported, Scope = scope } };
    }

    private void BindModule(Scope scope, ModuleDeclaration m, bool export, Scope? lexical)
    {
        if (m.IsGlobal)
        {
            Bind(Global, m.Body, false, lexical ?? scope);
            return;
        }
        if (m.IsStringName)
        {
            if (scope.IsModule)
            {
                // Module augmentation: merged into the named module once it is loaded.
                _augmentations.Add(new KeyValuePair<ModuleDeclaration, Scope>(m, lexical ?? scope));
            }
            else
            {
                // Ambient module declaration in a script file.
                if (!_ambient.TryGetValue(m.Name, out var amb))
                {
                    amb = new Scope { IsModule = true, File = scope.File, Name = m.Name };
                    _ambient[m.Name] = amb;
                }
                Bind(amb, m.Body, false, null);
            }
            return;
        }
        // Namespace, possibly dotted: A.B.C declares nested namespaces.
        string[] parts = m.Name.Split(Seps.Dot);
        Scope current = scope;
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            var sym = GetOrAdd(current.Locals, parts[i]);
            if (sym.Declarations.Count == 0 || last) sym.Declarations.Add(new Declaration { Node = m, Scope = current });
            var ns = new Scope { Parent = i == 0 ? (lexical ?? current) : current, File = scope.File, Name = parts[i] };
            sym.Namespaces.Add(ns);
            if (i == 0 ? export : true) { if (!current.Exports.ContainsKey(parts[i])) current.Exports[parts[i]] = sym; }
            current = ns;
        }
        Bind(current, m.Body, true);
    }

    // ---- Resolution ----

    /// <summary>Finds the scope of an imported module: an ambient module of that name first, then a file.</summary>
    public Scope? ResolveModuleScope(string specifier, SourceFile from)
    {
        if (_ambient.TryGetValue(specifier, out var amb)) return amb;
        string? path = Resolver.Resolve(specifier, from.Path);
        if (path == null)
        {
            Unresolved.Add(from.Path + ": cannot resolve module '" + specifier + "'");
            return null;
        }
        var s = LoadModule(path);
        // A script file that declares `declare module "name"` (the style Svelte ships) provides the module through the ambient table.
        if (s != null && s.IsGlobal && _ambient.TryGetValue(specifier, out var provided)) return provided;
        return s;
    }

    /// <summary>Follows alias symbols to the declaration-bearing symbol; null when the target cannot be found.</summary>
    public Symbol? Resolve(Symbol? sym)
    {
        int guard = 0;
        while (sym != null && sym.Alias != null)
        {
            if (++guard > 64) return null;
            var a = sym.Alias;
            if (a.Resolved) { sym = a.Result; continue; }
            if (a.Resolving) return null;
            a.Resolving = true;
            Symbol? target;
            try { target = ResolveAliasTarget(a); }
            finally { a.Resolving = false; }
            a.Resolved = true;
            a.Result = target;
            sym = target;
        }
        return sym;
    }

    private Symbol? ResolveAliasTarget(AliasTarget a)
    {
        if (a.Specifier != null)
        {
            var module = ResolveModuleScope(a.Specifier, a.Scope.File);
            if (module == null) return null;
            if (a.Name == "*" || a.Name == "=")
            {
                // The namespace object of a module: the export= target when there is one, else a synthetic symbol over the scope.
                if (module.ExportEquals != null) return Resolve(module.ExportEquals);
                var ns = new Symbol { Name = a.Name };
                ns.Namespaces.Add(module);
                return ns;
            }
            var member = GetExport(module, a.Name);
            if (member == null && a.Name == "default" && module.ExportEquals != null) return Resolve(module.ExportEquals);
            return member;
        }
        // Local entity alias: look the first name up in the scope, then walk members.
        Symbol? cur = Lookup(a.Scope, a.Path[0]);
        if (cur == null || ReferenceEquals(cur.Alias, a)) return null;
        for (int i = 1; i < a.Path.Count && cur != null; i++) cur = GetMember(cur, a.Path[i]);
        return Resolve(cur);
    }

    /// <summary>The named export of a module scope, following <c>export *</c> and <c>export =</c>.</summary>
    public Symbol? GetExport(Scope module, string name) => GetExport(module, name, new HashSet<Scope>());

    private Symbol? GetExport(Scope module, string name, HashSet<Scope> seen)
    {
        if (!seen.Add(module)) return null;
        if (module.Exports.TryGetValue(name, out var sym)) return sym;
        if (module.ExportEquals != null)
        {
            var target = Resolve(module.ExportEquals);
            if (target != null)
            {
                var m = GetMember(target, name);
                if (m != null) return m;
            }
        }
        if (name != "default")
        {
            foreach (string from in module.Stars)
            {
                var other = ResolveModuleScope(from, module.File);
                if (other == null) continue;
                var found = GetExport(other, name, seen);
                if (found != null) return found;
            }
        }
        return null;
    }

    /// <summary>All export names of a module scope in a stable order, following <c>export *</c>.</summary>
    public List<string> GetExportNames(Scope module)
    {
        var names = new List<string>();
        var seenNames = new HashSet<string>();
        CollectExportNames(module, names, seenNames, new HashSet<Scope>());
        return names;
    }

    private void CollectExportNames(Scope module, List<string> names, HashSet<string> seenNames, HashSet<Scope> seen)
    {
        if (!seen.Add(module)) return;
        foreach (var kv in module.Exports) if (seenNames.Add(kv.Key)) names.Add(kv.Key);
        if (module.ExportEquals != null)
        {
            var t = Resolve(module.ExportEquals);
            if (t != null)
                foreach (var ns in t.Namespaces)
                    foreach (var kv in ns.Exports) if (seenNames.Add(kv.Key)) names.Add(kv.Key);
        }
        foreach (string from in module.Stars)
        {
            var other = ResolveModuleScope(from, module.File);
            if (other == null) continue;
            var tmp = new List<string>();
            CollectExportNames(other, tmp, new HashSet<string>(), seen);
            foreach (string n in tmp) if (n != "default" && seenNames.Add(n)) names.Add(n);
        }
    }

    /// <summary>A member exported from a symbol's namespaces (namespace members and module-namespace members).</summary>
    public Symbol? GetMember(Symbol sym, string name)
    {
        sym = Resolve(sym) ?? sym;
        foreach (var ns in sym.Namespaces)
        {
            var m = ns.IsModule ? GetExport(ns, name) : (ns.Exports.TryGetValue(name, out var e) ? e : null);
            if (m != null) return m;
        }
        return null;
    }

    /// <summary>Looks a name up from <paramref name="scope"/> outward to the globals.</summary>
    public Symbol? Lookup(Scope? scope, string name)
    {
        for (var s = scope; s != null; s = s.Parent)
        {
            if (s.Locals.TryGetValue(name, out var sym)) return sym;
        }
        return Global.Locals.TryGetValue(name, out var g) ? g : null;
    }

    /// <summary>Resolves a qualified name such as <c>ns.Type</c> from a scope.</summary>
    public Symbol? ResolveEntity(Scope scope, IList<string> parts)
    {
        var cur = Lookup(scope, parts[0]);
        if (cur == null) return null;
        cur = Resolve(cur);
        for (int i = 1; i < parts.Count && cur != null; i++) cur = Resolve(GetMember(cur, parts[i]));
        return cur;
    }

    /// <summary>The module scope of an already known file path (the generator's entry points).</summary>
    public Scope? ModuleScopeOf(string path) => LoadModule(path);

    /// <summary>The package that owns a file, by its path.</summary>
    public static string? PackageOf(string path) => ModuleResolver.PackageNameOf(path);
}
