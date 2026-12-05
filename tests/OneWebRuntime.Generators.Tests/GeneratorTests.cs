using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>The incremental generator driven the way the compiler drives it: AdditionalFiles with OwrKind metadata in, source and OWR diagnostics out.</summary>
public sealed class GeneratorTests
{
    private sealed class Text : AdditionalText
    {
        private readonly string _content;
        public Text(string path, string content) { Path = path; _content = content; }
        public override string Path { get; }
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_content);
    }

    private sealed class Options : AnalyzerConfigOptions
    {
        private readonly Dictionary<string, string> _values;
        public Options(Dictionary<string, string> values) { _values = values; }
        public override bool TryGetValue(string key, out string value) => _values.TryGetValue(key, out value!);
    }

    private sealed class Provider : AnalyzerConfigOptionsProvider
    {
        private readonly Dictionary<string, Dictionary<string, string>> _perFile = new Dictionary<string, Dictionary<string, string>>();
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(new Dictionary<string, string> { ["build_property.RootNamespace"] = "App" });
        public void Set(string path, params string[] keyValues)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < keyValues.Length; i += 2) d["build_metadata.AdditionalFiles." + keyValues[i]] = keyValues[i + 1];
            _perFile[path] = d;
        }
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(new Dictionary<string, string>());
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Options(_perFile.TryGetValue(textFile.Path, out var d) ? d : new Dictionary<string, string>());
    }

    private static (List<AdditionalText> Texts, Provider Options) Inputs(string dts = "export declare class A { n: number; go(): void; }", string? extra = null)
    {
        var texts = new List<AdditionalText>
        {
            new Text("/w/node_modules/p/package.json", "{\"name\":\"p\",\"types\":\"index.d.ts\"}"),
            new Text("/w/node_modules/p/index.d.ts", dts),
            new Text("/w/readme.txt", "not an input"),
        };
        if (extra != null) texts.Add(new Text("/w/node_modules/p/extra.d.ts", extra));
        var o = new Provider();
        o.Set("/w/node_modules/p/package.json", "OwrKind", "Package", "OwrPackage", "p", "OwrNamespace", "App.P");
        o.Set("/w/node_modules/p/index.d.ts", "OwrKind", "Declaration");
        if (extra != null) o.Set("/w/node_modules/p/extra.d.ts", "OwrKind", "Declaration");
        return (texts, o);
    }

    private static CSharpGeneratorDriver NewDriver() =>
        CSharpGeneratorDriver.Create(new[] { new ProxyGenerator().AsSourceGenerator() }, driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    private static CSharpCompilation Compilation() => CSharpCompilation.Create("t");

    [Fact]
    public void Declaration_files_become_a_generated_source_and_unrelated_additional_files_are_ignored()
    {
        var (texts, options) = Inputs();
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options).RunGenerators(Compilation());
        var run = driver.GetRunResult().Results.Single();
        var source = Assert.Single(run.GeneratedSources);
        Assert.EndsWith(".g.cs", source.HintName);
        string text = source.SourceText.ToString();
        Assert.Contains("namespace App.P;", text);
        Assert.Contains("public partial class A", text);
        Assert.Contains(run.Diagnostics, d => d.Id == "OWR010" && d.GetMessage().Contains("1 types"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void The_namespace_defaults_to_the_root_namespace_plus_the_facade_name()
    {
        var (texts, _) = Inputs();
        var o = new Provider();
        o.Set("/w/node_modules/p/package.json", "OwrKind", "Package", "OwrPackage", "p");
        o.Set("/w/node_modules/p/index.d.ts", "OwrKind", "Declaration");
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(o).RunGenerators(Compilation());
        Assert.Contains("namespace App.P;", driver.GetRunResult().GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void Syntax_the_parser_does_not_understand_is_a_warning_naming_file_and_line_and_the_rest_still_generates()
    {
        var (texts, options) = Inputs(extra: "export declare const q: ;");
        // extra.d.ts is only reached through an import.
        texts[1] = new Text("/w/node_modules/p/index.d.ts", "export * from './extra'; export declare class A { n: number }");
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options).RunGenerators(Compilation());
        var run = driver.GetRunResult().Results.Single();
        var warning = Assert.Single(run.Diagnostics, d => d.Id == "OWR001");
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("extra.d.ts:1", warning.GetMessage());
        Assert.Contains("class A", run.GeneratedSources.Single().SourceText.ToString());
    }

    [Fact]
    public void A_package_json_without_a_name_is_reported()
    {
        var texts = new List<AdditionalText> { new Text("/w/node_modules/p/package.json", "{}") };
        var o = new Provider();
        o.Set("/w/node_modules/p/package.json", "OwrKind", "Package");
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(o).RunGenerators(Compilation());
        var run = driver.GetRunResult().Results.Single();
        Assert.Contains(run.Diagnostics, d => d.Id == "OWR009");
        Assert.Empty(run.GeneratedSources);
    }

    [Fact]
    public void An_unreadable_manifest_is_a_warning_and_a_missing_entry_is_a_warning()
    {
        var (texts, options) = Inputs();
        texts.Add(new Text("/w/node_modules/p/custom-elements.json", "{ nope"));
        options.Set("/w/node_modules/p/custom-elements.json", "OwrKind", "Manifest", "OwrPackage", "p");
        options.Set("/w/node_modules/p/package.json", "OwrKind", "Package", "OwrPackage", "p", "OwrEntries", "p;p/missing");
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options).RunGenerators(Compilation());
        var run = driver.GetRunResult().Results.Single();
        Assert.Contains(run.Diagnostics, d => d.Id == "OWR006" && d.Severity == DiagnosticSeverity.Warning);
        Assert.Contains(run.Diagnostics, d => d.Id == "OWR007" && d.GetMessage().Contains("p/missing"));
    }

    [Fact]
    public void An_unchanged_second_run_is_served_from_the_cache_and_a_changed_file_reruns()
    {
        var (texts, options) = Inputs();
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options);
        var compilation = Compilation();
        driver = driver.RunGenerators(compilation);
        // Replace every text with a fresh instance of the same content: the checksums match, so nothing reruns.
        var same = Inputs().Texts;
        driver = driver.ReplaceAdditionalText(texts[0], same[0]).ReplaceAdditionalText(texts[1], same[1]).ReplaceAdditionalText(texts[2], same[2]);
        driver = driver.RunGenerators(compilation);
        var step = driver.GetRunResult().Results.Single().TrackedSteps[ProxyGenerator.TrackingName].Single();
        Assert.All(step.Outputs, o => Assert.True(o.Reason == IncrementalStepRunReason.Cached || o.Reason == IncrementalStepRunReason.Unchanged, o.Reason.ToString()));

        var changed = Inputs("export declare class A { n: number; extra: string }").Texts;
        driver = driver.ReplaceAdditionalText(same[1], changed[1]).RunGenerators(compilation);
        step = driver.GetRunResult().Results.Single().TrackedSteps[ProxyGenerator.TrackingName].Single();
        Assert.All(step.Outputs, o => Assert.Equal(IncrementalStepRunReason.Modified, o.Reason));
        Assert.Contains("Extra", driver.GetRunResult().GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void Hidden_inherited_members_are_decided_from_the_compilations_element_type()
    {
        var (texts, options) = Inputs("export declare class El extends HTMLElement { title: string; extra: number; }\ndeclare global { interface HTMLElementTagNameMap { 'p-el': El } }");
        var withBase = CSharpCompilation.Create("t", new[] { CSharpSyntaxTree.ParseText("namespace RecursiveAI.OneWebRuntime.Html { public class HTMLElement { public string Title { get; set; } = \"\"; } }") });
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options).RunGenerators(withBase);
        string text = driver.GetRunResult().GeneratedTrees.Single().ToString();
        Assert.Contains("public new string Title", text);
        Assert.DoesNotContain("public new double Extra", text);
    }
}
