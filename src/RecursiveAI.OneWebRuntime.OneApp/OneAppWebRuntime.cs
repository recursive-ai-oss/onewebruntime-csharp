using System;
using System.Collections.Generic;
using System.Linq;
using OneApp;
using OneRender.Image;
using OneRender.Interaction;
using IImageSource = OneRender.Painting.IImageSource;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.Proxies;
using Ui = OneUI.Components;

namespace RecursiveAI.OneWebRuntime.OneApp;

/// <summary>What a OneApp window needs to run script: the document's address, where its files come from and the host seams.</summary>
public sealed class OneAppWebRuntimeOptions
{
    /// <summary>The address and origin the window's document claims. Default <c>https://app.local/</c>.</summary>
    public Uri Url { get; init; } = new("https://app.local/");

    /// <summary>
    /// Serves the document's scripts, modules, assets and <c>fetch</c> requests. Default: <see cref="Assets"/> when set, else a resolver that
    /// denies everything (the window has no network until the host says so).
    /// </summary>
    public IResourceResolver? Resolver { get; init; }

    /// <summary>
    /// The assembly built with <c>JsPackage</c> items and embedded files: its files under <c>app/</c> and its npm packages are served from it,
    /// and the import map the build wrote is registered before the first script. Requests it does not serve go to <see cref="Resolver"/>.
    /// </summary>
    public System.Reflection.Assembly? Assets { get; init; }

    /// <summary>Where <c>console</c> output goes. Default: discarded.</summary>
    public IConsoleSink? Console { get; init; }

    /// <summary>The clock timers and animation frames read. Default: the system clock.</summary>
    public IClock? Clock { get; init; }

    /// <summary>The scheduler timers use. Default: the system scheduler on the window's thread.</summary>
    public IScheduler? Scheduler { get; init; }

    /// <summary>The OneUI components offered to script as custom elements. Default: <see cref="Ui.ComponentRegistry.Default"/>.</summary>
    public Ui.ComponentRegistry? Components { get; init; }

    /// <summary>
    /// Draws canvas bitmaps for <c>getContext('2d')</c> and <c>OffscreenCanvas</c>. Default: a <see cref="OneImageCanvasHost"/>, so canvas scripts (charts)
    /// run; the window draws their bitmaps through <see cref="OneAppWebRuntime.ImageSource"/>.
    /// </summary>
    public ICanvasHost? Canvas { get; init; }

    /// <summary>
    /// What a navigation that leaves the window's document means (HTML §7.4.2): <c>location.assign</c> to another document, <c>reload()</c>,
    /// <c>history.back()</c> past the document's own entries. OneApp owns the window's document, so the engine cannot swap it for another one;
    /// the host acts instead. Default: ignored.
    /// </summary>
    public INavigationHost? Navigation { get; init; }

    /// <summary>
    /// A veto and take-over for those navigations, asked before <see cref="Navigation"/>: answer <see cref="NavigationDecision.Handled"/> after opening
    /// the address in the system browser, say. Default: none, so every request reaches <see cref="Navigation"/>. OneApp has no shell seam to open an
    /// external address, so no default does it.
    /// </summary>
    public INavigationPolicy? NavigationPolicy { get; init; }
}

/// <summary>
/// The web platform inside one OneApp window. It is the window's <see cref="IElementInterop"/> (OneUI markup uses JavaScript custom elements
/// through typed proxies), attaches a <see cref="WebPage"/> to the window's document, runs the HTML event loop on the window's thread, runs the
/// rendering steps before each frame and asks the window to draw what script changed. Components of a <see cref="Ui.ComponentRegistry"/> are
/// defined as custom elements for script.
/// </summary>
/// <remarks>
/// <para>One instance serves one window; a second window gets its own instance and its own realm. Nothing of the engine is created until
/// something needs it: <see cref="Web"/> is first used, a template uses a custom element, or <see cref="DefineComponents"/> runs. A window
/// that never does pays for nothing.</para>
/// <para>Threading: every member is for the window's UI thread, which is also the event-loop thread.</para>
/// </remarks>
public sealed class OneAppWebRuntime : IElementInterop, IDisposable
{
    private readonly OneAppWebRuntimeOptions _options;
    private readonly Ui.ComponentRegistry _components;
    private readonly Dictionary<string, OneUiDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<(MutableNode, string), IDisposable> _listening = [];
    private InteractivePage? _page;
    private AppWindow? _window;
    private WebPage? _web;
    private IElementEvents? _events;
    private IResourceResolver? _resolver;
    private ICanvasHost? _canvasHost;
    private CanvasBitmaps? _bitmaps;
    private bool _disposed;
    private bool _ranDocumentScripts;
    private bool _holdDocumentScripts;

    /// <summary>Creates the runtime for one window. Nothing is attached yet.</summary>
    /// <param name="options">The document's address and the host seams.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    public OneAppWebRuntime(OneAppWebRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _components = options.Components ?? Ui.ComponentRegistry.Default;
    }

    /// <summary>Whether the script environment exists yet.</summary>
    public bool HasScript => OneAppFeatures.Script && _web?.HasScript == true;

    /// <summary>The window this runtime serves; null until <see cref="Bind"/> (or <see cref="AppHostExtensions.UseWebRuntime(AppHost, OneAppWebRuntime)"/>).</summary>
    public AppWindow? Window => _window;

    /// <summary>The OneUI components offered to script as custom elements.</summary>
    public Ui.ComponentRegistry Components => _components;

    /// <summary>
    /// The web platform over the window's document, created on first use. <c>Document</c>, <c>Window</c>, <c>RunScript</c> and
    /// <c>ImportModuleAsync</c> are on it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window has no document yet: it was not given <see cref="Setup"/>, or it was opened with
    /// <c>AppHost.OpenWindow</c> and the host has not stepped since. (A window made from HTML text by <c>CreateHost</c> has its document on return.)</exception>
    /// <exception cref="ObjectDisposedException">The runtime was disposed.</exception>
    public WebPage Web => _web ?? CreateWeb();

    /// <summary>The resolver every request of the document goes through.</summary>
    public IResourceResolver Resolver => _resolver ?? CreateResolver();

    /// <summary>
    /// The address the window's pages are deemed to have: <see cref="OneAppWebRuntimeOptions.Url"/>. A relative <c>href</c> of a linked style sheet
    /// resolves against it. <c>UseWebRuntime</c> gives it to the window as <c>BaseUrl</c> unless the options already name one.
    /// </summary>
    public string BaseUrl => _options.Url.AbsoluteUri;

    /// <summary>
    /// Reads a linked or imported style sheet (HTML section 4.2.4) for an absolute address through <see cref="Resolver"/>: UTF-8 bytes, or null when the
    /// request fails or answers with an error status. Called by the renderer on the UI thread while it builds the page, so the resolver has to answer
    /// without needing that thread (an embedded or in-memory resolver does). <c>UseWebRuntime</c> gives it to the window as <c>StylesheetBytes</c>.
    /// </summary>
    /// <param name="address">The absolute address.</param>
    /// <returns>The sheet's bytes, or null.</returns>
    public byte[]? StylesheetBytes(string address) => Load(address, ResourceKind.Style);

    /// <summary>
    /// The images and <c>canvas</c> bitmaps the window's own images do not have: pictures the document names, read through <see cref="Resolver"/>, and the
    /// bitmap of every <c>canvas</c> script draws into (HTML section 4.12.5). It also resolves their pixels. <c>UseWebRuntime</c> gives it to the window as
    /// <c>ImageSource</c>; the window repaints a canvas when script draws into it.
    /// </summary>
    public IImageSource ImageSource => Bitmaps;

    private CanvasBitmaps Bitmaps => _bitmaps ??= new CanvasBitmaps(new ImageStore(address => Load(address, ResourceKind.Image), BaseUrl));

    private byte[]? Load(string address, ResourceKind kind)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        // Where there is a script environment there are policies, and they hold the renderer's reads too.
        if (OneAppFeatures.Script && _web is { } web)
        {
            return (Hosting.ScriptingContext.Current ?? web.Script).ReadForRenderer(uri, kind, Resolver);
        }

        if (uri.Scheme == "data")
        {
            return Fetch.DataUrl.Read(uri);
        }

        try
        {
            var request = new ResourceRequest(uri, kind) { Referrer = Fetch.Referrers.Determine(_options.Url, uri, null) };
            using ResourceResponse response = Resolver.FetchAsync(request, System.Threading.CancellationToken.None).AsTask().GetAwaiter().GetResult();
            if (response.Status >= 400)
            {
                return null;
            }

            using var body = new System.IO.MemoryStream();
            response.Body.CopyTo(body);
            return body.ToArray();
        }
        catch (ResourceResolverException)
        {
            return null;
        }
    }

    /// <summary>Called when a diagnostic is worth surfacing: a component change that could not be applied. Default: the document's console.</summary>
    public Action<string>? DiagnosticSink { get; set; }

    internal void Diagnostics(string message)
    {
        if (DiagnosticSink is { } sink)
        {
            sink(message);
        }
        else if (_options.Console is { } console)
        {
            console.Write(new ConsoleMessage(ConsoleLevel.Warn, message, []));
        }
    }

    /// <summary>
    /// Receives the window's page when OneApp makes it: pass it as <c>AppOptions.Setup</c> (or <c>AppWindowOptions.Setup</c>). The page is only
    /// recorded and the web platform is attached on first use, except that a window made from HTML whose markup has a <c>script</c> element
    /// starts it here, so that the scripts run.
    /// </summary>
    /// <param name="page">The window's page, made over its mutable document.</param>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is null.</exception>
    public void Setup(InteractivePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        _page = page;
        Bitmaps.Attach(page);
        if (!OneAppFeatures.Script)
        {
            return;
        }

        if (_web is { HasPage: false } web)
        {
            web.AttachPage(page);
        }

        if (!_holdDocumentScripts)
        {
            StartDocumentScripts();
        }
    }

    // Makes the window's first frame, and with it the document, then starts the markup's scripts: after the step, so that they run at a
    // later one and what the caller does next comes before them.
    internal void FirstStep(AppHost host)
    {
        _holdDocumentScripts = true;
        try
        {
            host.Step(0);
        }
        finally
        {
            _holdDocumentScripts = false;
        }

        StartDocumentScripts();
    }

    private void StartDocumentScripts()
    {
        // A component window has had Attach called by now; only a window made from HTML text has markup whose scripts have to run.
        if (_events is null && !_ranDocumentScripts && _page?.MutableDocument is { } document && HasScriptElements(document))
        {
            _ranDocumentScripts = true;
            // The document is already parsed: its scripts are prepared as parser-inserted ones, in tree order, from a task on the window's
            // thread, then "the end" (HTML §13.2.7) runs: deferred and module scripts, DOMContentLoaded and load.
            Web.Script.Parser!.AttachParsed();
        }
    }

    private static bool HasScriptElements(MutableDocument document)
    {
        for (MutableNode n = document.Root; !n.IsNull; n = Following(n))
        {
            if (n.Kind == RecursiveAI.OneHtml.NodeKind.Element && n.LocalName == "script")
            {
                return true;
            }
        }

        return false;

        static MutableNode Following(MutableNode n)
        {
            if (!n.FirstChild.IsNull)
            {
                return n.FirstChild;
            }

            for (; !n.IsNull; n = n.Parent)
            {
                if (!n.NextSibling.IsNull)
                {
                    return n.NextSibling;
                }
            }

            return default;
        }
    }

    /// <summary>Whether the runtime has not been told of the window's document: a window made from HTML text before its first step.</summary>
    internal bool NeedsFirstStep => OneAppFeatures.Script && _events is null && _page is null;

    /// <summary>
    /// Joins the runtime to its window: the rendering steps run before each frame the window draws, and what script changes is drawn.
    /// <see cref="AppHostExtensions.UseWebRuntime(AppHost, OneAppWebRuntime)"/> calls this.
    /// </summary>
    /// <param name="window">The window this runtime serves.</param>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The runtime already serves a window.</exception>
    public void Bind(AppWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_window is not null)
        {
            throw new InvalidOperationException("This runtime already serves a window; give each window its own OneAppWebRuntime.");
        }

        _window = window;
        if (!OneAppFeatures.Script)
        {
            // No script environment can exist, so there is no rendering step to run and no canvas to draw.
            return;
        }

        // HTML §8.1.7.3 "update the rendering": once per frame the window draws, before it paints. Does nothing until script exists.
        window.BeforeFrame += OnBeforeFrame;
        // A canvas script drew into keeps its place in the page: the window draws the new pixels without laying the page out again.
        Bitmaps.Invalidated += window.InvalidateImage;
        // OneApp takes a canvas's size from what the source reports, so a resized canvas needs the page laid out again.
        Bitmaps.SizeChanged += window.Invalidate;
    }

    private void OnBeforeFrame()
    {
        if (OneAppFeatures.Script)
        {
            _web?.RenderingOpportunity();
        }
    }

    private IResourceResolver CreateResolver() =>
        _resolver = _options.Assets is { } assembly ? new AssemblyResolver(assembly, _options.Url, _options.Resolver) : _options.Resolver ?? DenyAllResolver.Instance;

    private WebPage CreateWeb(MutableDocument? known = null)
    {
        if (!OneAppFeatures.Script)
        {
            throw OneAppFeatures.ScriptOff();
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        MutableDocument document = known ?? _page?.MutableDocument ?? throw new InvalidOperationException("The window has no document yet. A window opened with AppHost.OpenWindow gets it at the next host.Step; options made without UseWebRuntime need OneAppWebRuntime.Setup as their Setup.");
        var options = new WebPageOptions
        {
            Url = _options.Url,
            Resolver = Resolver,
            Clock = _options.Clock,
            Scheduler = _options.Scheduler,
            Console = _options.Console,
            Canvas = CreateCanvasHost(),
            Navigation = new PolicyNavigation(_options.NavigationPolicy, _options.Navigation),
            // Script changed the document outside input handling: re-sync the page and draw.
            Changed = () => _window?.Invalidate(),
        };
        // OneApp mounts the window's root component while it makes the window, before the page exists, and a template that uses a
        // script element asks for its proxy right then: the web platform starts on the document and gets the page when OneApp makes it.
        WebPage web = _page is { } page ? WebPage.Attach(page, options) : WebPage.Attach(document, options);
        _web = web;
        KeepNodesOfComponents();
        if (_resolver is AssemblyResolver { ImportMapJson: { } importMap })
        {
            web.RegisterImportMap(importMap);
        }

        DefineComponents();
        return web;
    }

    private ICanvasHost CreateCanvasHost()
    {
        if (_canvasHost is { } made)
        {
            return made;
        }

        ICanvasHost host = _options.Canvas ?? new OneImageCanvasHost();
        if (host is OneImageCanvasHost oneImage)
        {
            oneImage.CanvasChanged += Bitmaps.Changed;
            oneImage.CanvasCleared += Bitmaps.Cleared;
        }

        return _canvasHost = host;
    }

    /// <summary>
    /// Defines every component of <see cref="Components"/> that is not yet defined as a custom element of the document (HTML §4.13.4), so script
    /// that calls <c>document.createElement('x-card')</c> or parses <c>&lt;x-card&gt;</c> gets the live component. Creates the script environment
    /// when it does not exist. Components added to the registry after this call need another call.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window has no page yet.</exception>
    public void DefineComponents()
    {
        if (!OneAppFeatures.Script)
        {
            throw OneAppFeatures.ScriptOff();
        }

        WebPage web = Web;
        RecursiveAI.OneWebRuntime.Html.CustomElementRegistry registry = web.Window.CustomElements;
        foreach (string tag in _components.Tags)
        {
            if (registry.Get(tag) is not null)
            {
                continue;
            }

            OneUiDefinition definition = _definitions.TryGetValue(tag, out OneUiDefinition? known) ? known : DefaultDefinition(tag);
            registry.Define(tag, () => new OneUiElement(this, definition), new CustomElementOptions { ObservedAttributes = [.. definition.Params.Keys] });
        }
    }

    private OneUiDefinition DefaultDefinition(string tag) =>
        new() { Tag = tag, Create = () => _components.Create(tag), Params = new Dictionary<string, Action<Ui.Component, string?>>() };

    /// <summary>
    /// Offers a OneUI component to script as a custom element, with attributes mapped to parameters: it is added to <see cref="Components"/> and, when
    /// the script environment exists, defined at once.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="tag">A valid custom element name (HTML §4.13.2).</param>
    /// <param name="create">Makes a fresh component for each element that connects.</param>
    /// <param name="configure">Maps attributes to parameters and chooses shadow or light DOM; null for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tag"/> or <paramref name="create"/> is null.</exception>
    /// <exception cref="ArgumentException">The tag is not a valid custom element name or is already defined.</exception>
    public void Define<T>(string tag, Func<T> create, Action<OneUiElementOptions<T>>? configure = null)
        where T : Ui.Component
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(create);
        var options = new OneUiElementOptions<T>();
        configure?.Invoke(options);
        _components.Define(tag, () => create());
        _definitions[tag] = new OneUiDefinition { Tag = tag, Create = () => create(), ShadowDom = options.ShadowDom, Params = options.Params };
        if (OneAppFeatures.Script && HasScript)
        {
            DefineComponents();
        }
    }

    private WebPage WebOf(MutableNode element) => _web ?? CreateWeb(element.Document);

    // ---- IElementInterop ----

    /// <inheritdoc />
    void IElementInterop.Attach(IElementEvents events)
    {
        _events = events;
        if (OneAppFeatures.Script)
        {
            KeepNodesOfComponents();
        }
    }

    // OneUI keeps the elements it rendered by handle, also ones a script has since taken out of the document.
    private void KeepNodesOfComponents()
    {
        if (_events is not null && _web?.Script.Dom is { } dom)
        {
            dom.HostKeepsNodes = true;
        }
    }

    /// <inheritdoc />
    object IElementInterop.GetProxy(MutableNode element, string tag)
    {
        if (!OneAppFeatures.Script)
        {
            throw OneAppFeatures.ScriptOff();
        }

        // The proxy is the document's element itself: the typed class when one is registered for the tag, else the plain HTMLElement.
        // One object per node, the one script sees, so identity holds both ways.
        return WebOf(element).Script.Wrap(element) ?? throw new InvalidOperationException("The element is not part of the window's document.");
    }

    /// <inheritdoc />
    void IElementInterop.SetProperty(MutableNode element, string name, object? value)
    {
        if (!OneAppFeatures.Script)
        {
            throw OneAppFeatures.ScriptOff();
        }

        Node node = WebOf(element).Script.Wrap(element) ?? throw new InvalidOperationException("The element is not part of the window's document.");
        // A string for a proxy property goes through the proxy's own text conversion first: an enum member name ("Dark") becomes the script value
        // the declaration maps it to ("dark"), a number or boolean typed as text parses. Other values keep the type the component gave
        // (null, bool, double) and set the script property directly.
        if (value is string text && node is IJsTextProperties properties && properties.TrySetPropertyFromText(name, text))
        {
            return;
        }

        JsBridge.Set(node, name, value);
    }

    /// <inheritdoc />
    void IElementInterop.AddListener(MutableNode element, string type)
    {
        if (!OneAppFeatures.Script)
        {
            return;
        }

        // The window already delivers the events it knows (pointer, key, input, focus) to components itself; script-defined events
        // reach component handlers through the element's own listener, which raises them the way a page event is raised.
        if (Ui.DomEvents.PayloadOf(type) is not null || _events is null || _listening.ContainsKey((element, type)))
        {
            return;
        }

        if (WebOf(element).Script.Wrap(element) is not RecursiveAI.OneWebRuntime.Dom.EventTarget target)
        {
            return;
        }

        IElementEvents events = _events;
        _listening[(element, type)] = target.On(type, e =>
        {
            int id = events.TargetOf(element);
            if (id != 0)
            {
                var ui = new Ui.DomEvent(e.Type) { Target = id };
                events.Raise(ui, bubbles: false);
                if (ui.PropagationStopped)
                {
                    e.StopPropagation();
                }

                if (ui.DefaultPrevented)
                {
                    e.PreventDefault();
                }
            }
        });
    }

    /// <inheritdoc />
    void IElementInterop.RemoveListener(MutableNode element, string type)
    {
        if (_listening.Remove((element, type), out IDisposable? subscription))
        {
            subscription.Dispose();
        }
    }

    /// <summary>Stops the runtime's work for the window: the rendering steps and the event loop's attachment.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OneAppFeatures.Script && _window is { } window)
        {
            window.BeforeFrame -= OnBeforeFrame;
            if (_bitmaps is { } bitmaps)
            {
                bitmaps.Invalidated -= window.InvalidateImage;
                bitmaps.SizeChanged -= window.Invalidate;
            }
        }

        foreach (IDisposable subscription in _listening.Values)
        {
            subscription.Dispose();
        }

        _listening.Clear();
        if (OneAppFeatures.Script)
        {
            _web?.Dispose();
            _web = null;
        }
    }
}

/// <summary>One-line setup of the web platform on a OneApp host.</summary>
public static class AppHostExtensions
{
    /// <summary>
    /// Returns a copy of the options that gives the runtime to the window as its element hook and its setup callback, and (where the options name none) its <c>BaseUrl</c>, <c>StylesheetBytes</c> and <c>ImageSource</c>; a <c>Setup</c> the options
    /// already had still runs, first. The runtime still has to be joined to the window once it exists: use <see cref="CreateHost"/>, or
    /// call <see cref="UseWebRuntime(AppHost, OneAppWebRuntime)"/> on the host.
    /// </summary>
    /// <param name="options">The window's options; not changed.</param>
    /// <param name="runtime">The runtime for this window only.</param>
    /// <returns>New options with <c>ElementInterop</c> and <c>Setup</c> set.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The options already have a different <c>ElementInterop</c>.</exception>
    public static AppOptions UseWebRuntime(this AppOptions options, OneAppWebRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(runtime);
        if (options.ElementInterop is { } other && !ReferenceEquals(other, runtime))
        {
            throw new InvalidOperationException("The options already have an ElementInterop; a window has one element hook.");
        }

        Action<InteractivePage>? existing = options.Setup;
        return new AppOptions(options)
        {
            ElementInterop = runtime,
            Setup = existing is null ? runtime.Setup : page =>
            {
                existing(page);
                runtime.Setup(page);
            },
            BaseUrl = options.BaseUrl ?? runtime.BaseUrl,
            StylesheetBytes = options.StylesheetBytes ?? runtime.StylesheetBytes,
            ImageSource = options.ImageSource ?? runtime.ImageSource,
        };
    }

    /// <summary>The one-line setup: <c>AppHost host = new AppOptions(root) { … }.CreateHost(web);</c> creates the host with the runtime wired in and joined to its main window.</summary>
    /// <param name="options">The window's options.</param>
    /// <param name="runtime">The runtime for the main window.</param>
    /// <returns>The host.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static AppHost CreateHost(this AppOptions options, OneAppWebRuntime runtime) => AppHost.Create(options.UseWebRuntime(runtime)).UseWebRuntime(runtime);

    /// <summary>Returns a copy of the window options with the runtime as element hook and setup callback (see <see cref="UseWebRuntime(AppOptions, OneAppWebRuntime)"/>); join it with <see cref="UseWebRuntime(AppWindow, OneAppWebRuntime)"/> once the window is open.</summary>
    /// <param name="options">The window's options; not changed.</param>
    /// <param name="runtime">The runtime for this window only.</param>
    /// <returns>New options.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The options already have a different <c>ElementInterop</c>.</exception>
    public static AppWindowOptions UseWebRuntime(this AppWindowOptions options, OneAppWebRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(runtime);
        if (options.ElementInterop is { } other && !ReferenceEquals(other, runtime))
        {
            throw new InvalidOperationException("The options already have an ElementInterop; a window has one element hook.");
        }

        Action<InteractivePage>? existing = options.Setup;
        return new AppWindowOptions(options)
        {
            ElementInterop = runtime,
            Setup = existing is null ? runtime.Setup : page =>
            {
                existing(page);
                runtime.Setup(page);
            },
            BaseUrl = options.BaseUrl ?? runtime.BaseUrl,
            StylesheetBytes = options.StylesheetBytes ?? runtime.StylesheetBytes,
            ImageSource = options.ImageSource ?? runtime.ImageSource,
        };
    }

    /// <summary>
    /// Joins a runtime to the host's main window: <c>AppHost.Create(options.UseWebRuntime(web)).UseWebRuntime(web)</c> (what <see cref="CreateHost"/> does).
    /// </summary>
    /// <param name="host">A host whose main window shows a component tree.</param>
    /// <param name="runtime">The runtime that was given to the window's options with <c>UseWebRuntime</c>.</param>
    /// <returns><paramref name="host"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static AppHost UseWebRuntime(this AppHost host, OneAppWebRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(runtime);
        runtime.Bind(host.MainWindow);
        if (runtime.NeedsFirstStep)
        {
            // A window made from HTML text gets its document with its first frame. It is made here, so that Web works as soon as the host exists.
            runtime.FirstStep(host);
        }

        return host;
    }

    /// <summary>Joins a runtime to a window opened with <c>AppHost.OpenWindow</c>, whose options went through <c>UseWebRuntime</c> with the same runtime.</summary>
    /// <param name="window">The window.</param>
    /// <param name="runtime">The runtime for this window only.</param>
    /// <returns><paramref name="window"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static AppWindow UseWebRuntime(this AppWindow window, OneAppWebRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(runtime);
        runtime.Bind(window);
        return window;
    }
}

/// <summary>Asks the host's <see cref="INavigationPolicy"/> before passing a navigation to its <see cref="INavigationHost"/>.</summary>
internal sealed class PolicyNavigation(INavigationPolicy? policy, INavigationHost? inner) : INavigationHost
{
    public void Navigate(NavigationRequest request)
    {
        if (policy?.Decide(request) is NavigationDecision.Cancel or NavigationDecision.Handled)
        {
            return;
        }

        inner?.Navigate(request);
    }

    public void Traverse(int delta) => inner?.Traverse(delta);
}
