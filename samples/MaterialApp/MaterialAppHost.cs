using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Samples;
using OneApp;
using RecursiveAI.OneWebRuntime.Dom;
using OnePlatform;
using OneRender.Interaction;
using OneUI.Components;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.OneApp;

namespace MaterialApp;

/// <summary>
/// The sample: a OneApp window whose page is made of OneUI markup (<see cref="Shell"/>) that uses Material Web components from npm through typed
/// proxies. <see cref="OneAppWebRuntime"/> attaches the web platform to the window's own document, so the same tree is the window's and the
/// components': C# reaches them through the proxies and the window's real input reaches both languages' listeners.
/// </summary>
public sealed class MaterialAppHost : IDisposable
{
    /// <summary>The origin the page claims: its scripts and modules are served from the assembly under it.</summary>
    public static readonly Uri BaseUrl = new("https://app.local/");

    private readonly AppHost _host;

    private MaterialAppHost(AppHost host, OneAppWebRuntime runtime, Shell shell, List<string> log)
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
    public static MaterialAppHost Start(bool headless = true, int width = 900, int height = 1100)
    {
        var log = new List<string>();
        var shell = new Shell();
        shell.Log.Clear();
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Url = BaseUrl, Assets = typeof(Material.MdFilledButton).Assembly, Console = new LogConsole(log) });
        AppHost host = new AppOptions(shell)
        {
            Title = "Material Web",
            Width = width,
            Height = height,
            Backend = headless ? PlatformBackendKind.Headless : PlatformBackendKind.Auto,
            UseGpu = !headless,
        }.CreateHost(web);
        var app = new MaterialAppHost(host, web, shell, log);
        // The window makes its page and mounts the shell on its first turn: its elements come from markup and wait for their definitions.
        host.Step(0);
        return app;
    }

    /// <summary>
    /// Loads the page's module, which defines the Material elements (the import map the build wrote resolves them offline); the elements the markup made are upgraded as their tags are defined (HTML §4.13.4).
    /// </summary>
    public void Mount()
    {
        Await(Web.ImportModuleAsync(new Uri(BaseUrl, "app/main.js")));
        Web.RunScript(((AssemblyResolver)Runtime.Resolver).ReadText("app/facts.js"), "facts.js");
        // `closed` is dispatched by the component itself, so it is not one of the proxy's typed events.
        Shell.Dialog.Proxy!.On("closed", Shell.OnDialogClosed);
        Settle();
    }

    /// <summary>What a user can see of the page, as <c>window.__facts()</c> (js/app/facts.js) reports it.</summary>
    public System.Text.Json.Nodes.JsonNode? Facts() =>
        System.Text.Json.Nodes.JsonNode.Parse(Web.Script.Engine.ToDisplayString(Web.Script.Engine.Evaluate("JSON.stringify(window.__facts())")));

    /// <summary>Runs the window until a script expression is true: how a step waits for an animation the component runs on the clock.</summary>
    /// <param name="expression">A script expression.</param>
    /// <param name="timeoutMilliseconds">Real time to give up after.</param>
    public void WaitFor(string expression, int timeoutMilliseconds = 10_000) =>
        Pump(() => Web.Script.Engine.ToDisplayString(Web.Script.Engine.Evaluate("String(!!(" + expression + "))")) == "true", timeoutMilliseconds);

    /// <summary>Runs the window for at least this long: used between two clicks on the same spot that must not count as a double click (UI Events: a second press within the double-click interval of the first, at the same place, selects a word).</summary>
    /// <param name="milliseconds">Real time to run for.</param>
    public void Pause(int milliseconds)
    {
        long end = Environment.TickCount64 + milliseconds;
        Pump(() => Environment.TickCount64 >= end, milliseconds + 10_000);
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
        Runtime.Dispose();
        _host.Dispose();
    }

    private sealed class LogConsole(List<string> log) : IConsoleSink
    {
        public void Write(ConsoleMessage message) => log.Add("console." + message.Level.ToString().ToLowerInvariant() + ": " + message.Text);
    }
}
