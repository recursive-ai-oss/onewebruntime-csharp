using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.ConsoleApi;
using RecursiveAI.OneWebRuntime.Headless;
using RecursiveAI.OneWebRuntime.Host;
using HostIResourceResolver = RecursiveAI.OneWebRuntime.Host.IResourceResolver;
using HostResourceRequest = RecursiveAI.OneWebRuntime.Host.ResourceRequest;
using HostResourceResponse = RecursiveAI.OneWebRuntime.Host.ResourceResponse;

namespace RecursiveAI.OneWebRuntime.Oracle.Sites;

/// <summary>
/// Loads a recording in the headless host. It runs in a process of its own, so that a crash, a stack overflow or a hang is a result of
/// that page and not the end of the run.
/// </summary>
internal static class EngineSide
{
    public static void Run(string directory, string output)
    {
        Recording recording = Recording.Load(directory);
        SiteResult result = new() { Status = "ok" };
        Stopwatch clock = Stopwatch.StartNew();
        HeadlessPage? page = null;
        // Where the time went, stage by stage, with the layout work each did: what a profile of a slow page starts from.
        JsonObject timing = [];
        string current = "";
        long started = 0;
        int flushes = 0, rebuilds = 0;
        void Enter(string name)
        {
            if (current.Length > 0)
            {
                JsonObject stage = new() { ["ms"] = clock.ElapsedMilliseconds - started };
                if (page is not null)
                {
                    stage["flushes"] = page.View.MutationFlushCount - flushes;
                    stage["rebuilds"] = page.View.MutationRebuildCount - rebuilds;
                    stage["lastRebuildReason"] = page.View.LastMutationRebuildReason;
                    (flushes, rebuilds) = (page.View.MutationFlushCount, page.View.MutationRebuildCount);
                }
                timing[current] = stage;
            }
            (current, started) = (name, clock.ElapsedMilliseconds);
            if (name.Length > 0)
            {
                Stage(name);
            }
        }
        try
        {
            Enter("load");
            page = HeadlessPage.Load(new Uri(recording.Url), new HeadlessOptions
            {
                Resolver = new Replay(recording),
                Clock = new ManualClock(DateTimeOffset.FromUnixTimeMilliseconds(recording.Time)),
                Width = ChromeSide.Width,
                Height = ChromeSide.Height,
                // A browser run headless has no pointing device, so its pages match (hover: none) and (pointer: none).
                Media = new RecursiveAI.OneHtml.Css.MediaFeatures
                {
                    PrimaryPointer = RecursiveAI.OneHtml.Css.PointerCapability.None,
                    Hover = RecursiveAI.OneHtml.Css.HoverCapability.None,
                    AnyPointer = RecursiveAI.OneHtml.Css.PointerCapability.None,
                    AnyHover = RecursiveAI.OneHtml.Css.HoverCapability.None,
                },
                InitScripts = [PageScripts.SiteEnvironment],
            });
            Enter("settle");
            RunResult run = page.RunUntilIdle(ChromeSide.SettleMilliseconds);
            if (run.Reason is StopReason.StepBudget)
            {
                result.Status = "no-settle";
                result.Detail = run.Reason.ToString();
            }
            Enter("facts");
            HeadlessPage loaded = page;
            string facts = loaded.RunOnLoop(() => loaded.Script.Realm.Js.Evaluate(PageScripts.SiteFacts, "facts.js").ToString()!);
            result.Facts = JsonNode.Parse(facts);
            Enter("paint");
            var image = loaded.Capture();
            File.WriteAllBytes(Path.Combine(output, "owr.png"), Png.Encode(new PixelBuffer(image.Width, image.Height, image.Pixels)));
            Enter("");
        }
        catch (Exception e)
        {
            // Whatever the engine throws for a page is that page's result.
            result.Status = "exception";
            Enter("");
            result.Detail = e.GetType().Name + ": " + e.Message + "\n" + string.Join('\n', (e.StackTrace ?? "").Split('\n').Take(12));
        }
        if (page is not null)
        {
            // A script the host stopped for running too long is our time limit (wall time, so a busy machine reaches it sooner), not an error of
            // the page: the page's result is that it timed out.
            const string Stopped = "JsLimitException: Execution was interrupted by the host";
            if (page.UncaughtErrors.Any(e => e.Message.StartsWith(Stopped, StringComparison.Ordinal)) && result.Status != "exception")
            {
                result.Status = "timeout";
                result.Detail = "a script ran longer than the time limit";
            }
            result.Errors.AddRange(page.UncaughtErrors.Where(e => !e.Message.StartsWith(Stopped, StringComparison.Ordinal)).Select(e => (JsonNode)SiteResult.Error(e.Message, e.Source ?? "", e.Line, e.Column, e.Stack)));
            result.Console.AddRange(page.Console.Where(m => m.Level == ConsoleLevel.Error).Select(m => m.Text));
            // A rejection nothing handles reaches the console only; Chrome reports it beside its exceptions.
            const string Rejected = "Uncaught (in promise) ";
            result.Errors.AddRange(result.Console.Where(m => m.StartsWith(Rejected, StringComparison.Ordinal))
                .Select(m => (JsonNode)SiteResult.Error(m.Split('\n')[0], "", 0, 0)));
        }
        result.Served = recording.Served;
        result.Missing.AddRange(recording.Missing.Order(StringComparer.Ordinal));
        result.Milliseconds = clock.ElapsedMilliseconds;
        timing["allocatedMegabytes"] = GC.GetTotalAllocatedBytes() >> 20;
        timing["gcPauseMs"] = (long)GC.GetTotalPauseDuration().TotalMilliseconds;
        timing["gen2Collections"] = GC.CollectionCount(2);
        result.Timing = timing;
        result.Save(Path.Combine(output, "owr.json"));
    }

    private static void Stage(string name)
    {
        System.Console.Out.WriteLine("stage " + name);
        System.Console.Out.Flush();
    }

    private sealed class Replay(Recording recording) : HostIResourceResolver
    {
        public ValueTask<HostResourceResponse> FetchAsync(HostResourceRequest request, CancellationToken cancellationToken)
        {
            Uri url = request.Url;
            string method = request.Method;
            string? post = request.Body.IsEmpty ? null : System.Text.Encoding.UTF8.GetString(request.Body.Span);
            for (int redirects = 0; ; redirects++)
            {
                Recorded? answer = recording.Find(method, url.AbsoluteUri, post);
                if (answer is null)
                {
                    throw new ResourceResolverException("Not in the recording: " + url.AbsoluteUri);
                }
                string? location = answer.Headers.FirstOrDefault(h => h.Key.Equals("location", StringComparison.OrdinalIgnoreCase)).Value;
                if (request.Redirect == "follow" && answer.Status is 301 or 302 or 303 or 307 or 308 && location is not null && redirects < 20)
                {
                    url = new Uri(url, location);
                    if (answer.Status == 303 || (answer.Status < 303 && method == "POST"))
                    {
                        (method, post) = ("GET", null);
                    }
                    continue;
                }
                return ValueTask.FromResult(new HostResourceResponse(answer.Status, new MemoryStream(answer.Body, writable: false))
                {
                    FinalUrl = url,
                    Headers = [.. answer.Headers.SelectMany(h => h.Value.Split('\n').Select(v => KeyValuePair.Create(h.Key, v)))],
                });
            }
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("The network is off.");
    }
}
