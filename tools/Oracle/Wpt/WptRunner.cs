using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle.Wpt;

/// <summary>One subtest outcome as testharness.js reports it.</summary>
/// <param name="Name">Subtest name.</param>
/// <param name="Status">PASS, FAIL, TIMEOUT, NOTRUN or PRECONDITION_FAILED.</param>
/// <param name="Message">Failure message, or empty.</param>
public sealed record WptSubtest(string Name, string Status, string Message);

/// <summary>The result of one test file (or variant).</summary>
public sealed class WptTestResult
{
    /// <summary>Test id.</summary>
    public required string Id { get; init; }
    /// <summary>File inside the checkout.</summary>
    public required string File { get; init; }
    /// <summary>Directory of the file.</summary>
    public required string Directory { get; init; }
    /// <summary>Harness status: OK, ERROR, TIMEOUT, PRECONDITION_FAILED, or CRASH when the engine could not run the page at all.</summary>
    public required string Status { get; init; }
    /// <summary>Harness message, or the crash reason.</summary>
    public string Message { get; init; } = "";
    /// <summary>All subtests, in order.</summary>
    public IReadOnlyList<WptSubtest> Subtests { get; init; } = [];

    /// <summary>Subtests that passed.</summary>
    public int Passed => Subtests.Count(s => s.Status == "PASS");

    /// <summary>True when the file ran to completion and every subtest passed.</summary>
    public bool FullyPassing => Status == "OK" && Subtests.All(s => s.Status == "PASS");
}

/// <summary>Counts for a set of test files.</summary>
public sealed class WptCounts
{
    /// <summary>Files run.</summary>
    public int Files { get; set; }
    /// <summary>Files whose harness status was OK.</summary>
    public int FilesOk { get; set; }
    /// <summary>Files whose harness status was anything else (ERROR, TIMEOUT, CRASH, ...).</summary>
    public int FilesNotOk { get; set; }
    /// <summary>Files where the harness completed and every subtest passed.</summary>
    public int FilesFullyPassing { get; set; }
    /// <summary>Subtests reported.</summary>
    public int Subtests { get; set; }
    /// <summary>Subtests that passed.</summary>
    public int SubtestsPassed { get; set; }
    /// <summary>Subtests that failed (FAIL).</summary>
    public int SubtestsFailed { get; set; }
    /// <summary>Subtests that timed out, did not run or had a failed precondition.</summary>
    public int SubtestsOther { get; set; }

    internal void Add(WptTestResult r)
    {
        Files++;
        if (r.Status == "OK") { FilesOk++; } else { FilesNotOk++; }
        if (r.FullyPassing) { FilesFullyPassing++; }
        foreach (WptSubtest s in r.Subtests)
        {
            Subtests++;
            if (s.Status == "PASS") { SubtestsPassed++; }
            else if (s.Status == "FAIL") { SubtestsFailed++; }
            else { SubtestsOther++; }
        }
    }

    /// <summary>The counts as JSON.</summary>
    public JsonObject ToJson() => new()
    {
        ["files"] = Files, ["filesOk"] = FilesOk, ["filesNotOk"] = FilesNotOk, ["filesFullyPassing"] = FilesFullyPassing,
        ["subtests"] = Subtests, ["subtestsPassed"] = SubtestsPassed, ["subtestsFailed"] = SubtestsFailed, ["subtestsOther"] = SubtestsOther,
    };
}

/// <summary>A finished run: per-file results and the per-directory counts derived from them.</summary>
public sealed class WptReport
{
    /// <summary>Format tag written to the file.</summary>
    public const string Format = "onewebruntime-wpt-report/1";

    /// <summary>The WPT revision the checkout is at.</summary>
    public string Revision { get; init; } = "";
    /// <summary>Adapter label.</summary>
    public string Engine { get; init; } = "";
    /// <summary>The directories asked for.</summary>
    public IReadOnlyList<string> Roots { get; init; } = [];
    /// <summary>Per-file results.</summary>
    public List<WptTestResult> Results { get; } = [];
    /// <summary>What discovery left out, by reason.</summary>
    public IReadOnlyDictionary<string, int> Skipped { get; init; } = new Dictionary<string, int>();

    /// <summary>Counts per directory (exact directory of each file), in name order.</summary>
    public SortedDictionary<string, WptCounts> ByDirectory()
    {
        SortedDictionary<string, WptCounts> d = new(StringComparer.Ordinal);
        foreach (WptTestResult r in Results)
        {
            if (!d.TryGetValue(r.Directory, out WptCounts? c)) { d[r.Directory] = c = new WptCounts(); }
            c.Add(r);
        }
        return d;
    }

    /// <summary>Counts over every file under <paramref name="area"/> (a directory path; its sub-directories included).</summary>
    public WptCounts Area(string area)
    {
        WptCounts c = new();
        foreach (WptTestResult r in Results.Where(r => r.File.StartsWith(area.TrimEnd('/') + "/", StringComparison.Ordinal))) { c.Add(r); }
        return c;
    }

    /// <summary>The report as JSON: counts per directory and per file, with every failure's name and message.</summary>
    public JsonObject ToJson()
    {
        JsonObject dirs = [];
        foreach (KeyValuePair<string, WptCounts> kv in ByDirectory()) { dirs[kv.Key] = kv.Value.ToJson(); }
        JsonObject roots = [];
        foreach (string root in Roots) { roots[root] = Area(root).ToJson(); }
        JsonArray tests = [];
        foreach (WptTestResult r in Results)
        {
            JsonArray failures = [];
            foreach (WptSubtest s in r.Subtests.Where(s => s.Status != "PASS"))
            {
                failures.Add(new JsonObject { ["name"] = s.Name, ["status"] = s.Status, ["message"] = s.Message });
            }
            tests.Add(new JsonObject
            {
                ["id"] = r.Id, ["file"] = r.File, ["status"] = r.Status, ["message"] = r.Message,
                ["subtests"] = r.Subtests.Count, ["passed"] = r.Passed, ["failures"] = failures,
            });
        }
        JsonObject skipped = [];
        foreach (KeyValuePair<string, int> kv in Skipped.OrderBy(k => k.Key, StringComparer.Ordinal)) { skipped[kv.Key] = kv.Value; }
        return new JsonObject
        {
            ["format"] = Format, ["revision"] = Revision, ["engine"] = Engine, ["roots"] = roots, ["directories"] = dirs, ["skipped"] = skipped, ["tests"] = tests,
        };
    }

    /// <summary>Writes the JSON report.</summary>
    public void Save(string path) => File.WriteAllText(path, ToJson().ToJsonString(Json.Indented) + "\n");

    /// <summary>Reads a saved report back (counts and failures; enough for floor checks and summaries).</summary>
    public static WptReport Load(string path)
    {
        JsonObject o = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException(path + " is not a report");
        WptReport r = new()
        {
            Revision = o["revision"]?.GetValue<string>() ?? "", Engine = o["engine"]?.GetValue<string>() ?? "",
            Roots = [.. (o["roots"] as JsonObject ?? []).Select(k => k.Key)],
        };
        foreach (JsonNode? t in o["tests"] as JsonArray ?? [])
        {
            string file = t?["file"]?.GetValue<string>() ?? "";
            int total = t?["subtests"]?.GetValue<int>() ?? 0, passed = t?["passed"]?.GetValue<int>() ?? 0;
            List<WptSubtest> subs = [];
            for (int i = 0; i < passed; i++) { subs.Add(new WptSubtest("", "PASS", "")); }
            foreach (JsonNode? f in t?["failures"] as JsonArray ?? []) { subs.Add(new WptSubtest(f?["name"]?.GetValue<string>() ?? "", f?["status"]?.GetValue<string>() ?? "FAIL", f?["message"]?.GetValue<string>() ?? "")); }
            _ = total;
            r.Results.Add(new WptTestResult
            {
                Id = t?["id"]?.GetValue<string>() ?? file, File = file, Directory = file.Contains('/', StringComparison.Ordinal) ? file[..file.LastIndexOf('/')] : "",
                Status = t?["status"]?.GetValue<string>() ?? "ERROR", Message = t?["message"]?.GetValue<string>() ?? "", Subtests = subs,
            });
        }
        return r;
    }

    /// <summary>A plain-text table: one row per directory, files and subtests passed of total.</summary>
    public string Summary()
    {
        StringBuilder b = new();
        b.AppendLine(CultureInfo.InvariantCulture, $"{"directory",-44} {"files",6} {"ok",6} {"all-pass",9} {"subtests",9} {"pass",8} {"fail",7} {"other",7}");
        WptCounts total = new();
        foreach (KeyValuePair<string, WptCounts> kv in ByDirectory())
        {
            WptCounts c = kv.Value;
            b.AppendLine(CultureInfo.InvariantCulture, $"{kv.Key,-44} {c.Files,6} {c.FilesOk,6} {c.FilesFullyPassing,9} {c.Subtests,9} {c.SubtestsPassed,8} {c.SubtestsFailed,7} {c.SubtestsOther,7}");
        }
        foreach (WptTestResult r in Results) { total.Add(r); }
        b.AppendLine(CultureInfo.InvariantCulture, $"{"total",-44} {total.Files,6} {total.FilesOk,6} {total.FilesFullyPassing,9} {total.Subtests,9} {total.SubtestsPassed,8} {total.SubtestsFailed,7} {total.SubtestsOther,7}");
        return b.ToString();
    }
}

/// <summary>Runner settings.</summary>
public sealed class WptRunOptions
{
    /// <summary>Wall-clock limit for a normal test, from page open to completion callback. testharness.js has its own, shorter, timeout; this one catches a page that never reports. Default 20 s.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);
    /// <summary>Limit for tests that declare the long timeout. Default 70 s.</summary>
    public TimeSpan LongTimeout { get; init; } = TimeSpan.FromSeconds(70);
    /// <summary>Gap between polls for the completion result. Default 20 ms.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(20);
    /// <summary>Viewport width. Default 800.</summary>
    public int Width { get; init; } = 800;
    /// <summary>Viewport height. Default 600.</summary>
    public int Height { get; init; } = 600;
    /// <summary>Called after each test with its result (progress output).</summary>
    public Action<WptTestResult>? OnResult { get; init; }
}

/// <summary>Serves a WPT checkout to a page: files as they are, the report hook in place of <c>testharnessreport.js</c>, and generated wrappers for <c>.any.js</c> / <c>.window.js</c> tests.</summary>
public sealed class WptResolver : IResourceResolver, IServerHandlers
{
    private readonly WptHandlers _handlers = new();

    /// <summary>Installed in place of <c>/resources/testharnessreport.js</c>: stores the completion result where the runner polls for it.</summary>
    public const string ReportScript = """
        // Like wptrunner: results go to the callback, not into a rendered report (which would need a laid-out page).
        setup({ output: false });
        add_completion_callback(function (tests, harness) {
          window.__owrWpt = {
            harness: { status: harness.status, message: harness.message === null || harness.message === undefined ? '' : String(harness.message) },
            tests: tests.map(function (t) { return { name: String(t.name), status: t.status, message: t.message === null || t.message === undefined ? '' : String(t.message) }; })
          };
        });
        """;

    private readonly DirectoryResolver _files;
    private readonly Dictionary<string, WptTest> _wrapped = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WptTest> _workerScripts = new(StringComparer.Ordinal);

    /// <summary>Creates a resolver over <paramref name="checkout"/> that can wrap the script tests among <paramref name="tests"/>.</summary>
    /// <param name="checkout">The WPT checkout.</param>
    /// <param name="tests">The tests whose script wrappers to generate.</param>
    /// <param name="engineRunsHarness">True when the engine runs testharness.js itself: <c>testharnessreport.js</c> is then served unmodified and <c>testdriver-vendor.js</c> connects <c>test_driver</c> to the engine.</param>
    public WptResolver(string checkout, IEnumerable<WptTest> tests, bool engineRunsHarness = false)
    {
        ArgumentNullException.ThrowIfNull(tests);
        DirectoryResolver files = new(checkout);
        _files = engineRunsHarness
            ? files.With("/resources/testdriver-vendor.js", "text/javascript; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(RecursiveAI.OneWebRuntime.Headless.TestDriverScript.Source))
            : files.With("/resources/testharnessreport.js", "text/javascript; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(ReportScript));
        // WPT's server serves the Web IDL parser under this name; idlharness tests load it.
        string parser = Path.Combine(checkout, "resources", "webidl2", "lib", "webidl2.js");
        if (File.Exists(parser))
        {
            _files = _files.With("/resources/WebIDLParser.js", "text/javascript; charset=utf-8", File.ReadAllBytes(parser));
        }

        foreach (WptTest t in tests.Where(t => t.Kind == WptKind.ScriptInWindow))
        {
            int q = t.Url.IndexOf('?', StringComparison.Ordinal);
            string page = q >= 0 ? t.Url[..q] : t.Url;
            _wrapped[page] = t;
            if (t.Global is WptGlobal.DedicatedWorker or WptGlobal.SharedWorker or WptGlobal.DedicatedWorkerModule or WptGlobal.SharedWorkerModule)
            {
                _workerScripts[WorkerScriptUrl(page)] = t;
            }
        }
    }

    /// <inheritdoc/>
    public ValueTask<ResourceResponse?> ResolveAsync(string pathAndQuery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pathAndQuery);
        int q = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        string path = q >= 0 ? pathAndQuery[..q] : pathAndQuery;
        if (_workerScripts.TryGetValue(path, out WptTest? w)) { return ValueTask.FromResult<ResourceResponse?>(new ResourceResponse(200, "text/javascript; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(WorkerScript(w)))); }
        if (_wrapped.TryGetValue(path, out WptTest? t)) { return ValueTask.FromResult<ResourceResponse?>(new ResourceResponse(200, "text/html; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(Wrapper(t)))); }
        ValueTask<ResourceResponse?> file = _files.ResolveAsync(pathAndQuery, cancellationToken);
        // The server fills in its names in files marked .sub.: everything is the one origin here.
        if (path.Contains(".sub.", StringComparison.Ordinal) && file.IsCompletedSuccessfully && file.Result is { } found)
        {
            return ValueTask.FromResult<ResourceResponse?>(new ResourceResponse(found.Status, found.ContentType, System.Text.Encoding.UTF8.GetBytes(Substitute(System.Text.Encoding.UTF8.GetString(found.Body)))));
        }
        return file;
    }

    /// <inheritdoc/>
    public Host.ResourceResponse? Handle(Host.ResourceRequest request) => _handlers.Handle(request);

    /// <inheritdoc/>
    public Host.IWebSocketChannel? Connect(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin) => WptHandlers.Connect(url, protocols, initiatorOrigin);

    private static string Substitute(string text)
    {
        string host = new Uri(OwrEngineAdapter.Origin).Host;
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\{\{(host|domains\[[^\]]*\]|hosts\[[^\]]*\]\[[^\]]*\])\}\}", host);
        return System.Text.RegularExpressions.Regex.Replace(text, @"\{\{ports\[(\w+)\]\[\d+\]\}\}", static m => m.Groups[1].Value is "https" or "wss" or "h2" ? "443" : "80");
    }

    // x.any.worker.html -> x.any.worker.js, x.any.sharedworker-module.html -> x.any.sharedworker-module.js.
    // A shared worker runs the same generated script as the dedicated one, so the name carries "worker" for both.
    private static string WorkerScriptUrl(string pageUrl) =>
        pageUrl.Replace(".sharedworker-module.html", ".worker-module.html", StringComparison.Ordinal).Replace(".sharedworker.html", ".worker.html", StringComparison.Ordinal) is var p ? p[..^".html".Length] + ".js" : pageUrl;

    // The worker script WPT builds for a .any.js test: the global marker, the harness, the META scripts, the test file, then done().
    private static string WorkerScript(WptTest t)
    {
        bool module = t.Global is WptGlobal.DedicatedWorkerModule or WptGlobal.SharedWorkerModule;
        StringBuilder b = new();
        b.Append("self.GLOBAL = { isWindow: function () { return false; }, isWorker: function () { return true; }, isShadowRealm: function () { return false; } };\n");
        void Load(string path) => b.Append(module ? "import " : "importScripts(").Append('"').Append(path.Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"').Append(module ? ";\n" : ");\n");
        Load("/resources/testharness.js");
        foreach (string s in t.MetaScripts) { Load(s); }
        Load("/" + t.File);
        b.Append("done();\n");
        return b.ToString();
    }

    // A page that starts the worker and relays its results through testharness.js's fetch_tests_from_worker (what wptserve generates).
    private static string WorkerPage(WptTest t)
    {
        string url = t.Url;
        int q = url.IndexOf('?', StringComparison.Ordinal);
        string scriptUrl = t.Global == WptGlobal.WorkerFile ? "/" + t.File + (q >= 0 ? url[q..] : "") : WorkerScriptUrl(q >= 0 ? url[..q] : url) + (q >= 0 ? url[q..] : "");
        string start = t.Global switch
        {
            WptGlobal.SharedWorker => "new SharedWorker(\"" + scriptUrl + "\")",
            WptGlobal.SharedWorkerModule => "new SharedWorker(\"" + scriptUrl + "\", { type: \"module\" })",
            WptGlobal.DedicatedWorkerModule => "new Worker(\"" + scriptUrl + "\", { type: \"module\" })",
            _ => "new Worker(\"" + scriptUrl + "\")",
        };
        return "<!doctype html>\n<meta charset=utf-8>\n<title>" + System.Net.WebUtility.HtmlEncode(t.File) + "</title>\n"
            + "<script src=\"/resources/testharness.js\"></script>\n<script src=\"/resources/testharnessreport.js\"></script>\n<div id=log></div>\n"
            + "<script>fetch_tests_from_worker(" + start + ");</script>\n";
    }

    // The page WPT builds for a .any.js test in a window: harness, report hook, the META scripts, then the test file.
    private static string Wrapper(WptTest t)
    {
        if (t.Global != WptGlobal.Window) { return WorkerPage(t); }
        StringBuilder b = new();
        b.Append("<!doctype html>\n<meta charset=utf-8>\n<title>").Append(System.Net.WebUtility.HtmlEncode(t.File)).Append("</title>\n");
        b.Append("<script>self.GLOBAL = { isWindow: function () { return true; }, isWorker: function () { return false; }, isShadowRealm: function () { return false; } };</script>\n");
        b.Append("<script src=\"/resources/testharness.js\"></script>\n<script src=\"/resources/testharnessreport.js\"></script>\n");
        foreach (string s in t.MetaScripts) { b.Append("<script src=\"").Append(System.Net.WebUtility.HtmlEncode(s)).Append("\"></script>\n"); }
        b.Append("<div id=log></div>\n<script src=\"/").Append(System.Net.WebUtility.HtmlEncode(t.File)).Append("\"></script>\n");
        return b.ToString();
    }
}

/// <summary>Runs discovered tests on an adapter and collects the testharness.js results.</summary>
public static class WptRunner
{
    /// <summary>Runs every discovered test, one fresh page each, and returns the report.</summary>
    public static async Task<WptReport> RunAsync(IEngineAdapter adapter, string checkout, string revision, IReadOnlyList<string> roots, WptDiscoveryResult discovered, WptRunOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(discovered);
        options ??= new WptRunOptions();
        WptResolver resolver = new(checkout, discovered.Tests, adapter is IHarnessEngine);
        WptReport report = new() { Revision = revision, Engine = adapter.Name, Roots = roots, Skipped = discovered.Skipped };
        foreach (WptTest test in discovered.Tests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WptTestResult r = await RunOneAsync(adapter, resolver, test, options, cancellationToken).ConfigureAwait(false);
            report.Results.Add(r);
            options.OnResult?.Invoke(r);
        }
        return report;
    }

    /// <summary>Runs one test.</summary>
    public static async Task<WptTestResult> RunOneAsync(IEngineAdapter adapter, IResourceResolver resolver, WptTest test, WptRunOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(options);
        TimeSpan limit = test.LongTimeout ? options.LongTimeout : options.Timeout;
        Stopwatch clock = Stopwatch.StartNew();
        try
        {
            PageSpec spec = new(resolver, test.Url, options.Width, options.Height, 1, []);
            if (adapter is IHarnessEngine harness)
            {
                // The engine's own harness support: subtests and completion come from testharness.js through its callbacks, on virtual time.
                return FromHarness(test, await harness.RunTestAsync(spec, limit.TotalMilliseconds, cancellationToken).ConfigureAwait(false));
            }
            IEnginePage page = await adapter.OpenPageAsync(spec, cancellationToken).ConfigureAwait(false);
            await using (page.ConfigureAwait(false))
            {
                // A page on virtual time runs until the harness reports or its clock reaches the limit; no polling in real time.
                if (page is IVirtualTimePage virtualPage && !virtualPage.RunUntilGlobal("__owrWpt", limit, out string stopped))
                {
                    JsonNode? last = await page.EvaluateAsync("window.__owrWpt || null", cancellationToken).ConfigureAwait(false);
                    return last is JsonObject lo ? Parse(test, lo) : Fail(test, "TIMEOUT", "no completion callback: " + stopped);
                }
                for (;;)
                {
                    JsonNode? v = await page.EvaluateAsync("window.__owrWpt || null", cancellationToken).ConfigureAwait(false);
                    if (v is JsonObject o) { return Parse(test, o); }
                    if (clock.Elapsed > limit) { return Fail(test, "TIMEOUT", "no completion callback within " + limit.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " s"); }
                    await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception e) when (e is PageScriptException or InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
        {
            return Fail(test, "CRASH", e.Message);
        }
    }

    private static WptTestResult FromHarness(WptTest t, RecursiveAI.OneWebRuntime.Headless.HarnessResult h)
    {
        string[] harness = ["OK", "ERROR", "TIMEOUT", "PRECONDITION_FAILED"];
        string[] sub = ["PASS", "FAIL", "TIMEOUT", "NOTRUN", "PRECONDITION_FAILED"];
        return new WptTestResult
        {
            Id = t.Id, File = t.File, Directory = t.Directory, Status = harness[(int)h.Status], Message = h.Message,
            Subtests = [.. h.Subtests.Select(s => new WptSubtest(s.Name, sub[(int)s.Status], s.Message))],
        };
    }

    private static WptTestResult Fail(WptTest t, string status, string message) => new() { Id = t.Id, File = t.File, Directory = t.Directory, Status = status, Message = message };

    private static WptTestResult Parse(WptTest t, JsonObject o)
    {
        string[] harness = ["OK", "ERROR", "TIMEOUT", "PRECONDITION_FAILED"];
        string[] sub = ["PASS", "FAIL", "TIMEOUT", "NOTRUN", "PRECONDITION_FAILED"];
        int hs = o["harness"]?["status"]?.GetValue<int>() ?? 1;
        List<WptSubtest> subs = [];
        foreach (JsonNode? n in o["tests"] as JsonArray ?? [])
        {
            int s = n?["status"]?.GetValue<int>() ?? 1;
            subs.Add(new WptSubtest(n?["name"]?.GetValue<string>() ?? "", s >= 0 && s < sub.Length ? sub[s] : "FAIL", n?["message"]?.GetValue<string>() ?? ""));
        }
        return new WptTestResult
        {
            Id = t.Id, File = t.File, Directory = t.Directory, Status = hs >= 0 && hs < harness.Length ? harness[hs] : "ERROR",
            Message = o["harness"]?["message"]?.GetValue<string>() ?? "", Subtests = subs,
        };
    }
}

/// <summary>
/// Per-area minimums a run must reach. Floors only rise: <see cref="Raise"/> never lowers one, and a report below a
/// floor fails <see cref="Check"/>. Known failures carry the reason they are accepted.
/// </summary>
public sealed class WptFloors
{
    /// <summary>Format tag written to the file.</summary>
    public const string Format = "onewebruntime-wpt-floors/1";

    /// <summary>Area (directory path) to its minimums.</summary>
    public SortedDictionary<string, (int FilesFullyPassing, int SubtestsPassed)> Areas { get; } = new(StringComparer.Ordinal);
    /// <summary>Test id to the reason its failures are known.</summary>
    public SortedDictionary<string, string> Known { get; } = new(StringComparer.Ordinal);

    /// <summary>Reads a floors file; a missing file is an empty set of floors.</summary>
    public static WptFloors Load(string path)
    {
        WptFloors f = new();
        if (!File.Exists(path)) { return f; }
        JsonObject o = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException(path + " is not a floors file");
        foreach (KeyValuePair<string, JsonNode?> kv in o["areas"] as JsonObject ?? [])
        {
            f.Areas[kv.Key] = (kv.Value?["filesFullyPassing"]?.GetValue<int>() ?? 0, kv.Value?["subtestsPassed"]?.GetValue<int>() ?? 0);
        }
        foreach (KeyValuePair<string, JsonNode?> kv in o["known"] as JsonObject ?? []) { f.Known[kv.Key] = kv.Value?.GetValue<string>() ?? ""; }
        return f;
    }

    /// <summary>Writes the floors file.</summary>
    public void Save(string path, string revision)
    {
        JsonObject areas = [];
        foreach (KeyValuePair<string, (int FilesFullyPassing, int SubtestsPassed)> kv in Areas)
        {
            areas[kv.Key] = new JsonObject { ["filesFullyPassing"] = kv.Value.FilesFullyPassing, ["subtestsPassed"] = kv.Value.SubtestsPassed };
        }
        JsonObject known = [];
        foreach (KeyValuePair<string, string> kv in Known) { known[kv.Key] = kv.Value; }
        File.WriteAllText(path, new JsonObject { ["format"] = Format, ["revision"] = revision, ["areas"] = areas, ["known"] = known }.ToJsonString(Json.Indented) + "\n");
    }

    /// <summary>Compares a report with the floors of the areas it covered; returns one message per floor missed.</summary>
    public List<string> Check(WptReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        List<string> misses = [];
        foreach (KeyValuePair<string, (int FilesFullyPassing, int SubtestsPassed)> kv in Areas)
        {
            if (!report.Roots.Any(r => kv.Key == r || kv.Key.StartsWith(r.TrimEnd('/') + "/", StringComparison.Ordinal))) { continue; }
            WptCounts c = report.Area(kv.Key);
            if (c.FilesFullyPassing < kv.Value.FilesFullyPassing) { misses.Add($"{kv.Key}: files fully passing {c.FilesFullyPassing} < floor {kv.Value.FilesFullyPassing}"); }
            if (c.SubtestsPassed < kv.Value.SubtestsPassed) { misses.Add($"{kv.Key}: subtests passed {c.SubtestsPassed} < floor {kv.Value.SubtestsPassed}"); }
        }
        return misses;
    }

    /// <summary>Raises each covered root's floor to the report's numbers where they are higher; never lowers one. Returns the areas that rose.</summary>
    public List<string> Raise(WptReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        List<string> rose = [];
        foreach (string root in report.Roots)
        {
            WptCounts c = report.Area(root);
            (int f, int s) = Areas.TryGetValue(root, out var cur) ? cur : (0, 0);
            if (c.FilesFullyPassing > f || c.SubtestsPassed > s || !Areas.ContainsKey(root))
            {
                Areas[root] = (Math.Max(f, c.FilesFullyPassing), Math.Max(s, c.SubtestsPassed));
                rose.Add(root);
            }
        }
        return rose;
    }

    /// <summary>Ids of failing files that have no entry in <see cref="Known"/>.</summary>
    public List<string> Unexplained(WptReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return [.. report.Results.Where(r => !r.FullyPassing && !Known.ContainsKey(r.Id)).Select(r => r.Id)];
    }
}
