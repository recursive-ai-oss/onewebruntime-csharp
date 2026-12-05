using System;
using System.Collections.Generic;
using System.Linq;
using OneApp;
using OneRender.Interaction;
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
    /// run; <see cref="OneAppWebRuntime.PaintCanvases"/> puts the bitmaps into a captured frame.
    /// </summary>
    public ICanvasHost? Canvas { get; init; }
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
    private readonly Dictionary<HTMLCanvasElement, ICanvasSurface> _canvases = [];
    private bool _disposed;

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
    public bool HasScript => _web?.HasScript == true;

    /// <summary>The window this runtime serves; null until <see cref="Bind"/> (or <see cref="AppHostExtensions.UseWebRuntime(AppHost, OneAppWebRuntime)"/>).</summary>
    public AppWindow? Window => _window;

    /// <summary>The OneUI components offered to script as custom elements.</summary>
    public Ui.ComponentRegistry Components => _components;

    /// <summary>
    /// The web platform over the window's document, created on first use. <c>Document</c>, <c>Window</c>, <c>RunScript</c> and
    /// <c>ImportModuleAsync</c> are on it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing has told the runtime about the window's document yet: it was not given <see cref="Setup"/>.</exception>
    /// <exception cref="ObjectDisposedException">The runtime was disposed.</exception>
    public WebPage Web => _web ?? CreateWeb();

    /// <summary>The resolver every request of the document goes through.</summary>
    public IResourceResolver Resolver => _resolver ?? CreateResolver();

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
    /// recorded; the web platform is attached on first use.
    /// </summary>
    /// <param name="page">The window's page, made over its mutable document.</param>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is null.</exception>
    public void Setup(InteractivePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        _page = page;
        if (_web is { HasPage: false } web)
        {
            web.AttachPage(page);
        }
    }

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
        // HTML §8.1.7.3 "update the rendering": once per frame the window draws, before it paints. Does nothing until script exists.
        window.BeforeFrame += OnBeforeFrame;
    }

    private void OnBeforeFrame() => _web?.RenderingOpportunity();

    private IResourceResolver CreateResolver() =>
        _resolver = _options.Assets is { } assembly ? new AssemblyResolver(assembly, _options.Url, _options.Resolver) : _options.Resolver ?? DenyAllResolver.Instance;

    private WebPage CreateWeb(MutableDocument? known = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        MutableDocument document = known ?? _page?.MutableDocument ?? throw new InvalidOperationException("The window has no document yet: pass OneAppWebRuntime.Setup as AppOptions.Setup, or use the runtime after a template has used a custom element.");
        var options = new WebPageOptions
        {
            Url = _options.Url,
            Resolver = Resolver,
            Clock = _options.Clock,
            Scheduler = _options.Scheduler,
            Console = _options.Console,
            Canvas = CreateCanvasHost(),
            // Script changed the document outside input handling: re-sync the page and draw.
            Changed = () => _window?.Invalidate(),
        };
        // OneApp mounts the window's root component while it makes the window, before the page exists, and a template that uses a
        // script element asks for its proxy right then: the web platform starts on the document and gets the page when OneApp makes it.
        WebPage web = _page is { } page ? WebPage.Attach(page, options) : WebPage.Attach(document, options);
        _web = web;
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
            // Workaround: OneApp. The window's own image source does not answer IImageSource.TryGetCanvas, so the page paints no canvas content;
            // the latest bitmap of each canvas is kept for PaintCanvases. Delete both when it does (then CanvasBitmaps serves the window).
            oneImage.CanvasChanged += (canvas, surface) => _canvases[canvas] = surface;
        }

        return _canvasHost = host;
    }

    /// <summary>
    /// Draws the latest bitmap of every connected canvas into its content box in a frame captured from the window, until the renderer paints canvas
    /// content itself. Ignores the stacking order, clips and transforms of a canvas's ancestors. Event-loop thread only.
    /// </summary>
    /// <param name="frame">A frame of the window (<c>CaptureRasterized</c>).</param>
    /// <param name="scale">The device pixel ratio the frame was captured at. Default 1.</param>
    /// <returns>A new frame; <paramref name="frame"/> itself when no canvas has been drawn.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is null.</exception>
    public CapturedFrame PaintCanvases(CapturedFrame frame, double scale = 1) // Workaround: OneApp (see the canvas host above)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_canvases.Count == 0)
        {
            return frame;
        }

        byte[] pixels = frame.Rgba.ToArray();
        int width = frame.Width, height = frame.Height;
        foreach ((HTMLCanvasElement canvas, ICanvasSurface surface) in _canvases)
        {
            if (!canvas.IsConnected || surface.Width == 0 || surface.Height == 0)
            {
                continue;
            }

            var r = canvas.GetBoundingClientRect();
            double left = (r.Left + canvas.ClientLeft) * scale, top = (r.Top + canvas.ClientTop) * scale;
            double boxWidth = canvas.ClientWidth * scale, boxHeight = canvas.ClientHeight * scale;
            if (!(boxWidth > 0) || !(boxHeight > 0))
            {
                continue;
            }

            int x0 = Math.Max(0, (int)Math.Round(left)), y0 = Math.Max(0, (int)Math.Round(top));
            int x1 = Math.Min(width, (int)Math.Round(left + boxWidth)), y1 = Math.Min(height, (int)Math.Round(top + boxHeight));
            // The bitmap is read once; its size is the canvas's own, bounded by the host that made it.
            byte[] src = new byte[checked(surface.Width * surface.Height * 4)];
            surface.GetPixels(0, 0, surface.Width, surface.Height, src);
            for (int y = y0; y < y1; y++)
            {
                int sy = Math.Clamp((int)((y + 0.5 - top) / boxHeight * surface.Height), 0, surface.Height - 1);
                for (int x = x0; x < x1; x++)
                {
                    int sx = Math.Clamp((int)((x + 0.5 - left) / boxWidth * surface.Width), 0, surface.Width - 1);
                    int s = ((sy * surface.Width) + sx) * 4, d = ((y * width) + x) * 4;
                    int a = src[s + 3];
                    if (a == 0)
                    {
                        continue;
                    }

                    for (int k = 0; k < 3; k++)
                    {
                        pixels[d + k] = (byte)(((src[s + k] * a) + (pixels[d + k] * (255 - a)) + 127) / 255);
                    }

                    pixels[d + 3] = (byte)(a + ((pixels[d + 3] * (255 - a)) + 127) / 255);
                }
            }
        }

        return new CapturedFrame(width, height, pixels, frame.Source + "+canvas");
    }

    /// <summary>
    /// Defines every component of <see cref="Components"/> that is not yet defined as a custom element of the document (HTML §4.13.4), so script
    /// that calls <c>document.createElement('x-card')</c> or parses <c>&lt;x-card&gt;</c> gets the live component. Creates the script environment
    /// when it does not exist. Components added to the registry after this call need another call.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window has no page yet.</exception>
    public void DefineComponents()
    {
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
        if (HasScript)
        {
            DefineComponents();
        }
    }

    private WebPage WebOf(MutableNode element) => _web ?? CreateWeb(element.Document);

    // ---- IElementInterop ----

    /// <inheritdoc />
    void IElementInterop.Attach(IElementEvents events) => _events = events;

    /// <inheritdoc />
    object IElementInterop.GetProxy(MutableNode element, string tag)
    {
        // The proxy is the document's element itself: the typed class when one is registered for the tag, else the plain HTMLElement.
        // One object per node, the one script sees, so identity holds both ways.
        return WebOf(element).Script.Wrap(element) ?? throw new InvalidOperationException("The element is not part of the window's document.");
    }

    /// <inheritdoc />
    void IElementInterop.SetProperty(MutableNode element, string name, object? value)
    {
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
        if (_window is { } window)
        {
            window.BeforeFrame -= OnBeforeFrame;
        }

        foreach (IDisposable subscription in _listening.Values)
        {
            subscription.Dispose();
        }

        _listening.Clear();
        _web?.Dispose();
        _web = null;
    }
}

/// <summary>One-line setup of the web platform on a OneApp host.</summary>
public static class AppHostExtensions
{
    /// <summary>
    /// Returns a copy of the options that gives the runtime to the window as its element hook and its setup callback; a <c>Setup</c> the options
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
