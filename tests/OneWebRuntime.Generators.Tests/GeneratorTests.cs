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

    private const string Dir = "/w/obj/owr-npm/types/p@1.0.0/";

    private static string IndexJson(string extra = "") =>
        "{\"packages\":[{\"name\":\"p\",\"version\":\"1.0.0\",\"root\":true,\"directory\":\"types/p@1.0.0\",\"types\":\"index.d.ts\"" + extra + "}]}";

    // The build step's layout: packages.json, then every package under types/<name>@<version>/, tagged the way the generator's build file tags the items.
    private static (List<AdditionalText> Texts, Provider Options) Inputs(string dts = "export declare class A { n: number; go(): void; }", string? extra = null, string? options = "p\tApp.P\t\t")
    {
        var texts = new List<AdditionalText>
        {
            new Text("/w/obj/owr-npm/packages.json", IndexJson()),
            new Text(Dir + "package.json", "{\"name\":\"p\",\"types\":\"index.d.ts\"}"),
            new Text(Dir + "index.d.ts", dts),
            new Text("/w/readme.txt", "not an input"),
        };
        var o = new Provider();
        o.Set("/w/obj/owr-npm/packages.json", "OwrKind", "Index");
        o.Set(Dir + "package.json", "OwrKind", "PackageJson");
        o.Set(Dir + "index.d.ts", "OwrKind", "Declaration");
        if (extra != null)
        {
            texts.Add(new Text(Dir + "extra.d.ts", extra));
            o.Set(Dir + "extra.d.ts", "OwrKind", "Declaration");
        }
        if (options != null)
        {
            texts.Add(new Text("/w/obj/owr-npm/proxy-options.tsv", options));
            o.Set("/w/obj/owr-npm/proxy-options.tsv", "OwrKind", "Options");
        }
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
        var (texts, o) = Inputs(options: null);
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(o).RunGenerators(Compilation());
        Assert.Contains("namespace App.P;", driver.GetRunResult().GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void Syntax_the_parser_does_not_understand_is_a_warning_naming_file_and_line_and_the_rest_still_generates()
    {
        var (texts, options) = Inputs(extra: "export declare const q: ;");
        // extra.d.ts is only reached through an import.
        texts[2] = new Text(Dir + "index.d.ts", "export * from './extra'; export declare class A { n: number }");
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options).RunGenerators(Compilation());
        var run = driver.GetRunResult().Results.Single();
        var warning = Assert.Single(run.Diagnostics, d => d.Id == "OWR001");
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("extra.d.ts:1", warning.GetMessage());
        Assert.Contains("class A", run.GeneratedSources.Single().SourceText.ToString());
    }

    [Fact]
    public void Declarations_without_a_package_index_and_an_index_that_is_not_json_are_reported()
    {
        var (texts, options) = Inputs();
        texts.RemoveAt(0);
        var driver = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options).RunGenerators(Compilation());
        var run = driver.GetRunResult().Results.Single();
        Assert.Contains(run.Diagnostics, d => d.Id == "OWR009" && d.GetMessage().Contains("packages.json"));
        Assert.Empty(run.GeneratedSources);

        var (texts2, options2) = Inputs();
        texts2[0] = new Text("/w/obj/owr-npm/packages.json", "{ nope");
        run = NewDriver().AddAdditionalTexts(texts2.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options2).RunGenerators(Compilation()).GetRunResult().Results.Single();
        Assert.Contains(run.Diagnostics, d => d.Id == "OWR009" && d.GetMessage().Contains("not a valid package index"));
        Assert.Empty(run.GeneratedSources);
    }

    [Fact]
    public void Only_root_packages_get_proxies_and_dependencies_are_found_by_module_resolution()
    {
        var (texts, options) = Inputs("import { B } from 'dep'; export declare class A { b: B }");
        texts[0] = new Text("/w/obj/owr-npm/packages.json", "{\"packages\":[{\"name\":\"p\",\"version\":\"1.0.0\",\"root\":true,\"directory\":\"types/p@1.0.0\"},{\"name\":\"dep\",\"version\":\"2.0.0\",\"root\":false,\"directory\":\"types/dep@2.0.0\"}]}");
        texts.Add(new Text("/w/obj/owr-npm/types/dep@2.0.0/index.d.ts", "export declare class B { x: number }"));
        texts.Add(new Text("/w/obj/owr-npm/types/dep@2.0.0/package.json", "{\"name\":\"dep\",\"types\":\"index.d.ts\"}"));
        options.Set("/w/obj/owr-npm/types/dep@2.0.0/index.d.ts", "OwrKind", "Declaration");
        options.Set("/w/obj/owr-npm/types/dep@2.0.0/package.json", "OwrKind", "PackageJson");
        var run = NewDriver().AddAdditionalTexts(texts.ToImmutableArray()).WithUpdatedAnalyzerConfigOptions(options).RunGenerators(Compilation()).GetRunResult().Results.Single();
        string text = Assert.Single(run.GeneratedSources).SourceText.ToString();
        Assert.Contains("class B", text);
    }

    [Fact]
    public void An_unreadable_manifest_is_a_warning_and_a_missing_entry_is_a_warning()
    {
        var (texts, options) = Inputs();
        texts.Add(new Text(Dir + "custom-elements.json", "{ nope"));
        options.Set(Dir + "custom-elements.json", "OwrKind", "Manifest");
        texts[4] = new Text("/w/obj/owr-npm/proxy-options.tsv", "p\tApp.P\t\tp,p/missing");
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
        for (int i = 0; i < texts.Count; i++) driver = driver.ReplaceAdditionalText(texts[i], same[i]);
        driver = driver.RunGenerators(compilation);
        var step = driver.GetRunResult().Results.Single().TrackedSteps[ProxyGenerator.TrackingName].Single();
        Assert.All(step.Outputs, o => Assert.True(o.Reason == IncrementalStepRunReason.Cached || o.Reason == IncrementalStepRunReason.Unchanged, o.Reason.ToString()));

        var changed = Inputs("export declare class A { n: number; extra: string }").Texts;
        driver = driver.ReplaceAdditionalText(same[2], changed[2]).RunGenerators(compilation);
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
