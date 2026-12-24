using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OneRender;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using DomEvent = RecursiveAI.OneHtml.Events.DomEvent;
using EventDispatcher = RecursiveAI.OneHtml.Events.EventDispatcher;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Parsing;
using WebDocument = RecursiveAI.OneWebRuntime.Dom.Document;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.Navigation;

namespace RecursiveAI.OneWebRuntime.Headless;

/// <summary>Why a run of a <see cref="HeadlessPage"/> returned.</summary>
public enum StopReason
{
    /// <summary>Nothing is left to do: no task, timer, frame callback, running animation or request waits.</summary>
    Idle,
    /// <summary>The caller's condition became true.</summary>
    Condition,
    /// <summary>The step budget ran out: the page keeps producing work (a loop of timers, a promise chain). The page is left as it was.</summary>
    StepBudget,
    /// <summary>The virtual time limit passed with work still waiting (an interval, an endless animation).</summary>
    TimeLimit,
    /// <summary>
    /// Script ran longer than <see cref="HeadlessOptions.ScriptTimeout"/> without a task or microtask checkpoint returning, and was stopped (a
    /// <c>while (true) {}</c>, a promise job that queues itself). The stop is reported to the console; the page is usable and the next run carries on.
    /// </summary>
    ScriptTimeout,
}

/// <summary>The outcome of a run.</summary>
/// <param name="Reason">Why the run returned.</param>
/// <param name="Steps">Steps taken in this run.</param>
/// <param name="ElapsedMilliseconds">Virtual time that passed in this run.</param>
public readonly record struct RunResult(StopReason Reason, long Steps, double ElapsedMilliseconds);

/// <summary>
/// A document loaded into a live page and run deterministically: the document's scripts on OneWebRuntime's HTML event loop, a OneRender
/// page over the same document for layout, painting and input, and a clock the caller drives. Nothing here reads real time or touches the
/// network: every request goes through the resolver.
/// </summary>
/// <remarks>
/// <para><b>Threading.</b> A page belongs to the thread that loaded it; every member is called from that thread. Tasks, timers, frames
/// and C# continuations run only inside <see cref="RunUntilIdle"/>, <see cref="RunUntil"/>, <see cref="AdvanceTime"/> and
/// <see cref="Load"/>, never between calls.</para>
/// <para><b>Time.</b> The clock moves only to the next thing that is due: the next timer or the next rendering opportunity, whichever
/// comes first (a timer due at the same instant runs first). Rendering opportunities come every <see cref="HeadlessOptions.FrameIntervalMilliseconds"/>
/// while a frame callback waits, an animation runs or the document changed since the last one.</para>
/// <para><b>Document loading</b> (HTML §8.4, with the deviations in <c>docs/headless.md</c>): <c>readystatechange</c> to
/// <c>interactive</c>, deferred and module scripts, <c>DOMContentLoaded</c>, then <c>readystatechange</c> to <c>complete</c> and <c>load</c>
/// at the window, once every request the page made has been answered. Timers do not delay <c>load</c>.</para>
/// </remarks>
public sealed class HeadlessPage : IDisposable
{
    private readonly HeadlessOptions _options;
    private readonly ManualSynchronizationContext _sync = new();
    private readonly IResourceResolver _resolver;
    private ScriptingContext _context;
    private readonly OneRenderLayoutFactory _layout;
    private readonly ImageStore _images;
    private readonly CanvasBitmaps _canvases;
    private readonly IncrementalParser? _parser;
    private readonly string _html;
    private readonly RecordingConsole? _recording;
    private double _lastFrameAt;
    private bool _frameOwed;
    private bool _loaded;

    private HeadlessPage(Uri url, HeadlessOptions options, ManualClock clock, RecursiveAI.OneWebRuntime.Cookies.CookieJar jar, string html, string? xmlContentType)
    {
        _options = options;
        Clock = clock;
        _recording = options.Console is null ? new RecordingConsole() : null;
        _resolver = new SyncResolver(options.Resolver, options.ResolverWaitMilliseconds);
        // Images are looked up while painting, by the address as written; the store reads their bytes through the resolver when first asked.
        _images = new ImageStore(u => LoadSync(u, ResourceKind.Image), url.AbsoluteUri);
        _canvases = new CanvasBitmaps(_images);
        var media = Media = new MediaEnvironment();
        if (options.Media is { } features)
        {
            media.Features = features;
        }
        var imageDecoder = options.LoadImages ? new OneRenderImageDecoder(_images) : null;
        _layout = new OneRenderLayoutFactory
        {
            ImageDecoder = imageDecoder,
            ViewportWidth = options.Width,
            ViewportHeight = options.Height,
            DevicePixelRatio = options.DevicePixelRatio,
            StylesheetBytes = u => LoadSync(u, ResourceKind.Style),
            Scrollbars = options.Scrollbars,
            Canvases = _canvases,
            Fonts = options.Fonts,
            Media = media,
        };
        var canvasHost = options.Canvas ?? new OneImageCanvasHost(options.Fonts);
        if (canvasHost is OneImageCanvasHost oneImage)
        {
            oneImage.CanvasChanged += _canvases.Changed;
            oneImage.CanvasCleared += _canvases.Cleared;
            _layout.Created += oneImage.UseFontsOf;
        }

        var host = new WebHost
        {
            Canvas = canvasHost,
            Playback = options.Playback,
            Fullscreen = options.Fullscreen ?? GrantsFullscreen.Instance,
            Print = options.Print,
            Resolver = _resolver,
            Clock = Clock,
            Scheduler = Clock,
            // Workers wait on the page's own virtual clock too, so a worker's timer and the page's timeout pass in one order whatever the machine's load.
            WorkerScheduler = Clock,
            SynchronizationContext = _sync,
            Console = options.Console ?? _recording!,
            ScriptTimeout = options.ScriptTimeout,
            Media = media,
            Layout = _layout,
            ImageDecoder = imageDecoder,
            Clipboard = options.Clipboard,
            NavigationPolicy = options.NavigationPolicy,
            Dialogs = options.Dialogs,
            Windows = options.Windows,
            Cookies = Cookies = jar,
            Navigator = options.Navigator ?? new NavigatorInfo(),
            Settings = options.Settings ?? new PageSettings(),
            Geolocation = options.Geolocation ?? new GeolocationSource(),
            Permissions = options.Permissions ?? (PermissionStore = new RecursiveAI.OneWebRuntime.Host.PermissionStore { DefaultState = RecursiveAI.OneWebRuntime.Host.PermissionState.Prompt }),
        };
        // The document is built by the incremental parser as the page loads, so scripts see it grow (HTML §13.2).
        _html = html;
        MutableDocument document;
        if (xmlContentType is null)
        {
            _parser = new IncrementalParser(new IncrementalParserOptions { ContentType = "text/html; charset=utf-8", ScriptingEnabled = options.Settings?.ScriptingEnabled ?? true });
            document = _parser.Document;
        }
        else
        {
            // HTML §13.3: a response of an XML type is parsed by the XML parser; a text that is not well-formed gives the error document.
            document = MutableDocument.ParseXml(html, xmlContentType);
        }

        _context = new ScriptingContext(host, url, document);
        // The page navigates by itself: a link, location or history traversal across documents loads the next document here, in this page.
        Navigable = Navigable.Adopt(_context);
        foreach (string init in options.InitScripts)
        {
            Navigable.InitScripts.Add(init);
        }

        Navigable.DocumentCreated += c => c.Loop.ExceptionObserver = _uncaught.Add;
        Navigable.DocumentActivated += c =>
        {
            _context = c;
            _input = null;
        };
        Navigable.DocumentLoaded += c =>
        {
            // As for the first document, the live page is made once the document has its elements.
            _ = c.DocumentObject!.DocumentElement?.GetBoundingClientRect();
            _loaded = true;
            _frameOwed = true;
        };
        // The layout seam adds every rendering step of the document: resize, scroll, animations on the host clock, observers, layout and the fonts checkpoint.
    }

    /// <summary>The address of the document the page shows now: where it was loaded from until a navigation changes it.</summary>
    public Uri Url => _context.DocumentUrl;

    /// <summary>
    /// The navigable the page is: it shows one document at a time, keeps the session history and performs cross-document navigation (see
    /// <see cref="Navigable"/>). <see cref="Script"/>, <see cref="Document"/>, <see cref="View"/> and the rest follow the document it shows now.
    /// </summary>
    public Navigable Navigable { get; }

    /// <summary>The cookie store behind the page's requests and <c>document.cookie</c>, to seed, read or clear from C#.</summary>
    public RecursiveAI.OneWebRuntime.Cookies.CookieJar Cookies { get; }

    /// <summary>The permissions the page was given when <see cref="HeadlessOptions.Permissions"/> was left out: every one denied until the test sets it. Null when the options named their own.</summary>
    public RecursiveAI.OneWebRuntime.Host.PermissionStore? PermissionStore { get; private set; }

    /// <summary>The clock and scheduler the page runs on.</summary>
    public ManualClock Clock { get; }

    /// <summary>The media environment; set its features on the page's thread to change what media queries see.</summary>
    public MediaEnvironment Media { get; }

    /// <summary>The mutable tree of the document the page shows now: the OneHtml layer under the DOM objects.</summary>
    public MutableDocument Document => _context.Document!;

    /// <summary>The script environment: the event loop, the realm, the window. Use it to run script or reach the engine.</summary>
    public ScriptingContext Script => _context;

    /// <summary>The C# <c>Document</c> object, the one script sees as <c>document</c>. Event-loop thread only.</summary>
    public WebDocument DomDocument => _context.DocumentObject!;

    /// <summary>The live OneRender page over the document: layout, hit testing, input and painting.</summary>
    public InteractivePage View => Layout.Page;

    /// <summary>The layout provider of the document (the layout seam over OneRender): viewport, device pixel ratio and what script's layout queries read.</summary>
    public OneRenderLayoutProvider Layout => _layout.Current!;

    /// <summary>The page's <c>document.fonts</c> as far as the host reports it.</summary>
    public RecursiveAI.OneWebRuntime.Fonts.FontFaceSet Fonts => DomDocument.Fonts;

    /// <summary>Console messages written so far when the options named no sink; empty otherwise.</summary>
    public IReadOnlyList<ConsoleMessage> Console => _recording?.Messages ?? [];

    /// <summary>Errors that reached the global scope as uncaught exceptions, in order, as the text the console got.</summary>
    public IReadOnlyList<ErrorReport> UncaughtErrors => _uncaught;

    private readonly List<ErrorReport> _uncaught = [];

    /// <summary>The viewport width in CSS pixels.</summary>
    public double Width => View.ViewportWidth;

    /// <summary>The viewport height in CSS pixels.</summary>
    public double Height => View.ViewportHeight;

    /// <summary>True while the root element has the <c>reftest-wait</c> class (the reftest convention for "not ready to be compared yet").</summary>
    public bool ReftestWaiting
    {
        get
        {
            MutableNode root = Document.DocumentElement;
            return !root.IsNull && (root.GetAttribute("class") ?? "").Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries).AsSpan().Contains("reftest-wait");
        }
    }

    /// <summary>
    /// Loads the document at <paramref name="url"/> through the resolver and runs it until its <c>load</c> event has been dispatched
    /// (see the type's remarks). Timers, frames and animations are not run further: call <see cref="RunUntilIdle"/>.
    /// </summary>
    /// <param name="url">An absolute URL.</param>
    /// <param name="options">How to run the page.</param>
    /// <param name="cancellationToken">Cancels the request for the document.</param>
    /// <exception cref="ResourceResolverException">The resolver failed the request for the document or answered with a status of 400 or more.</exception>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not absolute.</exception>
    public static HeadlessPage Load(Uri url, HeadlessOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(options);
        if (!url.IsAbsoluteUri)
        {
            throw new ArgumentException("The document's address must be absolute.", nameof(url));
        }
        // Through the cookie store, as every later navigation goes: seeded cookies are sent and the response's are kept.
        ManualClock clock = options.Clock ?? new ManualClock(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var jar = options.Cookies ?? new RecursiveAI.OneWebRuntime.Cookies.CookieJar();
        var resolver = new CookieResolver(options.Resolver, jar, CookieHandling.Engine, clock, () => url);
        var request = new ResourceRequest(url, ResourceKind.Document) { Mode = "navigate", Credentials = "include", IsUserActivated = true };
        using ResourceResponse response = resolver.FetchAsync(request, cancellationToken).AsTask().GetAwaiter().GetResult();
        if (response.Status >= 400)
        {
            throw new ResourceResolverException("The document " + url.AbsoluteUri + " answered " + response.Status.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }
        using var buffer = new MemoryStream();
        response.Body.CopyTo(buffer);
        string? contentType = DocumentDecoding.ContentTypeOf(response.Headers);
        string? xml = XmlTypeOf(response);
        DocumentDecoding.Result decoded = DocumentDecoding.Decode(buffer.ToArray(), contentType, xml ?? "text/html");
        var page = new HeadlessPage(response.FinalUrl ?? url, options, clock, jar, decoded.Text, xml);
        page.DomDocument.EncodingName = decoded.Encoding;
        page.Script.ResponseStatus = response.Status;
        page.Script.ApplyResponseHeaders(response.Headers);
        if (response.Headers.FirstOrDefault(h => h.Key.Equals("Refresh", StringComparison.OrdinalIgnoreCase)).Value is { } refresh)
        {
            page.Script.Refresh?.Declare(refresh);
        }
        try
        {
            page.RunLoad();
        }
        catch
        {
            page.Dispose();
            throw;
        }
        return page;
    }

    // The essence of the Content-Type header when it names an XML type the document parser reads (HTML §7.5.? "XML MIME type"), else null.
    private static string? XmlTypeOf(ResourceResponse response)
    {
        foreach (KeyValuePair<string, string> h in response.Headers)
        {
            if (!string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int semicolon = h.Value.IndexOf(';', StringComparison.Ordinal);
            string essence = (semicolon < 0 ? h.Value : h.Value[..semicolon]).Trim().ToLowerInvariant();
            return essence is "text/xml" or "application/xml" or "application/xhtml+xml" or "image/svg+xml" ? essence : null;
        }

        return null;
    }

    // ---- loading (HTML §8.4) ----

    private void RunLoad()
    {
        ScriptingContext context = _context;
        context.Loop.ExceptionObserver = _uncaught.Add;
        if (_options.BeforeScripts is { } before)
        {
            OnLoop(() => before(this));
        }
        // A script may navigate while this document loads; the navigable then loads the next one with its own steps.
        bool Replaced()
        {
            if (ReferenceEquals(Navigable.ActiveContext, context))
            {
                return false;
            }

            Drain(null);
            return true;
        }

        int n = 0;
        foreach (string init in Navigable.InitScripts)
        {
            string source = init;
            string name = "init-" + (++n).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".js";
            OnLoop(() => context.RunClassicScript(source, name));
        }
        // The parser reads the document on the loop and stops at each script (HTML §13.2.6.4.8); an external parsing-blocking script holds it
        // until the resolver has answered. Nothing else of the page runs a clock tick meanwhile.
        DocumentParser parser = context.Parser!;
        bool parsed = false;
        bool contentLoaded = false;
        void ContentLoaded()
        {
            contentLoaded = true;
            EventDispatcher.Dispatch(new EventTargetRef(Document.Root), new DomEvent("DOMContentLoaded", bubbles: true), Document.EventHooks);
            context.ScrollToFragment();
        }

        parser.Finished = () =>
        {
            // Only the navigation's parser is finished by this tail; a document opened later by script ends with the default steps.
            parsed = true;
            parser.Finished = null;
            // A style sheet still to arrive blocks the deferred scripts too: then they run after the drain below.
            if (!ReferenceEquals(Navigable.ActiveContext, context) || context.Scripts!.HasBlockingStyleSheet())
            {
                return;
            }

            // HTML "the end": interactive and the deferred scripts follow the last of the markup at once, and DOMContentLoaded waits
            // for those only. A task queued here would instead run after every script that happens to have arrived meanwhile.
            context.DocumentObject!.UpdateReadiness(DocumentReadyState.Interactive);
            context.Scripts!.DocumentFinishedParsing();
            if (!context.Scripts.HasDeferredScripts)
            {
                context.Loop.QueueTask(TaskSource.DomManipulation, ContentLoaded);
            }
        };
        if (_parser is null)
        {
            OnLoop(parser.AttachParsed);
        }
        else
        {
            parser.Attach(_parser);
            OnLoop(() =>
            {
                parser.Feed(_html);
                parser.End();
            });
        }
        Drain(() => parsed || !ReferenceEquals(Navigable.ActiveContext, context));
        if (Replaced())
        {
            return;
        }

        ScriptElements scripts = context.Scripts!;
        // The live page is the point of this host; ask for it once the document has its elements.
        OnLoop(() => _ = context.DocumentObject!.DocumentElement?.GetBoundingClientRect());
        WebDocument doc = context.DocumentObject!;
        Drain(null);
        if (Replaced())
        {
            return;
        }

        if (!contentLoaded)
        {
            if (doc.ReadyState == DocumentReadyState.Loading)
            {
                OnLoop(() => doc.UpdateReadiness(DocumentReadyState.Interactive));
                OnLoop(scripts.DocumentFinishedParsing);
                Drain(null);
                if (Replaced())
                {
                    return;
                }
            }

            OnLoop(ContentLoaded);
            Drain(null);
            if (Replaced())
            {
                return;
            }
        }

        OnLoop(() =>
        {
            doc.UpdateReadiness(DocumentReadyState.Complete);
            context.GlobalEventTarget.DispatchEvent(new DomEvent("load"));
            context.Refresh?.Loaded();
            context.WindowObject.DispatchEvent(new RecursiveAI.OneWebRuntime.Html.PageTransitionEvent("pageshow"));
        });
        Drain(null);
        _loaded = true;
        _frameOwed = true;
    }

    // Style sheets and images are read while the renderer builds and paints its page, synchronous steps; the answer comes from the resolver.
    // The nonce of the link element that asks for this sheet: a policy may allow it by that alone.
    // What the renderer reads, for the document that asks: a frame's is held to the frame's policy.
    private byte[]? LoadSync(string url, ResourceKind kind)
    {
        ScriptingContext asker = ScriptingContext.Current ?? Script;
        if (!Uri.TryCreate(asker.DocumentUrl, url, out Uri? abs))
        {
            return null;
        }
        // Fonts are read the way sheets are.
        bool font = kind == ResourceKind.Style && Path.GetExtension(abs.AbsolutePath).ToUpperInvariant() is ".WOFF2" or ".WOFF" or ".TTF" or ".OTF" or ".TTC";
        // The document itself asks for its pictures and sheets too, and reports them; fonts only the renderer asks for.
        LoadDecision Check(ResourceKind what) => asker.CheckLoad(new LoadCheck(what, abs) { ByAddress = true, Report = what == ResourceKind.Font && font });
        LoadDecision decision = Check(font ? ResourceKind.Font : kind);
        if (decision.Url is not { } target)
        {
            return null;
        }
        // What arrives must be allowed as what it is, whatever it was named.
        bool Judged(byte[] body) => kind != ResourceKind.Style || IsFont(body) == font || Check(font ? ResourceKind.Style : ResourceKind.Font).Allowed;

        // A sheet the asking document fetches itself (an @import, or a link without one of its own) is not asked for a second time. The document
        // knows it by the address before any upgrade.
        if (kind == ResourceKind.Style && asker.Dom is { } dom && dom.Styles.TryGetSheet(abs.GetLeftPart(UriPartial.Query), out string? held))
        {
            return held is null ? null : [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(held)];
        }

        if (target.Scheme == "data")
        {
            return Fetch.DataUrl.Read(target) is { } data && Judged(data) ? data : null;
        }
        try
        {
            // The renderer's sheets and images are no-cors requests with credentials, made by the document.
            var request = new ResourceRequest(target, font ? ResourceKind.Font : kind)
            {
                Mode = "no-cors",
                Credentials = "include",
                InitiatorOrigin = asker.DocumentUrl.Scheme is "http" or "https" ? asker.DocumentUrl.GetLeftPart(UriPartial.Authority) : null,
                Referrer = decision.Referrer,
            };
            using ResourceResponse r = _options.Resolver.FetchAsync(request, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            if (r.Status >= 400)
            {
                return null;
            }
            using var ms = new MemoryStream();
            r.Body.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            if (!Judged(bytes))
            {
                return null;
            }
            // The renderer knows neither a sheet's response charset nor who refers to it, so it is given a sheet as UTF-8.
            if (kind != ResourceKind.Style || IsFont(bytes))
            {
                return bytes;
            }
            string text = asker.DecodeStyleSheet(abs, bytes, DocumentDecoding.ContentTypeOf(r.Headers));
            return [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(text)];
        }
        catch (ResourceResolverException)
        {
            return null;
        }
    }

    private static bool IsFont(byte[] body) => body.Length >= 4
        && (body.AsSpan(0, 4).SequenceEqual("wOF2"u8) || body.AsSpan(0, 4).SequenceEqual("wOFF"u8) || body.AsSpan(0, 4).SequenceEqual("OTTO"u8)
            || body.AsSpan(0, 4).SequenceEqual("ttcf"u8) || body.AsSpan(0, 4).SequenceEqual("\0\u0001\0\0"u8));

    // ---- running ----

    /// <summary>
    /// Runs the page until nothing is left to do: tasks, timers, frame callbacks, animations and resolver requests, in the order of the
    /// HTML event loop, moving the clock from one due event to the next. Returns why it stopped.
    /// </summary>
    /// <param name="maxVirtualMilliseconds">The most virtual time the run may pass; default 30 seconds.</param>
    public RunResult RunUntilIdle(double maxVirtualMilliseconds = 30_000) => Run(null, maxVirtualMilliseconds);

    /// <summary>Runs as <see cref="RunUntilIdle"/> but returns as soon as <paramref name="condition"/> is true, checked after every step.</summary>
    /// <param name="condition">Called on the page's thread between steps.</param>
    /// <param name="maxVirtualMilliseconds">The most virtual time the run may pass; default 30 seconds.</param>
    public RunResult RunUntil(Func<bool> condition, double maxVirtualMilliseconds = 30_000)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Run(condition, maxVirtualMilliseconds);
    }

    /// <summary>
    /// Runs until the root element has no <c>reftest-wait</c> class and <c>document.fonts.ready</c> has completed, then through one more
    /// rendering update, as the reftest convention asks; the page is then ready to <see cref="Capture"/>. A page that never had the class
    /// gets the font wait and the one rendering update only.
    /// </summary>
    /// <param name="maxVirtualMilliseconds">The most virtual time the run may pass; default 30 seconds.</param>
    public RunResult RunUntilReftestReady(double maxVirtualMilliseconds = 30_000)
    {
        // TODO: fonts.Status follows the first rendering update after load until per-face loading state is reported for this page.
        RunResult result = Run(() => !ReftestWaiting && Fonts.Status == RecursiveAI.OneWebRuntime.Fonts.FontFaceSetLoadStatus.Loaded && Fonts.Ready.IsCompleted, maxVirtualMilliseconds);
        if (result.Reason is StopReason.Condition or StopReason.Idle && !ReftestWaiting)
        {
            RenderingUpdate();
            Drain(null);
            return result with { Reason = StopReason.Condition };
        }
        return result;
    }

    /// <summary>Moves the clock forward by <paramref name="milliseconds"/> of virtual time, running everything that comes due, then stops even if work remains.</summary>
    /// <param name="milliseconds">Virtual milliseconds, at least zero.</param>
    public RunResult AdvanceTime(double milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        return Run(null, milliseconds, exactTime: true);
    }

    /// <summary>Runs one rendering update now (HTML §8.1.7.3 "update the rendering") at the clock's current time, with the tasks and microtasks it queues.</summary>
    public void RenderingUpdate()
    {
        _lastFrameAt = Clock.MonotonicMilliseconds;
        _frameOwed = false;
        if (Clock.HasPendingFrames)
        {
            Clock.RunFrame();
        }
        else
        {
            _context.Loop.RenderingOpportunity(_lastFrameAt);
        }
        Drain(null);
    }

    /// <summary>Resizes the viewport. The page sees the new size at its next rendering update, which fires <c>resize</c> at the window (HTML §8.1.7.3 "run the resize steps") and runs the observers.</summary>
    /// <param name="width">CSS pixels, at least 1.</param>
    /// <param name="height">CSS pixels, at least 1.</param>
    public void Resize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        Layout.Resize(width, height);
        _frameOwed = true;
    }

    private bool NeedsFrame() => _loaded && _layout.Current is not null && (_frameOwed || View.IsAnimating || View.HasPendingChanges);

    private RunResult Run(Func<bool>? condition, double maxMs, bool exactTime = false)
    {
        double start = Clock.MonotonicMilliseconds;
        double limit = start + maxMs;
        long steps = 0;
        long budget = _options.StepBudget;
        double interval = _options.FrameIntervalMilliseconds;
        // Script stops are counted per document loop; a navigation inside the run changes the loop that counts them.
        ScriptingContext counted = _context;
        long stops = counted.Loop.ScriptStops;
        int graceMs = 250;
        while (true)
        {
            while (_sync.RunNext())
            {
                if (!ReferenceEquals(counted, _context))
                {
                    counted = _context;
                    stops = counted.Loop.ScriptStops;
                }
                if (counted.Loop.ScriptStops != stops)
                {
                    return new RunResult(StopReason.ScriptTimeout, steps + 1, Clock.MonotonicMilliseconds - start);
                }
                if (++steps > budget)
                {
                    return new RunResult(StopReason.StepBudget, steps, Clock.MonotonicMilliseconds - start);
                }
            }
            if (condition?.Invoke() == true)
            {
                return new RunResult(StopReason.Condition, steps, Clock.MonotonicMilliseconds - start);
            }
            if (WaitForExternalOperations(ref graceMs))
            {
                continue;
            }
            double now = Clock.MonotonicMilliseconds;
            double timerAt = Clock.NextTimerDue ?? double.PositiveInfinity;
            double frameAt = double.PositiveInfinity;
            if (Clock.HasPendingFrames || NeedsFrame())
            {
                // The next refresh boundary after the last frame that is not in the past.
                double after = Math.Max(now, _lastFrameAt + interval);
                frameAt = Math.Ceiling(after / interval - 1e-9) * interval;
            }
            double next = Math.Min(timerAt, frameAt);
            if (double.IsPositiveInfinity(next) || next > limit)
            {
                StopReason reason = double.IsPositiveInfinity(next) && !exactTime ? StopReason.Idle : StopReason.TimeLimit;
                if (exactTime && limit > now)
                {
                    Clock.Advance(TimeSpan.FromMilliseconds(limit - now));
                    while (_sync.RunNext())
                    {
                        steps++;
                    }
                }
                return new RunResult(reason, steps, Clock.MonotonicMilliseconds - start);
            }
            if (++steps > budget)
            {
                return new RunResult(StopReason.StepBudget, steps, Clock.MonotonicMilliseconds - start);
            }
            // Timers due at or before the instant run first (their tasks are queued ahead of the rendering task); then the frame.
            // Move by whole clock ticks, at least one: a timer due a hair after now (a fraction of a tick, from floating-point millisecond
            // sums) would otherwise advance by zero ticks forever.
            Clock.Advance(TimeSpan.FromTicks(next > now ? Math.Max(1, (long)Math.Round((next - now) * TimeSpan.TicksPerMillisecond)) : 0));
            if (frameAt <= next)
            {
                RenderingUpdateAt(next);
            }
            if (!ReferenceEquals(counted, _context))
            {
                counted = _context;
                stops = counted.Loop.ScriptStops;
            }
            if (counted.Loop.ScriptStops != stops)
            {
                return new RunResult(StopReason.ScriptTimeout, steps, Clock.MonotonicMilliseconds - start);
            }
        }
    }

    // Real milliseconds one wait gives busy workers before the page counts itself idle: a thread start, the script's fetch and a cold engine fit well inside.
    private const long WorkerWaitMilliseconds = 20_000;

    // The clock moves on whenever nothing is queued, but work that has already finished elsewhere may be on its way to the queue: a continuation
    // that hopped to the thread pool, or an operation the loop counts as in flight (HtmlEventLoop.ExternalOperations, which includes the tasks
    // handed to script). Without a wait every timer overtakes it and the run depends on machine load, so the page waits in real time, boundedly
    // (at most 250 ms in all per run, so a promise that never settles costs a fixed amount), until the pool is quiet and nothing is counted.
    private bool WaitForExternalOperations(ref int graceMs)
    {
        if (_sync.Pending > 0)
        {
            return true;
        }

        HtmlEventLoop loop = _context.Loop;
        long began = Stopwatch.GetTimestamp();
        long deadline = began + Stopwatch.Frequency / 1000 * Math.Max(graceMs, 0);
        // A worker is computing on a thread of its own: wait for it for a longer, separate bound that does not use up the grace of the other kinds of work.
        long workerDeadline = began + Stopwatch.Frequency / 1000 * WorkerWaitMilliseconds;
        int quiet = 0;
        bool workedOnWorkers = false;
        bool result = false;
        while (quiet < 2)
        {
            ThreadPool.GetMaxThreads(out int maxWorkers, out _);
            ThreadPool.GetAvailableThreads(out int availableWorkers, out _);
            bool workersBusy = loop.WorkerOperations > 0;
            workedOnWorkers |= workersBusy;
            bool busy = workersBusy || loop.ExternalOperations > 0 || ThreadPool.PendingWorkItemCount > 0 || maxWorkers - availableWorkers > 0;
            if (_sync.Pending > 0)
            {
                result = true;
                break;
            }

            if (!busy)
            {
                quiet++;
            }
            else
            {
                quiet = 0;
                if (Stopwatch.GetTimestamp() > (workersBusy ? workerDeadline : deadline))
                {
                    break;
                }
            }

            Thread.Sleep(0);
        }

        if (!workedOnWorkers)
        {
            graceMs -= (int)((Stopwatch.GetTimestamp() - began) * 1000 / Stopwatch.Frequency);
        }
        return result || _sync.Pending > 0;
    }

    private void RenderingUpdateAt(double at)
    {
        _lastFrameAt = at;
        _frameOwed = false;
        if (Clock.HasPendingFrames)
        {
            Clock.RunFrame();
        }
        else
        {
            _context.Loop.RenderingOpportunity(at);
        }
    }

    // Runs what is queued without moving the clock; with a condition, requires it to hold once the queue is empty.
    private void Drain(Func<bool>? until)
    {
        int drainGrace = 250;
        while (true)
        {
            RunQueuedTasks();

            // A resolver answer may still be on its way back from the thread pool; wait for it (bounded) before calling the condition unmet.
            if (until is null || until() || !WaitForExternalOperations(ref drainGrace))
            {
                break;
            }
        }
        if (until is not null && !until())
        {
            throw new InvalidOperationException("The document's script did not become ready after its request was answered.");
        }
    }

    /// <summary>
    /// Runs <paramref name="steps"/> as a DOM manipulation task on the page's event loop, then everything that task queued without moving
    /// the clock (microtasks, and tasks already waiting). The way for C# to touch the document or the realm as a task would.
    /// </summary>
    /// <param name="steps">The steps; an exception they throw is reported to the page like any task's.</param>
    public void RunOnLoop(Action steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        // A navigation queued before the steps may replace the document first, and its loop drops them: they run in the next one.
        bool ran = false;
        HtmlEventLoop loop;
        do
        {
            loop = _context.Loop;
            OnLoop(() =>
            {
                ran = true;
                steps();
            });
        }
        while (!ran && !ReferenceEquals(loop, _context.Loop));
    }

    /// <summary>As <see cref="RunOnLoop(Action)"/>, returning what <paramref name="steps"/> returns.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="steps">The steps.</param>
    public T RunOnLoop<T>(Func<T> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        T result = default!;
        RunOnLoop(() => { result = steps(); });
        return result;
    }

    // Runs what is queued without moving the clock, for at most StepBudget tasks. Tasks that keep queueing tasks (a chain of database
    // requests, a promise loop through the host) never let a timer come due on a clock that only moves when the queue is empty, so an
    // unbounded drain would never return and the caller's own time limits would never be consulted. What is left stays queued for
    // the next run, which counts its steps and reports StopReason.StepBudget.
    private void RunQueuedTasks()
    {
        for (long steps = 0; steps < _options.StepBudget && _sync.RunNext(); steps++)
        {
        }
    }

    private void OnLoop(Action steps)
    {
        _context.Loop.QueueTask(TaskSource.DomManipulation, steps);
        RunQueuedTasks();
    }

    // ---- input ----

    private PageInput? _input;

    /// <summary>
    /// The user-input driver of this page (pointer, wheel, keyboard, text and composition), made on first use over the page's layout and
    /// <see cref="Clock"/>, so double-click intervals and event time stamps follow the manual clock. Its methods must run on the event
    /// loop; <see cref="Interact"/> does that.
    /// </summary>
    public PageInput Input => _input ??= new PageInput(Layout, Clock);

    /// <summary>
    /// Runs <paramref name="steps"/> as a user-interaction task on the page's event loop, then everything that task queued without moving
    /// the clock (microtasks, and tasks already waiting).
    /// </summary>
    /// <param name="steps">Receives <see cref="Input"/>; an exception it throws is reported to the page like any task's.</param>
    public void Interact(Action<PageInput> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        _context.Loop.QueueTask(TaskSource.UserInteraction, () => steps(Input));
        RunQueuedTasks();
    }

    // ---- capture ----

    /// <summary>Brings the page's layout up to date and paints it into a display list, for any rasterizer.</summary>
    /// <param name="cancellationToken">Stops painting.</param>
    public DisplayList Paint(CancellationToken cancellationToken = default)
    {
        Layout.UpdateStyleAndLayout();
        cancellationToken.ThrowIfCancellationRequested();

        // Painted through the interactive page: what it holds beside the tree (the state of media controls) is drawn too.
        var list = new RetainedDisplayList();
        View.Repaint(new Painter(), list, new PaintOptions(View.ViewportWidth, View.ViewportHeight)
        {
            Scroll = View.Page.Scroll,
            Fonts = View.Page.Options.Fonts,
            Images = View.Page.Options.Images,
            BaseUrl = View.Page.Options.BaseUrl,
            DevicePixelRatio = View.DevicePixelRatio,
        });
        return list.Current;
    }

    /// <summary>The page as pixels at the viewport size and device pixel ratio, on a white background, as the renderer paints it.</summary>
    /// <param name="cancellationToken">Stops painting.</param>
    public RgbaImage Capture(CancellationToken cancellationToken = default)
    {
        DisplayList list = Paint(cancellationToken);
        double dpr = View.DevicePixelRatio;
        int w = (int)Math.Ceiling(View.ViewportWidth * dpr);
        int h = (int)Math.Ceiling(View.ViewportHeight * dpr);
        RgbaImage image = DisplayListRasterizer.Render(list, w, h, new RasterOptions { DevicePixelRatio = (float)dpr, Background = PaintColor.White, Images = _canvases }, cancellationToken);
        return image;
    }

    /// <summary>Releases the page.</summary>
    public void Dispose()
    {
        _context.Loop.ExceptionObserver = null;
        // The document is going away: so do the workers it started (HTML §10.2.6).
        _context.TerminateWorkers();
        _context.ReleaseMedia();
    }

    private sealed class Step(RenderingStepKind kind, Action<double> run) : IRenderingStep
    {
        public RenderingStepKind Kind => kind;

        public void Run(double timestamp) => run(timestamp);
    }

    // Answers each request before returning, on the page's thread. A page that has asked for a script then sees it come back in the
    // same step, in request order, with no thread of the resolver's racing the event loop: that is what makes a run repeatable. The
    // resolver's own continuations run with no context to resume on, so a resolver that awaits cannot wait for the page's thread.
    private sealed class SyncResolver(IResourceResolver inner, int waitMilliseconds) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                ValueTask<ResourceResponse> pending = inner.FetchAsync(request, cancellationToken);
                if (pending.IsCompleted)
                {
                    return pending;
                }
                Task<ResourceResponse> task = pending.AsTask();
                if (!task.Wait(waitMilliseconds, cancellationToken))
                {
                    throw new ResourceResolverException("The resolver did not answer " + request.Url.AbsoluteUri + " in time.");
                }
                return new ValueTask<ResourceResponse>(task.GetAwaiter().GetResult());
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(handshake, protocols, cancellationToken);
    }
}
