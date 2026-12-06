using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using OneApp.Browser;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.OneApp;
using RecursiveAI.OneWebRuntime.Proxies;

namespace RecursiveAI.OneWebRuntime.BrowserTests;

/// <summary>
/// A corpus app mounted in the test page, as the shared tours and tests drive it. The sample's own component is defined as a custom element in
/// OneApp's browser host (light DOM, so the page's elements are in the document as they are in a OneApp window), the app's modules are imported
/// through the page's import map, and input is events dispatched in the page by <c>owr-driver.js</c>. The loop is the page's: waiting means awaiting.
/// </summary>
internal sealed class BrowserAppDriver : IAppDriver
{
    private readonly object _shell;
    private readonly Func<IReadOnlyList<string>>? _shellLog;

    private BrowserAppDriver(object shell, Func<IReadOnlyList<string>>? shellLog)
    {
        _shell = shell;
        _shellLog = shellLog;
    }

    public Document Document => BrowserWeb.Document;

    public IReadOnlyList<string> Log
    {
        get
        {
            var lines = new List<string>();
            JsonNode? array = JsonNode.Parse(BrowserWeb.Evaluate("JSON.stringify(window.__owrConsole || [])"));
            foreach (JsonNode? line in array!.AsArray())
            {
                lines.Add(line!.GetValue<string>());
            }

            return lines;
        }
    }

    public object? Shell => _shell;

    public IReadOnlyList<string> ShellLog => _shellLog?.Invoke() ?? [];

    // Pixels are the browser's own: the trace and pixel comparison with Chrome stays with the native backend.
    public bool CanCapture => false;

    /// <summary>
    /// Defines the sample's component as a custom element, puts one into the page where the OneApp window's page would be, and waits for it to mount.
    /// </summary>
    /// <typeparam name="TShell">The sample's <c>Shell</c> component.</typeparam>
    /// <param name="tag">A custom element name that is not used by another sample.</param>
    /// <param name="create">Makes the component, which the driver keeps as <see cref="Shell"/>.</param>
    /// <param name="shellLog">Reads the component's event log, for a sample whose tour waits on it.</param>
    public static async Task<BrowserAppDriver> StartAsync<TShell>(string tag, Func<TShell> create, Func<TShell, IReadOnlyList<string>>? shellLog = null)
        where TShell : OneUI.Components.Component
    {
        TShell? made = null;
        // The page's own #root belongs to the platform tests; the sample's markup brings its own.
        BrowserWeb.Document.GetElementById("root")?.Remove();
        // The window's page has no default body margin, and a test that clicks at window coordinates (a chart legend, a text line) relies on it.
        // The component's host is the page's root box, as the window's page root is: a block, not the inline box a custom element is by default.
        BrowserWeb.Evaluate("document.head.appendChild(Object.assign(document.createElement('style'), { textContent: 'html, body { margin: 0; } " + tag + " { display: block; }' }))");
        BrowserWeb.Evaluate(
            "window.__owrConsole = []; for (const level of ['log', 'info', 'warn', 'error', 'debug']) { const original = console[level].bind(console); " +
            "console[level] = (...args) => { window.__owrConsole.push('console.' + level + ': ' + args.map(String).join(' ')); original(...args); }; }");
        BrowserApp.Define(tag, _ => made = create(), o =>
        {
            o.ShadowDom = false;
            o.WithWebProxies();
        });
        BrowserWeb.Document.Body!.AppendChild(BrowserWeb.Document.CreateElement(tag));
        await BrowserWeb.SettleAsync().ConfigureAwait(true);
        TShell component = made ?? throw new InvalidOperationException("The component of " + tag + " was not created.");
        return new BrowserAppDriver(component, shellLog is null ? null : () => shellLog(component));
    }

    /// <summary>Imports the app's entry module and the modules its generated proxies reach, in order (the import map names them).</summary>
    /// <param name="importMap">An import map for the app's own module, or null.</param>
    /// <param name="modules">Specifiers or paths, imported in order.</param>
    public static async Task ImportAsync(string? importMap, params string[] modules)
    {
        if (importMap is not null)
        {
            BrowserWeb.AddImportMap(importMap);
        }

        foreach (string module in modules)
        {
            await BrowserWeb.ImportModuleAsync(module).ConfigureAwait(true);
        }
    }

    /// <summary>Loads the sample's <c>facts.js</c> as a classic script (what the OneApp window runs after the page's module).</summary>
    public static Task LoadFactsAsync() => BrowserWeb.LoadScriptAsync("/app/facts.js");

    public async Task SettleAsync()
    {
        for (int i = 0; i < 3; i++)
        {
            await JsBridge.InvokeAsync(BrowserWeb.Window, "__owrFrame", []).ConfigureAwait(true);
            await BrowserWeb.SettleAsync().ConfigureAwait(true);
        }
    }

    public async Task PumpAsync(Func<bool> done, int timeoutMilliseconds = 10_000)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (!done())
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("The page did not reach the expected state in " + timeoutMilliseconds + " ms.\n" + Snapshot());
            }

            await Task.Delay(5).ConfigureAwait(true);
        }
    }

    // What the page looked like when a wait gave up: its facts, its focused element and the last lines it logged, so the step that stalled can be told from the log.
    private string Snapshot()
    {
        try
        {
            string facts = BrowserWeb.Evaluate("typeof window.__facts === 'function' ? JSON.stringify(window.__facts()) : 'no facts'");
            string active = BrowserWeb.Evaluate("(() => { let a = document.activeElement; while (a && a.shadowRoot && a.shadowRoot.activeElement) a = a.shadowRoot.activeElement; return a ? a.localName + (a.id ? '#' + a.id : '') : 'none'; })()");
            string log = BrowserWeb.Evaluate("(window.__owrConsole || []).slice(-8).join(' | ')");
            return "facts: " + (facts.Length > 1500 ? facts[..1500] + "..." : facts) + "\nfocused: " + active + "\nlog: " + log + "\nshell log: " + string.Join(" | ", ShellLog.TakeLast(8));
        }
        catch (Exception e)
        {
            return "(no page snapshot: " + e.Message + ")";
        }
    }

    public Task PauseAsync(int milliseconds) => Task.Delay(milliseconds);

    // The browser runs the page's tasks while this awaits; there is no loop of ours to turn.
    public Task<T> AwaitAsync<T>(Task<T> task) => task;

    public Task AwaitAsync(Task task) => task;

    public JsonNode? Facts() => JsonNode.Parse(BrowserWeb.Evaluate("JSON.stringify(window.__facts())"));

    public string Evaluate(string expression) => BrowserWeb.Evaluate(expression);

    public void RunScript(string script) => BrowserWeb.Evaluate(script);

    public Task WaitForAsync(string expression, int timeoutMilliseconds = 10_000) =>
        PumpAsync(() => BrowserWeb.Evaluate("String(!!(" + expression + "))") == "true", timeoutMilliseconds);

    private static Task Call(string function, params object?[] args) => JsBridge.InvokeAsync(BrowserWeb.Window, function, args);

    public Task ClickAsync(Element element) => Call("__owrClick", element);

    public Task ClickAtAsync(double x, double y) => Call("__owrClickAt", x, y);

    public Task MoveToAsync(double x, double y) => Call("__owrMoveTo", x, y);

    public Task HoverAsync(Element element) => Call("__owrHover", element);

    public Task WheelAsync(double x, double y, double notches) => Call("__owrWheel", x, y, notches);

    public Task DragAsync(double fromX, double fromY, double toX, double toY) => Call("__owrDrag", fromX, fromY, toX, toY);

    public Task TypeAsync(string text) => Call("__owrType", text);

    public Task PressAsync(string key, params string[] modifiers) => Call("__owrPress", key, modifiers);

    public void Capture(string path) => throw new NotSupportedException("The browser's pixels are Chrome's own; the pixel comparison is a native-backend test.");
}
