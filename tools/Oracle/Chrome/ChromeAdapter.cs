using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle.Chrome;

/// <summary>Where Chrome for Testing and its driver are and how to start them.</summary>
public sealed class ChromeOptions
{
    /// <summary>The <c>chrome</c> executable (from tools/Oracle/fetch/fetch-chrome.sh).</summary>
    public required string ChromePath { get; init; }
    /// <summary>The matching <c>chromedriver</c> executable.</summary>
    public required string DriverPath { get; init; }
    /// <summary>A work directory for profiles and driver logs; created fresh sub-directories are used, nothing is shared.</summary>
    public required string WorkDirectory { get; init; }
    /// <summary>A fontconfig file (tools/Oracle/fetch/fontconfig.sh) so Chrome sees only the pinned fonts. Null leaves system fonts visible and the run unpinned.</summary>
    public string? FontConfigFile { get; init; }
    /// <summary>
    /// A directory for Chrome's temporary files. Chrome puts a Unix socket under it and socket paths are limited to about 100
    /// characters, so keep it short. Null uses the system temporary directory.
    /// </summary>
    public string? TempDirectory { get; init; }
    /// <summary>Pass <c>--no-sandbox</c>, for hosts where the sandbox cannot start.</summary>
    public bool NoSandbox { get; init; }
    /// <summary>
    /// Starts Chrome with <c>--force-device-scale-factor</c>, so it runs at that ratio as a display of that ratio does (borders and scroll offsets
    /// snap to device pixels) instead of emulating it. Null leaves the ratio to each page's emulation.
    /// </summary>
    public double? ForceDeviceScaleFactor { get; init; }
}

/// <summary>
/// Chrome for Testing as an <see cref="IEngineAdapter"/>: headless, fixed flags, the pinned fonts, offline except for the
/// loopback fixture server. Driven through chromedriver (WebDriver classic for sessions and tabs, the DevTools Protocol it
/// forwards for evaluation, input and capture). Chrome is only ever read through what it does.
/// </summary>
public sealed class ChromeAdapter : IEngineAdapter
{
    // Same flag set the family's other Chrome comparisons use: offline, fixed colour profile, no hinting or LCD text, no scrollbars.
    // Background-throttling flags are off so tabs that are not frontmost keep their timers and frames.
    internal static readonly string[] Flags =
    [
        "--headless=new", "--no-first-run", "--no-default-browser-check", "--disable-gpu", "--disable-dev-shm-usage",
        "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-extensions",
        "--disable-default-apps", "--disable-breakpad", "--disable-client-side-phishing-detection",
        "--metrics-recording-only", "--mute-audio", "--force-color-profile=srgb", "--lang=en-US",
        "--font-render-hinting=none", "--disable-lcd-text", "--hide-scrollbars",
        "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows",
        "--disable-features=Translate,OptimizationHints,MediaRouter,HttpsUpgrades,HttpsFirstBalancedModeAutoEnable",
        "--proxy-server=http://127.0.0.1:9", "--proxy-bypass-list=127.0.0.1", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1",
    ];

    private readonly Process _driver;
    private readonly HttpClient _http;
    private readonly string _session;
    private readonly string _startWindow;
    private readonly string _version;
    private readonly string _pidFile;
    private readonly string? _temp;
    private bool _forced;

    internal bool ForcedScale => _forced;

    private ChromeAdapter(Process driver, HttpClient http, string session, string startWindow, string version, string pidFile, string? temp)
    {
        _driver = driver; _http = http; _session = session; _startWindow = startWindow; _version = version; _pidFile = pidFile; _temp = temp;
    }

    /// <inheritdoc/>
    public string Name => "chrome " + _version;

    /// <summary>Starts chromedriver and a Chrome session. The driver's PID is written to <c>chromedriver.pid</c> in the work directory.</summary>
    public static async Task<ChromeAdapter> StartAsync(ChromeOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        Directory.CreateDirectory(options.WorkDirectory);
        string profile = Path.Combine(options.WorkDirectory, "profile-" + Guid.NewGuid().ToString("N")[..8]);
        int port = FixtureServer.FreePort();
        ProcessStartInfo psi = new(options.DriverPath) { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("--port=" + port.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--allowed-ips=127.0.0.1");
        psi.ArgumentList.Add("--log-path=" + Path.Combine(options.WorkDirectory, "chromedriver.log"));
        // The desktop session of the host must never reach the browser.
        foreach (string v in new[] { "DISPLAY", "WAYLAND_DISPLAY", "DBUS_SESSION_BUS_ADDRESS", "XDG_RUNTIME_DIR", "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP" }) { psi.Environment.Remove(v); }
        if (options.FontConfigFile is not null) { psi.Environment["FONTCONFIG_FILE"] = options.FontConfigFile; }
        string? temp = null;
        if (options.TempDirectory is not null)
        {
            temp = Path.Combine(options.TempDirectory, Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(temp);
            psi.Environment["TMPDIR"] = temp;
        }
        Process driver = Process.Start(psi) ?? throw new InvalidOperationException("chromedriver did not start");
        string pidFile = Path.Combine(options.WorkDirectory, "chromedriver.pid");
        await File.WriteAllTextAsync(pidFile, driver.Id.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        HttpClient http = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromMinutes(2) };
        try
        {
            for (int i = 0; ; i++)
            {
                try { (await http.GetAsync("status", cancellationToken).ConfigureAwait(false)).EnsureSuccessStatusCode(); break; }
                catch (HttpRequestException) when (i < 100) { await Task.Delay(100, cancellationToken).ConfigureAwait(false); }
            }
            JsonArray args = [];
            foreach (string f in Flags) { args.Add(f); }
            args.Add("--user-data-dir=" + profile);
            if (options.NoSandbox) { args.Add("--no-sandbox"); }
            if (options.ForceDeviceScaleFactor is double force) { args.Add("--force-device-scale-factor=" + force.ToString(CultureInfo.InvariantCulture)); }
            JsonObject caps = new()
            {
                ["capabilities"] = new JsonObject
                {
                    ["alwaysMatch"] = new JsonObject
                    {
                        ["browserName"] = "chrome",
                        ["unhandledPromptBehavior"] = "ignore",
                        ["goog:chromeOptions"] = new JsonObject { ["binary"] = options.ChromePath, ["args"] = args },
                    },
                },
            };
            JsonNode created = await PostAsync(http, "session", caps, cancellationToken).ConfigureAwait(false);
            string session = created["sessionId"]!.GetValue<string>();
            string version = created["capabilities"]?["browserVersion"]?.GetValue<string>() ?? "unknown";
            JsonNode handle = await GetAsync(http, $"session/{session}/window", cancellationToken).ConfigureAwait(false);
            return new ChromeAdapter(driver, http, session, handle.GetValue<string>(), version, pidFile, temp) { _forced = options.ForceDeviceScaleFactor is not null };
        }
        catch
        {
            Kill(driver);
            http.Dispose();
            DeleteTemp(temp);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<IEnginePage> OpenPageAsync(PageSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        FixtureServer server = new(spec.Resources);
        try
        {
            JsonNode win = await PostAsync(_http, $"session/{_session}/window/new", new JsonObject { ["type"] = "tab" }, cancellationToken).ConfigureAwait(false);
            string handle = win["handle"]!.GetValue<string>();
            await PostAsync(_http, $"session/{_session}/window", new JsonObject { ["handle"] = handle }, cancellationToken).ConfigureAwait(false);
            ChromePage page = new(this, server, handle);
            await page.InitializeAsync(spec, cancellationToken).ConfigureAwait(false);
            return page;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        try { await _http.DeleteAsync($"session/{_session}").ConfigureAwait(false); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
        Kill(_driver);
        _http.Dispose();
        try { File.Delete(_pidFile); }
        catch (IOException) { }
        DeleteTemp(_temp);
    }

    // The directory is one this adapter created (a fresh sub-directory of the configured temp directory).
    private static void DeleteTemp(string? dir)
    {
        if (dir is null) { return; }
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
    }

    private static void Kill(Process p)
    {
        try
        {
            if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(5000); }
        }
        catch (InvalidOperationException) { }
        p.Dispose();
    }

    internal static async Task<JsonNode> PostAsync(HttpClient http, string url, JsonNode body, CancellationToken ct)
    {
        using HttpResponseMessage r = await http.PostAsync(url, new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
        return await ReadAsync(r, url, ct).ConfigureAwait(false);
    }

    internal static async Task<JsonNode> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        using HttpResponseMessage r = await http.GetAsync(url, ct).ConfigureAwait(false);
        return await ReadAsync(r, url, ct).ConfigureAwait(false);
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage r, string url, CancellationToken ct)
    {
        string text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonNode? value = JsonNode.Parse(text)?["value"];
        if (!r.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"WebDriver {url}: {value?["error"]}: {value?["message"]}");
        }
        return value!;
    }

    internal HttpClient Http => _http;
    internal string Session => _session;
    internal string StartWindow => _startWindow;

    /// <summary>The tab close hook: closes the tab and returns to the first tab.</summary>
    internal async Task CloseTabAsync(string handle)
    {
        try
        {
            using HttpResponseMessage r = await _http.DeleteAsync($"session/{_session}/window").ConfigureAwait(false);
            _ = handle;
            await PostAsync(_http, $"session/{_session}/window", new JsonObject { ["handle"] = _startWindow }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException) { }
    }
}

internal sealed class ChromePage : IEnginePage
{
    private readonly ChromeAdapter _owner;
    private readonly FixtureServer _server;
    private readonly string _handle;
    private double _dpr = 1;

    internal ChromePage(ChromeAdapter owner, FixtureServer server, string handle) { _owner = owner; _server = server; _handle = handle; }

    internal async Task InitializeAsync(PageSpec spec, CancellationToken ct)
    {
        _dpr = spec.DevicePixelRatio;
        await CdpAsync("Emulation.setDeviceMetricsOverride", new JsonObject
        {
            ["width"] = spec.Width, ["height"] = spec.Height, // 0 turns the emulation off, leaving the ratio the browser was started with.
            ["deviceScaleFactor"] = _owner.ForcedScale ? 0 : spec.DevicePixelRatio, ["mobile"] = false,
        }, ct).ConfigureAwait(false);
        await CdpAsync("Page.enable", new JsonObject(), ct).ConfigureAwait(false);
        foreach (string script in spec.InitScripts)
        {
            await CdpAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = script }, ct).ConfigureAwait(false);
        }
        await ChromeAdapter.PostAsync(_owner.Http, $"session/{_owner.Session}/url", new JsonObject { ["url"] = $"http://127.0.0.1:{_server.Port}{spec.PathAndQuery}" }, ct).ConfigureAwait(false);
    }

    internal async Task<JsonNode> CdpAsync(string cmd, JsonObject args, CancellationToken ct) =>
        await ChromeAdapter.PostAsync(_owner.Http, $"session/{_owner.Session}/goog/cdp/execute", new JsonObject { ["cmd"] = cmd, ["params"] = args }, ct).ConfigureAwait(false);

    public async Task<JsonNode?> EvaluateAsync(string expression, CancellationToken cancellationToken)
    {
        JsonNode r = await CdpAsync("Runtime.evaluate", new JsonObject
        {
            ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true, ["userGesture"] = false,
        }, cancellationToken).ConfigureAwait(false);
        if (r["exceptionDetails"] is JsonNode ex)
        {
            throw new PageScriptException(ex["exception"]?["description"]?.GetValue<string>() ?? ex["text"]?.GetValue<string>() ?? "script error");
        }
        return r["result"]?["value"]?.DeepClone();
    }

    public async Task DispatchAsync(MouseInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        JsonObject p = new()
        {
            ["type"] = input.Kind switch { MouseKind.Move => "mouseMoved", MouseKind.Down => "mousePressed", _ => "mouseReleased" },
            ["x"] = input.X, ["y"] = input.Y, ["modifiers"] = (int)input.Modifiers, ["buttons"] = input.Buttons, ["pointerType"] = "mouse",
        };
        if (input.Kind != MouseKind.Move) { p["button"] = input.Button switch { 0 => "left", 1 => "middle", _ => "right" }; p["clickCount"] = input.ClickCount; }
        else { p["button"] = "none"; }
        await CdpAsync("Input.dispatchMouseEvent", p, cancellationToken).ConfigureAwait(false);
    }

    public async Task DispatchAsync(KeyInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        JsonObject p = new()
        {
            ["type"] = input.Down ? (input.Text.Length > 0 ? "keyDown" : "rawKeyDown") : "keyUp",
            ["modifiers"] = (int)input.Modifiers, ["key"] = input.Key, ["code"] = input.Code, ["windowsVirtualKeyCode"] = input.KeyCode,
        };
        if (input.Down && input.Text.Length > 0) { p["text"] = input.Text; p["unmodifiedText"] = input.Text; }
        await CdpAsync("Input.dispatchKeyEvent", p, cancellationToken).ConfigureAwait(false);
    }

    public async Task DispatchAsync(WheelInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        await CdpAsync("Input.dispatchMouseEvent", new JsonObject
        {
            ["type"] = "mouseWheel", ["x"] = input.X, ["y"] = input.Y, ["deltaX"] = input.DeltaX, ["deltaY"] = input.DeltaY, ["modifiers"] = (int)input.Modifiers,
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PixelBuffer> CaptureAsync(CancellationToken cancellationToken)
    {
        JsonNode r = await CdpAsync("Page.captureScreenshot", new JsonObject { ["format"] = "png", ["fromSurface"] = true }, cancellationToken).ConfigureAwait(false);
        _ = _dpr;
        return Png.Decode(Convert.FromBase64String(r["data"]!.GetValue<string>()));
    }

    public async ValueTask DisposeAsync()
    {
        await _owner.CloseTabAsync(_handle).ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
    }
}
