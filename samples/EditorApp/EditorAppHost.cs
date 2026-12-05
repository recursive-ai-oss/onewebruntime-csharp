using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Samples;
using OneApp;
using OnePlatform;
using OneRender.Interaction;
using OneUI.Components;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.OneApp;

namespace EditorApp;

/// <summary>
/// The sample: a OneApp window whose page has two CodeMirror 6 editors from npm (a 2,000-line JavaScript document you can edit, and a read-only one) and a box
/// in which C# makes an editor through the typed proxies generated from CodeMirror's own declarations.
/// <see cref="OneAppWebRuntime"/> attaches the web platform to the window's own document, so the same tree is the window's, CodeMirror's and C#'s.
/// </summary>
public sealed class EditorAppHost : IDisposable
{
    /// <summary>The origin the page claims: its scripts and modules are served from the assembly under it.</summary>
    public static readonly Uri BaseUrl = new("https://app.local/");

    private readonly AppHost _host;

    private EditorAppHost(AppHost host, OneAppWebRuntime runtime, Shell shell, List<string> log)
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
    public IAppDriver Driver => _driver ??= new WindowDriver(_host, Runtime, Shell, Log, typeByKeys: true);

    /// <summary>Opens the window (headless by default for tests); the web platform is attached to its document and nothing of it exists until the markup or the app needs script.</summary>
    /// <param name="headless">True for no window system and no GPU (what tests and the harness use).</param>
    /// <param name="width">Window width in pixels.</param>
    /// <param name="height">Window height in pixels.</param>
    public static EditorAppHost Start(bool headless = true, int width = 800, int height = 760)
    {
        var log = new List<string>();
        var shell = new Shell();
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Url = BaseUrl, Assets = typeof(EditorApp.CodeMirror.AppModule).Assembly, Console = new LogConsole(log) });
        AppHost host = new AppOptions(shell)
        {
            Title = "Editors",
            Width = width,
            Height = height,
            Backend = headless ? PlatformBackendKind.Headless : PlatformBackendKind.Auto,
            UseGpu = !headless,
            // The Chrome trace's page is captured with scrollbars hidden (headless Chrome hides them), so the window lays out at the full width too.
            Scrollbars = OneRender.Layout.ScrollbarMode.Hidden,
        }.CreateHost(web);
        var app = new EditorAppHost(host, web, shell, log);
        // The window makes its page and mounts the shell on its first turn: its elements come from markup and wait for their definitions.
        host.Step(0);
        // The app's own module is served under the name its declarations use, so C# can reach its exports through the generated facade.
        app.Web.RegisterImportMap("{\"imports\":{\"owr-editor-app\":\"/app/editor.js\"}}");
        return app;
    }

    /// <summary>
    /// Loads the page's module, which mounts the editors (the import map the build wrote resolves <c>codemirror</c> offline), and runs the loop until
    /// they have measured themselves.
    /// </summary>
    public void Mount()
    {
        Await(Web.ImportModuleAsync(new Uri(BaseUrl, "app/main.js")));
        Settle();
        WaitIdle();
    }

    /// <summary>Runs the window until the editors have stopped updating and measuring: the page's <c>__idle()</c>, which looks for a quiet quarter of a second.</summary>
    public void WaitIdle()
    {
        Pump(() => Web.Script.Engine.Evaluate("window.__idle()") is { } v && Web.Script.Engine.ToDisplayString(v) == "true", 15_000);
        Settle();
    }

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

    /// <summary>Types text into the focused element with the window's own input: one key press per character, as a keyboard sends them.</summary>
    /// <param name="text">Letters, digits, space and the punctuation of a US keyboard's unshifted keys.</param>
    /// <exception cref="ArgumentException">A character has no key.</exception>
    public void Type(string text)
    {
        var injector = _host.Platform.Injector;
        foreach (char c in text)
        {
            (Key key, bool shift) = KeyOf(c);
            if (Web.Document.ActiveElement is RecursiveAI.OneWebRuntime.Html.HTMLInputElement or RecursiveAI.OneWebRuntime.Html.HTMLTextAreaElement)
            {
                // A text field takes the character as text that follows its key.
                injector.Key(_host.Window.Id, key, true);
                injector.Text(_host.Window.Id, c.ToString());
                injector.Key(_host.Window.Id, key, false);
                Settle();
            }
            else
            {
                // The keys go to the window's queue at once and the loop runs afterwards, as a fast typist's keystrokes arrive: the editor's history groups them.
                if (shift) { injector.Key(_host.Window.Id, Key.LeftShift, true); }
                injector.KeyPress(_host.Window.Id, key);
                if (shift) { injector.Key(_host.Window.Id, Key.LeftShift, false); }
                // One turn of the window for each key: its listeners and the microtasks that follow run before the next key arrives.
                _host.Step(0);
            }
        }
        Settle();
    }

    private static (Key Key, bool Shift) KeyOf(char c) => c switch
    {
        >= 'a' and <= 'z' => ((Key)((int)Key.A + (c - (char)97)), false),
        >= 'A' and <= 'Z' => ((Key)((int)Key.A + (c - (char)65)), true),
        >= '1' and <= '9' => ((Key)((int)Key.Digit1 + (c - (char)49)), false),
        '0' => (Key.Digit0, false),
        ' ' => (Key.Space, false),
        '=' => (Key.Equal, false),
        ';' => (Key.Semicolon, false),
        '.' => (Key.Period, false),
        ',' => (Key.Comma, false),
        '-' => (Key.Minus, false),
        '/' => (Key.Slash, false),
        '\'' => (Key.Quote, false),
        _ => throw new ArgumentException("No key types '" + c + "'."),
    };

    /// <summary>Presses and releases a key with the window's own input.</summary>
    /// <param name="key">The key.</param>
    public void Press(Key key)
    {
        _host.Platform.Injector.KeyPress(_host.Window.Id, key);
        Settle();
    }

    /// <summary>Moves the pointer to a point of the window (CSS pixels) with the window's own input.</summary>
    /// <param name="x">Distance from the left edge.</param>
    /// <param name="y">Distance from the top edge.</param>
    public void MoveTo(double x, double y)
    {
        _host.Platform.Injector.PointerMove(_host.Window.Id, (float)x, (float)y);
        Settle();
    }

    /// <summary>Presses and releases the left button at a point of the window (CSS pixels).</summary>
    /// <param name="x">Distance from the left edge.</param>
    /// <param name="y">Distance from the top edge.</param>
    public void ClickAt(double x, double y)
    {
        var injector = _host.Platform.Injector;
        int id = _host.Window.Id;
        injector.PointerMove(id, (float)x, (float)y);
        injector.PointerButton(id, MouseButton.Left, true);
        injector.PointerButton(id, MouseButton.Left, false);
        Settle();
    }

    /// <summary>Turns the wheel at a point of the window, in notches, with the window's own input.</summary>
    /// <param name="x">Distance from the left edge (CSS pixels).</param>
    /// <param name="y">Distance from the top edge.</param>
    /// <param name="deltaY">Notches of 48 CSS pixels; positive scrolls down (the injector counts the other way).</param>
    public void Wheel(double x, double y, float deltaY)
    {
        var injector = _host.Platform.Injector;
        injector.PointerMove(_host.Window.Id, (float)x, (float)y);
        injector.Wheel(_host.Window.Id, 0, -deltaY);
        Settle();
    }

    /// <summary>Presses and releases a key while modifier keys are held (the modifiers go down first and up last).</summary>
    /// <param name="key">The key.</param>
    /// <param name="modifiers">Modifier keys to hold.</param>
    public void Press(Key key, params Key[] modifiers)
    {
        var injector = _host.Platform.Injector;
        foreach (Key m in modifiers) { injector.Key(_host.Window.Id, m, true); }
        injector.KeyPress(_host.Window.Id, key);
        foreach (Key m in modifiers.Reverse()) { injector.Key(_host.Window.Id, m, false); }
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
