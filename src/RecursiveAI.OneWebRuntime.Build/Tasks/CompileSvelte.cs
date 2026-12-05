using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using RecursiveAI.OneWebRuntime.Build.Svelte;

namespace RecursiveAI.OneWebRuntime.Build.Tasks;

/// <summary>
/// Compiles <c>SvelteComponent</c> items with Svelte's own compiler, running on OneEcma, from the <c>svelte</c> package the npm step resolved.
/// Output is cached by content hash: a component whose source, options and compiler version did not change is not compiled again, and when
/// nothing changed the compiler is not even loaded. Components compiled as custom elements also get a Custom Elements Manifest for the proxy generator.
/// </summary>
public sealed class CompileSvelte : Microsoft.Build.Utilities.Task
{
    /// <summary>The <c>SvelteComponent</c> items: <c>.svelte</c> components and <c>.svelte.js</c> modules.</summary>
    [Required]
    public ITaskItem[] Components { get; set; } = [];

    /// <summary>The archive the npm step wrote; it holds the compiler.</summary>
    [Required]
    public string ArchivePath { get; set; } = "";

    /// <summary>Where compiled files and the manifest package go.</summary>
    [Required]
    public string OutputDirectory { get; set; } = "";

    /// <summary>The URL path the packages are served under; it must match what the npm step used.</summary>
    public string BaseUrlPath { get; set; } = "/_npm/";

    /// <summary>The prefix of the compiled files' URLs and resource names, with a trailing slash (<c>app/</c>).</summary>
    public string LogicalPrefix { get; set; } = "app/";

    /// <summary>Compile with the compiler's development checks.</summary>
    public bool Dev { get; set; }

    /// <summary>The package name the manifest of the custom-element components is written under.</summary>
    public string ManifestPackage { get; set; } = "svelte-components";

    /// <summary>The compiled files, as embedded resources: <c>LogicalName</c> is the URL path the page loads them from.</summary>
    [Output]
    public ITaskItem[] CompiledFiles { get; set; } = [];

    /// <summary>The manifest file written for the proxy generator, or empty when no component is a custom element.</summary>
    [Output]
    public string ManifestPath { get; set; } = "";

    /// <summary>The package index written beside the manifest, or empty.</summary>
    [Output]
    public string PackageIndexPath { get; set; } = "";

    /// <summary>The declaration file written beside the manifest, or empty.</summary>
    [Output]
    public string DeclarationPath { get; set; } = "";

    /// <summary>The <c>package.json</c> written beside the manifest, or empty.</summary>
    [Output]
    public string PackageJsonPath { get; set; } = "";

    /// <inheritdoc />
    public override bool Execute()
    {
        Directory.CreateDirectory(OutputDirectory);
        string version = SvelteVersionOf(ArchivePath, BaseUrlPath);
        SvelteCompiler? compiler = null;
        var outputs = new List<ITaskItem>();
        var declarations = new List<(string Name, string Json)>();
        try
        {
            foreach (ITaskItem item in Components)
            {
                string path = item.GetMetadata("FullPath");
                string relative = (item.GetMetadata("RecursiveDir") + item.GetMetadata("Filename") + item.GetMetadata("Extension")).Replace('\\', '/');
                string source = File.ReadAllText(path, Encoding.UTF8);
                bool isModule = path.EndsWith(".svelte.js", StringComparison.Ordinal) || path.EndsWith(".svelte.ts", StringComparison.Ordinal);
                var options = new SvelteCompileOptions
                {
                    Dev = ParseBool(item.GetMetadata("Dev"), Dev),
                    CustomElement = ParseBool(item.GetMetadata("CustomElement"), false),
                    Module = isModule,
                    Runes = item.GetMetadata("Runes") is { Length: > 0 } r ? ParseBool(r, true) : null,
                    Namespace = item.GetMetadata("Namespace") is { Length: > 0 } ns ? ns : null,
                };
                // The file name the compiler sees is the logical one, so scoped class names do not depend on where the project is checked out.
                string logical = LogicalPrefix + relative;
                string key = Hash(version + "\n" + options.Dev + options.CustomElement + options.Module + options.Runes + options.Namespace + "\n" + logical + "\n" + source);
                string cached = Path.Combine(OutputDirectory, "compiled", key + ".js");
                string describeCache = Path.Combine(OutputDirectory, "compiled", key + ".manifest.json");
                if (!File.Exists(cached) || (options.CustomElement && !File.Exists(describeCache)))
                {
                    compiler ??= SvelteCompiler.Open(ArchivePath, BaseUrlPath);
                    try
                    {
                        SvelteCompileResult result = compiler.Compile(source, logical, options);
                        foreach (BuildDiagnostic w in result.Warnings)
                        {
                            Log.LogWarning(null, "OWRS100", null, path, w.Line, 0, 0, 0, w.Message);
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
                        File.WriteAllText(cached, RewriteSpecifiers(result.Code), new UTF8Encoding(false));
                        if (options.CustomElement)
                        {
                            var d = compiler.Describe(source, ClassName(relative));
                            File.WriteAllText(describeCache, d is null ? "" : d.Value.DeclarationJson, new UTF8Encoding(false));
                        }
                    }
                    catch (SvelteCompileException e)
                    {
                        Log.LogError(null, "OWRS101", null, path, e.Line, e.Column + 1, e.Line, e.Column + 1, e.Code + ": " + e.Message);
                        continue;
                    }
                }

                if (options.CustomElement)
                {
                    string json = File.ReadAllText(describeCache, Encoding.UTF8);
                    if (json.Length > 0)
                    {
                        declarations.Add((logical, json));
                    }
                    else
                    {
                        Log.LogWarning(null, "OWRS102", null, path, 0, 0, 0, 0, "CustomElement is set but the component has no <svelte:options customElement=\"tag\" />; no proxy is generated for it.");
                    }
                }

                // A component is served as <name>.svelte.js, so a module's `./Child.svelte` import is rewritten to match (see RewriteSpecifiers).
                string url = isModule ? logical : logical + ".js";
                var output = new TaskItem(cached);
                output.SetMetadata("LogicalName", url);
                outputs.Add(output);
                // Also laid out as the page will see it (served/app/Foo.svelte.js), so a trace fixture or a static server can use the files as they are.
                string served = Path.Combine(OutputDirectory, "served", url.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(served)!);
                File.Copy(cached, served, true);
            }
        }
        finally
        {
            compiler = null;
        }

        CompiledFiles = [.. outputs];
        if (declarations.Count > 0 && !Log.HasLoggedErrors)
        {
            WriteManifest(declarations);
        }

        return !Log.HasLoggedErrors;
    }

    /// <summary>
    /// A relative import of a <c>.svelte</c> file keeps its name in the compiler's output, but the page loads the compiled file as
    /// <c>name.svelte.js</c>, so a script-type MIME check passes and no server needs to know the extension. Only import and export-from declarations
    /// at the start of a line are rewritten: that is where the compiler writes them.
    /// </summary>
    internal static string RewriteSpecifiers(string code)
    {
        var sb = new StringBuilder(code.Length);
        foreach (string line in code.Split('\n'))
        {
            string l = line;
            if (l.StartsWith("import ", StringComparison.Ordinal) || l.StartsWith("export ", StringComparison.Ordinal))
            {
                int from = l.LastIndexOf(" from ", StringComparison.Ordinal);
                int start = from >= 0 ? from + 6 : (l.StartsWith("import '", StringComparison.Ordinal) || l.StartsWith("import \"", StringComparison.Ordinal) ? 7 : -1);
                if (start >= 0 && start < l.Length && l[start] is '\'' or '"')
                {
                    char q = l[start];
                    int end = l.IndexOf(q, start + 1);
                    if (end > start && l[(start + 1)..end].EndsWith(".svelte", StringComparison.Ordinal) && l[start + 1] == '.')
                    {
                        l = l[..end] + ".js" + l[end..];
                    }
                }
            }

            sb.Append(l).Append('\n');
        }

        sb.Length--;
        return sb.ToString();
    }

    private void WriteManifest(List<(string Name, string Json)> declarations)
    {
        string dir = Path.Combine(OutputDirectory, "types", ManifestPackage + "@1.0.0");
        Directory.CreateDirectory(dir);
        using (var stream = new MemoryStream())
        {
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schemaVersion", "1.0.0");
                w.WriteStartArray("modules");
                declarations.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                foreach ((string name, string json) in declarations)
                {
                    using JsonDocument decl = JsonDocument.Parse(json);
                    string tag = decl.RootElement.GetProperty("tagName").GetString()!;
                    string url = name + ".js";
                    w.WriteStartObject();
                    w.WriteString("kind", "javascript-module");
                    w.WriteString("path", url);
                    w.WritePropertyName("declarations");
                    w.WriteStartArray();
                    decl.RootElement.WriteTo(w);
                    w.WriteEndArray();
                    w.WritePropertyName("exports");
                    w.WriteStartArray();
                    string cls = decl.RootElement.GetProperty("name").GetString()!;
                    WriteExport(w, "js", cls, cls, url);
                    WriteExport(w, "custom-element-definition", tag, cls, url);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            ManifestPath = Path.Combine(dir, "custom-elements.json");
            File.WriteAllBytes(ManifestPath, [.. stream.ToArray(), (byte)'\n']);
        }

        PackageJsonPath = Path.Combine(dir, "package.json");
        File.WriteAllText(PackageJsonPath, "{\n  \"name\": \"" + ManifestPackage + "\",\n  \"version\": \"1.0.0\",\n  \"type\": \"module\",\n  \"types\": \"index.d.ts\",\n  \"customElements\": \"custom-elements.json\"\n}\n", new UTF8Encoding(false));
        // The elements are described by the manifest alone; the generator wants a declaration file to anchor the package.
        DeclarationPath = Path.Combine(dir, "index.d.ts");
        File.WriteAllText(DeclarationPath, "export {};\n", new UTF8Encoding(false));
        PackageIndexPath = Path.Combine(OutputDirectory, "packages.json");
        File.WriteAllText(
            PackageIndexPath,
            "{\n  \"packages\": [\n    {\n      \"name\": \"" + ManifestPackage + "\",\n      \"version\": \"1.0.0\",\n      \"root\": true,\n      \"directory\": \"" + "types/" + ManifestPackage + "@1.0.0\",\n      \"types\": \"index.d.ts\",\n      \"customElements\": \"custom-elements.json\",\n      \"declarations\": []\n    }\n  ]\n}\n",
            new UTF8Encoding(false));
    }

    private static void WriteExport(Utf8JsonWriter w, string kind, string name, string cls, string module)
    {
        w.WriteStartObject();
        w.WriteString("kind", kind);
        w.WriteString("name", name);
        w.WritePropertyName("declaration");
        w.WriteStartObject();
        w.WriteString("name", cls);
        w.WriteString("module", module);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>The class name a component's declaration gets: the file name in PascalCase (<c>x-counter.svelte</c> → <c>XCounter</c>).</summary>
    internal static string ClassName(string relative)
    {
        string file = Path.GetFileName(relative);
        int dot = file.IndexOf('.', StringComparison.Ordinal);
        string stem = dot > 0 ? file[..dot] : file;
        var sb = new StringBuilder();
        bool up = true;
        foreach (char c in stem)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(up ? char.ToUpperInvariant(c) : c);
                up = false;
            }
            else
            {
                up = true;
            }
        }

        return sb.Length == 0 ? "Component" : sb.ToString();
    }

    private static bool ParseBool(string text, bool fallback) =>
        text.Length == 0 ? fallback : string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant();

    private static string SvelteVersionOf(string archive, string baseUrlPath)
    {
        using System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(archive);
        string prefix = baseUrlPath.TrimStart('/') + "svelte@";
        foreach (System.IO.Compression.ZipArchiveEntry e in zip.Entries)
        {
            if (e.FullName.StartsWith(prefix, StringComparison.Ordinal))
            {
                return e.FullName[prefix.Length..e.FullName.IndexOf('/', prefix.Length)];
            }
        }

        return string.Format(CultureInfo.InvariantCulture, "none");
    }
}
