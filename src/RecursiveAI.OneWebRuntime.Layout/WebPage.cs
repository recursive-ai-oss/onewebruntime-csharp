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

/// <summary>What a host gives <see cref="WebPage.Attach"/>.</summary>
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
    /// Called on the event-loop thread after a task's commit when the document has edits the host has not drawn yet (a timer callback or a
    /// promise job changed the DOM): ask the host to draw a frame. Default: none.
    /// </summary>
    public Action? Changed { get; init; }
}

/// <summary>
/// The web platform attached to a document that a host already shows: the host owns the <c>MutableDocument</c>, the OneRender
/// <see cref="InteractivePage"/> over it (size, scale, painting, input) and a UI <see cref="SynchronizationContext"/>; this object gives that
/// document a <see cref="Dom.Document"/>, a <see cref="Html.Window"/>, the HTML event loop on the host's context, scripts and modules,
/// and layout queries answered from the host's page.
/// </summary>
/// <remarks>
/// <para><b>Pay for what you use.</b> <see cref="Attach"/> only records the page: no engine, realm, bindings or DOM objects exist until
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
    private readonly InteractivePage _page;
    private readonly WebPageOptions _options;
    private ScriptingContext? _context;
    private OneRenderLayoutFactory? _layout;
    private IClock _clock = SystemClock.Instance;
    private bool _disposed;

    private WebPage(InteractivePage page, WebPageOptions options)
    {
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
        return new WebPage(page, options);
    }

    /// <summary>The host's page.</summary>
    public InteractivePage Page => _page;

    /// <summary>The host's mutable document, the tree <see cref="Document"/> stands over.</summary>
    public RecursiveAI.OneHtml.Mutation.MutableDocument MutableDocument => _page.MutableDocument!;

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
            ViewportWidth = _page.ViewportWidth,
            ViewportHeight = _page.ViewportHeight,
            DevicePixelRatio = _page.DevicePixelRatio,
            ExistingPage = _page,
            Media = media,
        };
        var host = new WebHost
        {
            Resolver = _options.Resolver,
            Clock = _clock = _options.Clock ?? SystemClock.Instance,
            Scheduler = _options.Scheduler,
            SynchronizationContext = _options.SynchronizationContext ?? SynchronizationContext.Current,
            Console = _options.Console ?? DiscardConsole.Instance,
            Media = media,
            Layout = _layout,
        };
        var context = new ScriptingContext(host, _options.Url, _page.MutableDocument);
        _context = context;
        // The layout provider is made on first use; make it now so trusted input from the host's page reaches script listeners from the start.
        _ = context.DocumentObject!.DocumentElement!.GetBoundingClientRect();
        if (_options.Changed is { } changed)
        {
            context.Loop.AddCommitParticipant(new ChangeNotifier(_page, changed));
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
        _disposed = true;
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
