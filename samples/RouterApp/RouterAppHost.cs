using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Samples;
using OneApp;
using OnePlatform;
using OneRender.Interaction;
using OneUI.Components;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.OneApp;

namespace RouterApp;

/// <summary>
/// The sample: a OneApp window whose page has one element React renders into (<see cref="Shell"/>). react-router from npm runs a data router over the
/// window's history and location, and C# drives the same router through the typed proxies generated from its declarations.
/// <see cref="OneAppWebRuntime"/> attaches the web platform to the window's own document, so the same tree is the window's, React's and C#'s.
/// </summary>
public sealed class RouterAppHost : IDisposable
{
    /// <summary>The origin the page claims: its scripts and modules are served from the assembly under it.</summary>
    public static readonly Uri BaseUrl = new("https://app.local/");

    private readonly AppHost _host;

    private RouterAppHost(AppHost host, OneAppWebRuntime runtime, Shell shell, List<string> log)
    {
        _host = host;
        Runtime = runtime;
        Shell = shell;
        Log = log;
    }

    /// <summary>The OneApp host: the window, its input injector and its capture.</summary>
    public AppHost Host => _host;

    /// <summary>The window's web runtime.</summary>
    public OneAppWebRuntime Runtime { get; }

    /// <summary>The web platform over the window's document.</summary>
    public WebPage Web => Runtime.Web;

    /// <summary>The window's component.</summary>
    public Shell Shell { get; }

    /// <summary>What the page and the C# handlers saw, in order: console output and one line per event.</summary>
    public List<string> Log { get; }

    private IAppDriver? _driver;

    /// <summary>The window as the shared tours and tests drive it.</summary>
    public IAppDriver Driver => _driver ??= new WindowDriver(_host, Runtime, Shell, Log);

    /// <summary>Opens the window (headless by default for tests); the web platform is attached to its document and nothing of it exists until the markup or the app needs script.</summary>
    /// <param name="headless">True for no window system and no GPU (what tests and the harness use).</param>
    /// <param name="width">Window width in pixels.</param>
    /// <param name="height">Window height in pixels.</param>
    public static RouterAppHost Start(bool headless = true, int width = 720, int height = 1500)
    {
        var log = new List<string>();
        var shell = new Shell();
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Url = BaseUrl, Assets = typeof(RouterApp.Router.AppModule).Assembly, Console = new LogConsole(log) });
        AppHost host = new AppOptions(shell)
        {
            Title = "Router",
            Width = width,
            Height = height,
            Backend = headless ? PlatformBackendKind.Headless : PlatformBackendKind.Auto,
            UseGpu = !headless,
        }.CreateHost(web);
        var app = new RouterAppHost(host, web, shell, log);
        // The window makes its page and mounts the shell on its first turn: its elements come from markup and wait for their definitions.
        host.Step(0);
        // The app's own module is served under the name its declarations use, so C# can reach its exports through the generated facade.
        app.Web.RegisterImportMap("{\"imports\":{\"owr-router-app\":\"/app/router.js\"}}");
        return app;
    }

    /// <summary>
    /// Loads the page's module, which renders the router into <c>#root</c> (the import map the build wrote resolves <c>react</c> and
    /// <c>react-dom</c> offline), and runs the loop until the first render and the application's fetch have finished.
    /// </summary>
    public void Mount()
    {
        Await(Web.ImportModuleAsync(new Uri(BaseUrl, "app/main.js")));
        Web.RunScript(((AssemblyResolver)Runtime.Resolver).ReadText("app/facts.js"), "facts.js");
        Settle();
        _unsubscribe = Router.Subscribe(state => RouterChanged?.Invoke(state));
        WaitIdle();
    }

    private Action? _unsubscribe;

    /// <summary>Runs the window until the router has finished its navigation: loaders, actions and redirects done and the page rendered.</summary>
    public void WaitIdle()
    {
        Settle();
        Pump(() => Web.Script.Engine.ToDisplayString(Web.Script.Engine.Evaluate("window.__router.state.initialized && window.__router.state.navigation.state")) == "idle");
        Settle();
    }

    /// <summary>The page's router through its generated proxy: <c>Navigate</c>, <c>State</c> and <c>Subscribe</c>, with no script values. Valid after <see cref="Mount"/>.</summary>
    public static RouterApp.Router.AppRouter Router => RouterApp.Router.AppModule.Router;

    /// <summary>Raised on the window's loop after every change of the router's state: a navigation starting, loaders finishing, a new location. Valid after <see cref="Mount"/>.</summary>
    public event Action<RouterApp.Router.RouterState>? RouterChanged;

    /// <summary>What a user can see of the page, as <c>window.__facts()</c> (js/app/facts.js) reports it.</summary>
    public System.Text.Json.Nodes.JsonNode? Facts() =>
        System.Text.Json.Nodes.JsonNode.Parse(Web.Script.Engine.ToDisplayString(Web.Script.Engine.Evaluate("JSON.stringify(window.__facts())")));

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
    public static Task<bool> Updated(RecursiveAI.OneWebRuntime.Dom.Element element) => RecursiveAI.OneWebRuntime.Proxies.JsBridge.Get<Task<bool>>(element, "updateComplete");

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
        _unsubscribe?.Invoke();
        Runtime.Dispose();
        _host.Dispose();
    }

    private sealed class LogConsole(List<string> log) : IConsoleSink
    {
        public void Write(ConsoleMessage message) => log.Add("console." + message.Level.ToString().ToLowerInvariant() + ": " + message.Text);
    }
}
