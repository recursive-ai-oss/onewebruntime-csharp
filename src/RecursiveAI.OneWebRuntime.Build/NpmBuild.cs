using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Build.Npm;

namespace RecursiveAI.OneWebRuntime.Build;

/// <summary>An npm dependency the app asks for: a package name and a version range or dist-tag.</summary>
/// <param name="Name">The package name, such as <c>lit</c> or <c>@lit/reactive-element</c>.</param>
/// <param name="Range">An npm version range (<c>3.3.3</c>, <c>^3.0.0</c>), or a dist-tag such as <c>latest</c>.</param>
/// <param name="Entry">The file the bare package name maps to, relative to the package root; null keeps what its <c>exports</c> say.</param>
/// <param name="Assets">Extra files of the package to embed as they are: <c>;</c>-separated patterns relative to the package root (<c>*</c> within a directory, <c>**</c> across directories); null embeds only what the modules reach.</param>
public sealed record JsPackageRequest(string Name, string Range, string? Entry = null, string? Assets = null);

/// <summary>Everything the npm build step needs. Paths are absolute.</summary>
public sealed class NpmBuildOptions
{
    /// <summary>Dependencies from <c>&lt;JsPackage&gt;</c> items. They win over the same name in <see cref="PackageJsonPath"/>.</summary>
    public IList<JsPackageRequest> Packages { get; } = [];

    /// <summary>An existing <c>package.json</c> whose <c>dependencies</c> are also requested, or null.</summary>
    public string? PackageJsonPath { get; set; }

    /// <summary>The lock file to read and, when the resolution changes, to write. It is meant to be committed. Null keeps the lock in memory only.</summary>
    public string? LockFilePath { get; set; }

    /// <summary>Where the archive, import map, package index and extracted declaration files go.</summary>
    public required string OutputDirectory { get; set; }

    /// <summary>The cache of registry metadata and tarballs, shared between builds.</summary>
    public required string CacheDirectory { get; set; }

    /// <summary>The registry base URL. Default <c>https://registry.npmjs.org/</c>.</summary>
    public string Registry { get; set; } = "https://registry.npmjs.org/";

    /// <summary>When true nothing is fetched: everything must come from the lock file and the cache, and a miss is an error (OWRN011).</summary>
    public bool Offline { get; set; }

    /// <summary>When true a lock file that does not already cover the requested packages is an error (OWRN061) instead of being rewritten. For CI.</summary>
    public bool LockedMode { get; set; }

    /// <summary><c>development</c> or <c>production</c>: the value substituted for <c>process.env.NODE_ENV</c> and the matching package export condition.</summary>
    public string Environment { get; set; } = "development";

    /// <summary>The URL path the packages are served under, with leading and trailing slash. Default <c>/_npm/</c>.</summary>
    public string BaseUrlPath { get; set; } = "/_npm/";

    /// <summary>A replacement for the registry connection, for tests.</summary>
    internal IPackageSource? Source { get; set; }
}

/// <summary>A declaration or manifest file extracted for the proxy generator.</summary>
/// <param name="PackageName">The package name.</param>
/// <param name="PackageVersion">The package version.</param>
/// <param name="Kind"><c>dts</c> for a TypeScript declaration file, <c>custom-elements</c> for a Custom Elements Manifest, <c>package</c> for a package.json.</param>
/// <param name="Path">The absolute path of the extracted file.</param>
/// <param name="PackagePath">The path inside the package.</param>
public sealed record PackageDeclaration(string PackageName, string PackageVersion, string Kind, string Path, string PackagePath);

/// <summary>What the npm build step produced.</summary>
public sealed class NpmBuildResult
{
    /// <summary>Everything the step reported, in order.</summary>
    public required IReadOnlyList<BuildDiagnostic> Diagnostics { get; init; }

    /// <summary>True when there is no error diagnostic.</summary>
    public bool Succeeded => !Diagnostics.Any(d => d.Severity == BuildSeverity.Error);

    /// <summary>The lock file content (also written to <see cref="NpmBuildOptions.LockFilePath"/> when it changed).</summary>
    public string LockFileText { get; init; } = "";

    /// <summary>True when the lock file was written or would be written.</summary>
    public bool LockFileChanged { get; init; }

    /// <summary>The import map JSON (Import Maps: <c>imports</c> and <c>scopes</c>).</summary>
    public string ImportMapJson { get; init; } = "";

    /// <summary>The path of the written archive, or null on failure.</summary>
    public string? ArchivePath { get; init; }

    /// <summary>The path of the written import map.</summary>
    public string? ImportMapPath { get; init; }

    /// <summary>The path of the written package index (<c>packages.json</c>).</summary>
    public string? PackageIndexPath { get; init; }

    /// <summary>Declaration files and manifests extracted for the proxy generator.</summary>
    public IReadOnlyList<PackageDeclaration> Declarations { get; init; } = [];

    /// <summary>Per-package counts.</summary>
    public IReadOnlyList<PackageSummary> Packages { get; init; } = [];
}

/// <summary>Per-package counts for the build report.</summary>
public sealed class PackageSummary
{
    /// <summary>The package name.</summary>
    public required string Name { get; init; }

    /// <summary>The package version.</summary>
    public required string Version { get; init; }

    /// <summary>JavaScript files written to the archive.</summary>
    public int ModulesEmitted { get; set; }

    /// <summary>Of those, files that were CommonJS and were converted.</summary>
    public int ModulesConverted { get; set; }

    /// <summary>Files of other kinds (CSS, JSON, fonts, images) written to the archive.</summary>
    public int AssetsEmitted { get; set; }

    /// <summary>Bytes written to the archive for this package.</summary>
    public long Bytes { get; set; }
}

/// <summary>The npm build step: resolve, verify, convert, map, embed. Pure C# with no Node.js.</summary>
public static class NpmBuild
{
    /// <summary>The name of the archive entry that holds the import map, relative to the base path.</summary>
    public const string ImportMapEntry = "importmap.json";

    /// <summary>
    /// The absolute URL path the archive is built under for a <c>BaseUrlPath</c>. A path that starts with <c>/</c> is absolute; one that does not (<c>_npm/</c>
    /// or <c>./_npm/</c>) is relative to the document's base URL (HTML 8.1.5 "document base URL"; Import Maps: addresses resolve against the map's base URL),
    /// which <paramref name="relative"/> reports. The archive layout and the import map in it use the absolute form either way (<c>/_npm/</c>), so the
    /// embedded archive and OneWebRuntime's own host read both the same; only the page script <see cref="Tasks.ExtractWebAssets"/> writes re-bases the map.
    /// </summary>
    /// <param name="path">The configured path; it must end with <c>/</c> and contain no <c>..</c> segment, query or scheme.</param>
    /// <param name="relative">True when the configured path was relative.</param>
    /// <exception cref="NpmBuildException">OWRN001: the path is not usable.</exception>
    public static string NormalizeBase(string path, out bool relative)
    {
        ArgumentNullException.ThrowIfNull(path);
        relative = !path.StartsWith('/');
        string trimmed = path;
        while (trimmed.StartsWith("./", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        string absolute = relative ? "/" + trimmed : trimmed;
        if (!path.EndsWith('/') || absolute.Length < 2 || absolute.Contains("//", StringComparison.Ordinal) || absolute.Contains(':', StringComparison.Ordinal)
            || absolute.Contains('?', StringComparison.Ordinal) || absolute.Contains('#', StringComparison.Ordinal) || absolute.Contains('\\', StringComparison.Ordinal)
            || Array.Exists(absolute.Split('/'), s => s == ".." || s == "."))
        {
            throw new NpmBuildException("OWRN001", "BaseUrlPath must end with '/', and be an absolute path ('/_npm/') or a path relative to the document ('_npm/'), with no '..', scheme, query or empty segment: " + path);
        }

        return absolute;
    }

    /// <summary>Runs the step.</summary>
    /// <exception cref="NpmBuildException">A condition that stops the build. Non-fatal findings are in <see cref="NpmBuildResult.Diagnostics"/>.</exception>
    public static async Task<NpmBuildResult> RunAsync(NpmBuildOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var diag = new DiagnosticBag();
        string baseUrl = NormalizeBase(options.BaseUrlPath, out _);

        if (options.Environment is not ("development" or "production"))
        {
            throw new NpmBuildException("OWRN001", "Environment must be 'development' or 'production', not '" + options.Environment + "'.");
        }

        // 1. What the app asks for.
        var roots = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (options.PackageJsonPath is not null && File.Exists(options.PackageJsonPath))
        {
            using PackageManifest pj = PackageManifest.Parse(await File.ReadAllBytesAsync(options.PackageJsonPath, cancellationToken).ConfigureAwait(false));
            foreach (string section in new[] { "dependencies", "optionalDependencies" })
            {
                if (pj.Root.TryGetProperty(section, out JsonElement deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty d in deps.EnumerateObject())
                    {
                        if (d.Value.ValueKind == JsonValueKind.String)
                        {
                            roots[d.Name] = d.Value.GetString()!;
                        }
                    }
                }
            }
        }

        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        var assets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsPackageRequest r in options.Packages)
        {
            if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Contains("..", StringComparison.Ordinal) || r.Name.Contains('\\', StringComparison.Ordinal))
            {
                throw new NpmBuildException("OWRN001", "Invalid JsPackage name '" + r.Name + "'.");
            }

            roots[r.Name.Trim()] = string.IsNullOrWhiteSpace(r.Range) ? "latest" : r.Range.Trim();
            if (!string.IsNullOrWhiteSpace(r.Entry))
            {
                entries[r.Name.Trim()] = r.Entry;
            }

            if (!string.IsNullOrWhiteSpace(r.Assets))
            {
                assets[r.Name.Trim()] = r.Assets;
            }
        }

        if (roots.Count == 0)
        {
            throw new NpmBuildException("OWRN001", "No packages requested: add <JsPackage Include=\"name\" Version=\"range\" /> items or a package.json with dependencies.");
        }

        Directory.CreateDirectory(options.OutputDirectory);
        Directory.CreateDirectory(options.CacheDirectory);

        // 2. The lock file, if there is one and it still covers the request.
        Lockfile? previous = null;
        string? previousText = null;
        if (options.LockFilePath is not null && File.Exists(options.LockFilePath))
        {
            previousText = await File.ReadAllTextAsync(options.LockFilePath, cancellationToken).ConfigureAwait(false);
            previous = Lockfile.TryParse(previousText, out string? problem);
            if (previous is null)
            {
                diag.Warn("OWRN060", "The lock file '" + options.LockFilePath + "' is not usable (" + problem + ") and is regenerated.");
            }
        }

        bool coversRequest = previous is not null && previous.IsClosed() && previous.Roots.Count == roots.Count
            && roots.All(r => previous.Roots.TryGetValue(r.Key, out var lr) && lr.Range == r.Value);

        IPackageSource? network = options.Offline ? null : options.Source ?? new HttpPackageSource(options.Registry);
        var cache = new CachingPackageSource(network, options.CacheDirectory, options.Offline);
        Lockfile lockfile;
        try
        {
            if (coversRequest)
            {
                lockfile = previous!;
            }
            else
            {
                if (options.LockedMode)
                {
                    throw new NpmBuildException("OWRN061", "The lock file does not cover the requested packages and locked mode is on. Build once without locked mode and commit the updated lock file.");
                }

                lockfile = await new DependencyResolver(cache, diag).ResolveAsync(roots, previous, cancellationToken).ConfigureAwait(false);
            }

            string lockText = lockfile.ToJson();
            bool lockChanged = previousText != lockText;
            if (lockChanged && options.LockFilePath is not null)
            {
                await File.WriteAllTextAsync(options.LockFilePath, lockText, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            }

            // 3. Fetch, verify and unpack every locked package.
            var loaded = await LoadPackagesAsync(lockfile, cache, cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (LockPackage lp in lockfile.Packages.Values)
                {
                    LoadedPackage pkg = loaded[lp.Key];
                    foreach (var (dn, dv) in lp.Dependencies)
                    {
                        pkg.Deps[dn] = dn + "@" + dv;
                    }
                }

                // 4. Convert and map.
                var graph = new ModuleGraph(loaded, diag, options.Environment, baseUrl);
                graph.RegisterRoots(lockfile.Roots.Select(r => loaded[r.Key + "@" + r.Value.Version]));
                foreach (var (name, r) in lockfile.Roots)
                {
                    LoadedPackage root = loaded[name + "@" + r.Version];
                    root.IsRoot = true;
                    graph.AddRoot(root);
                    if (entries.TryGetValue(name, out string? entry))
                    {
                        graph.SetEntry(root, entry);
                    }

                    if (assets.TryGetValue(name, out string? globs))
                    {
                        graph.AddAssets(root, globs);
                    }
                }

                graph.Complete();

                // 5. Write.
                string mapJson = WriteImportMap(graph);
                graph.Output[baseUrl.TrimStart('/') + ImportMapEntry] = Encoding.UTF8.GetBytes(mapJson);
                string archive = Path.Combine(options.OutputDirectory, "assets.zip");
                WriteIfChanged(archive, BuildZip(graph.Output));
                string mapPath = Path.Combine(options.OutputDirectory, "importmap.json");
                WriteIfChanged(mapPath, Encoding.UTF8.GetBytes(mapJson));

                List<PackageDeclaration> decls = ExtractDeclarations(loaded.Values, Path.Combine(options.OutputDirectory, "types"));
                string indexPath = Path.Combine(options.OutputDirectory, "packages.json");
                WriteIfChanged(indexPath, Encoding.UTF8.GetBytes(WritePackageIndex(loaded, lockfile, decls, options.OutputDirectory)));

                var summaries = graph.Summaries.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Version, StringComparer.Ordinal).ToList();
                return new NpmBuildResult
                {
                    Diagnostics = diag.Items,
                    LockFileText = lockText,
                    LockFileChanged = lockChanged,
                    ImportMapJson = mapJson,
                    ArchivePath = archive,
                    ImportMapPath = mapPath,
                    PackageIndexPath = indexPath,
                    Declarations = decls,
                    Packages = summaries,
                };
            }
            finally
            {
                foreach (LoadedPackage p in loaded.Values)
                {
                    p.Dispose();
                }
            }
        }
        finally
        {
            (network as IDisposable)?.Dispose();
        }
    }

    private static async Task<Dictionary<string, LoadedPackage>> LoadPackagesAsync(Lockfile lockfile, CachingPackageSource cache, CancellationToken ct)
    {
        var result = new Dictionary<string, LoadedPackage>(StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(8);
        var tasks = lockfile.Packages.Values.Select(async lp =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string key = Integrity.CacheKey(lp.Integrity);
                byte[] data = await cache.GetTarballAsync(lp.Resolved, key, ct).ConfigureAwait(false);
                if (!Integrity.Verify(data, lp.Integrity))
                {
                    cache.Evict(key);
                    throw new NpmBuildException("OWRN020", "Integrity check failed for " + lp.Key + ": the tarball from " + lp.Resolved + " does not match " + lp.Integrity + ". Nothing from it was used.");
                }

                await cache.StoreTarballAsync(key, data, ct).ConfigureAwait(false);
                SortedDictionary<string, byte[]> files = TarballReader.Read(data, lp.Key);
                if (!files.TryGetValue("package.json", out byte[]? pj))
                {
                    throw new NpmBuildException("OWRN002", lp.Key + " has no package.json.");
                }

                return new LoadedPackage { Name = lp.Name, Version = lp.Version, Files = files, Manifest = PackageManifest.Parse(pj) };
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        foreach (LoadedPackage p in await Task.WhenAll(tasks).ConfigureAwait(false))
        {
            result[p.Key] = p;
        }

        return result;
    }

    private static string WriteImportMap(ModuleGraph g)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteStartObject("imports");
            foreach (var (k, v) in g.Imports)
            {
                w.WriteString(k, v);
            }

            w.WriteEndObject();
            w.WriteStartObject("scopes");
            foreach (var (scope, map) in g.Scopes)
            {
                w.WriteStartObject(scope);
                foreach (var (k, v) in map)
                {
                    w.WriteString(k, v);
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    private static byte[] BuildZip(SortedDictionary<string, byte[]> files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
                e.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using Stream s = e.Open();
                s.Write(data);
            }
        }

        return ms.ToArray();
    }

    private static List<PackageDeclaration> ExtractDeclarations(IEnumerable<LoadedPackage> packages, string root)
    {
        var list = new List<PackageDeclaration>();
        string rootFull = Path.GetFullPath(root);
        foreach (LoadedPackage p in packages.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var (path, data) in p.Files)
            {
                string? kind = path.EndsWith(".d.ts", StringComparison.Ordinal) || path.EndsWith(".d.mts", StringComparison.Ordinal) || path.EndsWith(".d.cts", StringComparison.Ordinal) ? "dts"
                    : path.EndsWith("custom-elements.json", StringComparison.Ordinal) ? "custom-elements"
                    : path == "package.json" ? "package" : null;
                if (kind is null || path.Contains("node_modules/", StringComparison.Ordinal))
                {
                    continue;
                }

                string full = Path.GetFullPath(Path.Combine(rootFull, p.Key.Replace('/', Path.DirectorySeparatorChar), path.Replace('/', Path.DirectorySeparatorChar)));
                if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    throw new NpmBuildException("OWRN030", "The path '" + path + "' in " + p.Key + " leaves the output directory.");
                }

                WriteIfChanged(full, data);
                list.Add(new PackageDeclaration(p.Name, p.Version, kind, full, path));
            }
        }

        return list;
    }

    private static string WritePackageIndex(Dictionary<string, LoadedPackage> loaded, Lockfile lockfile, List<PackageDeclaration> decls, string outputDir)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteStartArray("packages");
            foreach (var p in loaded.Values.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("name", p.Name);
                w.WriteString("version", p.Version);
                w.WriteBoolean("root", lockfile.Roots.TryGetValue(p.Name, out var r) && r.Version == p.Version);
                w.WriteString("directory", "types/" + p.Key);
                if (p.Manifest.Types is string t)
                {
                    w.WriteString("types", t);
                }

                if (p.Manifest.CustomElements is string ce)
                {
                    w.WriteString("customElements", ce);
                }

                w.WriteStartArray("declarations");
                foreach (PackageDeclaration d in decls.Where(d => d.PackageName == p.Name && d.PackageVersion == p.Version && d.Kind != "package"))
                {
                    w.WriteStringValue(d.PackagePath);
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        _ = outputDir;
        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    private static void WriteIfChanged(string path, byte[] data)
    {
        if (File.Exists(path) && new FileInfo(path).Length == data.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }
}
