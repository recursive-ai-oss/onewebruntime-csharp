using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle.Sites;

/// <summary>
/// A headless Chrome for Testing driven over the DevTools protocol with flattened sessions. Request interception needs the protocol
/// itself; the WebDriver adapter the traces use cannot do it. Only the process this object started is ever stopped.
/// </summary>
internal sealed class CdpBrowser : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode>> _pending = new();
    private readonly CancellationTokenSource _closed = new();
    private readonly Process _process;
    private readonly string _profile;
    private int _nextId;

    private const int SampleMilliseconds = 100;
    private const int QuietSamples = 3;

    private CdpBrowser(Process process, string profile)
    {
        _process = process;
        _profile = profile;
    }

    /// <summary>Raised on the read loop for every protocol event: method, session id and params.</summary>
    public event Action<string, string?, JsonNode>? Event;

    /// <summary>
    /// Starts a browser with a fresh profile and its sandbox on. <paramref name="offline"/> sends whatever escapes interception to a dead
    /// proxy and an empty resolver.
    /// </summary>
    public static async Task<CdpBrowser> StartAsync(string chrome, string work, string? fontConfig, bool offline, CancellationToken ct)
    {
        string profile = Path.Combine(work, "profile-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(profile);
        ProcessStartInfo psi = new(chrome) { RedirectStandardError = true, RedirectStandardOutput = true };
        List<string> flags =
        [
            "--headless=new", "--remote-debugging-port=0", "--no-first-run", "--no-default-browser-check", "--disable-gpu",
            "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-extensions",
            "--disable-default-apps", "--disable-breakpad", "--mute-audio", "--force-color-profile=srgb",
            "--force-device-scale-factor=1", "--lang=en-US", "--font-render-hinting=none", "--disable-lcd-text",
            "--user-data-dir=" + profile,
        ];
        const string Features = "Translate,OptimizationHints,MediaRouter,HttpsUpgrades,HttpsFirstBalancedModeAutoEnable";
        flags.Add("--disable-features=" + Features + (offline ? ",IsolateOrigins,site-per-process" : ""));
        if (offline)
        {
            // In-process frames keep every request of a replayed page under one interception; recording keeps site isolation.
            flags.Add("--disable-site-isolation-trials");
            flags.Add("--proxy-server=http://127.0.0.1:9");
            flags.Add("--host-resolver-rules=MAP * ~NOTFOUND");
        }
        foreach (string f in flags)
        {
            psi.ArgumentList.Add(f);
        }
        psi.ArgumentList.Add("about:blank");
        // The desktop session of the host must never reach the browser.
        foreach (string v in new[] { "DISPLAY", "WAYLAND_DISPLAY", "DBUS_SESSION_BUS_ADDRESS", "XDG_RUNTIME_DIR", "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP" })
        {
            psi.Environment.Remove(v);
        }
        if (fontConfig is not null)
        {
            psi.Environment["FONTCONFIG_FILE"] = fontConfig;
        }
        Process p = Process.Start(psi) ?? throw new InvalidOperationException("Chrome did not start");
        p.ErrorDataReceived += static (_, _) => { };
        p.OutputDataReceived += static (_, _) => { };
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        CdpBrowser browser = new(p, profile);
        try
        {
            string portFile = Path.Combine(profile, "DevToolsActivePort");
            string[] lines = [];
            for (int i = 0; lines.Length < 2; i++)
            {
                if (p.HasExited || i > 600)
                {
                    throw new InvalidOperationException("Chrome did not open a DevTools port");
                }
                await Task.Delay(50, ct).ConfigureAwait(false);
                lines = File.Exists(portFile) ? await File.ReadAllLinesAsync(portFile, ct).ConfigureAwait(false) : [];
            }
            await browser._ws.ConnectAsync(new Uri("ws://127.0.0.1:" + lines[0].Trim() + lines[1].Trim()), ct).ConfigureAwait(false);
            _ = Task.Run(browser.ReadAsync, CancellationToken.None);
            return browser;
        }
        catch
        {
            await browser.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<JsonNode> SendAsync(string method, JsonObject? parameters = null, string? session = null, int timeoutMs = 30_000, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        TaskCompletionSource<JsonNode> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = done;
        JsonObject message = new() { ["id"] = id, ["method"] = method };
        if (parameters is not null)
        {
            message["params"] = parameters;
        }
        if (session is not null)
        {
            message["sessionId"] = session;
        }
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(message.ToJsonString());
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
        try
        {
            return await done.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadAsync()
    {
        byte[] chunk = new byte[64 * 1024];
        try
        {
            using MemoryStream message = new();
            while (_ws.State == WebSocketState.Open)
            {
                ValueWebSocketReceiveResult r = await _ws.ReceiveAsync(chunk.AsMemory(), _closed.Token).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
                message.Write(chunk, 0, r.Count);
                if (!r.EndOfMessage)
                {
                    continue;
                }
                JsonNode root = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length), documentOptions: new JsonDocumentOptions { MaxDepth = 512 })!;
                message.SetLength(0);
                if (root["id"] is JsonNode id)
                {
                    if (_pending.TryRemove(id.GetValue<int>(), out TaskCompletionSource<JsonNode>? done))
                    {
                        if (root["error"] is JsonNode error)
                        {
                            done.TrySetException(new InvalidOperationException(error.ToJsonString()));
                        }
                        else
                        {
                            done.TrySetResult(root["result"]!);
                        }
                    }
                }
                else if (root["method"] is JsonNode method)
                {
                    Event?.Invoke(method.GetValue<string>(), root["sessionId"]?.GetValue<string>(), root["params"] ?? new JsonObject());
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or JsonException)
        {
            // The browser went away; the pending calls fail below.
        }
        foreach (TaskCompletionSource<JsonNode> done in _pending.Values)
        {
            done.TrySetException(new InvalidOperationException("the browser connection closed"));
        }
    }

    /// <summary>
    /// Waits until the browser's processes stop using the processor, or until <paramref name="limit"/> passes. A page's workers and frames
    /// compute in real time, which the protocol reports nowhere; where <c>/proc</c> is absent this returns at once.
    /// </summary>
    public async Task IdleAsync(TimeSpan limit, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        Stopwatch clock = Stopwatch.StartNew();
        long last = ProcessorTicks(_process.Id);
        for (int quiet = 0; quiet < QuietSamples && clock.Elapsed < limit;)
        {
            await Task.Delay(SampleMilliseconds, ct).ConfigureAwait(false);
            long now = ProcessorTicks(_process.Id);
            // A tick is 10 ms; an idle browser still wakes for one now and then.
            quiet = now - last <= 1 ? quiet + 1 : 0;
            last = now;
        }
    }

    // The processor time, in clock ticks, of a process and everything it started (proc_pid_stat(5): fields 4, 14 and 15).
    private static long ProcessorTicks(int root)
    {
        Dictionary<int, (int Parent, long Ticks)> all = [];
        foreach (string directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
            {
                continue;
            }
            try
            {
                string stat = File.ReadAllText(Path.Combine(directory, "stat"));
                string[] f = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                all[pid] = (int.Parse(f[1], CultureInfo.InvariantCulture), long.Parse(f[11], CultureInfo.InvariantCulture) + long.Parse(f[12], CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The process ended between the listing and the read.
            }
        }
        long ticks = 0;
        foreach ((int pid, (int parent, long own)) in all)
        {
            int at = pid;
            for (int depth = 0; at != root && depth < 16 && all.TryGetValue(at, out (int Parent, long Ticks) entry); depth++)
            {
                at = entry.Parent;
            }
            if (at == root)
            {
                ticks += own;
            }
        }
        return ticks;
    }

    public async ValueTask DisposeAsync()
    {
        await _closed.CancelAsync().ConfigureAwait(false);
        _ws.Dispose();
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
        catch (InvalidOperationException)
        {
        }
        _process.Dispose();
        _closed.Dispose();
        try
        {
            Directory.Delete(_profile, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A helper process still holding the profile is harmless: the work directory is thrown away.
        }
    }
}
