using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.Syntax;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

/// <summary>
/// The corpus packages through the real registry. These need the network (or a warm cache) and take a while, so they run only when
/// <c>OWR_NPM_LIVE</c> is set; <c>OWR_NPM_CACHE</c>, <c>OWR_NPM_OUT</c> and <c>OWR_NPM_LOG</c> choose the cache, output and report locations.
/// </summary>
public sealed class CorpusTests
{
    private static readonly (string Name, string Version)[] Corpus =
    [
        ("lit", "3.3.3"), ("react", "19.3.1"), ("react-dom", "19.3.1"), ("@shoelace-style/shoelace", "2.20.1"), ("date-fns", "4.4.0"), ("zod", "4.6.7"),
    ];

    private static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    private static NpmBuildOptions Options(string out_, bool offline, string environment = "development")
    {
        var o = new NpmBuildOptions
        {
            OutputDirectory = out_,
            CacheDirectory = Env("OWR_NPM_CACHE", Path.Combine(Path.GetTempPath(), "owr-npm-cache")),
            LockFilePath = Path.Combine(out_, "..", "onewebruntime.lock.json"),
            Offline = offline,
            Environment = environment,
        };
        foreach (var (n, v) in Corpus)
        {
            o.Packages.Add(new JsPackageRequest(n, v));
        }

        return o;
    }

    [Fact]
    public async Task Corpus_resolves_verifies_converts_and_rebuilds_offline_identically()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("OWR_NPM_LIVE") is not null, "set OWR_NPM_LIVE to run the registry corpus");
        string root = Env("OWR_NPM_OUT", Path.Combine(Path.GetTempPath(), "owr-npm-out"));
        string log = Env("OWR_NPM_LOG", Path.Combine(root, "report.txt"));
        Directory.CreateDirectory(root);
        string first = Path.Combine(root, "first", "out");
        string second = Path.Combine(root, "second", "out");
        foreach (string d in new[] { first, second })
        {
            Directory.CreateDirectory(d);
        }

        File.Delete(Path.Combine(root, "first", "onewebruntime.lock.json"));
        File.Delete(Path.Combine(root, "second", "onewebruntime.lock.json"));
        var sb = new StringBuilder();

        // Online from whatever the cache has, producing the lock file.
        NpmBuildResult r1 = await NpmBuild.RunAsync(Options(first, offline: false));
        foreach (BuildDiagnostic d in r1.Diagnostics)
        {
            sb.AppendLine(d.ToString());
        }

        foreach (PackageSummary s in r1.Packages)
        {
            sb.AppendLine(s.Name + "@" + s.Version + " modules=" + s.ModulesEmitted + " converted=" + s.ModulesConverted + " assets=" + s.AssetsEmitted + " bytes=" + s.Bytes);
        }

        // The same lock file, offline: outputs must be byte-identical.
        File.Copy(Path.Combine(root, "first", "onewebruntime.lock.json"), Path.Combine(root, "second", "onewebruntime.lock.json"), overwrite: true);
        NpmBuildResult r2 = await NpmBuild.RunAsync(Options(second, offline: true));
        Assert.Equal(File.ReadAllBytes(r1.ArchivePath!), File.ReadAllBytes(r2.ArchivePath!));
        Assert.Equal(r1.ImportMapJson, r2.ImportMapJson);
        Assert.Equal(r1.LockFileText, r2.LockFileText);
        sb.AppendLine("offline rebuild identical: archive " + new FileInfo(r1.ArchivePath!).Length + " bytes");

        // Every emitted module parses.
        var archive = new Archive(r1.ArchivePath!);
        var counts = new SortedDictionary<string, (int Ok, int Bad)>(StringComparer.Ordinal);
        foreach (string name in archive.Names.Where(n => n.EndsWith(".js", StringComparison.Ordinal) || n.EndsWith(".mjs", StringComparison.Ordinal)))
        {
            string[] parts = name.Split('/');
            string pkg = name.StartsWith("_npm/@", StringComparison.Ordinal) ? parts[1] + "/" + parts[2] : parts.Length > 1 ? parts[1] : name;
            ParseResult pr = JsParser.Parse(archive.Text(name), new ParseOptions { Goal = ParseGoal.Module, FileName = name, MaxDepth = 4096 });
            counts.TryGetValue(pkg, out var c);
            counts[pkg] = pr.HasErrors ? (c.Ok, c.Bad + 1) : (c.Ok + 1, c.Bad);
            if (pr.HasErrors)
            {
                sb.AppendLine("PARSE FAIL " + name + ": " + pr.Diagnostics[0].Headline);
            }
        }

        foreach (var (pkg, c) in counts)
        {
            sb.AppendLine("parse " + pkg + ": ok=" + c.Ok + " failed=" + c.Bad);
        }

        File.WriteAllText(log, sb.ToString());
        Assert.True(r1.Succeeded);
        Assert.All(counts, kv => Assert.Equal(0, kv.Value.Bad));
    }

    [Fact]
    public async Task Corpus_modules_evaluate_in_oneecma()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("OWR_NPM_LIVE") is not null, "set OWR_NPM_LIVE to run the registry corpus");
        string root = Env("OWR_NPM_OUT", Path.Combine(Path.GetTempPath(), "owr-npm-out"));
        string dir = Path.Combine(root, "eval");
        Directory.CreateDirectory(Path.Combine(dir, "out"));
        NpmBuildOptions o = Options(Path.Combine(dir, "out"), offline: false);
        o.LockFilePath = Path.Combine(dir, "onewebruntime.lock.json");
        NpmBuildResult r = await NpmBuild.RunAsync(o);
        var archive = new Archive(r.ArchivePath!);
        var report = new StringBuilder();

        string Run(string name, string module, string expression, string? prelude = null)
        {
            var host = new ImportMapHost(archive, r.ImportMapJson).Add("/app/" + name + ".js", module);
            var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
            try
            {
                // The engine has no console of its own; the web runtime supplies one.
                engine.Evaluate("globalThis.console = { log() {}, warn() {}, error() {}, info() {}, debug() {} };");
                if (prelude is not null)
                {
                    engine.Evaluate(prelude);
                }

                engine.EvaluateModule("/app/" + name + ".js");
                string v = engine.ToDisplayString(engine.Evaluate(expression));
                report.AppendLine(name + ": ok " + v);
                return v;
            }
            catch (Exception e)
            {
                report.AppendLine(name + ": FAILED " + e.GetType().Name + ": " + e.Message.Split('\n')[0]);
                File.WriteAllText(Path.Combine(dir, name + ".error.txt"), e.ToString());
                throw;
            }
        }

        try
        {
            string react = Run("react", "import React from 'react'; import * as NS from 'react'; const el = React.createElement('div', { id: 'a' }, 'hi'); globalThis.result = JSON.stringify({ type: el.type, id: el.props.id, kids: el.props.children, named: typeof NS.useState, same: NS.createElement === React.createElement });", "globalThis.result");
            Assert.Contains("\"type\":\"div\"", react);
            Assert.Contains("\"same\":true", react);
            Run("zod", "import { z } from 'zod'; const s = z.object({ a: z.string() }); globalThis.result = JSON.stringify([s.safeParse({ a: 'x' }).success, s.safeParse({ a: 1 }).success]);", "globalThis.result");
            Run("datefns", "import { addDays, format } from 'date-fns'; globalThis.result = format(addDays(new Date(2020, 0, 30), 3), 'yyyy-MM-dd');", "globalThis.result");
            // Lit needs the DOM classes it extends at load time; a few empty stand-ins are all this test supplies.
            string stubs = "globalThis.queueMicrotask = (f) => Promise.resolve().then(f); globalThis.window = globalThis; globalThis.HTMLElement = class {}; globalThis.document = { createTreeWalker() { return {}; }, createElement() { return {}; }, createComment() { return {}; } }; globalThis.customElements = { define() {}, get() {} }; globalThis.CSSStyleSheet = class { replaceSync() {} }; globalThis.ShadowRoot = class {}; globalThis.Document = class {}; globalThis.Node = class {}; globalThis.Text = class {};";
            Run("lit", "import { html, LitElement } from 'lit'; const t = html`<p>${1}</p>`; globalThis.result = JSON.stringify({ strings: t.strings.length, values: t.values, element: typeof LitElement });", "globalThis.result", stubs);
        }
        finally
        {
            File.WriteAllText(Path.Combine(root, "eval-report.txt"), report.ToString());
        }
    }
}
