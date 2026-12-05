using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Build.Svelte;

/// <summary>What a Svelte compile should produce.</summary>
public sealed class SvelteCompileOptions
{
    /// <summary>True adds the compiler's development checks and hooks to the output.</summary>
    public bool Dev { get; set; }

    /// <summary>True compiles a component as a custom element (its <c>&lt;svelte:options customElement&gt;</c> names the tag).</summary>
    public bool CustomElement { get; set; }

    /// <summary>True compiles a <c>.svelte.js</c> module (runes outside components) instead of a component.</summary>
    public bool Module { get; set; }

    /// <summary>Forces runes mode on (<see langword="true"/>) or legacy mode (<see langword="false"/>); null lets the compiler decide per component.</summary>
    public bool? Runes { get; set; }

    /// <summary>The compiler's <c>namespace</c> option (<c>html</c>, <c>svg</c>, <c>mathml</c>), or null for the default.</summary>
    public string? Namespace { get; set; }
}

/// <summary>A compiled component or module.</summary>
/// <param name="Code">The generated JavaScript module.</param>
/// <param name="Warnings">What the compiler warned about.</param>
public sealed record SvelteCompileResult(string Code, IReadOnlyList<BuildDiagnostic> Warnings);

/// <summary>A Svelte source the compiler rejected.</summary>
public sealed class SvelteCompileException : Exception
{
    /// <summary>Creates the exception.</summary>
    public SvelteCompileException(string code, string message, int line, int column)
        : base(message)
    {
        Code = code;
        Line = line;
        Column = column;
    }

    /// <summary>Creates the exception.</summary>
    public SvelteCompileException()
        : this("compile_error", "Svelte compile failed", 0, 0)
    {
    }

    /// <summary>Creates the exception.</summary>
    public SvelteCompileException(string message)
        : this("compile_error", message, 0, 0)
    {
    }

    /// <summary>Creates the exception.</summary>
    public SvelteCompileException(string message, Exception inner)
        : base(message, inner)
    {
        Code = "compile_error";
    }

    /// <summary>The compiler's error code, such as <c>js_parse_error</c>.</summary>
    public string Code { get; }

    /// <summary>The 1-based line in the source, or 0.</summary>
    public int Line { get; }

    /// <summary>The 0-based column in the source.</summary>
    public int Column { get; }
}

/// <summary>
/// Svelte's own compiler (<c>svelte/compiler</c>, from the package the build resolved) running on OneEcma inside the build: no Node.js. The
/// compiler's modules are read from the build step's archive and its import map, so the version compiled with is the one the app runs with.
/// One instance holds one engine; it is not thread-safe.
/// </summary>
public sealed class SvelteCompiler
{
    private readonly ScriptEngine _engine;

    private SvelteCompiler(ScriptEngine engine, string version)
    {
        _engine = engine;
        Version = version;
    }

    /// <summary>A hash of the script that drives the compiler; a cache of compiled output is stale when it changes.</summary>
    public static string LayerHash { get; } = ComputeLayerHash();

    /// <summary>The version of the <c>svelte</c> package that compiles.</summary>
    public string Version { get; }

    /// <summary>Reads the compiler out of the archive the npm build step wrote.</summary>
    /// <param name="archivePath">The <c>assets.zip</c> of the build step; it must hold <c>svelte</c> as a resolved package.</param>
    /// <param name="baseUrlPath">The base URL path the packages were built under (leading and trailing slash).</param>
    /// <exception cref="NpmBuildException">The archive has no svelte compiler.</exception>
    public static SvelteCompiler Open(string archivePath, string baseUrlPath = "/_npm/")
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        string importMap = "";
        string version = "";
        using (ZipArchive zip = ZipFile.OpenRead(archivePath))
        {
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                bool script = e.FullName.EndsWith(".js", StringComparison.Ordinal) || e.FullName.EndsWith(".mjs", StringComparison.Ordinal);
                bool map = e.FullName == baseUrlPath.TrimStart('/') + NpmBuild.ImportMapEntry;
                if (!script && !map)
                {
                    continue;
                }

                using var reader = new StreamReader(e.Open(), Encoding.UTF8);
                string text = reader.ReadToEnd();
                if (map)
                {
                    importMap = text;
                }
                else
                {
                    files["/" + e.FullName] = text;
                }

                string prefix = baseUrlPath.TrimStart('/') + "svelte@";
                if (e.FullName.StartsWith(prefix, StringComparison.Ordinal) && version.Length == 0)
                {
                    int slash = e.FullName.IndexOf('/', prefix.Length);
                    version = e.FullName[prefix.Length..slash];
                }
            }
        }

        if (version.Length == 0 || importMap.Length == 0)
        {
            throw new NpmBuildException("OWRS001", "The npm build output has no 'svelte' package: add <JsPackage Include=\"svelte\" Version=\"…\" /> next to the SvelteComponent items.");
        }

        string entry;
        using (Stream s = typeof(SvelteCompiler).Assembly.GetManifestResourceStream("RecursiveAI.OneWebRuntime.Build.Svelte.entry.js")
            ?? throw new NpmBuildException("OWRS002", "The build task assembly lacks its Svelte entry script."))
        using (var reader = new StreamReader(s, Encoding.UTF8))
        {
            entry = reader.ReadToEnd();
        }

        const string EntryId = "/owr-svelte-entry.js";
        files[EntryId] = entry;
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new ArchiveHost(files, importMap) });
        engine.EvaluateModule(EntryId);
        return new SvelteCompiler(engine, version);
    }

    /// <summary>Compiles one component or rune module.</summary>
    /// <param name="source">The <c>.svelte</c> or <c>.svelte.js</c> text.</param>
    /// <param name="fileName">The path the compiler reports in messages and hashes into scoped class names; use a path relative to the project so output does not depend on the machine.</param>
    /// <param name="options">What to produce.</param>
    /// <exception cref="SvelteCompileException">The compiler rejected the source.</exception>
    public SvelteCompileResult Compile(string source, string fileName, SvelteCompileOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(options);
        using JsonDocument doc = Call("__owrCompile", source, OptionsJson(fileName, options));
        JsonElement root = doc.RootElement;
        if (root.TryGetProperty("error", out JsonElement err))
        {
            throw Failure(err);
        }

        var warnings = new List<BuildDiagnostic>();
        foreach (JsonElement w in root.GetProperty("warnings").EnumerateArray())
        {
            warnings.Add(new BuildDiagnostic("OWRS100", BuildSeverity.Warning, w.GetProperty("code").GetString() + ": " + w.GetProperty("message").GetString(), fileName, w.GetProperty("line").GetInt32()));
        }

        return new SvelteCompileResult(root.GetProperty("code").GetString()!, warnings);
    }

    /// <summary>
    /// Describes a custom-element component in the Custom Elements Manifest format: its tag from <c>&lt;svelte:options customElement&gt;</c>, the properties
    /// of its <c>$props()</c> and <c>customElement.props</c>, its exported functions and the <c>CustomEvent</c> names it creates.
    /// </summary>
    /// <param name="source">The <c>.svelte</c> text.</param>
    /// <param name="className">The class name to give the declaration.</param>
    /// <returns>The declaration as JSON and the tag name, or null when the component names no tag.</returns>
    /// <exception cref="SvelteCompileException">The compiler could not parse the source.</exception>
    public (string DeclarationJson, string Tag)? Describe(string source, string className)
    {
        ArgumentNullException.ThrowIfNull(source);
        using JsonDocument doc = Call("__owrDescribe", source, className);
        JsonElement root = doc.RootElement;
        if (root.TryGetProperty("error", out JsonElement err))
        {
            throw Failure(err);
        }

        if (root.GetProperty("tag").ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return (root.GetProperty("declaration").GetRawText(), root.GetProperty("tag").GetString()!);
    }

    private static string ComputeLayerHash()
    {
        using Stream? s = typeof(SvelteCompiler).Assembly.GetManifestResourceStream("RecursiveAI.OneWebRuntime.Build.Svelte.entry.js");
        if (s is null)
        {
            return "none";
        }

        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s))[..16];
    }

    private static SvelteCompileException Failure(JsonElement err) =>
        new(err.GetProperty("code").GetString()!, err.GetProperty("message").GetString()!, err.GetProperty("line").GetInt32(), err.GetProperty("column").GetInt32());

    private JsonDocument Call(string function, string first, string second)
    {
        JsValue f = _engine.GetProperty(_engine.MainRealm.Global, function);
        JsValue result = _engine.Call(f, JsValue.Undefined, [JsValue.FromString(first), JsValue.FromString(second)]);
        return JsonDocument.Parse(_engine.ToDisplayString(result));
    }

    private static string OptionsJson(string fileName, SvelteCompileOptions o)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("filename", fileName);
            w.WriteString("generate", "client");
            w.WriteBoolean("dev", o.Dev);
            w.WriteBoolean("module", o.Module);
            if (!o.Module)
            {
                // CSS goes into the component's JavaScript so a module import carries its styles (and a custom element carries them into its shadow root).
                w.WriteString("css", "injected");
                w.WriteBoolean("customElement", o.CustomElement);
                if (o.Runes is bool runes)
                {
                    w.WriteBoolean("runes", runes);
                }

                if (o.Namespace is not null)
                {
                    w.WriteString("namespace", o.Namespace);
                }
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Serves the archive's modules to the engine, resolving specifiers with the import map (Import Maps, "resolve a module specifier").</summary>
    private sealed class ArchiveHost : DefaultHost
    {
        private readonly Dictionary<string, string> _files;
        private readonly JsonDocument _map;

        public ArchiveHost(Dictionary<string, string> files, string importMap)
        {
            _files = files;
            _map = JsonDocument.Parse(importMap);
        }

        public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
        {
            string? id = null;
            if (specifier.StartsWith('/'))
            {
                id = specifier;
            }
            else if (specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal))
            {
                id = Join(referrerId ?? "/", specifier);
            }
            else
            {
                JsonElement root = _map.RootElement;
                if (referrerId is not null && root.TryGetProperty("scopes", out JsonElement scopes))
                {
                    // The longest scope prefix that names an entry wins.
                    int best = -1;
                    foreach (JsonProperty scope in scopes.EnumerateObject())
                    {
                        if (scope.Name.Length > best && referrerId.StartsWith(scope.Name, StringComparison.Ordinal) && scope.Value.TryGetProperty(specifier, out JsonElement t))
                        {
                            best = scope.Name.Length;
                            id = t.GetString();
                        }
                    }
                }

                if (id is null && root.TryGetProperty("imports", out JsonElement imports) && imports.TryGetProperty(specifier, out JsonElement t2))
                {
                    id = t2.GetString();
                }
            }

            return id is not null && _files.TryGetValue(id, out string? text) ? new HostModule(id, text) : null;
        }

        private static string Join(string referrer, string relative)
        {
            var parts = new List<string>(referrer.Split('/'));
            parts.RemoveAt(parts.Count - 1);
            foreach (string seg in relative.Split('/'))
            {
                if (seg == "..")
                {
                    if (parts.Count > 1)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else if (seg.Length > 0 && seg != ".")
                {
                    parts.Add(seg);
                }
            }

            return string.Join('/', parts);
        }
    }
}
