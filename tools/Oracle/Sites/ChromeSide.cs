using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle.Sites;

/// <summary>Records a page with Chrome from the live network, and replays a recording in Chrome with the network off.</summary>
internal static class ChromeSide
{
    public const int Width = 1280;
    public const int Height = 800;
    public const int SettleMilliseconds = 10_000;
    private const int ReadingMilliseconds = 500;
    private const int SettleSlices = 10;
    private const int BusySeconds = 20;

    // Notes that a script of the page asked for the user agent; reading it for the report goes through the same getter afterwards.
    private const string AgentReadProbe = "(function(){var d=Object.getOwnPropertyDescriptor(Navigator.prototype,'userAgent');"
        + "Object.defineProperty(Navigator.prototype,'userAgent',{configurable:true,enumerable:true,get:function userAgent(){window.__agentRead=true;return d.get.call(this);}});})();";

    /// <summary>One visit to a public page. Returns null when it was recorded, else why it should be left out of the list.</summary>
    public static async Task<string?> RecordAsync(SiteOptions o, string url, string directory, CancellationToken ct)
    {
        Recording recording = Recording.Create(directory);
        recording.Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using CdpBrowser browser = await CdpBrowser.StartAsync(o.Chrome, o.Work, o.FontConfig, offline: false, ct).ConfigureAwait(false);
        long lastRequest = Stopwatch.GetTimestamp();
        TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int documentStatus = 0;
        string session = "";
        browser.Event += (method, s, p) =>
        {
            if (method == "Page.loadEventFired" && s == session)
            {
                loaded.TrySetResult();
            }
            else if (method == "Fetch.requestPaused")
            {
                lastRequest = Stopwatch.GetTimestamp();
                if (p["resourceType"]?.GetValue<string>() == "Document" && documentStatus is 0 or >= 300 and < 400)
                {
                    documentStatus = p["responseStatusCode"]?.GetValue<int>() ?? 0;
                }
                _ = StoreAsync(browser, s, p, recording);
            }
        };
        await browser.SendAsync("Fetch.enable", new JsonObject { ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*", ["requestStage"] = "Response" }) }, ct: ct).ConfigureAwait(false);
        session = await OpenPageAsync(browser, ct).ConfigureAwait(false);
        if (o.UserAgent is not null)
        {
            // The request header and navigator.userAgent both; without metadata the browser sends no client hints for it.
            await browser.SendAsync("Emulation.setUserAgentOverride", new JsonObject { ["userAgent"] = o.UserAgent }, session, ct: ct).ConfigureAwait(false);
        }
        await browser.SendAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = AgentReadProbe }, session, ct: ct).ConfigureAwait(false);
        JsonNode navigated = await browser.SendAsync("Page.navigate", new JsonObject { ["url"] = url }, session, 30_000, ct).ConfigureAwait(false);
        if (navigated["errorText"] is JsonNode error)
        {
            return "navigation failed: " + error.GetValue<string>();
        }
        await Task.WhenAny(loaded.Task, Task.Delay(30_000, ct)).ConfigureAwait(false);
        for (int i = 0; i < 60 && Stopwatch.GetElapsedTime(lastRequest).TotalSeconds < 3; i++)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        string page = await EvaluateStringAsync(browser, session, "JSON.stringify([location.href, document.title, (document.body && document.body.innerText || '').slice(0, 3000)])", ct).ConfigureAwait(false);
        JsonArray facts = JsonNode.Parse(page)!.AsArray();
        // Loading starts at the address the visit ended at only when that was fetched: one a script set with the history API was not.
        string ended = facts[0]!.GetValue<string>();
        recording.Url = recording.Has(ended) ? ended : url;
        await File.WriteAllBytesAsync(Path.Combine(directory, "recorded.png"), await ScreenshotAsync(browser, session, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        recording.Save();
        string? refusal = Refusal(documentStatus, facts[1]!.GetValue<string>(), facts[2]!.GetValue<string>());
        // What the visit showed, for comparing visits with each other.
        JsonObject live = new()
        {
            ["status"] = documentStatus,
            ["refusal"] = refusal,
            ["userAgentRead"] = await EvaluateStringAsync(browser, session, "String(window.__agentRead === true)", ct).ConfigureAwait(false) == "true",
            ["userAgent"] = await EvaluateStringAsync(browser, session, "navigator.userAgent", ct).ConfigureAwait(false),
            ["facts"] = JsonNode.Parse(await EvaluateStringAsync(browser, session, PageScripts.SiteFacts, ct).ConfigureAwait(false)),
        };
        await File.WriteAllTextAsync(Path.Combine(directory, "live.json"), live.ToJsonString(), ct).ConfigureAwait(false);
        return refusal;
    }

    // A page that answers with a challenge or a wall is left out of the list, never worked around.
    private static string? Refusal(int status, string title, string text)
    {
        if (status >= 400)
        {
            return "the server answered " + status.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        string all = title + "\n" + text;
        string[] signs = ["just a moment", "captcha", "verify you are human", "are you a robot", "access denied", "unusual traffic", "checking your browser", "enable javascript and cookies to continue"];
        string? found = signs.FirstOrDefault(s => all.Contains(s, StringComparison.OrdinalIgnoreCase));
        return found is null ? null : "challenge or wall: \"" + found + "\"";
    }

    private static async Task StoreAsync(CdpBrowser browser, string? session, JsonNode p, Recording recording)
    {
        string id = p["requestId"]!.GetValue<string>();
        try
        {
            JsonNode request = p["request"]!;
            if (p["responseStatusCode"] is JsonNode status)
            {
                int code = status.GetValue<int>();
                byte[] body = [];
                if (code is < 300 or >= 400 && code != 204 && code != 304)
                {
                    JsonNode answer = await browser.SendAsync("Fetch.getResponseBody", new JsonObject { ["requestId"] = id }, session, 15_000).ConfigureAwait(false);
                    string text = answer["body"]!.GetValue<string>();
                    body = answer["base64Encoded"]!.GetValue<bool>() ? Convert.FromBase64String(text) : System.Text.Encoding.UTF8.GetBytes(text);
                }
                IEnumerable<KeyValuePair<string, string>> headers = p["responseHeaders"]?.AsArray().Select(h => KeyValuePair.Create(h!["name"]!.GetValue<string>(), h["value"]!.GetValue<string>())) ?? [];
                recording.Add(request["method"]!.GetValue<string>(), request["url"]!.GetValue<string>(), request["postData"]?.GetValue<string>(), code, headers, body);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or FormatException)
        {
            // A response that never completes (a stream, a long poll) is not recorded; both replays see it as missing.
        }
        try
        {
            await browser.SendAsync("Fetch.continueRequest", new JsonObject { ["requestId"] = id }, session).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
        }
    }

    /// <summary>Loads a recording with the network off and writes <c>&lt;name&gt;.json</c> and <c>&lt;name&gt;.png</c>.</summary>
    public static async Task ReplayAsync(SiteOptions o, string directory, string output, string name, CancellationToken ct)
    {
        Recording recording = Recording.Load(directory);
        await using CdpBrowser browser = await CdpBrowser.StartAsync(o.Chrome, o.Work, o.FontConfig, offline: true, ct).ConfigureAwait(false);
        Stopwatch clock = Stopwatch.StartNew();
        TaskCompletionSource expired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<JsonNode> errors = [];
        List<string> console = [];
        bool loaded = false;
        string session = "";
        browser.Event += (method, s, p) =>
        {
            switch (method)
            {
                case "Fetch.requestPaused":
                    _ = AnswerAsync(browser, s, p, recording);
                    break;
                case "Emulation.virtualTimeBudgetExpired":
                    expired.TrySetResult();
                    break;
                case "Page.loadEventFired" when s == session:
                    loaded = true;
                    break;
                case "Runtime.exceptionThrown" when s == session:
                    JsonNode d = p["exceptionDetails"]!;
                    lock (errors)
                    {
                        errors.Add(SiteResult.Error(
                            d["exception"]?["description"]?.GetValue<string>().Split('\n')[0] ?? d["text"]!.GetValue<string>(),
                            d["url"]?.GetValue<string>() ?? "", (d["lineNumber"]?.GetValue<int>() ?? -1) + 1, (d["columnNumber"]?.GetValue<int>() ?? -1) + 1));
                    }
                    break;
                case "Runtime.consoleAPICalled" when s == session && p["type"]!.GetValue<string>() == "error":
                    lock (console)
                    {
                        console.Add(string.Join(" ", p["args"]!.AsArray().Select(a => a!["value"]?.ToString() ?? a["description"]?.ToString() ?? "")));
                    }
                    break;
            }
        };
        await browser.SendAsync("Fetch.enable", new JsonObject { ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*", ["requestStage"] = "Request" }) }, ct: ct).ConfigureAwait(false);
        session = await OpenPageAsync(browser, ct).ConfigureAwait(false);
        // Time passes only while the page has nothing left to fetch or to compute, as on the other side's manual clock. The protocol waits for
        // fetches itself; workers and frames are waited for between slices of the settle time, up to a total for a page that never rests.
        await browser.SendAsync("Emulation.setVirtualTimePolicy", new JsonObject { ["policy"] = "pause", ["initialVirtualTime"] = recording.Time / 1000.0 }, session, ct: ct).ConfigureAwait(false);
        await browser.SendAsync("Page.navigate", new JsonObject { ["url"] = recording.Url }, session, 30_000, ct).ConfigureAwait(false);
        Task deadline = Task.Delay(60_000, ct);
        TimeSpan busy = TimeSpan.FromSeconds(BusySeconds);
        bool settled = true;
        for (int slice = 0; settled && slice < SettleSlices; slice++)
        {
            long waiting = Stopwatch.GetTimestamp();
            await browser.IdleAsync(busy, ct).ConfigureAwait(false);
            busy -= Stopwatch.GetElapsedTime(waiting);
            expired = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await browser.SendAsync("Emulation.setVirtualTimePolicy", new JsonObject { ["policy"] = "pauseIfNetworkFetchesPending", ["budget"] = SettleMilliseconds / SettleSlices, ["maxVirtualTimeTaskStarvationCount"] = 10_000 }, session, ct: ct).ConfigureAwait(false);
            settled = await Task.WhenAny(expired.Task, deadline).ConfigureAwait(false) != deadline;
        }
        SiteResult result = new() { Status = !loaded ? "no-load" : settled ? "ok" : "no-settle" };
        // Reading needs a frame or two of virtual time, no more: left to run free, time passes while the screenshot is taken, far enough for a
        // page's own time limits to fire on work that is still running.
        await browser.SendAsync("Emulation.setVirtualTimePolicy", new JsonObject { ["policy"] = "advance", ["budget"] = ReadingMilliseconds }, session, ct: ct).ConfigureAwait(false);
        for (bool again = true; ;)
        {
            try
            {
                // The screenshot comes first: it makes the browser render a frame, and until one is rendered an animation started late in the load
                // is still at its first keyframe for the boxes the script reads.
                await File.WriteAllBytesAsync(Path.Combine(output, name + ".png"), await ScreenshotAsync(browser, session, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                result.Facts = JsonNode.Parse(await EvaluateStringAsync(browser, session, PageScripts.SiteFacts, ct).ConfigureAwait(false));
                break;
            }
            catch (TimeoutException) when (again)
            {
                // The moment ran out before a frame was drawn, which leaves nothing to compare with: read again with time running free.
                again = false;
                await browser.SendAsync("Emulation.setVirtualTimePolicy", new JsonObject { ["policy"] = "advance" }, session, ct: ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException)
            {
                result.Status = "hang";
                result.Detail = e.Message;
                break;
            }
        }

        lock (errors)
        {
            result.Errors.AddRange(errors);
        }
        lock (console)
        {
            result.Console.AddRange(console);
        }
        result.Served = recording.Served;
        result.Missing.AddRange(recording.Missing.Order(StringComparer.Ordinal));
        result.Milliseconds = clock.ElapsedMilliseconds;
        result.Save(Path.Combine(output, name + ".json"));
    }

    private static async Task AnswerAsync(CdpBrowser browser, string? session, JsonNode p, Recording recording)
    {
        string id = p["requestId"]!.GetValue<string>();
        JsonNode request = p["request"]!;
        string method = request["method"]!.GetValue<string>();
        Recorded? answer = recording.Find(method, request["url"]!.GetValue<string>(), PostText(request));
        try
        {
            if (answer is null)
            {
                await browser.SendAsync("Fetch.failRequest", new JsonObject { ["requestId"] = id, ["errorReason"] = "Failed" }, session).ConfigureAwait(false);
                return;
            }
            JsonObject fulfil = new()
            {
                ["requestId"] = id,
                ["responseCode"] = answer.Status,
                ["responseHeaders"] = new JsonArray([.. answer.Headers.SelectMany(h => h.Value.Split('\n').Select(v => (JsonNode)new JsonObject { ["name"] = h.Key, ["value"] = v }))]),
                ["body"] = Convert.ToBase64String(answer.Body),
            };
            if (!System.Enum.IsDefined((System.Net.HttpStatusCode)answer.Status))
            {
                // Chrome refuses a code it has no phrase for unless one is given, and the request would then never be answered.
                fulfil["responsePhrase"] = "Recorded";
            }
            await browser.SendAsync("Fetch.fulfillRequest", fulfil, session).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
            // The request was cancelled by the page, or the browser is closing.
        }
    }

    /// <summary>
    /// The body of an intercepted request; null when it has none or when it is not text. The protocol writes a binary body as a JSON string
    /// with unpaired surrogates, which cannot be read back; such a request is matched without it.
    /// </summary>
    internal static string? PostText(JsonNode request)
    {
        try
        {
            return request["postData"]?.GetValue<string>();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<string> OpenPageAsync(CdpBrowser browser, CancellationToken ct)
    {
        JsonNode target = await browser.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }, ct: ct).ConfigureAwait(false);
        JsonNode attached = await browser.SendAsync("Target.attachToTarget", new JsonObject { ["targetId"] = target["targetId"]!.GetValue<string>(), ["flatten"] = true }, ct: ct).ConfigureAwait(false);
        string session = attached["sessionId"]!.GetValue<string>();
        await browser.SendAsync("Page.enable", null, session, ct: ct).ConfigureAwait(false);
        await browser.SendAsync("Runtime.enable", null, session, ct: ct).ConfigureAwait(false);
        await browser.SendAsync("Network.enable", null, session, ct: ct).ConfigureAwait(false);
        await browser.SendAsync("Network.setBypassServiceWorker", new JsonObject { ["bypass"] = true }, session, ct: ct).ConfigureAwait(false);
        await browser.SendAsync("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = Width, ["height"] = Height, ["deviceScaleFactor"] = 1, ["mobile"] = false }, session, ct: ct).ConfigureAwait(false);
        await browser.SendAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = PageScripts.SiteEnvironment }, session, ct: ct).ConfigureAwait(false);
        return session;
    }

    private static async Task<string> EvaluateStringAsync(CdpBrowser browser, string session, string expression, CancellationToken ct)
    {
        JsonNode result = await browser.SendAsync("Runtime.evaluate", new JsonObject { ["expression"] = expression, ["returnByValue"] = true }, session, 30_000, ct).ConfigureAwait(false);
        return result["result"]?["value"]?.GetValue<string>() ?? throw new InvalidOperationException("the script gave no value: " + result.ToJsonString());
    }

    private static async Task<byte[]> ScreenshotAsync(CdpBrowser browser, string session, CancellationToken ct)
    {
        JsonNode shot = await browser.SendAsync("Page.captureScreenshot", new JsonObject { ["format"] = "png" }, session, 30_000, ct).ConfigureAwait(false);
        return Convert.FromBase64String(shot["data"]!.GetValue<string>());
    }
}
