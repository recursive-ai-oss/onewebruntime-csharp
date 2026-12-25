using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OneRender.Interaction;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>What a host gives <see cref="WebPage.Attach(InteractivePage, WebPageOptions)"/>.</summary>
public sealed class WebPageOptions
{
    /// <summary>The document's address: the base of relative URLs, the origin of its storage and requests. Required.</summary>
    public required Uri Url { get; init; }

    /// <summary>Where every request goes (scripts, modules, <c>fetch</c>). Default: all requests fail.</summary>
    public IResourceResolver Resolver { get; init; } = DenyAllResolver.Instance;

    /// <summary>The clock. Default: the system clock.</summary>
    public IClock? Clock { get; init; }

    /// <summary>The timer and frame scheduler. Default: .NET timers whose expiry is queued on the event loop.</summary>
    public IScheduler? Scheduler { get; init; }

    /// <summary>Where <c>console</c> output goes. Default: discarded.</summary>
    public IConsoleSink? Console { get; init; }

    /// <summary>The thread's context the event loop runs on: the host's UI context. Default: <see cref="SynchronizationContext.Current"/> when the page is attached (it must not be null then).</summary>
    public SynchronizationContext? SynchronizationContext { get; init; }

    /// <summary>
    /// Draws and encodes canvas bitmaps (HTML §4.12.5). Default: none, so <c>getContext('2d')</c> returns null and a canvas stays an empty replaced
    /// element. <see cref="OneImageCanvasHost"/> is the host that uses OneImage; its text uses the page's fonts.
    /// </summary>
    public ICanvasHost? Canvas { get; init; }

    /// <summary>The media player behind <c>video</c>, <c>audio</c> and Media Source Extensions (<see cref="WebHost.Playback"/>). Default: none, so no format can be played.</summary>
    public IMediaPlayback? Playback { get; init; }

    /// <summary>
    /// Called on the event-loop thread after a task's commit when the document has edits the host has not drawn yet (a timer callback or a
    /// promise job changed the DOM): ask the host to draw a frame. Default: none.
    /// </summary>
    public Action? Changed { get; init; }

    /// <summary>
    /// Where navigations that leave the document go (HTML §7.4.2). The host owns the document this page is attached to, so the engine cannot replace it
    /// with the next one; the host decides what a navigation means. Default: ignored.
    /// </summary>
    public INavigationHost? Navigation { get; init; }
}

/// <summary>
/// The web platform attached to a document that a host already shows: the host owns the <c>MutableDocument</c>, the OneRender
/// <see cref="InteractivePage"/> over it (size, scale, painting, input) and a UI <see cref="SynchronizationContext"/>; this object gives that
/// document a <see cref="Dom.Document"/>, a <see cref="Html.Window"/>, the HTML event loop on the host's context, scripts and modules,
/// and layout queries answered from the host's page.
/// </summary>
/// <remarks>
/// <para><b>Pay for what you use.</b> <see cref="Attach(InteractivePage, WebPageOptions)"/> only records the page: no engine, realm, bindings or DOM objects exist until
/// <see cref="Script"/>, <see cref="Document"/>, <see cref="Window"/>, <see cref="RunScript"/> or <see cref="ImportModuleAsync"/> is first
/// used. <see cref="HasScript"/> says whether that happened.</para>
/// <para><b>Input.</b> The host keeps giving pointer, key and wheel input to its page; the page's events reach script listeners and C#
/// listeners (<see cref="Document"/>, <see cref="EventTargetExtensions.On"/>) as the same objects, in dispatch order. Nothing is
/// forwarded by this class.</para>
/// <para><b>Drawing.</b> Edits made by script or C# land in the host's <c>MutableDocument</c>; the page shows them at its next flush.
/// <see cref="WebPageOptions.Changed"/> tells the host to draw. Call <see cref="RenderingOpportunity"/> once per frame the host presents so
/// animation frame callbacks and the resize, scroll and observer steps run (HTML §8.1.7.3 "update the rendering").</para>
/// <para><b>Threading.</b> Everything belongs to the thread of the host context the page was attached on; nothing here is thread-safe.</para>
/// </remarks>
public sealed class WebPage : IDisposable
{
    private readonly RecursiveAI.OneHtml.Mutation.MutableDocument _document;
    private readonly WebPageOptions _options;
    private InteractivePage? _page;
    private ScriptingContext? _context;
    private OneRenderLayoutFactory? _layout;
    private IClock _clock = SystemClock.Instance;
    private bool _disposed;

    private WebPage(RecursiveAI.OneHtml.Mutation.MutableDocument document, InteractivePage? page, WebPageOptions options)
    {
        _document = document;
        _page = page;
        _options = options;
    }

    /// <summary>
    /// Attaches the web platform to a host's page. Nothing is created yet (see the remarks of the type).
    /// </summary>
    /// <param name="page">The host's page, made over a <c>MutableDocument</c> (<see cref="InteractivePage.MutableDocument"/> is not null). The page is not owned: the host keeps resizing, painting and feeding it.</param>
    /// <param name="options">The document's address and the host seams.</param>
    /// <returns>The attachment; dispose it to stop the event loop's work for the page.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="page"/> does not follow a mutable document (it was made from an HTML string): the web platform edits the document in place, so the page must be made over one.</exception>
    /// <exception cref="InvalidOperationException">No <see cref="WebPageOptions.SynchronizationContext"/> was given and the calling thread has none.</exception>
    public static WebPage Attach(InteractivePage page, WebPageOptions options)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        if (page.MutableDocument is null)
        {
            throw new ArgumentException("The page follows no mutable document. Make the page with InteractivePage.Create(MutableDocument, ...) (OneApp's component windows are made that way).", nameof(page));
        }
        if (options.SynchronizationContext is null && SynchronizationContext.Current is null)
        {
            throw new InvalidOperationException("Attach the page on the host's UI thread (it has a SynchronizationContext) or give WebPageOptions.SynchronizationContext.");
        }
        return new WebPage(page.MutableDocument, page, options);
    }

    /// <summary>
    /// Attaches the web platform to a document whose page the host has not made yet (a host that builds the document first and makes the page
    /// over it a moment later). The script environment, DOM objects and event loop work at once; layout queries and drawing wait for
    /// <see cref="AttachPage"/>, and a layout query before it throws <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="document">The host's mutable document.</param>
    /// <param name="options">The document's address and the host seams.</param>
    /// <returns>The attachment; dispose it to stop the event loop's work for the document.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">No <see cref="WebPageOptions.SynchronizationContext"/> was given and the calling thread has none.</exception>
    public static WebPage Attach(RecursiveAI.OneHtml.Mutation.MutableDocument document, WebPageOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SynchronizationContext is null && SynchronizationContext.Current is null)
        {
            throw new InvalidOperationException("Attach the document on the host's UI thread (it has a SynchronizationContext) or give WebPageOptions.SynchronizationContext.");
        }
        return new WebPage(document, null, options);
    }

    /// <summary>
    /// Gives a page-less attachment its page: layout, geometry and trusted input from the host's page start to work, and
    /// <see cref="WebPageOptions.Changed"/> reports edits the page has not drawn.
    /// </summary>
    /// <param name="page">The host's page over the same document. The host keeps owning it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="page"/> follows another document.</exception>
    /// <exception cref="InvalidOperationException">The attachment already has a page.</exception>
    public void AttachPage(InteractivePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (_page is not null)
        {
            throw new InvalidOperationException("The attachment already has a page.");
        }
        if (!ReferenceEquals(page.MutableDocument, _document))
        {
            throw new ArgumentException("The page follows another document.", nameof(page));
        }
        _page = page;
        if (_layout is not null)
        {
            _layout.ExistingPage = page;
        }
        if (_context is { } context)
        {
            _ = context.DocumentObject!.DocumentElement!.GetBoundingClientRect();
            if (_options.Changed is { } changed)
            {
                context.Loop.AddCommitParticipant(new ChangeNotifier(page, changed));
            }
        }
    }

    /// <summary>The host's page.</summary>
    /// <exception cref="InvalidOperationException">The page was attached without one and <see cref="AttachPage"/> has not run.</exception>
    public InteractivePage Page => _page ?? throw new InvalidOperationException("The host has not made the page for this document yet.");

    /// <summary>True once the host's page is attached.</summary>
    public bool HasPage => _page is not null;

    /// <summary>The host's mutable document, the tree <see cref="Document"/> stands over.</summary>
    public RecursiveAI.OneHtml.Mutation.MutableDocument MutableDocument => _document;

    /// <summary>True once the script environment exists (the realm is created by the first use of a member that needs it).</summary>
    public bool HasScript => _context is not null;

    /// <summary>The script environment: the event loop, the realm and the window. Created on first use.</summary>
    /// <exception cref="ObjectDisposedException">The page was disposed.</exception>
    public ScriptingContext Script => _context ?? Create();

    /// <summary>The C# <c>Document</c> over the host's tree: the one script sees as <c>document</c>. Event-loop thread only.</summary>
    public Dom.Document Document => Script.DocumentObject!;

    /// <summary>The C# <c>Window</c>: the realm's global object. Event-loop thread only.</summary>
    public Window Window => Script.WindowObject;

    /// <summary>The layout provider over the host's page (viewport, scroll, geometry queries); null before <see cref="Script"/> exists.</summary>
    public OneRenderLayoutProvider? Layout => _layout?.Current;

    private ScriptingContext Create()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var media = new MediaEnvironment();
        _layout = new OneRenderLayoutFactory
        {
            ViewportWidth = _page?.ViewportWidth ?? 800,
            ViewportHeight = _page?.ViewportHeight ?? 600,
            DevicePixelRatio = _page?.DevicePixelRatio ?? 1,
            ExistingPage = _page,
            AwaitExistingPage = _page is null,
            Media = media,
        };
        if (_options.Canvas is OneImageCanvasHost oneImage)
        {
            _layout.Created += oneImage.UseFontsOf;
        }
        var host = new WebHost
        {
            Canvas = _options.Canvas,
            Playback = _options.Playback,
            Resolver = _options.Resolver,
            Clock = _clock = _options.Clock ?? SystemClock.Instance,
            Scheduler = _options.Scheduler,
            SynchronizationContext = _options.SynchronizationContext ?? SynchronizationContext.Current,
            Console = _options.Console ?? DiscardConsole.Instance,
            Media = media,
            Layout = _layout,
            Navigation = _options.Navigation ?? IgnoreNavigation.Instance,
        };
        var context = new ScriptingContext(host, _options.Url, _document);
        _context = context;
        if (_page is not null)
        {
            // The layout provider is made on first use; make it now so trusted input from the host's page reaches script listeners from the start.
            _ = context.DocumentObject!.DocumentElement!.GetBoundingClientRect();
        }
        if (_page is { } existing && _options.Changed is { } changed)
        {
            context.Loop.AddCommitParticipant(new ChangeNotifier(existing, changed));
        }
        return context;
    }

    /// <summary>Registers an import map (Import Maps) so bare specifiers such as <c>lit</c> resolve in module scripts, as a <c>&lt;script type="importmap"&gt;</c> before the first module would.</summary>
    /// <param name="json">The import map text.</param>
    /// <returns>The warnings the parse produced (entries that were dropped), empty when the map was clean.</returns>
    public IReadOnlyList<string> RegisterImportMap(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Script.Modules.RegisterImportMap(json, _options.Url);
    }

    /// <summary>Runs a classic script (HTML "run a classic script"). A script that throws is reported to the console and the window's <c>error</c> event, not thrown.</summary>
    /// <param name="source">The script text.</param>
    /// <param name="name">A name for stack traces.</param>
    /// <returns>True when the script completed normally.</returns>
    public bool RunScript(string source, string name = "script.js") => Script.RunClassicScript(source, name);

    /// <summary>Fetches, links and evaluates a module script and what it imports (HTML "fetch a module script graph"); bare specifiers use the registered import map.</summary>
    /// <param name="url">The module's absolute URL.</param>
    /// <returns>The module's namespace object, when it has finished evaluating.</returns>
    public Task<JsValue> ImportModuleAsync(Uri url) => Script.ImportModuleAsync(url);

    /// <summary>
    /// Runs one "update the rendering" (HTML §8.1.7.3) as a task of the event loop: resize and scroll steps, media queries, animation frame
    /// callbacks, style and layout with the Resize Observer steps, and the Intersection Observer steps. Call it once per frame the host presents; it does nothing until script has been used (<see cref="HasScript"/>).
    /// </summary>
    /// <param name="timestampMilliseconds">The frame's time on the host clock's monotonic scale; default: the clock's reading now.</param>
    public void RenderingOpportunity(double? timestampMilliseconds = null)
    {
        // Nothing can have registered a frame callback or an observer before script exists: do not create the engine for a frame.
        if (_context is null)
        {
            return;
        }

        ScriptingContext context = _context;
        context.Loop.RenderingOpportunity(timestampMilliseconds ?? _clock.MonotonicMilliseconds);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_context is { } context)
        {
            // Timers, channels, workers and media end with the document. The engine then forgets its wrappers: an object of the host's that
            // lives on, the document among them, would otherwise keep the whole engine.
            context.Discard();
            if (context.Agent.LiveDocuments == 0)
            {
                context.Engine.ReleaseWrappers();
            }
        }
    }

    private sealed class ChangeNotifier(InteractivePage page, Action changed) : ICommitParticipant
    {
        public void Commit()
        {
            if (page.HasPendingChanges)
            {
                changed();
            }
        }
    }
}
