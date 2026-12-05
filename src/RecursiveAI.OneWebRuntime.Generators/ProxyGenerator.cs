using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using RecursiveAI.OneWebRuntime.Generators.Json;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators;

/// <summary>
/// Turns the declaration files and custom elements manifests of the packages the build resolved into typed C# proxies. The input is the
/// build step's items handed over as AdditionalFiles tagged with <c>OwrKind</c> (docs/proxies.md): <c>Index</c> (packages.json),
/// <c>Declaration</c> (every .d.ts), <c>Manifest</c> (custom-elements.json), <c>PackageJson</c> and <c>Options</c> (per-package overrides).
/// Files without the metadata are ignored.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ProxyGenerator : IIncrementalGenerator
{
    /// <summary>The MSBuild item metadata names the generator reads from AdditionalFiles; the generator's build file declares them compiler-visible.</summary>
    internal static readonly string[] MetadataNames = { "OwrKind" };

    /// <summary>The name of the pipeline step that gathers every input; tests read its cache state to check incrementality.</summary>
    internal const string TrackingName = "OwrInputs";

    /// <summary>The folder the generator mounts every package under, so module resolution sees an ordinary node_modules tree.</summary>
    private const string Mount = "/owr/node_modules/";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var files = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, ct) => InputFile.Describe(pair.Left, pair.Right, ct))
            .Where(static f => f != null)
            .Select(static (f, ct) => f!);
        var rootNamespace = context.AnalyzerConfigOptionsProvider.Select(static (o, ct) =>
        {
            o.GlobalOptions.TryGetValue("build_property.RootNamespace", out string? ns);
            return string.IsNullOrWhiteSpace(ns) ? "Js" : ns!;
        });
        var members = context.CompilationProvider.Select(static (c, ct) => ElementMemberSet.From(c));
        var all = files.Collect().Combine(rootNamespace).Combine(members).WithTrackingName(TrackingName);
        context.RegisterSourceOutput(all, static (spc, input) => Generate(spc, input.Left.Left, input.Left.Right, input.Right));
    }

    private sealed class PackageEntry
    {
        public string Name = "";
        public string Version = "";
        public bool Root;
        public string Directory = "";
        public string? CustomElements;
        public string BaseDir = "";
    }

    private sealed class PackageOptions
    {
        public string? Namespace;
        public string? Facade;
        public string? Entries;
        public bool Skip;
    }

    private static void Generate(SourceProductionContext spc, ImmutableArray<InputFile> inputs, string rootNamespace, ElementMemberSet members)
    {
        var indexes = inputs.Where(f => f.Kind == "Index").OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        if (indexes.Count == 0)
        {
            if (inputs.Any(f => f.Kind != "Options"))
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.InputInvalid, Location.None, "declaration files were supplied without the package index (packages.json); is the OneWebRuntime.Build step part of this project?"));
            return;
        }

        var options = ReadOptions(inputs.Where(f => f.Kind == "Options"));
        var used = new HashSet<string>(StringComparer.Ordinal);
        // Every index contributes its packages to one module tree, so a package of the app's own (declared next to the project) can import the
        // npm packages the build resolved, and the other way round.
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        var packages = new List<PackageEntry>();
        foreach (var index in indexes)
        {
            var parsed = JsonReader.Parse(index.Text, out string? err);
            if (parsed == null || !parsed.IsObject)
            {
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.InputInvalid, Location.None, index.Path + " is not a valid package index: " + (err ?? "not an object")));
                continue;
            }
            string baseDir = Dir(index.Path);
            foreach (var p in parsed["packages"].AsArray)
            {
                var e = new PackageEntry
                {
                    Name = p["name"].AsString ?? "",
                    Version = p["version"].AsString ?? "",
                    Root = p["root"].IsTrue,
                    Directory = p["directory"].AsString ?? "",
                    CustomElements = p["customElements"].AsString,
                    BaseDir = baseDir,
                };
                if (e.Name.Length == 0 || e.Directory.Length == 0 || e.Directory.Contains(".."))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.InputInvalid, Location.None, "a package entry in " + index.Path + " has no name or directory and was ignored"));
                    continue;
                }
                packages.Add(e);
            }
        }
        {

            // Mount each package's files at /owr/node_modules/<name>/…; of two versions of one name the root, then the highest version, is the one
            // other packages' imports find (the build's import map scopes tell the runtime which copy each importer gets; declarations only need one).
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            var mounted = new Dictionary<string, PackageEntry>(StringComparer.Ordinal);
            foreach (var p in packages.OrderByDescending(p => p.Root).ThenByDescending(p => p.Version, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal))
                if (!mounted.ContainsKey(p.Name)) mounted[p.Name] = p;
            var manifestOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var anyManifest = new Dictionary<string, string>(StringComparer.Ordinal);
            var hasPackageJson = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in inputs)
            {
                if (f.Kind != "Declaration" && f.Kind != "Manifest" && f.Kind != "PackageJson") continue;
                foreach (var p in mounted.Values)
                {
                    string prefix = p.BaseDir + "/" + p.Directory.Trim('/') + "/";
                    if (!f.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    string rel = f.Path.Substring(prefix.Length);
                    texts[Mount + p.Name + "/" + rel] = f.Text;
                    if (rel == "package.json") hasPackageJson.Add(p.Name);
                    if (f.Kind == "Manifest")
                    {
                        string? target = p.CustomElements != null ? ModuleResolver.Normalize(p.CustomElements) : null;
                        if (target != null && ModuleResolver.Normalize(rel) == target) manifestOf[p.Name] = f.Text;
                        else if (!anyManifest.ContainsKey(p.Name) || string.Equals(rel, "custom-elements.json", StringComparison.Ordinal)) anyManifest[p.Name] = f.Text;
                    }
                    break;
                }
            }
            var provider = new DictionaryFileProvider(texts);

            foreach (var p in packages.Where(p => p.Root && ReferenceEquals(mounted[p.Name], p)).OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                string pkgJson = Mount + p.Name + "/package.json";
                if (!hasPackageJson.Contains(p.Name)) texts[pkgJson] = "{\"name\":" + JsonString(p.Name) + "}";
                options.TryGetValue(p.Name, out var opt);
                if (opt != null && opt.Skip) continue;
                var request = new PackageRequest { PackageJsonPath = pkgJson, Package = p.Name };
                if (opt?.Entries != null)
                    foreach (string e in opt.Entries.Split(Seps.EntrySeparators, StringSplitOptions.RemoveEmptyEntries)) request.Entries.Add(e.Trim());
                if (request.Entries.Count == 0) request.Entries.Add(p.Name);
                request.Facade = opt?.Facade ?? "";
                string facadeName = request.Facade.Length > 0 ? request.Facade : Mapping.Names.FacadeNameFor(p.Name);
                request.Namespace = opt?.Namespace ?? rootNamespace + "." + facadeName;
                request.ManifestText = manifestOf.TryGetValue(p.Name, out string? m) ? m : anyManifest.TryGetValue(p.Name, out m) ? m : null;

                var result = ProxyBuilder.Build(provider, request, out string source, out _, members.Names, emitted);
                foreach (var d in result.Diagnostics)
                    spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.ForId(d.Id), Location.None, d.Message));
                var s = result.Stats;
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.Summary, Location.None,
                    request.Package + ": " + s.Types.ToString(CultureInfo.InvariantCulture) + " types, " + s.Members.ToString(CultureInfo.InvariantCulture) + " members (" + s.Typed.ToString(CultureInfo.InvariantCulture) + " typed, " + s.Fallback.ToString(CultureInfo.InvariantCulture) + " with JsValue), " + s.Skipped.ToString(CultureInfo.InvariantCulture) + " skipped, " + s.Elements.ToString(CultureInfo.InvariantCulture) + " elements"));
                spc.AddSource(HintName(request.Package, used), SourceText.From(source, Encoding.UTF8));
            }
        }
    }

    /// <summary>The Options file: one line per package, tab-separated: name, namespace, facade, entries, generate (empty fields keep the defaults).</summary>
    private static Dictionary<string, PackageOptions> ReadOptions(IEnumerable<InputFile> files)
    {
        var map = new Dictionary<string, PackageOptions>(StringComparer.Ordinal);
        foreach (var f in files.OrderBy(f => f.Path, StringComparer.Ordinal))
            foreach (string raw in f.Text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                string[] c = line.Split('\t');
                if (c[0].Length == 0) continue;
                string? At(int i) => i < c.Length && c[i].Trim().Length > 0 ? c[i].Trim() : null;
                map[c[0]] = new PackageOptions { Namespace = At(1), Facade = At(2), Entries = At(3), Skip = string.Equals(At(4), "false", StringComparison.OrdinalIgnoreCase) };
            }
        return map;
    }

    private static string Dir(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash <= 0 ? "" : path.Substring(0, slash);
    }

    private static string JsonString(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s) sb.Append(c == '"' || c == '\\' ? "\\" + c : c.ToString());
        return sb.Append('"').ToString();
    }

    private static string HintName(string package, HashSet<string> used)
    {
        var sb = new StringBuilder("OneWebRuntime.Proxies.");
        foreach (char c in package) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        string name = sb.ToString();
        string unique = name;
        int i = 2;
        while (!used.Add(unique)) unique = name + i++.ToString(CultureInfo.InvariantCulture);
        return unique + ".g.cs";
    }
}

/// <summary>One AdditionalFile the generator cares about. Equality ignores the text and compares its checksum, so an unchanged file does not rerun the pipeline.</summary>
internal sealed class InputFile : IEquatable<InputFile>
{
    public string Path = "";
    public string Kind = "";
    public string Text = "";
    private string _checksum = "";

    public static InputFile? Describe(AdditionalText file, AnalyzerConfigOptionsProvider provider, CancellationToken ct)
    {
        var o = provider.GetOptions(file);
        if (!o.TryGetValue("build_metadata.AdditionalFiles.OwrKind", out string? kind) || string.IsNullOrEmpty(kind)) return null;
        SourceText? text = file.GetText(ct);
        if (text == null) return null;
        var f = new InputFile { Path = ModuleResolver.Normalize(file.Path), Kind = kind!.Trim(), Text = text.ToString() };
        f._checksum = string.Concat(text.GetChecksum().Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return f;
    }

    public bool Equals(InputFile? other) => other != null && Path == other.Path && Kind == other.Kind && _checksum == other._checksum;

    public override bool Equals(object? obj) => Equals(obj as InputFile);

    public override int GetHashCode() => (Path.GetHashCode() * 31) ^ _checksum.GetHashCode();
}

/// <summary>
/// The names of the members of the platform's HTMLElement type in the compilation, so the generator knows exactly which proxy members hide an
/// inherited one. When the type is not there the generator falls back to a table built from the Web IDL.
/// </summary>
internal sealed class ElementMemberSet : IEquatable<ElementMemberSet>
{
    private const string ElementType = "RecursiveAI.OneWebRuntime.Html.HTMLElement";

    public HashSet<string>? Names;
    private string _key = "";

    public static ElementMemberSet From(Compilation compilation)
    {
        var result = new ElementMemberSet();
        var type = compilation.GetTypeByMetadataName(ElementType);
        if (type == null) return result;
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (INamedTypeSymbol? t = type; t != null; t = t.BaseType)
            foreach (var m in t.GetMembers())
                if (!m.IsImplicitlyDeclared && m.DeclaredAccessibility != Accessibility.Private && m.Kind != SymbolKind.NamedType && m.MetadataName != ".ctor" && m.MetadataName != ".cctor")
                    names.Add(m.Name);
        result.Names = names;
        result._key = string.Join("|", names.OrderBy(n => n, StringComparer.Ordinal));
        return result;
    }

    public bool Equals(ElementMemberSet? other) => other != null && _key == other._key && (Names == null) == (other.Names == null);

    public override bool Equals(object? obj) => Equals(obj as ElementMemberSet);

    public override int GetHashCode() => _key.GetHashCode();
}
