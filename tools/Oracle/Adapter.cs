using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>One answer to a request for a resource: what a page loads through the host's resolver.</summary>
public sealed record ResourceResponse(int Status, string ContentType, byte[] Body);

/// <summary>
/// Serves the files of a trace fixture or a web-platform-tests checkout to a page. Chrome reaches it through a loopback
/// HTTP server; our engine reaches it through the host resolver seam, so no network server is involved on our side.
/// </summary>
public interface IResourceResolver
{
    /// <summary>Returns the response for an absolute path plus query (<c>/dom/nodes/a.html?x</c>), or null for not found.</summary>
    ValueTask<ResourceResponse?> ResolveAsync(string pathAndQuery, CancellationToken cancellationToken);
}

/// <summary>What an engine is asked to open.</summary>
/// <param name="Resources">Where the page and everything it loads come from.</param>
/// <param name="PathAndQuery">The page, as an absolute path plus query served by <paramref name="Resources"/>.</param>
/// <param name="Width">Viewport width in CSS pixels.</param>
/// <param name="Height">Viewport height in CSS pixels.</param>
/// <param name="DevicePixelRatio">Device pixels per CSS pixel.</param>
/// <param name="InitScripts">Classic scripts run in the page before any of its own scripts, in order.</param>
public sealed record PageSpec(IResourceResolver Resources, string PathAndQuery, int Width, int Height, double DevicePixelRatio, IReadOnlyList<string> InitScripts);

/// <summary>Pointer event kinds an adapter can inject.</summary>
public enum MouseKind
{
    /// <summary>Pointer moved.</summary>
    Move,
    /// <summary>Button pressed.</summary>
    Down,
    /// <summary>Button released.</summary>
    Up,
}

/// <summary>Modifier keys, bit values as in UI Events (alt 1, ctrl 2, meta 4, shift 8).</summary>
[Flags]
public enum Modifiers
{
    /// <summary>None held.</summary>
    None = 0,
    /// <summary>Alt.</summary>
    Alt = 1,
    /// <summary>Control.</summary>
    Control = 2,
    /// <summary>Meta.</summary>
    Meta = 4,
    /// <summary>Shift.</summary>
    Shift = 8,
}

/// <summary>A pointer input in viewport CSS pixels. Button is 0 primary, 1 auxiliary, 2 secondary; Buttons is the UI Events bit set held after the event.</summary>
public sealed record MouseInput(MouseKind Kind, double X, double Y, int Button, int Buttons, int ClickCount, Modifiers Modifiers);

/// <summary>A keyboard input. <c>Text</c> is the character a key down produces (empty for keys that produce none); <c>KeyCode</c> is the legacy numeric code.</summary>
public sealed record KeyInput(bool Down, string Key, string Code, string Text, int KeyCode, Modifiers Modifiers);

/// <summary>A wheel input at a point, with deltas in CSS pixels (positive y scrolls down).</summary>
public sealed record WheelInput(double X, double Y, double DeltaX, double DeltaY, Modifiers Modifiers);

/// <summary>A captured frame: tightly packed RGBA, 8 bits per channel, top row first, in device pixels.</summary>
public sealed class PixelBuffer
{
    /// <summary>Creates a buffer; <paramref name="rgba"/> must hold exactly width*height*4 bytes.</summary>
    public PixelBuffer(int width, int height, byte[] rgba)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (width < 0 || height < 0 || (long)width * height * 4 != rgba.Length)
        {
            throw new ArgumentException("RGBA length does not match the dimensions.", nameof(rgba));
        }
        Width = width;
        Height = height;
        Rgba = rgba;
    }

    /// <summary>Width in device pixels.</summary>
    public int Width { get; }
    /// <summary>Height in device pixels.</summary>
    public int Height { get; }
    /// <summary>The pixels.</summary>
    public byte[] Rgba { get; }
}

/// <summary>An engine the traces and the web-platform-tests runner can drive: Chrome for Testing, or ours.</summary>
public interface IEngineAdapter : IAsyncDisposable
{
    /// <summary>A short label recorded in logs, for example the browser name and version.</summary>
    string Name { get; }

    /// <summary>Opens a fresh page (own document, own realm), loads <see cref="PageSpec.PathAndQuery"/> and returns once the load event has fired.</summary>
    Task<IEnginePage> OpenPageAsync(PageSpec spec, CancellationToken cancellationToken);
}

/// <summary>One open page. Everything a trace or a test run needs, and no more.</summary>
public interface IEnginePage : IAsyncDisposable
{
    /// <summary>
    /// Evaluates a script expression in the page's main world and returns its JSON-compatible value; a promise is awaited
    /// (driving the event loop meanwhile). Throws <see cref="PageScriptException"/> when the expression throws or rejects.
    /// </summary>
    Task<JsonNode?> EvaluateAsync(string expression, CancellationToken cancellationToken);

    /// <summary>Delivers a pointer input as the user agent would, trusted, and returns after its events were dispatched.</summary>
    Task DispatchAsync(MouseInput input, CancellationToken cancellationToken);

    /// <summary>Delivers a key input.</summary>
    Task DispatchAsync(KeyInput input, CancellationToken cancellationToken);

    /// <summary>Delivers a wheel input.</summary>
    Task DispatchAsync(WheelInput input, CancellationToken cancellationToken);

    /// <summary>Captures the viewport at the page's viewport size and device pixel ratio.</summary>
    Task<PixelBuffer> CaptureAsync(CancellationToken cancellationToken);
}

/// <summary>The page's script threw or rejected.</summary>
public sealed class PageScriptException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PageScriptException(string message) : base(message) { }
    /// <summary>Creates the exception.</summary>
    public PageScriptException() { }
    /// <summary>Creates the exception.</summary>
    public PageScriptException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>The scripts both sides inject, embedded so Chrome and our engine run the same bytes.</summary>
public static class PageScripts
{
    /// <summary>The page-side support script (<c>__owr</c>, <c>owrRecord</c>, <c>owrLog</c>).</summary>
    public static string Init { get; } = Read("Oracle.owr-page.js");

    /// <summary>The init scripts for a trace: a virtual-clock flag when asked, then <see cref="Init"/>.</summary>
    public static IReadOnlyList<string> For(bool virtualClock) =>
        virtualClock ? ["window.__owrVirtual = true;", Init] : [Init];

    /// <summary>The seeded randomness both sides of a recorded page load run with.</summary>
    public static string SiteEnvironment { get; } = Read("Oracle.site-env.js");

    /// <summary>The script that measures a loaded page.</summary>
    public static string SiteFacts { get; } = Read("Oracle.site-facts.js");

    private static string Read(string name)
    {
        using Stream s = typeof(PageScripts).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("missing resource " + name);
        using StreamReader r = new(s);
        return r.ReadToEnd();
    }
}

/// <summary>Serves a directory, plus in-memory overrides, as a resolver. Paths cannot leave the directory.</summary>
public sealed class DirectoryResolver : IResourceResolver
{
    private readonly string _root;
    private readonly Dictionary<string, ResourceResponse> _overrides = new(StringComparer.Ordinal);

    /// <summary>Creates a resolver over <paramref name="root"/>.</summary>
    public DirectoryResolver(string root) { _root = Path.GetFullPath(root); }

    /// <summary>Serves <paramref name="body"/> for the path (no query) instead of any file.</summary>
    public DirectoryResolver With(string path, string contentType, byte[] body)
    {
        _overrides[path] = new ResourceResponse(200, contentType, body);
        return this;
    }

    /// <inheritdoc/>
    public ValueTask<ResourceResponse?> ResolveAsync(string pathAndQuery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pathAndQuery);
        int q = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        string path = Uri.UnescapeDataString(q >= 0 ? pathAndQuery[..q] : pathAndQuery);
        if (_overrides.TryGetValue(path, out ResourceResponse? o)) { return new ValueTask<ResourceResponse?>(o); }
        string full = Path.GetFullPath(Path.Combine(_root, path.TrimStart('/')));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(full)) { return new ValueTask<ResourceResponse?>((ResourceResponse?)null); }
        // Read synchronously: the headless clock moves on as soon as nothing is queued, so a read that finished on another thread later would race with it and make runs depend on machine load.
        return new ValueTask<ResourceResponse?>(new ResourceResponse(200, ContentTypeOf(full), File.ReadAllBytes(full)));
    }

    // web-platform-tests keeps a file's response headers next to it, in <name>.headers (one "Name: value" per line); the content type is the one the runner needs.
    private static string ContentTypeOf(string full)
    {
        string headers = full + ".headers";
        if (File.Exists(headers))
        {
            foreach (string line in File.ReadAllLines(headers))
            {
                if (line.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase)) { return line["Content-Type:".Length..].Trim(); }
            }
        }
        string type = ContentTypes.For(full);
        // The server of web-platform-tests names no charset, so a page that declares its own encoding is read in it.
        return type.StartsWith("text/html", StringComparison.Ordinal) && DeclaresCharset(full) ? "text/html" : type;
    }

    private static bool DeclaresCharset(string full)
    {
        using FileStream file = File.OpenRead(full);
        byte[] start = new byte[1024];
        int length = file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        string text = System.Text.Encoding.Latin1.GetString(start, 0, length);
        return text.Contains("<meta charset=", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Content types by extension for the files fixtures and tests use.</summary>
public static class ContentTypes
{
    /// <summary>The content type for a file name.</summary>
    public static string For(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".HTML" or ".HTM" => "text/html; charset=utf-8",
        ".EVENT_STREAM" => "text/event-stream",
        ".XML" => "text/xml",
        ".XHTML" or ".XHT" => "application/xhtml+xml; charset=utf-8",
        ".JS" or ".MJS" or ".SVELTE" => "text/javascript; charset=utf-8",
        ".CSS" => "text/css; charset=utf-8",
        ".JSON" => "application/json",
        ".SVG" => "image/svg+xml",
        ".PNG" => "image/png",
        ".JPG" or ".JPEG" => "image/jpeg",
        ".GIF" => "image/gif",
        ".WASM" => "application/wasm",
        ".TXT" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };
}

/// <summary>A page whose clock the runner may move: it runs on virtual time, so a test's own timeouts pass without waiting.</summary>
public interface IVirtualTimePage
{
    /// <summary>
    /// Runs the page until the global <paramref name="name"/> is set, the page has nothing left to do, or <paramref name="limit"/> of
    /// virtual time has passed.
    /// </summary>
    /// <param name="name">The global property to wait for.</param>
    /// <param name="limit">The most virtual time to run.</param>
    /// <param name="reason">Why the run stopped, when the global was not set.</param>
    /// <returns>True when the global was set.</returns>
    bool RunUntilGlobal(string name, TimeSpan limit, out string reason);
}

/// <summary>An engine that runs a testharness.js file itself and reports its subtests (the public headless host's harness support), so the runner serves the harness files unmodified.</summary>
public interface IHarnessEngine
{
    /// <summary>Loads the test page and runs it to completion on virtual time.</summary>
    /// <param name="spec">The page.</param>
    /// <param name="timeoutMilliseconds">The most virtual time the file may run.</param>
    /// <param name="cancellationToken">Cancels loading.</param>
    Task<RecursiveAI.OneWebRuntime.Headless.HarnessResult> RunTestAsync(PageSpec spec, double timeoutMilliseconds, CancellationToken cancellationToken);
}
