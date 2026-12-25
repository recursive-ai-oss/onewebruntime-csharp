using System;
using System.Buffers.Binary;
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
    public static void Run(string directory, string output, string? userAgent = null)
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
                Playback = new StandInPlayback(),
                Media = new RecursiveAI.OneHtml.Css.MediaFeatures
                {
                    PrimaryPointer = RecursiveAI.OneHtml.Css.PointerCapability.None,
                    Hover = RecursiveAI.OneHtml.Css.HoverCapability.None,
                    AnyPointer = RecursiveAI.OneHtml.Css.PointerCapability.None,
                    AnyHover = RecursiveAI.OneHtml.Css.HoverCapability.None,
                },
                InitScripts = userAgent is null ? [HeadlessChromeScreen, PageScripts.SiteEnvironment] : [HeadlessChromeScreen, PageScripts.SiteEnvironment, NavigatorAgent(userAgent)],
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
            result.Errors.AddRange(page.Console.Where(m => m.Level == ConsoleLevel.Error && m.Text.StartsWith(Rejected, StringComparison.Ordinal))
                .Select(m => (JsonNode)SiteResult.Error(m.Text.Split('\n')[0], m.Source ?? "", m.Line, m.Column)));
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

    // A string given for the run is what page script reads, as Chrome reports it under the same option (HTML 8.9.1.1).
    private static string NavigatorAgent(string userAgent)
    {
        string agent = JsonValue.Create(userAgent)!.ToJsonString();
        string version = JsonValue.Create(userAgent.StartsWith("Mozilla/", StringComparison.Ordinal) ? userAgent[8..] : userAgent)!.ToJsonString();
        return "for (const [name, value] of [['userAgent', " + agent + "], ['appVersion', " + version + "]]) "
            + "Object.defineProperty(Navigator.prototype, name, { get: () => value, configurable: true, enumerable: true });";
    }

    // Headless Chrome, which recorded the page and gives the result we compare with, reports an 800 by 600 screen whatever viewport it is
    // given, and pages lay themselves out by it. A host here reports the viewport.
    private const string HeadlessChromeScreen =
        "for (const [name, value] of [['width', 800], ['height', 600], ['availWidth', 800], ['availHeight', 600]]) "
        + "Object.defineProperty(Screen.prototype, name, { get: () => value, configurable: true, enumerable: true });";

    private sealed class Replay(Recording recording) : HostIResourceResolver
    {
        public ValueTask<HostResourceResponse> FetchAsync(HostResourceRequest request, CancellationToken cancellationToken)
        {
            Uri url = request.Url;
            string method = request.Method;
            string? post = request.Body.IsEmpty ? null : System.Text.Encoding.UTF8.GetString(request.Body.Span);
            for (int redirects = 0; ; redirects++)
            {
                Recorded? answer = recording.Find(method, url.AbsoluteUri, post) ?? (method == "GET" ? InPlaceOfAvif(url) : null);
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
                List<KeyValuePair<string, string>> headers = [.. answer.Headers.SelectMany(h => h.Value.Split('\n').Select(v => KeyValuePair.Create(h.Key, v)))];
                byte[] body = Negotiated(request, url, answer.Body, headers);
                return ValueTask.FromResult(new HostResourceResponse(answer.Status, new MemoryStream(body, writable: false))
                {
                    FinalUrl = url,
                    Headers = [.. headers],
                });
            }
        }

        // Where a page offers AVIF and another format, Chrome took the AVIF and ours asks for the other, which was never recorded. A blank PNG
        // of the AVIF's size stands in when exactly one recorded picture in the same folder has the same name up to the first dot.
        private Recorded? InPlaceOfAvif(Uri url)
        {
            string path = url.AbsolutePath;
            if (!(path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            string address = url.GetLeftPart(UriPartial.Path);
            int name = address.LastIndexOf('/') + 1;
            string stem = address[..(address.IndexOf('.', name) + 1)];
            return recording.Only(stem, ".avif") is { } avif && TryAvifSize(avif.Body, out int width, out int height)
                ? new Recorded(200, [KeyValuePair.Create("content-type", "image/png"), KeyValuePair.Create("access-control-allow-origin", "*")], Blank(width, height))
                : null;
        }

        private static byte[] Blank(int width, int height) => Png.Encode(new PixelBuffer(width, height, new byte[width * height * 4]));

        // Chrome asks for AVIF, so a server that negotiates answered the recording with it. Ours does not ask, and such a server would send
        // another format of the same size: a blank PNG stands in for that, which leaves the layout as the real answer would.
        private static byte[] Negotiated(HostResourceRequest request, Uri url, byte[] body, List<KeyValuePair<string, string>> headers)
        {
            bool asked = request.Headers.Any(h => h.Key.Equals("accept", StringComparison.OrdinalIgnoreCase) && h.Value.Contains("image/avif", StringComparison.OrdinalIgnoreCase));
            int type = headers.FindIndex(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase));
            if (asked || type < 0 || !headers[type].Value.StartsWith("image/avif", StringComparison.OrdinalIgnoreCase)
                || url.AbsolutePath.EndsWith(".avif", StringComparison.OrdinalIgnoreCase) || !TryAvifSize(body, out int width, out int height))
            {
                return body;
            }

            headers[type] = KeyValuePair.Create(headers[type].Key, "image/png");
            return Blank(width, height);
        }

        // The largest image spatial extents property (ISO/IEC 23008-12 section 6.5.3): the picture's own, beside any thumbnail or tile.
        private static bool TryAvifSize(ReadOnlySpan<byte> avif, out int width, out int height)
        {
            (width, height) = (0, 0);
            for (int at = avif.IndexOf("ispe"u8); at >= 0 && at + 16 <= avif.Length;)
            {
                uint w = BinaryPrimitives.ReadUInt32BigEndian(avif[(at + 8)..]), h = BinaryPrimitives.ReadUInt32BigEndian(avif[(at + 12)..]);
                if (w is > 0 and <= 8192 && h is > 0 and <= 8192 && (long)w * h > (long)width * height)
                {
                    (width, height) = ((int)w, (int)h);
                }

                int next = avif[(at + 4)..].IndexOf("ispe"u8);
                at = next < 0 ? -1 : at + 4 + next;
            }

            return width > 0;
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("The network is off.");
    }
}
