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
/// Turns the declaration files and custom elements manifests handed over as AdditionalFiles into typed C# proxies.
/// The input contract is documented in docs/proxies.md: each AdditionalFile carries <c>OwrKind</c> metadata
/// (<c>Declaration</c>, <c>Package</c> or <c>Manifest</c>); files without it are ignored.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ProxyGenerator : IIncrementalGenerator
{
    /// <summary>The MSBuild item metadata names the generator reads from AdditionalFiles; <c>.Build</c> declares them compiler-visible.</summary>
    internal static readonly string[] MetadataNames = { "OwrKind", "OwrPackage", "OwrNamespace", "OwrEntries", "OwrFacade" };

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
        context.RegisterSourceOutput(files.Collect().Combine(rootNamespace), static (spc, input) => Generate(spc, input.Left, input.Right));
    }

    private static void Generate(SourceProductionContext spc, ImmutableArray<InputFile> inputs, string rootNamespace)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in inputs) texts[f.Path] = f.Text;
        var provider = new DictionaryFileProvider(texts);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pkgFile in inputs.Where(f => f.Kind == "Package").OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var request = new PackageRequest { PackageJsonPath = pkgFile.Path, Package = pkgFile.Package ?? "" };
            if (request.Package.Length == 0)
            {
                var pj = JsonReader.Parse(pkgFile.Text, out string? err);
                request.Package = pj?["name"].AsString ?? "";
                if (request.Package.Length == 0)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.InputInvalid, Location.None, pkgFile.Path + " has no package name (set OwrPackage or fix package.json): " + (err ?? "no \"name\" field")));
                    continue;
                }
            }
            if (pkgFile.Entries != null)
                foreach (string e in pkgFile.Entries.Split(Seps.Semicolon, StringSplitOptions.RemoveEmptyEntries)) request.Entries.Add(e.Trim());
            if (request.Entries.Count == 0) request.Entries.Add(request.Package);
            request.Facade = pkgFile.Facade ?? "";
            string facadeName = request.Facade.Length > 0 ? request.Facade : Mapping.Names.FacadeNameFor(request.Package);
            request.Namespace = pkgFile.Namespace ?? rootNamespace + "." + facadeName;
            var manifest = inputs.FirstOrDefault(f => f.Kind == "Manifest" && f.Package == request.Package);
            request.ManifestText = manifest?.Text;

            var result = ProxyBuilder.Build(provider, request, out string source, out _);
            foreach (var d in result.Diagnostics)
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.ForId(d.Id), Location.None, d.Message));
            var s = result.Stats;
            spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.Summary, Location.None,
                request.Package + ": " + s.Types.ToString(CultureInfo.InvariantCulture) + " types, " + s.Members.ToString(CultureInfo.InvariantCulture) + " members (" + s.Typed.ToString(CultureInfo.InvariantCulture) + " typed, " + s.Fallback.ToString(CultureInfo.InvariantCulture) + " with JsValue), " + s.Skipped.ToString(CultureInfo.InvariantCulture) + " skipped, " + s.Elements.ToString(CultureInfo.InvariantCulture) + " elements"));
            string hint = HintName(request.Package, used);
            spc.AddSource(hint, SourceText.From(source, Encoding.UTF8));
        }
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
    public string? Package;
    public string? Namespace;
    public string? Entries;
    public string? Facade;
    public string Text = "";
    private string _checksum = "";

    public static InputFile? Describe(AdditionalText file, AnalyzerConfigOptionsProvider options, CancellationToken ct)
    {
        var o = options.GetOptions(file);
        if (!o.TryGetValue("build_metadata.AdditionalFiles.OwrKind", out string? kind) || string.IsNullOrEmpty(kind)) return null;
        SourceText? text = file.GetText(ct);
        if (text == null) return null;
        string Meta(string name) => o.TryGetValue("build_metadata.AdditionalFiles." + name, out string? v) && !string.IsNullOrWhiteSpace(v) ? v!.Trim() : "";
        var f = new InputFile
        {
            Path = ModuleResolver.Normalize(file.Path),
            Kind = kind!,
            Package = Meta("OwrPackage").Length > 0 ? Meta("OwrPackage") : null,
            Namespace = Meta("OwrNamespace").Length > 0 ? Meta("OwrNamespace") : null,
            Entries = Meta("OwrEntries").Length > 0 ? Meta("OwrEntries") : null,
            Facade = Meta("OwrFacade").Length > 0 ? Meta("OwrFacade") : null,
            Text = text.ToString(),
        };
        f._checksum = string.Concat(text.GetChecksum().Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return f;
    }

    public bool Equals(InputFile? other) =>
        other != null && Path == other.Path && Kind == other.Kind && Package == other.Package && Namespace == other.Namespace && Entries == other.Entries && Facade == other.Facade && _checksum == other._checksum;

    public override bool Equals(object? obj) => Equals(obj as InputFile);

    public override int GetHashCode() => (Path.GetHashCode() * 31) ^ _checksum.GetHashCode();
}
