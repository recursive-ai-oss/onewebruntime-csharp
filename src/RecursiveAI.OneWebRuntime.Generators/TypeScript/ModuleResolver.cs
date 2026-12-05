using System;
using RecursiveAI.OneWebRuntime.Generators;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Generators.Json;

namespace RecursiveAI.OneWebRuntime.Generators.TypeScript;

/// <summary>Read access to the files a package resolution touches. Paths use '/' and are absolute within the provider.</summary>
internal interface IFileProvider
{
    /// <summary>The file's text, or null when it does not exist.</summary>
    string? ReadFile(string path);

    /// <summary>True when the file exists.</summary>
    bool FileExists(string path);
}

/// <summary>A file provider over an in-memory table, which is what the source generator uses (it only sees AdditionalFiles).</summary>
internal sealed class DictionaryFileProvider : IFileProvider
{
    private readonly Dictionary<string, string> _files;

    public DictionaryFileProvider(Dictionary<string, string> files) { _files = files; }

    public string? ReadFile(string path) => _files.TryGetValue(path, out string? t) ? t : null;

    public bool FileExists(string path) => _files.ContainsKey(path);
}

/// <summary>
/// Module resolution as the TypeScript handbook describes it for Node-style packages: relative paths with
/// extension substitution, <c>node_modules</c> lookup walking up the tree, <c>package.json</c> "exports" with the
/// "types" condition first, then "types"/"typings", "main", an index file, and finally the <c>@types</c> scope.
/// </summary>
internal sealed class ModuleResolver
{
    private readonly IFileProvider _files;
    private readonly Dictionary<string, JsonValue?> _packageJson = new Dictionary<string, JsonValue?>();

    /// <summary>The export conditions honoured, in the order a declaration consumer prefers.</summary>
    private static readonly HashSet<string> Conditions = new HashSet<string> { "types", "import", "node", "default", "module", "require", "browser" };

    public ModuleResolver(IFileProvider files) { _files = files; }

    /// <summary>Resolves an import specifier written in <paramref name="fromFile"/> to a declaration file path, or null.</summary>
    public string? Resolve(string specifier, string fromFile)
    {
        if (specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal) || specifier == "." || specifier == "..")
            return ResolveFileOrDirectory(Combine(Dir(fromFile), specifier));
        if (specifier.StartsWith("/", StringComparison.Ordinal)) return ResolveFileOrDirectory(Normalize(specifier));
        SplitPackage(specifier, out string pkg, out string sub);
        string dir = Dir(fromFile);
        while (true)
        {
            string nm = dir.Length == 0 ? "node_modules" : dir + "/node_modules";
            string? r = ResolveInPackageDir(nm + "/" + pkg, sub);
            if (r != null) return r;
            string typesPkg = pkg.StartsWith("@", StringComparison.Ordinal) ? "@types/" + pkg.Substring(1).Replace("/", "__") : "@types/" + pkg;
            r = ResolveInPackageDir(nm + "/" + typesPkg, sub);
            if (r != null) return r;
            if (dir.Length == 0) return null;
            int slash = dir.LastIndexOf('/');
            dir = slash <= 0 ? "" : dir.Substring(0, slash);
        }
    }

    /// <summary>The package name that owns a file, by the nearest enclosing node_modules segment; null for files outside node_modules.</summary>
    public static string? PackageNameOf(string path)
    {
        int i = path.LastIndexOf("/node_modules/", StringComparison.Ordinal);
        if (i < 0) return null;
        string rest = path.Substring(i + "/node_modules/".Length);
        string[] parts = rest.Split(Seps.Slash);
        if (parts.Length == 0) return null;
        if (parts[0].StartsWith("@", StringComparison.Ordinal) && parts.Length > 1) return parts[0] + "/" + parts[1];
        return parts[0];
    }

    private static void SplitPackage(string spec, out string pkg, out string sub)
    {
        string[] parts = spec.Split(Seps.Slash);
        int n = spec.StartsWith("@", StringComparison.Ordinal) && parts.Length > 1 ? 2 : 1;
        pkg = string.Join("/", parts, 0, n);
        sub = parts.Length > n ? "./" + string.Join("/", parts, n, parts.Length - n) : ".";
    }

    /// <summary>The parsed package.json of a package directory, or null.</summary>
    public JsonValue? PackageJson(string packageDir)
    {
        if (_packageJson.TryGetValue(packageDir, out var cached)) return cached;
        JsonValue? v = null;
        string? text = _files.ReadFile(packageDir + "/package.json");
        if (text != null) v = JsonReader.Parse(text, out _);
        _packageJson[packageDir] = v;
        return v;
    }

    private string? ResolveInPackageDir(string packageDir, string sub)
    {
        var pj = PackageJson(packageDir);
        if (pj == null)
        {
            // A package directory without a manifest (rare): fall back to file lookup.
            return sub == "." ? ResolveFileOrDirectory(packageDir) : ResolveFileOrDirectory(packageDir + "/" + sub.Substring(2));
        }
        var exports = pj["exports"];
        if (!exports.IsObject && !exports.IsString && !exports.IsArray)
        {
            if (sub != ".") return ResolveFileOrDirectory(packageDir + "/" + sub.Substring(2));
            return ResolveMain(packageDir, pj);
        }
        string? target = ResolveExports(exports, sub);
        if (target == null) return sub == "." ? ResolveMain(packageDir, pj) : null;
        return ResolveTargetFile(packageDir, target);
    }

    private string? ResolveMain(string packageDir, JsonValue pj)
    {
        foreach (string field in new[] { "types", "typings" })
        {
            string? t = pj[field].AsString;
            if (t != null)
            {
                string? r = ResolveFileOrDirectory(Combine(packageDir, t));
                if (r != null) return r;
            }
        }
        string? main = pj["main"].AsString;
        if (main != null)
        {
            string? r = ResolveFileOrDirectory(Combine(packageDir, main));
            if (r != null) return r;
        }
        return ResolveFileOrDirectory(packageDir + "/index");
    }

    private string? ResolveTargetFile(string packageDir, string target)
    {
        string full = Combine(packageDir, target);
        return ResolveFileOrDirectory(full);
    }

    /// <summary>Package exports resolution (Node documentation: package entry points, subpath exports and patterns), restricted to type conditions.</summary>
    private static string? ResolveExports(JsonValue exports, string sub)
    {
        // Sugar: a string, an array or an object of conditions means the "." entry.
        bool isSubpathMap = false;
        if (exports.IsObject)
            foreach (var m in exports.AsObject) { isSubpathMap = m.Key.StartsWith(".", StringComparison.Ordinal); break; }
        if (!isSubpathMap) return sub == "." ? ResolveCondition(exports) : null;
        var direct = exports[sub];
        if (direct.Type != JsonValue.Kind.Null) return ResolveCondition(direct);
        // Patterns: "./*" and "./lib/*.js".
        string? best = null;
        JsonValue? bestTarget = null;
        string bestMatch = "";
        foreach (var m in exports.AsObject)
        {
            int star = m.Key.IndexOf('*');
            if (star < 0) continue;
            string prefix = m.Key.Substring(0, star), suffix = m.Key.Substring(star + 1);
            if (sub.Length >= prefix.Length + suffix.Length && sub.StartsWith(prefix, StringComparison.Ordinal) && sub.EndsWith(suffix, StringComparison.Ordinal))
            {
                if (best == null || prefix.Length > best.IndexOf('*'))
                {
                    best = m.Key;
                    bestTarget = m.Value;
                    bestMatch = sub.Substring(prefix.Length, sub.Length - prefix.Length - suffix.Length);
                }
            }
        }
        if (bestTarget == null) return null;
        string? t = ResolveCondition(bestTarget);
        return t?.Replace("*", bestMatch);
    }

    private static string? ResolveCondition(JsonValue v)
    {
        if (v.IsString) return v.String;
        if (v.IsArray)
        {
            foreach (var item in v.AsArray)
            {
                string? r = ResolveCondition(item);
                if (r != null) return r;
            }
            return null;
        }
        if (v.IsObject)
        {
            foreach (var m in v.AsObject)
            {
                if (!Conditions.Contains(m.Key)) continue;
                string? r = ResolveCondition(m.Value);
                if (r != null) return r;
            }
        }
        return null;
    }

    private string? ResolveFileOrDirectory(string path)
    {
        path = Normalize(path);
        // Exact declaration file.
        if (IsDeclarationPath(path) && _files.FileExists(path)) return path;
        // Extension substitution: ./x.js -> ./x.d.ts, ./x.mjs -> ./x.d.mts, ./x.cjs -> ./x.d.cts.
        foreach (var pair in s_substitutions)
        {
            if (path.EndsWith(pair[0], StringComparison.Ordinal))
            {
                string alt = path.Substring(0, path.Length - pair[0].Length) + pair[1];
                if (_files.FileExists(alt)) return alt;
            }
        }
        foreach (string ext in new[] { ".d.ts", ".d.mts", ".d.cts" })
            if (_files.FileExists(path + ext)) return path + ext;
        foreach (string ext in new[] { "/index.d.ts", "/index.d.mts", "/index.d.cts" })
            if (_files.FileExists(path + ext)) return path + ext;
        // A directory with its own package.json "types" (e.g. a nested package marker).
        var pj = PackageJson(path);
        if (pj != null)
        {
            string? t = pj["types"].AsString ?? pj["typings"].AsString;
            if (t != null && _files.FileExists(Combine(path, t))) return Combine(path, t);
        }
        return null;
    }

    // A written extension maps to the declaration extension beside it; `.ts` imports (allowImportingTsExtensions) try each.
    private static readonly string[][] s_substitutions =
    {
        new[] { ".js", ".d.ts" }, new[] { ".mjs", ".d.mts" }, new[] { ".cjs", ".d.cts" }, new[] { ".jsx", ".d.ts" },
        new[] { ".ts", ".d.ts" }, new[] { ".ts", ".d.cts" }, new[] { ".ts", ".d.mts" }, new[] { ".mts", ".d.mts" }, new[] { ".cts", ".d.cts" },
    };

    private static bool IsDeclarationPath(string p) => p.EndsWith(".d.ts", StringComparison.Ordinal) || p.EndsWith(".d.mts", StringComparison.Ordinal) || p.EndsWith(".d.cts", StringComparison.Ordinal);

    internal static string Dir(string path)
    {
        int i = path.LastIndexOf('/');
        return i <= 0 ? "" : path.Substring(0, i);
    }

    internal static string Combine(string dir, string rel) => Normalize(dir + "/" + rel);

    /// <summary>Collapses '.', '..' and doubled separators.</summary>
    internal static string Normalize(string path)
    {
        path = path.Replace('\\', '/');
        bool abs = path.StartsWith("/", StringComparison.Ordinal);
        var stack = new List<string>();
        foreach (string seg in path.Split(Seps.Slash))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == ".." && stack.Count > 0 && stack[stack.Count - 1] != "..") stack.RemoveAt(stack.Count - 1);
            else stack.Add(seg);
        }
        return (abs ? "/" : "") + string.Join("/", stack);
    }
}
