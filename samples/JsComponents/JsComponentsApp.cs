using System.Reflection;
using OneApp;
using OnePlatform;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Assets;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;

namespace JsComponents;

/// <summary>
/// Serves the page's own files (<c>/app/…</c>, embedded in this assembly) and the npm packages the build embedded (<c>/_npm/…</c>);
/// every other request fails. The window has no network: nothing here reads a file or opens a socket.
/// </summary>
public sealed class AppResources : IResourceResolver
{
    private readonly EmbeddedAssetResolver _inner;

    /// <summary>Creates the resolver over the assembly that holds the files.</summary>
    /// <param name="assembly">The assembly the build embedded the npm archive and the page's files into.</param>
    /// <param name="origin">The origin the app is served from.</param>
    public AppResources(Assembly assembly, Uri origin)
    {
        Assembly = assembly;
        Archive = EmbeddedAssetArchive.FromAssembly(assembly);
        Origin = origin;
        _inner = new EmbeddedAssetResolver(Archive, new OwnFiles(assembly, origin), origin);
    }

    /// <summary>The assembly the files come from.</summary>
    public Assembly Assembly { get; }

    /// <summary>The npm packages the build embedded, with their import map.</summary>
    public EmbeddedAssetArchive Archive { get; }

    /// <summary>The origin the app is served from.</summary>
    public Uri Origin { get; }

    /// <inheritdoc />
    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) => _inner.FetchAsync(request, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        _inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

    /// <summary>Reads an embedded text file of the page, such as <c>app/stage.html</c>.</summary>
    /// <param name="name">The resource name.</param>
    public string ReadText(string name)
    {
        using Stream stream = Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException("The assembly has no embedded file " + name + ".");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private sealed class OwnFiles(Assembly assembly, Uri origin) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            Uri url = request.Url;
            string path = url.AbsolutePath.TrimStart('/');
            if (string.Equals(url.Host, origin.Host, StringComparison.OrdinalIgnoreCase) && path.StartsWith("app/", StringComparison.Ordinal) && assembly.GetManifestResourceStream(path) is { } stream)
            {
                string type = path.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : path.EndsWith(".html", StringComparison.Ordinal) ? "text/html" : "application/octet-stream";
                return ValueTask.FromResult(new ResourceResponse(200, stream) { StatusText = "OK", FinalUrl = url, Headers = [new KeyValuePair<string, string>("Content-Type", type)] });
            }
            return ValueTask.FromResult(new ResourceResponse(404) { StatusText = "Not Found", FinalUrl = url });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("The app has no network.");
    }
}

/// <summary>
/// The sample: a OneApp window whose page is made of OneUI markup (<see cref="Shell"/>) and, in its <c>#stage</c>, a Lit component and a
/// vanilla custom element that came from npm. The web platform is attached to the window's own document, so the same tree is the
/// window's and the JavaScript elements': C# reaches them through generated typed proxies, walks and edits the DOM, and listens to
/// their events, and the window's real input reaches both languages' listeners.
/// </summary>
public sealed class JsComponentsApp : IDisposable
{
    /// <summary>The origin the page claims: its scripts and modules are served from the assembly under it.</summary>
    public static readonly Uri BaseUrl = new("https://app.local/");

    private readonly AppHost _host;
    private InteractivePage? _page;

    private JsComponentsApp(AppOptions options, AppResources resources)
    {
        Resources = resources;
        _host = AppHost.Create(options);
    }

    /// <summary>The OneApp host: the window, its input injector and its capture.</summary>
    public AppHost Host => _host;

    /// <summary>The page's files and npm packages.</summary>
    public AppResources Resources { get; }

    /// <summary>The web platform over the window's document.</summary>
    public WebPage Web { get; private set; } = null!;

    /// <summary>The Lit component, once <see cref="Mount"/> ran.</summary>
    public OwrCards.OwrCounterCard Card { get; private set; } = null!;

    /// <summary>The vanilla tab container, once <see cref="Mount"/> ran.</summary>
    public TabContainer.TabContainerElement Tabs { get; private set; } = null!;

    /// <summary>What C# listeners saw, in order: one line per event.</summary>
    public List<string> Log { get; } = [];

    /// <summary>Opens the window (headless by default for tests) and attaches the web platform to its document. Nothing of the web platform exists until <see cref="Mount"/>.</summary>
    /// <param name="headless">True for no window system and no GPU (what tests and the harness use).</param>
    /// <param name="width">Window width in pixels.</param>
    /// <param name="height">Window height in pixels.</param>
    public static JsComponentsApp Start(bool headless = true, int width = 720, int height = 640)
    {
        var resources = new AppResources(typeof(JsComponentsApp).Assembly, BaseUrl);
        InteractivePage? made = null;
        var options = new AppOptions(new Shell())
        {
            Title = "JavaScript components",
            Width = width,
            Height = height,
            Backend = headless ? PlatformBackendKind.Headless : PlatformBackendKind.Auto,
            UseGpu = !headless,
            Setup = page => made = page,
        };
        var app = new JsComponentsApp(options, resources);
        // The window makes its page on its first turn; Setup hands it over.
        app._host.Step(0);
        app._page = made ?? throw new InvalidOperationException("The window did not make its page.");
        app.Web = WebPage.Attach(app._page, new WebPageOptions
        {
            Url = BaseUrl,
            Resolver = resources,
            Changed = app._host.Invalidate,
            Console = new LogConsole(app.Log),
        });
        return app;
    }

    /// <summary>
    /// Puts the elements into the window's document from markup, loads the page's module (which defines them; the import map the build
    /// wrote resolves <c>lit</c> and the tab container offline), and finds them as typed proxies.
    /// </summary>
    public void Mount()
    {
        Web.RegisterImportMap(Resources.Archive.ImportMapJson);
        RecursiveAI.OneWebRuntime.Dom.Element stage = Web.Document.GetElementById("stage") ?? throw new InvalidOperationException("The shell has no #stage.");
        // The elements come from markup first and are upgraded when the module defines them (HTML §4.13.4), as in a page that loads its script last.
        stage.InnerHTML = Resources.ReadText("app/stage.html");
        Await(Web.ImportModuleAsync(new Uri(BaseUrl, "app/main.js")));
        Card = (OwrCards.OwrCounterCard)Web.Document.GetElementById("card")!;
        Tabs = (TabContainer.TabContainerElement)Web.Document.GetElementById("tabs")!;
        Web.RunScript(Resources.ReadText("app/facts.js"), "facts.js");

        // The app's behaviour, in C#: the status line follows the elements' events, and the card's heading follows the text field.
        RecursiveAI.OneWebRuntime.Dom.Element status = Web.Document.GetElementById("status")!;
        Card.CountChange += (_, e) =>
        {
            Log.Add("count-change " + e.Detail.Previous + "->" + e.Detail.Current);
            status.TextContent = "count: " + e.Detail.Current;
        };
        Tabs.TabContainerChanged += (_, e) =>
        {
            Log.Add("tab-container-changed " + e.TabIndex);
            status.TextContent = "tab: " + e.TabIndex;
        };
        Tabs.TabContainerChange += (_, e) => Log.Add("tab-container-change " + e.TabIndex);
        var name = (RecursiveAI.OneWebRuntime.Html.HTMLInputElement)Web.Document.GetElementById("name")!;
        name.On("input", _ => Card.Heading = name.Value);
    }

    /// <summary>Runs the window's turns, and with them the page's event loop, until <paramref name="done"/> holds.</summary>
    /// <param name="done">Checked after every turn.</param>
    /// <param name="timeoutMilliseconds">Real time to give up after.</param>
    /// <exception cref="TimeoutException">The condition did not hold in time.</exception>
    public void Pump(Func<bool> done, int timeoutMilliseconds = 10_000)
    {
        long end = Environment.TickCount64 + timeoutMilliseconds;
        while (!done())
        {
            if (Environment.TickCount64 > end)
            {
                throw new TimeoutException("The page did not reach the expected state in " + timeoutMilliseconds + " ms.");
            }
            _host.Step(5);
        }
    }

    /// <summary>Runs the window until <paramref name="task"/> completes and returns its result.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="task">A task whose continuations run on the window's loop.</param>
    public T Await<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Runs the window until <paramref name="task"/> completes.</summary>
    /// <param name="task">A task whose continuations run on the window's loop.</param>
    public void Await(Task task)
    {
        Pump(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    /// <summary>A task that completes when a Lit element has finished its pending update (<c>updateComplete</c>); the generated proxy of a Lit component does not carry Lit's base members yet.</summary>
    /// <param name="element">A Lit element.</param>
    public Task<bool> Updated(RecursiveAI.OneWebRuntime.Dom.Element element) => RecursiveAI.OneWebRuntime.Proxies.JsBridge.Get<Task<bool>>(element, "updateComplete");

    /// <summary>Runs the window for a few turns so frames, timers and promise jobs that are due have run.</summary>
    public void Settle()
    {
        for (int i = 0; i < 6; i++)
        {
            _host.Step(0);
            Web.RenderingOpportunity();
        }
    }

    /// <summary>Clicks the centre of an element with the window's own input: a pointer move, press and release through the platform's injector.</summary>
    /// <param name="element">The element to click; it must have a box.</param>
    public void Click(RecursiveAI.OneWebRuntime.Dom.Element element)
    {
        RecursiveAI.OneWebRuntime.Geometry.DOMRect r = element.GetBoundingClientRect();
        var injector = _host.Platform.Injector;
        int id = _host.Window.Id;
        injector.PointerMove(id, (float)(r.X + r.Width / 2), (float)(r.Y + r.Height / 2));
        injector.PointerButton(id, MouseButton.Left, true);
        injector.PointerButton(id, MouseButton.Left, false);
        Settle();
    }

    /// <summary>Types text into the focused element with the window's own input.</summary>
    /// <param name="text">The text.</param>
    public void Type(string text)
    {
        _host.Platform.Injector.Text(_host.Window.Id, text);
        Settle();
    }

    /// <summary>Presses and releases a key with the window's own input.</summary>
    /// <param name="key">The key.</param>
    public void Press(Key key)
    {
        _host.Platform.Injector.KeyPress(_host.Window.Id, key);
        Settle();
    }

    /// <summary>Draws the window with the rasterizer.</summary>
    public CapturedFrame Capture() => _host.CaptureRasterized();

    /// <inheritdoc />
    public void Dispose()
    {
        Web?.Dispose();
        _host.Dispose();
    }

    private sealed class LogConsole(List<string> log) : IConsoleSink
    {
        public void Write(ConsoleMessage message) => log.Add("console." + message.Level.ToString().ToLowerInvariant() + ": " + message.Text);
    }
}
