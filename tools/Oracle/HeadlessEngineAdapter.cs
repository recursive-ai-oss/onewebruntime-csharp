using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RecursiveAI.OneWebRuntime.ConsoleApi;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OneRender.Interaction;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Headless;
using RecursiveAI.OneWebRuntime.Host;
using HostResolver = RecursiveAI.OneWebRuntime.Host.IResourceResolver;
using HostRequest = RecursiveAI.OneWebRuntime.Host.ResourceRequest;
using HostResponse = RecursiveAI.OneWebRuntime.Host.ResourceResponse;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>
/// Our engine on the public headless host: the same two interfaces as <see cref="OwrEngineAdapter"/>, but the page runs on a manual
/// clock, so timers, animation frames and a test's own timeouts pass in virtual time and a run repeats exactly. This is the adapter the
/// web-platform-tests runner uses for floors.
/// </summary>
public sealed class HeadlessEngineAdapter : IEngineAdapter, IHarnessEngine
{
    /// <inheritdoc/>
    public string Name => "onewebruntime-headless";

    /// <summary>The scrollbar layout of the pages. Default <c>Classic</c>; Chrome run headless hides them, so a comparison with it sets <c>Hidden</c>.</summary>
    public OneRender.Layout.ScrollbarMode Scrollbars { get; init; } = OneRender.Layout.ScrollbarMode.Classic;

    /// <summary>Messages the pages wrote to the console, as <c>level: text</c>.</summary>
    public List<string> Console { get; } = [];

    /// <inheritdoc/>
    public Task<IEnginePage> OpenPageAsync(PageSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var options = new HeadlessOptions
        {
            Resolver = new Resolver(spec.Resources),
            Width = spec.Width,
            Height = spec.Height,
            DevicePixelRatio = spec.DevicePixelRatio,
            InitScripts = spec.InitScripts,
            Scrollbars = Scrollbars,
            Console = new ListConsole(Console),
            // A page under test has a clipboard of its own, as a browser under automation has: tests set the permissions through test_driver.
            Clipboard = new RecursiveAI.OneWebRuntime.Host.InMemoryClipboard(),
            // Pop-ups are allowed, as under WPT's own runner.
            Windows = new PopupHost(),
        };
        HeadlessPage page = HeadlessPage.Load(PageUrl(spec), options, cancellationToken);
        return Task.FromResult<IEnginePage>(new Page(page));
    }

    /// <inheritdoc/>
    public Task<HarnessResult> RunTestAsync(PageSpec spec, double timeoutMilliseconds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var options = new HeadlessOptions
        {
            Resolver = new Resolver(spec.Resources),
            Width = spec.Width,
            Height = spec.Height,
            DevicePixelRatio = spec.DevicePixelRatio,
            InitScripts = spec.InitScripts,
            Scrollbars = Scrollbars,
            Console = new ListConsole(Console),
            // A page under test has a clipboard of its own, as a browser under automation has: tests set the permissions through test_driver.
            Clipboard = new RecursiveAI.OneWebRuntime.Host.InMemoryClipboard(),
            // Pop-ups are allowed, as under WPT's own runner.
            Windows = new PopupHost(),
            // The touch tests are written for a device with a touch screen; without one the legacy touch API is not exposed.
            Navigator = spec.PathAndQuery.StartsWith("/touch-events/", StringComparison.Ordinal) ? new RecursiveAI.OneWebRuntime.Host.NavigatorInfo { MaxTouchPoints = 1 } : null,
        };
        using TestHarnessRun run = TestHarnessRun.Load(PageUrl(spec), options, new TestHarnessOptions { TimeoutMilliseconds = timeoutMilliseconds }, cancellationToken);
        HarnessResult result = run.Run();
        // OWR_WPT_CONSOLE=<file> appends what each page wrote to the console, to see why a test failed or timed out.
        if (Environment.GetEnvironmentVariable("OWR_WPT_CONSOLE") is { Length: > 0 } log)
        {
            File.AppendAllLines(log, ["## " + spec.PathAndQuery, .. run.Page.Console.Select(m => m.Level + " " + m.Text)]);
        }
        return Task.FromResult(result);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // The cookie and security policy tests tell secure from insecure pages by the scheme, as the WPT server serves a file without
    // ".https." over http.
    private static readonly string[] SchemeSensitive = ["/cookies/", "/content-security-policy/", "/cors/", "/fetch/api/cors/", "/mixed-content/", "/referrer-policy/",
        "/html/browsers/origin/cross-origin-objects/"];

    private static Uri PageUrl(PageSpec spec) => new(Array.Exists(SchemeSensitive, f => spec.PathAndQuery.StartsWith(f, StringComparison.Ordinal))
            && !spec.PathAndQuery.Contains(".https.", StringComparison.Ordinal)
        ? "http://oracle.test" + spec.PathAndQuery
        : OwrEngineAdapter.Origin + spec.PathAndQuery);

    private sealed class Page(HeadlessPage page) : IEnginePage, IVirtualTimePage
    {
        private double _inputTime;

        public bool RunUntilGlobal(string name, TimeSpan limit, out string reason)
        {
            RunResult r = page.RunUntil(() => IsSet(name), limit.TotalMilliseconds);
            reason = r.Reason switch
            {
                StopReason.Idle => "the page went idle without it",
                StopReason.TimeLimit => "virtual time limit of " + limit.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " s reached",
                StopReason.StepBudget => "step budget reached (the page keeps producing work)",
                _ => r.Reason.ToString(),
            };
            if (r.Reason != StopReason.Condition)
            {
                // What the page said before it stopped is the quickest way to see why it never reported.
                var said = page.UncaughtErrors.Take(2).Select(e => "uncaught: " + e.Message + " (" + e.Source + ":" + e.Line + ":" + e.Column + ")" + (e.Exception is { } ex ? " [" + ex.GetType().Name + ": " + ex.Message + "]" : "") + (e.Stack is { } st ? " stack: " + st.ReplaceLineEndings(" / ") : ""))
                    .Concat(page.Console.Where(m => m.Level == ConsoleLevel.Error).Take(2).Select(m => "console: " + m.Text));
                string text = string.Join(" | ", said);
                if (text.Length > 0)
                {
                    reason += "; " + (text.Length > 900 ? text[..900] : text);
                }
            }
            return r.Reason == StopReason.Condition;
        }

        private bool IsSet(string name)
        {
            JsRealm js = page.Script.Realm.Js;
            return !js.Get(js.Global, name).IsUndefined;
        }

        public Task<JsonNode?> EvaluateAsync(string expression, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(expression);
            Task<JsValue>? settled = null;
            string? thrown = null;
            page.RunOnLoop(() =>
            {
                try
                {
                    JsValue value = page.Script.Realm.Js.Evaluate(expression, "evaluate.js");
                    settled = page.Script.Bridge.ToTask(page.Script.Realm, value);
                }
                catch (Exception e) when (e is JsException or JsLimitException)
                {
                    thrown = e.Message;
                }
            });
            if (thrown is not null)
            {
                throw new PageScriptException(thrown);
            }
            page.RunUntil(() => settled!.IsCompleted, 30_000);
            if (!settled!.IsCompleted)
            {
                throw new PageScriptException("The expression did not settle.");
            }
            if (settled.IsFaulted)
            {
                throw new PageScriptException(settled.Exception!.GetBaseException().Message);
            }
            return Task.FromResult(page.RunOnLoop(() => ToJson(page.Script.Realm.Js, settled.Result)));
        }

        private static JsonNode? ToJson(JsRealm js, JsValue value)
        {
            if (value.IsUndefined)
            {
                return null;
            }
            JsObject json = js.Get(js.Global, "JSON").AsObject!;
            JsValue text = js.Call(js.Get(json, "stringify"), JsValue.FromObject(json), value);
            return text.IsString ? JsonNode.Parse(text.AsString) : null;
        }

        public Task DispatchAsync(MouseInput input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(input);
            page.RunOnLoop(() =>
            {
                PointerAction action = input.Kind switch { MouseKind.Down => PointerAction.Down, MouseKind.Up => PointerAction.Up, _ => PointerAction.Move };
                page.View.HandlePointer(new PointerInput
                {
                    Action = action,
                    X = input.X,
                    Y = input.Y,
                    Button = input.Button,
                    Buttons = (MouseButtons)input.Buttons,
                    Modifiers = (KeyModifiers)(int)input.Modifiers,
                    Time = _inputTime += 1,
                });
            });
            return Task.CompletedTask;
        }

        public Task DispatchAsync(KeyInput input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(input);
            page.RunOnLoop(() => page.View.HandleKey(new OneRender.Interaction.KeyInput { Down = input.Down, Key = input.Key, Code = input.Code, Modifiers = (KeyModifiers)(int)input.Modifiers }));
            return Task.CompletedTask;
        }

        public Task DispatchAsync(WheelInput input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(input);
            page.RunOnLoop(() => page.View.HandleWheel(new OneRender.Interaction.WheelInput
            {
                X = input.X,
                Y = input.Y,
                DeltaX = input.DeltaX,
                DeltaY = input.DeltaY,
                Modifiers = (KeyModifiers)(int)input.Modifiers,
                Time = _inputTime += 1,
            }));
            return Task.CompletedTask;
        }

        public Task<PixelBuffer> CaptureAsync(CancellationToken cancellationToken)
        {
            page.RunUntilReftestReady();
            OneRender.Image.RgbaImage image = page.Capture(cancellationToken);
            return Task.FromResult(new PixelBuffer(image.Width, image.Height, image.Pixels));
        }

        public ValueTask DisposeAsync()
        {
            page.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ListConsole(List<string> into) : IConsoleSink
    {
        public void Write(ConsoleMessage message) => into.Add(message.Level.ToString().ToLowerInvariant() + ": " + message.Text);
    }

    // The host resolver over the oracle's: the page loads what the fixture server would have served, by path and query.
    // New windows share the page's host, so they load from the same files and run on the same loop and clock; nothing shows them.
    private sealed class PopupHost : RecursiveAI.OneWebRuntime.Host.IWindowHost
    {
        public bool AllowsPopups => true;

        // Some tests open a window per case, all at once.
        public int MaxOpenWindows => 1000;

        public RecursiveAI.OneWebRuntime.Navigation.Navigable Open(RecursiveAI.OneWebRuntime.Host.WindowOpenRequest request) =>
            RecursiveAI.OneWebRuntime.Navigation.Navigable.Create(request.Source.Host);
    }

    private sealed class Resolver(IResourceResolver inner) : HostResolver
    {
        public async ValueTask<HostResponse> FetchAsync(HostRequest request, CancellationToken cancellationToken)
        {
            if ((WptCookieHandlers.Answer(request) ?? (inner as IServerHandlers)?.Handle(request)) is { } answer)
            {
                return answer;
            }
            ResourceResponse? found = await inner.ResolveAsync(request.Url.PathAndQuery, cancellationToken).ConfigureAwait(false);
            if (found is null)
            {
                return new HostResponse(404) { FinalUrl = request.Url };
            }
            byte[] bytes = request.Url.AbsolutePath == "/cookies/resources/cookie-helper.sub.js" ? WptCookieHandlers.Substitute(found.Body) : found.Body;
            return new HostResponse(found.Status, new MemoryStream(bytes))
            {
                StatusText = found.Status == 200 ? "OK" : "",
                FinalUrl = request.Url,
                Headers = [new KeyValuePair<string, string>("Content-Type", found.ContentType)],
            };
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            (inner as IServerHandlers)?.Connect(url, protocols, initiatorOrigin) is { } socket
                ? ValueTask.FromResult(socket)
                : throw new ResourceResolverException("Sockets are not served to pages under test.");
    }
}
