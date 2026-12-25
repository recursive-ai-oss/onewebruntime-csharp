using System;
using System.Threading;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>Who applies cookies to the requests of a page.</summary>
public enum CookieHandling
{
    /// <summary>
    /// The engine adds the <c>Cookie</c> header from <see cref="WebHost.Cookies"/> before each request reaches the resolver and stores the response's
    /// <c>Set-Cookie</c> headers. It follows the redirects of subresources itself, so each hop gets and sets its own cookies.
    /// </summary>
    Engine,

    /// <summary>
    /// The resolver does it, for example with <see cref="Cookies.CookieJar.AttachCookies"/> and <see cref="Cookies.CookieJar.StoreCookies"/> on every hop.
    /// The engine only sets <see cref="ResourceRequest.TopLevelUrl"/>.
    /// </summary>
    Resolver,
}

/// <summary>
/// Everything the host decides, in one object: what leaves the process (<see cref="Resolver"/>, <see cref="Storage"/>), what time it
/// is (<see cref="Clock"/>, <see cref="Scheduler"/>), where console output goes and how permissions are asked. Every property has a
/// safe default: nothing reaches the network, storage is in memory, console output is dropped, permissions are denied.
/// </summary>
/// <remarks>Immutable; create one per page or share one across pages. Thread-safe for reading.</remarks>
public sealed class WebHost
{
    /// <summary>The seam for every network request and WebSocket. Default <see cref="DenyAllResolver"/>.</summary>
    public IResourceResolver Resolver
    {
        get => _resolver;
        init => _resolver = value;
    }

    private IResourceResolver _resolver = DenyAllResolver.Instance;

    /// <summary>
    /// The cookie store every page of this host shares (RFC 6265bis): <c>document.cookie</c> reads and writes it, and requests through <see cref="Resolver"/> carry its
    /// cookies and add the ones responses set, subject to credentials mode, <c>SameSite</c> and the third-party policy. Default: a new in-memory <see cref="global::RecursiveAI.OneWebRuntime.Cookies.CookieJar"/>.
    /// A host seeds, reads and clears it from C#, and persists it with <see cref="global::RecursiveAI.OneWebRuntime.Cookies.CookiePersistence"/>.
    /// </summary>
    public global::RecursiveAI.OneWebRuntime.Cookies.CookieJar Cookies { get; init; } = new global::RecursiveAI.OneWebRuntime.Cookies.CookieJar();

    /// <summary>
    /// Who attaches <see cref="Cookies"/> to requests and stores what responses set. Default <see cref="Host.CookieHandling.Engine"/>. A resolver with its own cookie
    /// handling takes <see cref="Host.CookieHandling.Resolver"/>, so nothing is added or stored twice; <c>document.cookie</c> uses <see cref="Cookies"/> either way.
    /// </summary>
    public CookieHandling CookieHandling { get; init; }

    /// <summary>
    /// Where external and module scripts are parsed ahead, off the event loop's thread, and kept for later loads of the same script. Give
    /// the hosts of a browser one cache between them. Null: each script is parsed when it runs. Default: a new cache, which this host's
    /// documents and frames share.
    /// </summary>
    public PreparedScriptCache? PreparedScripts { get; init; } = new();

    /// <summary>
    /// Told of each <c>fetch</c> or <c>XMLHttpRequest</c> of a <c>data:</c> URL, in a document or a worker, on that one's thread. The engine
    /// answers these itself, so <see cref="Resolver"/> never sees them.
    /// </summary>
    public Action<ResourceRequest>? DataUrlFetched { get; init; }

    /// <summary>
    /// For a host whose navigables browse: whether a document of a <see cref="Navigation.Navigable.Create(WebHost)"/> navigable is freed, with all
    /// its script made, once another replaces it. The engine of its origin then starts with a realm that is no document's, so
    /// <see cref="Hosting.ScriptingContext.Engine"/>'s own <c>Evaluate</c> sees no window: run script through
    /// <see cref="Hosting.ScriptingContext.MainWorld"/> or <see cref="Hosting.ScriptingContext.JsRealm"/>. Default false: the first document's
    /// realm lasts as long as the engine.
    /// </summary>
    public bool FreesReplacedDocuments { get; init; }

    /// <summary>
    /// Asked when a top-level navigable is about to replace a document that may be kept for going back and forward to (HTML
    /// "salvageable"). True keeps it, unless after its <c>pagehide</c> it or a frame of it still has or waits for a Web Lock, or has an
    /// unfinished IndexedDB transaction or request. See <see cref="Navigation.Navigable.KeptDocuments"/>. The host bounds how many are kept, with
    /// <see cref="Navigation.Navigable.DiscardKept"/>. Default null: none is kept.
    /// </summary>
    public Func<Hosting.ScriptingContext, bool>? KeepDocument { get; init; }

    // A frame's documents share every seam but layout, which each lays out for itself.
    internal WebHost ForFrame(Func<(double Width, double Height)> size, Func<bool> scrollingDisabled)
    {
        var copy = (WebHost)MemberwiseClone();
        // Media queries in a frame ask about the frame's viewport.
        copy._media = _media.Follow();
        copy._layout = _layout?.ForFrame(copy._media, size);
        if (copy._layout is IFrameLayoutFactory frame)
        {
            frame.FollowScrolling(scrollingDisabled);
        }
        return copy;
    }

    /// <summary>A copy of this host whose resolver is <paramref name="resolver"/>: how a document puts the cookie store in front of the host's resolver for everything it loads.</summary>
    internal WebHost WithResolver(IResourceResolver resolver)
    {
        var copy = (WebHost)MemberwiseClone();
        copy._resolver = resolver;
        return copy;
    }

    // Shared by the copies WithResolver makes.
    internal Fetch.PreflightCache Preflights { get; } = new();

    /// <summary>The seam for every storage location. Default: a new <see cref="InMemoryStorageResolver"/> per host.</summary>
    public IStorageResolver Storage { get; init; } = new InMemoryStorageResolver();

    /// <summary>The time source. Default <see cref="SystemClock"/>.</summary>
    public IClock Clock { get; init; } = SystemClock.Instance;

    /// <summary>The screen, for the Fullscreen API. Without one <c>fullscreenEnabled</c> is false and every request is refused.</summary>
    public IFullscreenHost? Fullscreen { get; init; }

    /// <summary>The timer and frame source. Default: none; a host must supply one (or a <see cref="ManualClock"/>) before a page can use timers.</summary>
    public IScheduler? Scheduler { get; init; }

    /// <summary>
    /// The timer and frame source of worker threads. Default: a <see cref="SystemScheduler"/> over <see cref="Clock"/>, so workers wait in real time
    /// beside a page whose own <see cref="Scheduler"/> is a manual one. A scheduler given here is called from every worker's thread and must be safe for that.
    /// </summary>
    public IScheduler? WorkerScheduler { get; init; }

    /// <summary>Where console output goes. Default <see cref="DiscardConsole"/>.</summary>
    public IConsoleSink Console { get; init; } = DiscardConsole.Instance;

    /// <summary>
    /// The longest one task with its microtask checkpoint may run, in real time, before the page's script is stopped (see <see cref="Hosting.HtmlEventLoop.ScriptTimeout"/>).
    /// Default <see cref="TimeSpan.Zero"/>: no watchdog.
    /// </summary>
    public TimeSpan ScriptTimeout { get; init; }

    /// <summary>
    /// The engine's resource limits for every page and worker realm of this host. Default <see langword="null"/>: the fuel and allocation budgets
    /// are effectively unbounded, because the engine counts them as totals over a realm's whole life and a long-lived page must not be ended
    /// by a lifetime budget; the depth and string-length limits keep the engine's defaults. A host that runs script it does not trust sets its own.
    /// A host that raises <c>MaxNativeDepth</c> gives the thread it runs a page on a stack to match; workers run on 16 MB stacks.
    /// </summary>
    public RecursiveAI.OneEcma.EngineLimits? ScriptLimits { get; init; }

    /// <summary>The system clipboard behind <c>navigator.clipboard</c> and the clipboard events. Default none: the page's clipboard calls reject with <c>NotAllowedError</c>.</summary>
    public IClipboardHost? Clipboard { get; init; }

    /// <summary>
    /// What <c>window.print()</c> does, given the environment of the window that called it. It runs on that page's event-loop thread, between the
    /// <c>beforeprint</c> and <c>afterprint</c> events of the window and its frames, and the script waits for it to return: take the copy to print before returning.
    /// Not called from a sandboxed document without <c>allow-modals</c>. <c>navigator.userActivation</c> tells whether a person's act led to the call.
    /// Default none: <c>print()</c> does nothing.
    /// </summary>
    public Action<Hosting.ScriptingContext>? Print { get; init; }

    /// <summary>How permissions are asked. Default <see cref="DenyPermissions"/>.</summary>
    public IPermissionPrompt Permissions { get; init; } = DenyPermissions.Instance;

    /// <summary>The display and preference values media queries are evaluated against. Default: a new <see cref="MediaEnvironment"/> with the default values; the host changes its <see cref="MediaEnvironment.Features"/> when the window or the user's settings change.</summary>
    public MediaEnvironment Media
    {
        get => _media;
        init => _media = value;
    }

    private MediaEnvironment _media = new();

    /// <summary>The media player behind <c>video</c>, <c>audio</c> and Media Source Extensions. Default: none, so no format can be played.</summary>
    public IMediaPlayback? Playback { get; init; }

    /// <summary>Answers the layout-dependent half of <c>getComputedStyle</c> ahead of the document's layout provider. Default: none, so the layout provider answers, or the computed value when there is none.</summary>
    public IResolvedStyleProvider? ResolvedStyles { get; init; }

    /// <summary>Shows <c>alert</c>, <c>confirm</c> and <c>prompt</c> and returns the answers; null (the default) dismisses them unseen.</summary>
    public IScriptDialogHandler? Dialogs { get; init; }

    /// <summary>Where navigations that leave the document go (HTML §7.4). Default: <see cref="IgnoreNavigation"/>.</summary>
    public INavigationHost Navigation { get; init; } = IgnoreNavigation.Instance;

    /// <summary>
    /// The host's veto over the navigations a <see cref="global::RecursiveAI.OneWebRuntime.Navigation.Navigable"/> performs, and its prompt for a cancelled <c>beforeunload</c>.
    /// Default <see langword="null"/>: every navigation proceeds. A document that no navigable shows never consults it (that path is
    /// <see cref="Navigation"/>).
    /// </summary>
    public INavigationPolicy? NavigationPolicy { get; init; }

    /// <summary>The values <c>navigator</c> reports. Default: <see cref="NavigatorInfo"/> defaults.</summary>
    public NavigatorInfo Navigator { get; init; } = new();

    /// <summary>The screen, the pixel ratio and whether the page's own scripts run.</summary>
    public PageSettings Settings { get; init; } = new();

    /// <summary>What <c>navigator.geolocation</c> answers from. Default: no position.</summary>
    public GeolocationSource Geolocation { get; init; } = new();

    /// <summary>
    /// Makes the layout provider of each document, which answers the layout queries (<c>getBoundingClientRect</c>, <c>offsetWidth</c>, <c>elementFromPoint</c>, scrolling) and
    /// feeds the resize and intersection observers. Default none: documents answer as documents that are not rendered (everything zero).
    /// </summary>
    public ILayoutProviderFactory? Layout
    {
        get => _layout;
        init => _layout = value;
    }

    private ILayoutProviderFactory? _layout;

    /// <summary>
    /// The context the HTML event loop runs on: tasks, microtask checkpoints and rendering steps are posted to it, so C# continuations and
    /// script interleave on one thread. Default: the current context when the host is used, or null for a loop the caller pumps itself.
    /// </summary>
    public SynchronizationContext? SynchronizationContext { get; init; }

    /// <summary>Receives form submissions (HTML §4.10.21.3). The default does nothing: navigation is the host's.</summary>
    public IFormSubmissionHandler FormSubmission { get; init; } = NoFormSubmission.Instance;

    /// <summary>Makes new windows for <c>window.open</c> and link and form targets. Default none: nothing opens.</summary>
    public IWindowHost? Windows { get; init; }

    /// <summary>Image state and decoding for <c>img</c> elements. The default has no image loaded.</summary>
    public IImageSource Images { get; init; } = NoImages.Instance;

    /// <summary>
    /// Decodes the images <c>img</c> elements fetch through <see cref="Resolver"/>. Default none: images are not loaded and <see cref="Images"/> answers.
    /// With a decoder, <c>img</c> elements load, fire <c>load</c> or <c>error</c>, delay the document's load event and report their natural size.
    /// </summary>
    public IImageDecoder? ImageDecoder { get; init; }

    /// <summary>The rasterizer behind <c>canvas</c> and <c>OffscreenCanvas</c>. Default none: <c>getContext("2d")</c> answers null, as in a browser without canvas support.</summary>
    public ICanvasHost? Canvas { get; init; }

    /// <summary>What the page around the document knows: visibility, referrer, rendering-dependent focusability, focus movement and text layout.</summary>
    public IPageHost Page { get; init; } = DefaultPageHost.Instance;

    /// <summary>A host with the safe defaults and a <see cref="ManualClock"/> that serves as clock and scheduler: nothing real, nothing racing. For tests.</summary>
    public static WebHost Deterministic(ManualClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new WebHost { Clock = clock, Scheduler = clock, Console = new RecordingConsole() };
    }
}
