using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Oracle.Wpt;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

public sealed class WptTests : System.IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wpt-").FullName;

    public WptTests()
    {
        Put("dom/nodes/a.html", "<!doctype html><script src=/resources/testharness.js></script><script src=/resources/testharnessreport.js></script>");
        Put("dom/nodes/b.html", "<!doctype html><meta name=timeout content=long><meta name=variant content='?x'><meta name=variant content='?y'><script src=/resources/testharness.js></script>");
        Put("dom/nodes/c.any.js", "// META: global=window,worker\n// META: script=/common/x.js\n// META: variant=?q\ntest(() => {}, 'c');");
        Put("dom/nodes/d.any.js", "// META: global=worker\ntest(() => {}, 'd');");
        Put("dom/nodes/e.window.js", "test(() => {}, 'e');");
        Put("dom/nodes/f.worker.js", "x");
        Put("dom/nodes/g.sub.html", "<script src=/resources/testharness.js></script>");
        Put("dom/nodes/h-manual.html", "<script src=/resources/testharness.js></script>");
        Put("dom/nodes/ref.html", "<link rel=match href=a-ref.html>");
        Put("dom/nodes/a-ref.html", "<p>");
        Put("dom/nodes/plain.html", "<p>no harness");
        Put("dom/nodes/resources/helper.html", "<script src=/resources/testharness.js></script>");
        Put("shadow-dom/s/i.html", "<script src=/resources/testharness.js></script>");
        Put("resources/testharness.js", "// harness");
    }

    private void Put(string rel, string text)
    {
        string p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Discovery_follows_the_wpt_conventions()
    {
        WptDiscoveryResult r = WptDiscovery.Discover(_root, ["dom/nodes", "shadow-dom"]);
        Assert.Equal(
            ["/dom/nodes/a.html", "/dom/nodes/b.html?x", "/dom/nodes/b.html?y", "/dom/nodes/c.any.html?q", "/dom/nodes/e.window.html", "/shadow-dom/s/i.html"],
            r.Tests.Select(t => t.Id));
        Assert.True(r.Tests.First(t => t.Id == "/dom/nodes/b.html?x").LongTimeout);
        Assert.Equal(["/common/x.js"], r.Tests.First(t => t.Id.StartsWith("/dom/nodes/c", System.StringComparison.Ordinal)).MetaScripts);
        Assert.Equal(2, r.Skipped["worker-only"]);
        Assert.Equal(1, r.Skipped["needs-server"]);
        Assert.Equal(1, r.Skipped["manual"]);
        Assert.Equal(1, r.Skipped["reftest"]);
        Assert.Equal(1, r.Skipped["not-testharness"]);
        Assert.Equal(5, r.ToJson()["perDirectory"]!["dom/nodes"]!.GetValue<int>());
    }

    [Fact]
    public void A_missing_directory_is_an_error()
    {
        Assert.Throws<DirectoryNotFoundException>(() => WptDiscovery.Discover(_root, ["nope"]));
    }

    [Fact]
    public async Task The_resolver_wraps_any_js_and_replaces_the_report_script()
    {
        Put("dom/nodes/resources-x.txt", "");
        WptDiscoveryResult r = WptDiscovery.Discover(_root, ["dom/nodes"]);
        WptResolver res = new(_root, r.Tests);
        ResourceResponse page = (await res.ResolveAsync("/dom/nodes/c.any.html?q", CancellationToken.None))!;
        string html = System.Text.Encoding.UTF8.GetString(page.Body);
        Assert.Contains("/resources/testharness.js", html, System.StringComparison.Ordinal);
        Assert.Contains("/common/x.js", html, System.StringComparison.Ordinal);
        Assert.Contains("src=\"/dom/nodes/c.any.js\"", html, System.StringComparison.Ordinal);
        ResourceResponse report = (await res.ResolveAsync("/resources/testharnessreport.js", CancellationToken.None))!;
        Assert.Contains("add_completion_callback", System.Text.Encoding.UTF8.GetString(report.Body), System.StringComparison.Ordinal);
    }

    // The fake answers the poll for the completion result the way testharness.js's callback would have stored it.
    private static JsonNode? Complete(FakeEnginePage p, string expr)
    {
        if (expr != "window.__owrWpt || null") { return null; }
        string url = p.Spec.PathAndQuery;
        if (url.Contains("b.html?y", System.StringComparison.Ordinal)) { return null; }  // never completes: runner must time out
        if (url.Contains("a.html", System.StringComparison.Ordinal))
        {
            return JsonNode.Parse("""{"harness":{"status":0,"message":""},"tests":[{"name":"one","status":0,"message":""},{"name":"two","status":1,"message":"assert_equals: expected 1 got 2"}]}""");
        }
        if (url.Contains("e.window", System.StringComparison.Ordinal)) { throw new PageScriptException("engine fell over"); }
        return JsonNode.Parse("""{"harness":{"status":0,"message":""},"tests":[{"name":"ok","status":0,"message":""}]}""");
    }

    [Fact]
    public async Task The_runner_collects_results_per_directory_and_checks_floors()
    {
        WptDiscoveryResult found = WptDiscovery.Discover(_root, ["dom/nodes", "shadow-dom"]);
        WptRunOptions opt = new() { Timeout = System.TimeSpan.FromMilliseconds(150), LongTimeout = System.TimeSpan.FromMilliseconds(150), PollInterval = System.TimeSpan.FromMilliseconds(10) };
        WptReport rep = await WptRunner.RunAsync(new FakeEngineAdapter(Complete), _root, "rev", ["dom/nodes", "shadow-dom"], found, opt, CancellationToken.None);

        Dictionary<string, WptTestResult> by = rep.Results.ToDictionary(r => r.Id);
        Assert.Equal("OK", by["/dom/nodes/a.html"].Status);
        Assert.Equal(1, by["/dom/nodes/a.html"].Passed);
        Assert.Equal("assert_equals: expected 1 got 2", by["/dom/nodes/a.html"].Subtests[1].Message);
        Assert.Equal("TIMEOUT", by["/dom/nodes/b.html?y"].Status);
        Assert.Equal("CRASH", by["/dom/nodes/e.window.html"].Status);
        Assert.Equal("engine fell over", by["/dom/nodes/e.window.html"].Message);

        WptCounts nodes = rep.ByDirectory()["dom/nodes"];
        Assert.Equal((5, 3, 3), (nodes.Files, nodes.FilesOk, nodes.SubtestsPassed));
        Assert.Equal(1, nodes.SubtestsFailed);
        Assert.Equal("dom/nodes", rep.Summary().Split('\n')[1].Split(' ')[0]);

        string reportPath = Path.Combine(_root, "report.json");
        rep.Save(reportPath);
        JsonObject j = (JsonObject)JsonNode.Parse(File.ReadAllText(reportPath))!;
        Assert.Equal("onewebruntime-wpt-report/1", j["format"]!.GetValue<string>());
        Assert.Equal(3, j["roots"]!["dom/nodes"]!["subtestsPassed"]!.GetValue<int>());
        WptReport back = WptReport.Load(reportPath);
        Assert.Equal(rep.Area("dom/nodes").SubtestsPassed, back.Area("dom/nodes").SubtestsPassed);

        // Floors: absent file = none; raise records the numbers; a worse run then fails; raising never lowers.
        string floorsPath = Path.Combine(_root, "floors.json");
        WptFloors floors = WptFloors.Load(floorsPath);
        Assert.Empty(floors.Check(rep));
        Assert.Equal(["dom/nodes", "shadow-dom"], floors.Raise(rep));
        floors.Save(floorsPath, "rev");
        floors = WptFloors.Load(floorsPath);
        Assert.Empty(floors.Check(rep));
        Assert.Empty(floors.Raise(rep));
        WptReport worse = new() { Revision = "rev", Roots = ["dom/nodes"] };
        Assert.Contains("dom/nodes: subtests passed 0 < floor 3", floors.Check(worse));
        Assert.Empty(floors.Raise(worse));
        Assert.Equal(3, floors.Areas["dom/nodes"].SubtestsPassed);
        floors.Known["/dom/nodes/a.html"] = "two fails until Node.cloneNode lands";
        Assert.DoesNotContain("/dom/nodes/a.html", floors.Unexplained(rep));
        Assert.Contains("/dom/nodes/b.html?y", floors.Unexplained(rep));
    }
}
