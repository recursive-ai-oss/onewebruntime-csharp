using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Samples;
using OneApp;
using OnePlatform;
using OneRender.Interaction;
using OneUI.Components;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.OneApp;

namespace D3App;

/// <summary>
/// The sample: a OneApp window whose page has the elements of <see cref="Shell"/>. A page from npm's d3 draws a bar chart and a zoomable line chart
/// into the first two, and C# draws into the third through the typed proxies generated from d3's own declarations.
/// <see cref="OneAppWebRuntime"/> attaches the web platform to the window's own document, so the same tree is the window's, d3's and C#'s.
/// </summary>
public sealed class D3AppHost : IDisposable
{
    /// <summary>The origin the page claims: its scripts and modules are served from the assembly under it.</summary>
    public static readonly Uri BaseUrl = new("https://app.local/");

    private readonly AppHost _host;

    private D3AppHost(AppHost host, OneAppWebRuntime runtime, Shell shell, List<string> log)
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
    public static D3AppHost Start(bool headless = true, int width = 720, int height = 840)
    {
        var log = new List<string>();
        var shell = new Shell();
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Url = BaseUrl, Assets = typeof(D3App.D3.AppModule).Assembly, Console = new LogConsole(log) });
        AppHost host = new AppOptions(shell)
        {
            Title = "d3",
            Width = width,
            Height = height,
            Backend = headless ? PlatformBackendKind.Headless : PlatformBackendKind.Auto,
            UseGpu = !headless,
        }.CreateHost(web);
        var app = new D3AppHost(host, web, shell, log);
        // The window makes its page and mounts the shell on its first turn: its elements come from markup and wait for their definitions.
        host.Step(0);
        // The app's own module is served under the name its declarations use, so C# can reach its exports through the generated facade.
        app.Web.RegisterImportMap("{\"imports\":{\"owr-d3-app\":\"/app/exports.js\"}}");
        return app;
    }

    /// <summary>
    /// Loads the page's module, which loads the CSV and draws the charts (the import map the build wrote resolves <c>d3</c> offline), and runs the loop until the first render and the application's fetch have finished.
    /// </summary>
    public void Mount()
    {
        Await(Web.ImportModuleAsync(new Uri(BaseUrl, "app/main.js")));
        Web.RunScript(((AssemblyResolver)Runtime.Resolver).ReadText("app/facts.js"), "facts.js");
        Pump(() => Evaluate("String(window.__d3Ready === true)") == "true");
        Settle();
    }

    /// <summary>Evaluates an expression in the page and returns its value as text.</summary>
    /// <param name="expression">A script expression.</param>
    public string Evaluate(string expression) => Web.Script.Engine.ToDisplayString(Web.Script.Engine.Evaluate(expression));

    /// <summary>Runs a statement in the page.</summary>
    /// <param name="script">The script.</param>
    public void Run(string script) => Web.RunScript(script);

    /// <summary>Runs the window until the page's own chart (<c>window.__bars</c>) has finished its transitions.</summary>
    public void Settled()
    {
        Run("window.__settledFlag = false; window.__bars.settled().then(() => { window.__settledFlag = true; });");
        Pump(() => Evaluate("String(window.__settledFlag)") == "true");
    }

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

    /// <summary>Moves the pointer to a point of the window (CSS pixels from its top left corner) with the window's own input.</summary>
    /// <param name="x">Window x.</param>
    /// <param name="y">Window y.</param>
    public void Move(double x, double y)
    {
        _host.Platform.Injector.PointerMove(_host.Window.Id, (float)x, (float)y);
        Settle();
    }

    /// <summary>
    /// Turns the wheel at a point. <paramref name="deltaY"/> is the <c>deltaY</c> the page sees: positive scrolls down (d3-zoom zooms out). The window's
    /// injector counts notches, positive up, and the platform turns a notch into 48 CSS pixels, so use multiples of 48.
    /// </summary>
    /// <param name="x">Window x.</param>
    /// <param name="y">Window y.</param>
    /// <param name="deltaY">The vertical delta in CSS pixels.</param>
    public void Wheel(double x, double y, double deltaY)
    {
        var injector = _host.Platform.Injector;
        injector.PointerMove(_host.Window.Id, (float)x, (float)y);
        injector.Wheel(_host.Window.Id, 0, (float)(-deltaY / 48));
        Settle();
    }

    /// <summary>Presses the main button at a point, moves in steps to another point and releases it there: a drag.</summary>
    /// <param name="fromX">Start x.</param>
    /// <param name="fromY">Start y.</param>
    /// <param name="toX">End x.</param>
    /// <param name="toY">End y.</param>
    public void Drag(double fromX, double fromY, double toX, double toY)
    {
        var injector = _host.Platform.Injector;
        int id = _host.Window.Id;
        injector.PointerMove(id, (float)fromX, (float)fromY);
        injector.PointerButton(id, MouseButton.Left, true);
        for (int i = 1; i <= 4; i++)
        {
            injector.PointerMove(id, (float)(fromX + ((toX - fromX) * i / 4)), (float)(fromY + ((toY - fromY) * i / 4)));
        }

        injector.PointerButton(id, MouseButton.Left, false);
        Settle();
    }

    /// <summary>The window position of the middle of an element, which must have a box.</summary>
    /// <param name="element">The element.</param>
    public static (double X, double Y) Centre(RecursiveAI.OneWebRuntime.Dom.Element element)
    {
        RecursiveAI.OneWebRuntime.Geometry.DOMRect r = element.GetBoundingClientRect();
        return (r.X + (r.Width / 2), r.Y + (r.Height / 2));
    }

    /// <summary>Draws the window with the rasterizer.</summary>
    public CapturedFrame Capture() => _host.CaptureRasterized();

    /// <inheritdoc />
    public void Dispose()
    {
        Runtime.Dispose();
        _host.Dispose();
    }

    private sealed class LogConsole(List<string> log) : IConsoleSink
    {
        public void Write(ConsoleMessage message) => log.Add("console." + message.Level.ToString().ToLowerInvariant() + ": " + message.Text);
    }
}
