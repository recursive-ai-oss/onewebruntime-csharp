using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Oracle.Chrome;
using RecursiveAI.OneWebRuntime.Oracle.Wpt;

namespace RecursiveAI.OneWebRuntime.Oracle;

internal static class Program
{
    private const string Usage = """
        oracle: Chrome for Testing traces and pixels, and the web-platform-tests runner.

          trace run     --trace <file.json> --out <dir> [--engine owr|headless] [chrome options]   run a trace on Chrome (or on our engine with --engine owr); writes <name>.log.json and captures
          trace compare <expected.log.json> <actual.log.json> [--tolerance <px>]   step-by-step diff; exit 1 when they diverge
          layout        --probe <probe.json> --out <dir> [--dpr <n>] [--owr-only] [--tolerance <px>] [chrome options]   layout-query numbers from the C# API against Chrome for Testing's script values on one fixture; exit 1 on any difference
          capture       --root <dir> --page </path> --viewport <W>x<H> [--dpr <n>] [--move <x>,<y>] [--engine owr|headless|chrome] --out <prefix>   PNG of the page (and after a pointer move)
          component-dom --site <dir> --captures <dir> --out <dir> [--viewport <W>x<H>] [--pages a.html,b.html]   component pages Chrome captured, loaded with scripts in our engine; serialized DOM compared; exit 1 on any difference
          pixeldiff     <expected.png> <actual.png> [--out <diff.png>] [--threshold <0..255>]   exit 1 when pixels differ
          wpt discover  --wpt <checkout> --dir <area> [--dir <area> ...] [--workers] [--json <file>]
          wpt run       --wpt <checkout> --dir <area> [--dir ...] --out <report.json> [--workers] [--filter <text>] [--exclude <text,text>] [--limit <n>] [--engine owr | chrome options]
          wpt floors    check|raise --report <report.json> --floors <floors.json>
          sites         record --list <file> | run | report   real pages recorded once and replayed in both engines (docs/real-pages.md)

        chrome options: --chrome <path> --driver <path> --fontconfig <file> --work <dir> --no-sandbox
        (defaults come from $ONEWEBRUNTIME_HOME, see tools/Oracle/fetch/fetch-chrome.sh)
        """;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { Console.Out.WriteLine(Usage); return args.Length == 0 ? 2 : 0; }
        Args a = new(args);
        using CancellationTokenSource cts = new();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        try
        {
            return (args[0], args.Length > 1 ? args[1] : "") switch
            {
                ("trace", "run") => await TraceRun(a, cts.Token).ConfigureAwait(false),
                ("trace", "compare") => TraceCompare(a),
                ("sites", _) => await Sites.SitesCommand.RunAsync(a, cts.Token).ConfigureAwait(false),
                ("layout", _) => await LayoutCommand(a, cts.Token).ConfigureAwait(false),
                ("capture", _) => await CaptureCommand(a, cts.Token).ConfigureAwait(false),
                ("component-dom", _) => await ComponentDom.RunAsync(a, cts.Token).ConfigureAwait(false),
                ("pixeldiff", _) => PixelDiffCommand(a),
                ("wpt", "discover") => WptDiscover(a),
                ("wpt", "run") => await WptRun(a, cts.Token).ConfigureAwait(false),
                ("wpt", "floors") => WptFloorsCommand(a),
                _ => Fail("unknown command\n" + Usage),
            };
        }
        catch (Exception e) when (e is TraceFormatException or IOException or InvalidOperationException or ArgumentException or InvalidDataException or NotSupportedException or DirectoryNotFoundException)
        {
            return Fail(e.Message);
        }
    }

    private static int Fail(string message) { Console.Error.WriteLine(message); return 2; }

    private static async Task<ChromeAdapter> StartChrome(Args a, CancellationToken ct, double? forceDpr = null)
    {
        string home = Environment.GetEnvironmentVariable("ONEWEBRUNTIME_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "onewebruntime");
        string pins = Path.Combine(home, "pins", "chrome-for-testing-156.0.8078.47");
        string work = a.Opt("--work") ?? Path.Combine(home, "work", "oracle");
        ChromeOptions o = new()
        {
            ChromePath = a.Opt("--chrome") ?? Path.Combine(pins, "chrome-linux64", "chrome"),
            DriverPath = a.Opt("--driver") ?? Path.Combine(pins, "chromedriver-linux64", "chromedriver"),
            WorkDirectory = work,
            TempDirectory = Path.Combine(home, "tmp"),
            FontConfigFile = a.Opt("--fontconfig"),
            NoSandbox = a.Flag("--no-sandbox"),
            ForceDeviceScaleFactor = forceDpr,
        };
        return await ChromeAdapter.StartAsync(o, ct).ConfigureAwait(false);
    }

    private static async Task<int> TraceRun(Args a, CancellationToken ct)
    {
        Trace trace = Trace.Load(a.Req("--trace"));
        string outDir = a.Req("--out");
        // --engine owr runs the trace on our engine instead of Chrome for Testing.
        IEngineAdapter engine = a.Opt("--engine") switch { "owr" => new OwrEngineAdapter { Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }, "headless" => new HeadlessEngineAdapter { Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }, _ => await StartChrome(a, ct).ConfigureAwait(false) };
        await using IEngineAdapter adapter = engine;
        TraceLog log = await TraceRunner.RunAsync(trace, adapter, outDir, ct).ConfigureAwait(false);
        string file = Path.Combine(outDir, trace.Name + ".log.json");
        log.Save(file);
        Console.Out.WriteLine($"{log.Entries.Count} steps on {adapter.Name} -> {file}");
        if (adapter is OwrEngineAdapter owr && owr.Console.Count > 0) { File.WriteAllLines(Path.Combine(outDir, trace.Name + ".console.txt"), owr.Console); }
        return log.Entries.Any(e => e?["error"] is not null) ? 1 : 0;
    }

    private static async Task<int> LayoutCommand(Args a, CancellationToken ct)
    {
        double tolerance = a.Opt("--tolerance") is string t ? double.Parse(t, System.Globalization.CultureInfo.InvariantCulture) : 0.01;
        // --dpr runs the fixture at that ratio; Chrome is then started at the ratio (not emulating it), as a display of that ratio would run it.
        double? dpr = a.Opt("--dpr") is string d ? double.Parse(d, System.Globalization.CultureInfo.InvariantCulture) : null;
        ChromeAdapter? chrome = a.Flag("--owr-only") ? null : await StartChrome(a, ct, dpr).ConfigureAwait(false);
        await using ChromeAdapter? _ = chrome;
        return await LayoutProbe.RunAsync(a.Req("--probe"), a.Req("--out"), chrome, tolerance, ct, dpr).ConfigureAwait(false);
    }

    private static int TraceCompare(Args a)
    {
        List<string> p = a.Positional(2);
        CompareOptions o = new() { LengthTolerance = a.Opt("--tolerance") is string t ? double.Parse(t, System.Globalization.CultureInfo.InvariantCulture) : 0.5 };
        List<Divergence> d = Comparator.Compare(TraceLog.Load(p[0]), TraceLog.Load(p[1]), o);
        Console.Out.WriteLine(Comparator.Format(d));
        return d.Count == 0 ? 0 : 1;
    }

    // Opens a page on our engine, optionally moves the pointer, and writes the viewport as PNGs: <out>.initial.png and <out>.moved.png.
    // For pages whose script needs bindings the engine does not have yet, so the trace runner's observations cannot run.
    private static async Task<int> CaptureCommand(Args a, CancellationToken ct)
    {
        string[] size = a.Req("--viewport").Split('x');
        int w = int.Parse(size[0], System.Globalization.CultureInfo.InvariantCulture), h = int.Parse(size[1], System.Globalization.CultureInfo.InvariantCulture);
        double dpr = double.Parse(a.Opt("--dpr") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
        PageSpec spec = new(new DirectoryResolver(a.Req("--root")), a.Req("--page"), w, h, dpr, []);
        string prefix = a.Req("--out");
        // --engine headless: the public headless host (virtual clock, waits for reftest-wait); --engine chrome: Chrome for Testing.
        string which = a.Opt("--engine") ?? "owr";
        await using IEngineAdapter engine = which switch { "headless" => new HeadlessEngineAdapter(), "chrome" => await StartChrome(a, ct).ConfigureAwait(false), _ => new OwrEngineAdapter() };
        IEnginePage page = await engine.OpenPageAsync(spec, ct).ConfigureAwait(false);
        await using (page.ConfigureAwait(false))
        {
            File.WriteAllBytes(prefix + ".initial.png", Png.Encode(await page.CaptureAsync(ct).ConfigureAwait(false)));
            if (a.Opt("--move") is string m)
            {
                string[] xy = m.Split(',');
                await page.DispatchAsync(new MouseInput(MouseKind.Move, double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture), 0, 0, 0, Modifiers.None), ct).ConfigureAwait(false);
                File.WriteAllBytes(prefix + ".moved.png", Png.Encode(await page.CaptureAsync(ct).ConfigureAwait(false)));
            }
        }
        foreach (string line in engine is OwrEngineAdapter o ? o.Console : engine is HeadlessEngineAdapter hd ? hd.Console : []) { Console.Error.WriteLine(line); }
        return 0;
    }

    private static int PixelDiffCommand(Args a)
    {
        List<string> p = a.Positional(1);
        PixelDiffResult r = PixelDiff.Compare(Png.Decode(File.ReadAllBytes(p[0])), Png.Decode(File.ReadAllBytes(p[1])), int.Parse(a.Opt("--threshold") ?? "0", System.Globalization.CultureInfo.InvariantCulture));
        if (a.Opt("--out") is string o) { File.WriteAllBytes(o, Png.Encode(r.DiffImage)); }
        Console.Out.WriteLine(r.ToJson().ToJsonString(Json.Indented));
        return r.DifferingPixels == 0 && !r.SizeMismatch ? 0 : 1;
    }

    private static string Checkout(Args a) => a.Opt("--wpt") ?? Path.Combine(
        Environment.GetEnvironmentVariable("ONEWEBRUNTIME_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "onewebruntime"), "wpt", "ffc4686d117de150daf1287809302e3edea82dc6");

    private static int WptDiscover(Args a)
    {
        WptDiscoveryResult r = WptDiscovery.Discover(Checkout(a), a.All("--dir"), a.Flag("--workers"));
        JsonObject j = r.ToJson();
        Console.Out.WriteLine(j.ToJsonString(Json.Indented));
        if (a.Opt("--json") is string f) { File.WriteAllText(f, j.ToJsonString(Json.Indented) + "\n"); }
        return 0;
    }

    private static async Task<int> WptRun(Args a, CancellationToken ct)
    {
        string checkout = Checkout(a);
        List<string> roots = a.All("--dir");
        WptDiscoveryResult found = WptDiscovery.Discover(checkout, roots, a.Flag("--workers"));
        if (a.Opt("--filter") is string flt) { found.Tests.RemoveAll(t => !t.Id.Contains(flt, StringComparison.Ordinal)); }
        if (a.Opt("--exclude") is string excl)
        {
            string[] parts = excl.Split(',', StringSplitOptions.RemoveEmptyEntries);
            found.Tests.RemoveAll(t => parts.Any(p => t.Id.Contains(p, StringComparison.Ordinal)));
        }
        if (a.Opt("--limit") is string lim) { int n = int.Parse(lim, System.Globalization.CultureInfo.InvariantCulture); if (found.Tests.Count > n) { found.Tests.RemoveRange(n, found.Tests.Count - n); } }
        // --engine owr runs the tests on our engine through the headless host (virtual time); the default is Chrome for Testing.
        bool ours = a.Opt("--engine") == "owr";
        await using IEngineAdapter chrome = ours ? new HeadlessEngineAdapter() : await StartChrome(a, ct).ConfigureAwait(false);
        WptRunOptions options = new() { OnResult = r => Console.Error.WriteLine($"{r.Status,-8} {r.Passed}/{r.Subtests.Count} {r.Id}") };
        WptReport report = await WptRunner.RunAsync(chrome, checkout, Path.GetFileName(checkout.TrimEnd('/')), roots, found, options, ct).ConfigureAwait(false);
        report.Save(a.Req("--out"));
        Console.Out.WriteLine(report.Summary());
        return 0;
    }

    private static int WptFloorsCommand(Args a)
    {
        string verb = a.Words.Length > 2 ? a.Words[2] : "";
        WptReport report = WptReport.Load(a.Req("--report"));
        string path = a.Req("--floors");
        WptFloors floors = WptFloors.Load(path);
        switch (verb)
        {
            case "check":
                List<string> misses = floors.Check(report);
                foreach (string m in misses) { Console.Out.WriteLine("BELOW FLOOR " + m); }
                List<string> unexplained = floors.Unexplained(report);
                Console.Out.WriteLine($"{misses.Count} floors missed; {unexplained.Count} failing files without a known reason");
                return misses.Count == 0 ? 0 : 1;
            case "raise":
                List<string> rose = floors.Raise(report);
                floors.Save(path, report.Revision);
                Console.Out.WriteLine(rose.Count == 0 ? "no floor rose" : "raised: " + string.Join(", ", rose));
                return 0;
            default:
                return Fail("floors check|raise");
        }
    }
}

internal sealed class Args
{
    internal Args(string[] args) { Words = args; }
    internal string[] Words { get; }

    internal string? Opt(string name)
    {
        int i = Array.IndexOf(Words, name);
        return i >= 0 && i + 1 < Words.Length ? Words[i + 1] : null;
    }

    internal string Req(string name) => Opt(name) ?? throw new ArgumentException("missing " + name);
    internal bool Flag(string name) => Array.IndexOf(Words, name) >= 0;
    internal List<string> All(string name)
    {
        List<string> r = [];
        for (int i = 0; i + 1 < Words.Length; i++) { if (Words[i] == name) { r.Add(Words[i + 1]); } }
        return r.Count > 0 ? r : throw new ArgumentException("missing " + name);
    }

    // Arguments that are not options or option values, after the first `skip` words.
    internal List<string> Positional(int skip)
    {
        string[] withValue = ["--out", "--root", "--page", "--viewport", "--dpr", "--move", "--threshold", "--tolerance", "--engine", "--trace", "--wpt", "--dir", "--json", "--chrome", "--driver", "--fontconfig", "--work", "--filter", "--exclude", "--limit", "--report", "--floors", "--home", "--list", "--only", "--jobs", "--user-agent"];
        List<string> r = [];
        for (int i = skip; i < Words.Length; i++)
        {
            if (withValue.Contains(Words[i])) { i++; }
            else if (!Words[i].StartsWith("--", StringComparison.Ordinal)) { r.Add(Words[i]); }
        }
        return r.Count >= 2 ? r : throw new ArgumentException("two files expected");
    }
}
