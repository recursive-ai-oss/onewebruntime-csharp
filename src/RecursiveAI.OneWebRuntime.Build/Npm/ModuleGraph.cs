using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneWebRuntime.Build.Js;

namespace RecursiveAI.OneWebRuntime.Build.Npm;

/// <summary>A package unpacked in memory.</summary>
internal sealed class LoadedPackage : IDisposable
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    public required SortedDictionary<string, byte[]> Files { get; init; }

    public required PackageManifest Manifest { get; init; }

    /// <summary>Dependency name to the key (<c>name@version</c>) of the package it resolved to.</summary>
    public Dictionary<string, string> Deps { get; } = new(StringComparer.Ordinal);

    public bool IsRoot { get; set; }

    public string Key => Name + "@" + Version;

    public Dictionary<string, string?>? NormalizedBrowserMap { get; set; }

    public void Dispose() => Manifest.Dispose();
}

/// <summary>What the graph learned about one emitted module.</summary>
internal sealed class ModuleInfo
{
    public bool InProgress { get; set; } = true;

    public string Kind { get; set; } = "raw"; // esm | cjs | raw

    public IReadOnlyList<string> Names { get; set; } = [];

    public Func<IReadOnlyList<string>>? ReExportedNames { get; set; }
}

/// <summary>
/// Walks the modules a build can reach, converts CommonJS, and records the import map. Starting points are the files each root
/// package exports; from there every static import, literal <c>import()</c>, literal <c>require</c>, <c>new URL(..., import.meta.url)</c>
/// and CSS <c>url()</c> that names a file in the package or a dependency pulls that file in, and nothing else is emitted.
/// </summary>
internal sealed class ModuleGraph
{
    internal const string EmptyModulePath = "_owr/empty.js";
    private const string EmptyModuleSource = "export default {};\nexport const __owr_exports = {};\n";

    private static readonly HashSet<string> NodeBuiltins = new(StringComparer.Ordinal)
    {
        "assert", "async_hooks", "buffer", "child_process", "cluster", "console", "constants", "crypto", "dgram", "diagnostics_channel", "dns", "domain",
        "events", "fs", "http", "http2", "https", "inspector", "module", "net", "os", "path", "perf_hooks", "process", "punycode", "querystring",
        "readline", "repl", "stream", "string_decoder", "sys", "timers", "tls", "trace_events", "tty", "url", "util", "v8", "vm", "wasi", "worker_threads", "zlib",
    };

    private readonly Dictionary<string, LoadedPackage> _packages;
    private readonly DiagnosticBag _diag;
    private readonly string _environment;
    private readonly string _baseUrl;
    private readonly HashSet<string> _importConditions;
    private readonly HashSet<string> _requireConditions;
    private readonly Dictionary<string, ModuleInfo> _modules = new(StringComparer.Ordinal);
    private readonly Queue<(LoadedPackage Pkg, string Path)> _pending = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    public ModuleGraph(Dictionary<string, LoadedPackage> packages, DiagnosticBag diagnostics, string environment, string baseUrl)
    {
        _packages = packages;
        _diag = diagnostics;
        _environment = environment;
        _baseUrl = baseUrl;
        _importConditions = new HashSet<string>(StringComparer.Ordinal) { "browser", "import", "module", environment };
        _requireConditions = new HashSet<string>(StringComparer.Ordinal) { "browser", "require", "module", environment };
    }

    /// <summary>Archive path (no leading slash) to bytes.</summary>
    public SortedDictionary<string, byte[]> Output { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, string> Imports { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, SortedDictionary<string, string>> Scopes { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, PackageSummary> Summaries { get; } = new(StringComparer.Ordinal);

    private string ArchiveRoot => _baseUrl.TrimStart('/');

    private string UrlFor(LoadedPackage p, string file) => _baseUrl + p.Key + "/" + file;

    private string ScopeKey(LoadedPackage p) => _baseUrl + p.Key + "/";

    private PackageSummary SummaryOf(LoadedPackage p)
    {
        if (!Summaries.TryGetValue(p.Key, out PackageSummary? s))
        {
            Summaries[p.Key] = s = new PackageSummary { Name = p.Name, Version = p.Version };
        }

        return s;
    }

    /// <summary>
    /// Points the root's bare specifier at <paramref name="entry"/> (a path relative to the package), as the <c>Entry</c> metadata of a <c>JsPackage</c> item asks;
    /// the other subpaths keep the mapping their <c>exports</c> give.
    /// </summary>
    public void SetEntry(LoadedPackage p, string entry)
    {
        string? file = PkgPath.Normalize(entry);
        if (file is null || !p.Files.ContainsKey(file) || !IsEmittable(file))
        {
            throw new NpmBuildException("OWRN051", p.Key + ": the Entry '" + entry + "' is not a file of the package.");
        }

        Imports[p.Name] = UrlFor(p, file);
        Seed(p, file);
    }

    /// <summary>
    /// Embeds the files of <paramref name="p"/> that match <paramref name="globs"/> (<c>;</c>-separated, relative to the package root, <c>*</c> within a
    /// directory, <c>**</c> across directories, <c>?</c> one character), as the <c>Assets</c> metadata of a <c>JsPackage</c> item asks. Files of any
    /// type are served as they are; JavaScript among them is converted like any module. A pattern that matches nothing is an error.
    /// </summary>
    public void AddAssets(LoadedPackage p, string globs)
    {
        foreach (string raw in globs.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string glob = raw.Replace('\\', '/').TrimStart('/');
            if (glob.StartsWith("./", StringComparison.Ordinal))
            {
                glob = glob[2..];
            }

            var pattern = new System.Text.RegularExpressions.Regex("^" + GlobToRegex(glob) + "$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);
            int matched = 0;
            foreach (string file in p.Files.Keys)
            {
                if (!file.Contains("node_modules/", StringComparison.Ordinal) && pattern.IsMatch(file))
                {
                    matched++;
                    Seed(p, file);
                }
            }

            if (matched == 0)
            {
                throw new NpmBuildException("OWRN052", p.Key + ": the Assets pattern '" + raw + "' matches no file of the package.");
            }
        }

        RunPending();
    }

    private static string GlobToRegex(string glob)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            if (c == '*')
            {
                if (i + 1 < glob.Length && glob[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < glob.Length && glob[i + 1] == '/')
                    {
                        i++;
                        sb.Append("(?:.*/)?");
                    }
                    else
                    {
                        sb.Append(".*");
                    }
                }
                else
                {
                    sb.Append("[^/]*");
                }
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(System.Text.RegularExpressions.Regex.Escape(c.ToString()));
            }
        }

        return sb.ToString();
    }

    /// <summary>Makes the root packages known before any file is visited: an import that a package does not declare falls back to a root, as hoisting would make it resolvable.</summary>
    public void RegisterRoots(IEnumerable<LoadedPackage> roots)
    {
        foreach (LoadedPackage r in roots)
        {
            _rootsByName[r.Name] = r;
        }
    }

    private readonly Dictionary<string, LoadedPackage> _rootsByName = new(StringComparer.Ordinal);

    /// <summary>Adds a root package: every export becomes an entry of the top-level import map and is emitted.</summary>
    public void AddRoot(LoadedPackage p)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (p.Manifest.Exports is JsonElement exports)
        {
            foreach (HashSet<string> conditions in new[] { _importConditions, _requireConditions })
            {
                foreach (var (sub, target, isPattern) in ExportsResolver.Expand(exports, conditions, p.Files.Keys))
                {
                    string? file = PkgPath.Normalize(target);
                    if (file is null || !p.Files.ContainsKey(file) || !IsEmittable(file) || !seen.Add(sub))
                    {
                        continue;
                    }

                    // A pattern such as "./locales/*" also matches the CommonJS twin of every module; the ES module is enough.
                    if (isPattern && file.EndsWith(".cjs", StringComparison.Ordinal) && (p.Files.ContainsKey(file[..^4] + ".js") || p.Files.ContainsKey(file[..^4] + ".mjs")))
                    {
                        continue;
                    }

                    Imports[p.Name + sub[1..]] = UrlFor(p, file);
                    Seed(p, file);
                }
            }
        }
        else
        {
            string? entry = LegacyEntry(p);
            if (entry is not null)
            {
                Imports[p.Name] = UrlFor(p, entry);
                Seed(p, entry);
            }

            Imports[p.Name + "/"] = ScopeKey(p);
            foreach (string f in p.Files.Keys)
            {
                if (IsWebFile(f))
                {
                    Seed(p, f);
                }
            }
        }

        RunPending();
    }

    /// <summary>Files an export may name: anything but declarations, source maps, docs and vendored trees.</summary>
    private static bool IsEmittable(string f) =>
        !f.EndsWith(".d.ts", StringComparison.Ordinal) && !f.EndsWith(".d.mts", StringComparison.Ordinal) && !f.EndsWith(".d.cts", StringComparison.Ordinal)
        && !f.EndsWith(".map", StringComparison.Ordinal) && !f.EndsWith(".md", StringComparison.Ordinal) && !f.Contains("node_modules/", StringComparison.Ordinal);

    private static bool IsWebFile(string f) =>
        !f.EndsWith(".d.ts", StringComparison.Ordinal) && !f.EndsWith(".d.mts", StringComparison.Ordinal) && !f.EndsWith(".d.cts", StringComparison.Ordinal)
        && !f.EndsWith(".map", StringComparison.Ordinal) && !f.EndsWith(".md", StringComparison.Ordinal) && !f.EndsWith(".ts", StringComparison.Ordinal) && !f.EndsWith(".tsx", StringComparison.Ordinal)
        && !f.Contains("node_modules/", StringComparison.Ordinal) && !f.StartsWith("test/", StringComparison.Ordinal) && !f.StartsWith("tests/", StringComparison.Ordinal)
        && (f.EndsWith(".js", StringComparison.Ordinal) || f.EndsWith(".mjs", StringComparison.Ordinal) || f.EndsWith(".cjs", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal) || f.EndsWith(".css", StringComparison.Ordinal));

    private void Seed(LoadedPackage p, string path) => _pending.Enqueue((p, path));

    private void RunPending()
    {
        while (_pending.Count > 0)
        {
            var (p, path) = _pending.Dequeue();
            Visit(p, path);
        }
    }

    /// <summary>Emits the stub used for modules a package's <c>browser</c> field maps to <c>false</c>, when something referenced it.</summary>
    public void FinishStubs()
    {
        if (_emptyUsed)
        {
            Output[ArchiveRoot + EmptyModulePath] = Encoding.UTF8.GetBytes(EmptyModuleSource);
        }
    }

    private bool _emptyUsed;

    private ModuleInfo Visit(LoadedPackage p, string path)
    {
        string id = p.Key + "/" + path;
        if (_modules.TryGetValue(id, out ModuleInfo? done))
        {
            return done;
        }

        var info = new ModuleInfo();
        _modules[id] = info;
        byte[] bytes = p.Files[path];
        PackageSummary sum = SummaryOf(p);
        string archivePath = ArchiveRoot + p.Key + "/" + path;
        if (path.EndsWith(".js", StringComparison.Ordinal) || path.EndsWith(".mjs", StringComparison.Ordinal) || path.EndsWith(".cjs", StringComparison.Ordinal))
        {
            ProcessJs(p, path, bytes, info, archivePath, sum);
        }
        else
        {
            if (path.EndsWith(".css", StringComparison.Ordinal))
            {
                ScanCss(p, path, Encoding.UTF8.GetString(bytes));
            }

            Output[archivePath] = bytes;
            sum.AssetsEmitted++;
            sum.Bytes += bytes.Length;
        }

        info.InProgress = false;
        return info;
    }

    private void ProcessJs(LoadedPackage p, string path, byte[] bytes, ModuleInfo info, string archivePath, PackageSummary sum)
    {
        string label = p.Key + "/" + path;
        string text = Encoding.UTF8.GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        if (text.StartsWith("#!", StringComparison.Ordinal))
        {
            text = "//" + text;
        }

        text = EnvFolder.Apply(text, label, _environment);
        JsSource.Parsed? parsed = JsSource.Parse(text, label, p.Manifest.Type);
        if (parsed is null)
        {
            _diag.Warn("OWRN041", "The file does not parse as an ES module or a script and is embedded unchanged.", label);
            Output[archivePath] = bytes;
            sum.ModulesEmitted++;
            sum.Bytes += bytes.Length;
            return;
        }

        string output;
        if (parsed.IsModule)
        {
            info.Kind = "esm";
            output = ProcessEsm(p, path, parsed, info);
        }
        else
        {
            info.Kind = "cjs";
            var host = new Host(this, p, path, label, parsed);
            CjsResult r = CjsConverter.Convert(parsed, UrlFor(p, path), host);
            output = r.Code;
            info.Names = r.ExportNames;
            sum.ModulesConverted++;
        }

        byte[] outBytes = Encoding.UTF8.GetBytes(output);
        Output[archivePath] = outBytes;
        sum.ModulesEmitted++;
        sum.Bytes += outBytes.Length;
    }

    // ---- ES modules ----

    private string ProcessEsm(LoadedPackage p, string path, JsSource.Parsed parsed, ModuleInfo info)
    {
        string label = p.Key + "/" + path;
        string text = parsed.Text;
        var edits = new TextEdits();
        var starSources = new List<string>();
        var names = new SortedSet<string>(StringComparer.Ordinal);

        void Specifier(StringLiteral lit)
        {
            string? rewritten = ResolveSpecifier(p, path, lit.Value, label, JsSource.Line(parsed.Result, lit.Start));
            if (rewritten is not null && rewritten != lit.Value)
            {
                edits.Replace(lit.Start, lit.End, CjsConverter.Quote(rewritten));
            }
        }

        foreach (Node n in parsed.Result.Program.Body)
        {
            switch (n)
            {
                case ImportDeclaration i:
                    Specifier(i.Source);
                    break;
                case ExportAllDeclaration ea:
                    Specifier(ea.Source);
                    if (ea.Exported is null)
                    {
                        starSources.Add(ea.Source.Value);
                    }
                    else if (ea.Exported is Identifier ei)
                    {
                        names.Add(ei.Name);
                    }

                    break;
                case ExportNamedDeclaration en:
                    if (en.Source is not null)
                    {
                        Specifier(en.Source);
                    }

                    foreach (ExportSpecifier s in en.Specifiers)
                    {
                        if (s.Exported is Identifier xi)
                        {
                            names.Add(xi.Name);
                        }
                        else if (s.Exported is StringLiteral xs)
                        {
                            names.Add(xs.Value);
                        }
                    }

                    CollectDeclared(en.Declaration, names);
                    break;
                case ExportDefaultDeclaration:
                    names.Add("default");
                    break;
            }
        }

        // Dynamic imports with a literal specifier and asset references anywhere in the file.
        bool hasDynamic = text.Contains("import(", StringComparison.Ordinal) || text.Contains("import (", StringComparison.Ordinal);
        bool hasUrl = text.Contains("import.meta.url", StringComparison.Ordinal);
        if (hasDynamic || hasUrl)
        {
            AstWalker.Walk(parsed.Result.Program, n =>
            {
                if (n is ImportCall { Source: StringLiteral dl })
                {
                    Specifier(dl);
                }
                else if (hasUrl && n is NewExpression { Callee: Identifier { Name: "URL" }, Arguments: [StringLiteral rel, MemberExpression { Object: MetaProperty { Meta: "import" }, Property: Identifier { Name: "url" } }] }
                         && (rel.Value.StartsWith("./", StringComparison.Ordinal) || rel.Value.StartsWith("../", StringComparison.Ordinal)))
                {
                    string? target = PkgPath.Resolve(path, rel.Value);
                    if (target is not null && p.Files.ContainsKey(target))
                    {
                        Seed(p, target);
                    }
                }

                return true;
            });
        }

        names.Remove("default");
        info.Names = [.. names];
        if (starSources.Count > 0)
        {
            var baseNames = info.Names;
            info.ReExportedNames = () =>
            {
                var all = new SortedSet<string>(baseNames, StringComparer.Ordinal);
                foreach (string s in starSources)
                {
                    ModuleInfo? target = TargetInfo(p, path, s);
                    if (target is not null)
                    {
                        foreach (string nm in NamesOf(target))
                        {
                            all.Add(nm);
                        }
                    }
                }

                return [.. all];
            };
        }

        return edits.Count == 0 ? text : edits.Apply(text);
    }

    private ModuleInfo? TargetInfo(LoadedPackage p, string fromPath, string spec)
    {
        (LoadedPackage Pkg, string Path)? t = LocateTarget(p, fromPath, spec, quiet: true);
        return t is null ? null : Visit(t.Value.Pkg, t.Value.Path);
    }

    private static IReadOnlyList<string> NamesOf(ModuleInfo m) => m.InProgress ? [] : m.ReExportedNames?.Invoke() ?? m.Names;

    private static void CollectDeclared(Node? decl, SortedSet<string> names)
    {
        switch (decl)
        {
            case VariableDeclaration v:
                foreach (VariableDeclarator d in v.Declarations)
                {
                    CollectBinding(d.Id, names);
                }

                break;
            case FunctionDeclaration { Function.Id: { } fid }:
                names.Add(fid.Name);
                break;
            case ClassDeclaration { Class.Id: { } cid }:
                names.Add(cid.Name);
                break;
        }
    }

    private static void CollectBinding(Node? n, SortedSet<string> names)
    {
        switch (n)
        {
            case Identifier i:
                names.Add(i.Name);
                break;
            case AssignmentPattern a:
                CollectBinding(a.Left, names);
                break;
            case RestElement r:
                CollectBinding(r.Argument, names);
                break;
            case ArrayPattern ap:
                foreach (Node? e in ap.Elements)
                {
                    CollectBinding(e, names);
                }

                break;
            case ObjectPattern op:
                foreach (Node pr in op.Properties)
                {
                    CollectBinding(pr is Property p ? p.Value : pr, names);
                }

                break;
        }
    }

    // ---- resolution ----

    /// <summary>
    /// Resolves a specifier written in an ES module. Relative specifiers that need an extension or an index file are rewritten to the exact file;
    /// bare specifiers are recorded in the importing package's scope. Returns the specifier to write (possibly unchanged).
    /// </summary>
    private string? ResolveSpecifier(LoadedPackage p, string fromPath, string spec, string label, int line)
    {
        if (spec.StartsWith("./", StringComparison.Ordinal) || spec.StartsWith("../", StringComparison.Ordinal) || spec.StartsWith('/'))
        {
            string? joined = PkgPath.Resolve(fromPath, spec);
            string? file = joined is null ? null : ResolveFilePath(p, joined);
            if (file is null)
            {
                _diag.Warn("OWRN042", "Cannot find '" + spec + "' in the package.", label, line);
                return spec;
            }

            if (file == EmptyModulePath)
            {
                _emptyUsed = true;
                return _baseUrl + EmptyModulePath;
            }

            Seed(p, file);
            return PkgPath.Relative(fromPath, file);
        }

        if (spec.StartsWith("data:", StringComparison.Ordinal) || spec.StartsWith("http:", StringComparison.Ordinal) || spec.StartsWith("https:", StringComparison.Ordinal) || spec.StartsWith("blob:", StringComparison.Ordinal))
        {
            return spec;
        }

        (LoadedPackage Pkg, string Path)? t = LocateTarget(p, fromPath, spec, quiet: false, label, line);
        if (t is null)
        {
            return spec;
        }

        AddScope(p, spec, UrlOf(t.Value));
        Seed(t.Value.Pkg, t.Value.Path);
        return spec;
    }

    private string UrlOf((LoadedPackage Pkg, string Path) t) => t.Path == EmptyModulePath ? _baseUrl + EmptyModulePath : UrlFor(t.Pkg, t.Path);

    private void AddScope(LoadedPackage p, string spec, string url)
    {
        string key = ScopeKey(p);
        if (!Scopes.TryGetValue(key, out SortedDictionary<string, string>? m))
        {
            Scopes[key] = m = new SortedDictionary<string, string>(StringComparer.Ordinal);
        }

        m[spec] = url;
    }

    /// <summary>Finds the package and file a bare or <c>#</c> specifier refers to, from a file of package <paramref name="p"/>.</summary>
    private (LoadedPackage Pkg, string Path)? LocateTarget(LoadedPackage p, string fromPath, string spec, bool quiet, string? label = null, int line = 0)
    {
        label ??= p.Key + "/" + fromPath;
        if (spec.StartsWith("./", StringComparison.Ordinal) || spec.StartsWith("../", StringComparison.Ordinal))
        {
            string? joined = PkgPath.Resolve(fromPath, spec);
            string? file = joined is null ? null : ResolveFilePath(p, joined);
            return file is null ? null : (p, file);
        }

        // package.json "browser" object: a module replaced by another or by an empty module.
        Dictionary<string, string?> bmap = BrowserMapOf(p);
        if (bmap.TryGetValue(spec, out string? replacement))
        {
            if (replacement is null)
            {
                _emptyUsed = true;
                return (p, EmptyModulePath);
            }

            spec = replacement;
            if (spec.StartsWith("./", StringComparison.Ordinal))
            {
                string? f = ResolveFilePath(p, PkgPath.Normalize(spec) ?? spec);
                return f is null ? null : (p, f);
            }
        }

        if (spec.StartsWith('#'))
        {
            if (p.Manifest.Imports is JsonElement imports)
            {
                string? target = ExportsResolver.ResolveImport(imports, spec, _importConditions) ?? ExportsResolver.ResolveImport(imports, spec, _requireConditions);
                if (target is not null)
                {
                    if (target.StartsWith("./", StringComparison.Ordinal))
                    {
                        string? file = PkgPath.Normalize(target);
                        if (file is not null && p.Files.ContainsKey(file))
                        {
                            return (p, file);
                        }
                    }
                    else
                    {
                        return LocateTarget(p, fromPath, target, quiet, label, line);
                    }
                }
            }

            if (!quiet)
            {
                _diag.Warn("OWRN042", "The private import '" + spec + "' is not defined in package.json.", label, line);
            }

            return null;
        }

        SplitSpecifier(spec, out string name, out string subpath);
        LoadedPackage? target2 = null;
        if (name == p.Name && p.Manifest.Exports is not null)
        {
            target2 = p; // self-reference through "exports"
        }
        else if (p.Deps.TryGetValue(name, out string? key) && _packages.TryGetValue(key, out LoadedPackage? dep))
        {
            target2 = dep;
        }

        if (target2 is null && _rootsByName.TryGetValue(name, out LoadedPackage? hoisted))
        {
            target2 = hoisted;
        }

        if (target2 is null)
        {
            bool builtin = spec.StartsWith("node:", StringComparison.Ordinal) || NodeBuiltins.Contains(name);
            if (!quiet)
            {
                if (builtin)
                {
                    if (_warned.Add("b " + p.Key + " " + name))
                    {
                        _diag.Add("OWRN043", BuildSeverity.Info, "The Node.js built-in module '" + spec + "' is not available in the browser; requiring it throws and importing it fails.", label, line);
                    }
                }
                else if (_warned.Add("u " + p.Key + " " + spec))
                {
                    _diag.Warn("OWRN042", "'" + spec + "' is not a dependency of " + p.Key + " and cannot be resolved.", label, line);
                }
            }

            return null;
        }

        string? entry = ResolveEntry(target2, subpath);
        if (entry is null)
        {
            if (!quiet)
            {
                _diag.Warn("OWRN050", "'" + spec + "' is not exported by " + target2.Key + " for the browser conditions.", label, line);
            }

            return null;
        }

        return (target2, entry);
    }

    private static void SplitSpecifier(string spec, out string name, out string subpath)
    {
        int slash = spec.StartsWith('@') ? spec.IndexOf('/', spec.IndexOf('/', StringComparison.Ordinal) + 1) : spec.IndexOf('/', StringComparison.Ordinal);
        if (spec.StartsWith('@') && spec.IndexOf('/', StringComparison.Ordinal) < 0)
        {
            slash = -1;
        }

        if (slash < 0)
        {
            name = spec;
            subpath = ".";
        }
        else
        {
            name = spec[..slash];
            subpath = "." + spec[slash..];
        }
    }

    /// <summary>The file of <paramref name="t"/> that <paramref name="subpath"/> (<c>.</c> or <c>./x</c>) names.</summary>
    private string? ResolveEntry(LoadedPackage t, string subpath)
    {
        if (t.Manifest.Exports is JsonElement exports)
        {
            string? r = ExportsResolver.ResolveExport(exports, subpath, _importConditions) ?? ExportsResolver.ResolveExport(exports, subpath, _requireConditions);
            string? file = r is null ? null : PkgPath.Normalize(r);
            return file is not null && t.Files.ContainsKey(file) ? file : null;
        }

        if (subpath == ".")
        {
            return LegacyEntry(t);
        }

        string? rel = PkgPath.Normalize(subpath);
        return rel is null ? null : ResolveFilePath(t, rel);
    }

    /// <summary>The entry of a package without <c>exports</c>: the <c>browser</c> string, <c>module</c>, <c>main</c>, then <c>index.js</c>.</summary>
    private string? LegacyEntry(LoadedPackage t)
    {
        foreach (string? candidate in new[] { t.Manifest.BrowserEntry, t.Manifest.ModuleField, t.Manifest.Main, "index" })
        {
            if (candidate is null)
            {
                continue;
            }

            string? rel = PkgPath.Normalize(candidate);
            string? file = rel is null ? null : ResolveFilePath(t, rel);
            if (file is not null)
            {
                return file;
            }
        }

        return null;
    }

    private static Dictionary<string, string?> BrowserMapOf(LoadedPackage p)
    {
        if (p.NormalizedBrowserMap is null)
        {
            var m = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (k, v) in p.Manifest.BrowserMap)
            {
                m[k] = v;
            }

            p.NormalizedBrowserMap = m;
        }

        return p.NormalizedBrowserMap;
    }

    /// <summary>Node's file-or-directory lookup (LOAD_AS_FILE, LOAD_AS_DIRECTORY) inside a package, then the <c>browser</c> file map.</summary>
    internal string? ResolveFilePath(LoadedPackage p, string path)
    {
        string? found = LoadAsFile(p, path) ?? LoadAsDirectory(p, path);
        if (found is null)
        {
            return null;
        }

        Dictionary<string, string?> map = BrowserMapOf(p);
        if (map.Count > 0)
        {
            foreach (string probe in new[] { "./" + found, "./" + (found.EndsWith(".js", StringComparison.Ordinal) ? found[..^3] : found), found })
            {
                if (map.TryGetValue(probe, out string? repl))
                {
                    if (repl is null)
                    {
                        _emptyUsed = true;
                        return EmptyModulePath;
                    }

                    string? n = PkgPath.Normalize(repl);
                    string? mapped = n is null ? null : LoadAsFile(p, n) ?? LoadAsDirectory(p, n);
                    if (mapped is not null)
                    {
                        return mapped;
                    }
                }
            }
        }

        return found;
    }

    private static string? LoadAsFile(LoadedPackage p, string path)
    {
        if (path.Length > 0 && p.Files.ContainsKey(path))
        {
            return path;
        }

        foreach (string ext in new[] { ".js", ".json", ".mjs", ".cjs" })
        {
            if (p.Files.ContainsKey(path + ext))
            {
                return path + ext;
            }
        }

        return null;
    }

    private static string? LoadAsDirectory(LoadedPackage p, string dir)
    {
        string prefix = dir.Length == 0 ? "" : dir + "/";
        string manifestPath = prefix + "package.json";
        if (p.Files.TryGetValue(manifestPath, out byte[]? json) && dir.Length > 0)
        {
            try
            {
                using PackageManifest m = PackageManifest.Parse(json);
                if (m.Main is string main && PkgPath.Resolve(prefix + "x", main) is string mp)
                {
                    string? f = LoadAsFile(p, mp) ?? LoadAsFile(p, mp + "/index");
                    if (f is not null)
                    {
                        return f;
                    }
                }
            }
            catch (NpmBuildException)
            {
                // fall through to index.js
            }
        }

        foreach (string idx in new[] { "index.js", "index.json", "index.mjs" })
        {
            if (p.Files.ContainsKey(prefix + idx))
            {
                return prefix + idx;
            }
        }

        return null;
    }

    // ---- CSS ----

    private void ScanCss(LoadedPackage p, string path, string css)
    {
        int i = 0;
        while (i < css.Length)
        {
            int u = css.IndexOf("url(", i, StringComparison.OrdinalIgnoreCase);
            int im = css.IndexOf("@import", i, StringComparison.OrdinalIgnoreCase);
            string? rel = null;
            if (u >= 0 && (im < 0 || u < im))
            {
                int s = u + 4;
                int e = css.IndexOf(')', s);
                if (e < 0)
                {
                    break;
                }

                rel = css[s..e].Trim().Trim('"', '\'');
                i = e + 1;
            }
            else if (im >= 0)
            {
                int s = im + 7;
                while (s < css.Length && char.IsWhiteSpace(css[s]))
                {
                    s++;
                }

                if (s < css.Length && css[s] is '"' or '\'')
                {
                    int e = css.IndexOf(css[s], s + 1);
                    if (e < 0)
                    {
                        break;
                    }

                    rel = css[(s + 1)..e];
                    i = e + 1;
                }
                else
                {
                    i = s;
                }
            }
            else
            {
                break;
            }

            if (string.IsNullOrEmpty(rel) || rel.Contains(':', StringComparison.Ordinal) || rel.StartsWith('#') || rel.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            int q = rel.IndexOfAny(['?', '#']);
            if (q >= 0)
            {
                rel = rel[..q];
            }

            string? target = PkgPath.Resolve(path, rel);
            if (target is not null && p.Files.ContainsKey(target))
            {
                Seed(p, target);
            }
        }
    }

    // ---- CommonJS host ----

    private sealed class Host : ICjsHost
    {
        private readonly ModuleGraph _g;
        private readonly LoadedPackage _p;
        private readonly string _path;
        private readonly string _label;
        private readonly JsSource.Parsed _parsed;

        public Host(ModuleGraph g, LoadedPackage p, string path, string label, JsSource.Parsed parsed)
        {
            _g = g;
            _p = p;
            _path = path;
            _label = label;
            _parsed = parsed;
        }

        public void DynamicRequire(int line) =>
            _g._diag.Warn("OWRN040", "A require call whose argument is not a string literal cannot be bundled; it throws when run.", _label, line);

        public CjsTarget? ResolveRequire(string spec, int line)
        {
            _ = _parsed;
            if (spec.StartsWith("./", StringComparison.Ordinal) || spec.StartsWith("../", StringComparison.Ordinal) || spec == "." || spec == "..")
            {
                string? joined = PkgPath.Resolve(_path, spec == "." ? "./" : spec == ".." ? "../" : spec);
                string? file = joined is null ? null : _g.ResolveFilePath(_p, joined);
                if (file is null)
                {
                    _g._diag.Warn("OWRN042", "Cannot find '" + spec + "' in the package; the require throws when run.", _label, line);
                    return null;
                }

                if (file == EmptyModulePath)
                {
                    return new CjsTarget(_g._baseUrl + EmptyModulePath, () => []);
                }

                if (file.EndsWith(".json", StringComparison.Ordinal))
                {
                    string sidecar = file + ".owr.js";
                    _g.EmitJsonModule(_p, file, sidecar);
                    return new CjsTarget(PkgPath.Relative(_path, sidecar), () => []);
                }

                _g.Seed(_p, file);
                return new CjsTarget(PkgPath.Relative(_path, file), () => NamesOf(_g.Visit(_p, file)));
            }

            (LoadedPackage Pkg, string Path)? t = _g.LocateTarget(_p, _path, spec, quiet: false, _label, line);
            if (t is null)
            {
                return null;
            }

            _g.AddScope(_p, spec, _g.UrlOf(t.Value));
            if (t.Value.Path == EmptyModulePath)
            {
                return new CjsTarget(spec, () => []);
            }

            if (t.Value.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                // A JSON file reached through a package specifier: serve its module form.
                string sidecar = t.Value.Path + ".owr.js";
                _g.EmitJsonModule(t.Value.Pkg, t.Value.Path, sidecar);
                _g.AddScope(_p, spec, _g.UrlFor(t.Value.Pkg, sidecar));
                return new CjsTarget(spec, () => []);
            }

            _g.Seed(t.Value.Pkg, t.Value.Path);
            (LoadedPackage Pkg, string Path) tv = t.Value;
            return new CjsTarget(spec, () => NamesOf(_g.Visit(tv.Pkg, tv.Path)));
        }
    }

    private void EmitJsonModule(LoadedPackage p, string jsonPath, string sidecar)
    {
        string archive = ArchiveRoot + p.Key + "/" + sidecar;
        if (Output.ContainsKey(archive))
        {
            return;
        }

        string json = Encoding.UTF8.GetString(p.Files[jsonPath]).TrimStart('\uFEFF').Replace("\u2028", "\\u2028", StringComparison.Ordinal).Replace("\u2029", "\\u2029", StringComparison.Ordinal);
        byte[] code = Encoding.UTF8.GetBytes("const __owr_json = " + json.Trim() + ";\nexport default __owr_json;\nexport { __owr_json as __owr_exports };\n");
        Output[archive] = code;
        SummaryOf(p).ModulesEmitted++;
        SummaryOf(p).Bytes += code.Length;
    }

    internal static string Describe(PackageSummary s) =>
        s.Name + "@" + s.Version + ": " + s.ModulesEmitted.ToString(CultureInfo.InvariantCulture) + " modules (" + s.ModulesConverted.ToString(CultureInfo.InvariantCulture) + " converted), " + s.AssetsEmitted.ToString(CultureInfo.InvariantCulture) + " assets";

    /// <summary>Drains work queued by resolution after <see cref="AddRoot"/> calls.</summary>
    public void Complete()
    {
        RunPending();
        FinishStubs();
    }
}
