using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;

namespace RecursiveAI.OneWebRuntime.Headless;

/// <summary>Where a pointer or wheel action's coordinates are measured from (WebDriver "Perform Actions").</summary>
public enum TestDriverOriginKind
{
    /// <summary>The top-left of the viewport.</summary>
    Viewport,
    /// <summary>The pointer's current position.</summary>
    PointerPosition,
    /// <summary>The centre of <see cref="TestDriverOrigin.Element"/>.</summary>
    Element,
}

/// <summary>The origin of a pointer or wheel action.</summary>
/// <param name="Kind">What the offsets are relative to.</param>
/// <param name="Element">The element, for <see cref="TestDriverOriginKind.Element"/>.</param>
public sealed record TestDriverOrigin(TestDriverOriginKind Kind, Element? Element = null);

/// <summary>One action of an input source at one tick, as testdriver-actions.js serializes it.</summary>
public sealed class TestDriverAction
{
    /// <summary>The WebDriver action type: <c>pause</c>, <c>keyDown</c>, <c>keyUp</c>, <c>pointerDown</c>, <c>pointerUp</c>, <c>pointerMove</c>, <c>pointerCancel</c> or <c>scroll</c>.</summary>
    public required string Type { get; init; }

    /// <summary>Milliseconds of virtual time the action takes; 0 when the sequence gave none.</summary>
    public double Duration { get; init; }

    /// <summary>The key of <c>keyDown</c>/<c>keyUp</c>: a character, or a WebDriver code point such as U+E007 for Enter.</summary>
    public string? Value { get; init; }

    /// <summary>The button of <c>pointerDown</c>/<c>pointerUp</c>: 0 primary, 1 auxiliary, 2 secondary.</summary>
    public int Button { get; init; }

    /// <summary>The x offset of <c>pointerMove</c> or <c>scroll</c>, CSS pixels from <see cref="Origin"/>.</summary>
    public double X { get; init; }

    /// <summary>The y offset of <c>pointerMove</c> or <c>scroll</c>, CSS pixels from <see cref="Origin"/>.</summary>
    public double Y { get; init; }

    /// <summary>The horizontal wheel delta of <c>scroll</c>.</summary>
    public double DeltaX { get; init; }

    /// <summary>The vertical wheel delta of <c>scroll</c>.</summary>
    public double DeltaY { get; init; }

    /// <summary>The contact width of a pen or touch <c>pointerDown</c> or <c>pointerMove</c>, CSS pixels; 0 when the sequence gave none.</summary>
    public double Width { get; init; }

    /// <summary>The contact height of a pen or touch action, CSS pixels; 0 when the sequence gave none.</summary>
    public double Height { get; init; }

    /// <summary>The pressure, 0 to 1, of a pen or touch action; 0 when the sequence gave none.</summary>
    public double Pressure { get; init; }

    /// <summary>The barrel pressure, -1 to 1, of a pen action.</summary>
    public double TangentialPressure { get; init; }

    /// <summary>The pen tilt around the Y axis in degrees.</summary>
    public double TiltX { get; init; }

    /// <summary>The pen tilt around the X axis in degrees.</summary>
    public double TiltY { get; init; }

    /// <summary>The pen twist in degrees.</summary>
    public double Twist { get; init; }

    /// <summary>Where <see cref="X"/> and <see cref="Y"/> are measured from.</summary>
    public TestDriverOrigin Origin { get; init; } = new(TestDriverOriginKind.Viewport);
}

/// <summary>An input source and its actions, one per tick.</summary>
/// <param name="Type">The source type: <c>none</c>, <c>key</c>, <c>pointer</c> or <c>wheel</c>.</param>
/// <param name="Id">The source's name.</param>
/// <param name="PointerType">For a pointer source: <c>mouse</c>, <c>pen</c> or <c>touch</c>; otherwise null.</param>
/// <param name="Actions">The actions, tick by tick.</param>
public sealed record TestDriverActionSource(string Type, string Id, string? PointerType, IReadOnlyList<TestDriverAction> Actions);

/// <summary>
/// What a test file's <c>test_driver</c> calls (testdriver.js) ask of the host. Every member runs on the page's event-loop thread and
/// returns a task the page sees as a promise: a returned task that completes fulfils it, an exception rejects it with that exception's
/// message. A member a host does not implement throws <see cref="NotSupportedException"/>, so a test that needs it fails at once.
/// </summary>
/// <remarks>The default implementation is <see cref="PageTestDriver"/>. A caller wraps or replaces it to answer in its own way.</remarks>
public interface ITestDriver
{
    /// <summary><c>test_driver.click</c>: a user's mouse click at a point of the viewport, after the page has scrolled the element into view.</summary>
    /// <param name="element">The element being clicked.</param>
    /// <param name="x">Viewport x of the click point, CSS pixels.</param>
    /// <param name="y">Viewport y of the click point, CSS pixels.</param>
    Task ClickAsync(Element element, double x, double y) => throw new NotSupportedException("click() is not implemented by this test driver.");

    /// <summary><c>test_driver.send_keys</c>: types <paramref name="keys"/> into the element (WebDriver "Element Send Keys"), focusing it first.</summary>
    /// <param name="element">The element to type into.</param>
    /// <param name="keys">Characters, and WebDriver key code points (U+E000 to U+E05D) for special keys.</param>
    Task SendKeysAsync(Element element, string keys) => throw new NotSupportedException("send_keys() is not implemented by this test driver.");

    /// <summary><c>test_driver.action_sequence</c> and <c>test_driver.Actions</c>: WebDriver "Perform Actions".</summary>
    /// <param name="sources">The input sources, each with one action per tick.</param>
    Task ActionSequenceAsync(IReadOnlyList<TestDriverActionSource> sources) => throw new NotSupportedException("action_sequence() is not implemented by this test driver.");

    /// <summary><c>test_driver.set_permission</c>.</summary>
    /// <param name="name">The permission's name from its descriptor, such as <c>geolocation</c>.</param>
    /// <param name="state">The state to set: <c>granted</c>, <c>denied</c> or <c>prompt</c>.</param>
    Task SetPermissionAsync(string name, string state) => throw new NotSupportedException("set_permission() is not implemented by this test driver.");

    /// <summary><c>test_driver.delete_all_cookies</c>.</summary>
    Task DeleteAllCookiesAsync() => throw new NotSupportedException("delete_all_cookies() is not implemented by this test driver.");

    /// <summary><c>test_driver.get_all_cookies</c> and <c>get_named_cookie</c>: the cookies the document's URL is sent, HttpOnly ones included.</summary>
    Task<IReadOnlyList<RecursiveAI.OneWebRuntime.Cookies.Cookie>> GetCookiesAsync() => throw new NotSupportedException("get_all_cookies() is not implemented by this test driver.");

    /// <summary>
    /// <c>test_driver.bless</c>: the page may act as though it had received user activation. Called before the test's action runs.
    /// The default completes at once.
    /// </summary>
    /// <param name="intent">What the page wants to do with the activation, as the test words it.</param>
    Task BlessAsync(string intent) => Task.CompletedTask;
}

/// <summary>
/// The text a runner serves as <c>/resources/testdriver-vendor.js</c> (the file testdriver.js leaves to the host) so that
/// <c>test_driver</c> calls reach the run's <see cref="ITestDriver"/>. testdriver.js and testdriver-actions.js stay unmodified.
/// </summary>
public static class TestDriverScript
{
    /// <summary>The script. It takes the host's entry point from the page's global, removes it from there, and sets the <c>test_driver_internal</c> members.</summary>
    public const string Source = """
        (function () {
          'use strict';
          var host = globalThis.__owrTestDriver;
          delete globalThis.__owrTestDriver;
          var internal = globalThis.test_driver_internal;
          if (typeof host !== 'function' || !internal) { return; }
          var send = function (op, args, elements) { return host(op, JSON.stringify(args), elements); };
          var noContext = function (context) {
            return context === null || context === undefined || context === window
              ? null : new Error('A browsing context other than the current one is not supported.');
          };
          internal.in_automation = true;
          internal.click = function (element, coords) {
            return send('click', { x: coords.x, y: coords.y }, [element]);
          };
          internal.send_keys = function (element, keys) {
            return send('sendKeys', { keys: String(keys) }, [element]);
          };
          internal.action_sequence = function (actions, context) {
            var bad = noContext(context);
            if (bad) { return Promise.reject(bad); }
            var elements = [];
            var json = JSON.stringify(actions, function (key, value) {
              if (value && typeof value === 'object' && value.nodeType === 1) {
                elements.push(value);
                return { element: elements.length - 1 };
              }
              return value;
            });
            return host('actionSequence', json, elements);
          };
          internal.set_permission = function (params, context) {
            var bad = noContext(context);
            if (bad) { return Promise.reject(bad); }
            return send('setPermission', { name: String(params.descriptor.name), state: String(params.state) }, []);
          };
          internal.delete_all_cookies = function (context) {
            var bad = noContext(context);
            if (bad) { return Promise.reject(bad); }
            return send('deleteAllCookies', {}, []);
          };
          internal.get_all_cookies = function (context) {
            var bad = noContext(context);
            if (bad) { return Promise.reject(bad); }
            return send('getCookies', {}, []).then(JSON.parse);
          };
          internal.get_named_cookie = function (name, context) {
            return internal.get_all_cookies(context).then(function (cookies) {
              var found = cookies.find(function (c) { return c.name === name; });
              if (!found) { throw new Error('no such cookie'); }
              return found;
            });
          };
          if (globalThis.test_driver) {
            globalThis.test_driver.bless = function (intent, action) {
              return send('bless', { intent: String(intent) }, []).then(function () {
                return typeof action === 'function' ? action() : null;
              });
            };
          }
        })();
        """;
}

// Receives the page's calls and hands them to the driver as typed requests. The page's arguments are parsed with limits: they come from
// script and are never trusted to be well formed.
internal static class TestDriverBridge
{
    private const int MaxSources = 64;
    private const int MaxActions = 20_000;

    internal static void Install(HeadlessPage page, ITestDriver driver)
    {
        JsRealm js = page.Script.Realm.Js;
        JsObject entry = js.NewFunction("__owrTestDriver", 3, (_, args) =>
        {
            Task task;
            try
            {
                task = Dispatch(js, driver, args);
            }
            catch (Exception e) when (e is not (JsException or JsLimitException))
            {
                task = Task.FromException(e);
            }
            return task is Task<string> text
                ? page.Script.Bridge.ToPromise(page.Script.Realm, text, static (_, s) => JsValue.FromString(s), TaskSource.UserInteraction)
                : page.Script.Bridge.ToPromise(page.Script.Realm, task, TaskSource.UserInteraction);
        });
        js.DefineData(js.Global, "__owrTestDriver", JsValue.FromObject(entry), JsAttributes.Writable | JsAttributes.Configurable);
    }

    private static Task Dispatch(JsRealm js, ITestDriver driver, ReadOnlySpan<JsValue> args)
    {
        string op = args.Length > 0 && args[0].IsString ? args[0].AsString : "";
        string json = args.Length > 1 && args[1].IsString ? args[1].AsString : "";
        List<Element> elements = Elements(js, args.Length > 2 ? args[2] : default);
        using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        JsonElement root = doc.RootElement;
        switch (op)
        {
            case "click":
                return driver.ClickAsync(Single(elements), Number(root, "x"), Number(root, "y"));
            case "sendKeys":
                return driver.SendKeysAsync(Single(elements), Text(root, "keys"));
            case "actionSequence":
                return driver.ActionSequenceAsync(Sources(root, elements));
            case "setPermission":
                return driver.SetPermissionAsync(Text(root, "name"), Text(root, "state"));
            case "deleteAllCookies":
                return driver.DeleteAllCookiesAsync();
            case "getCookies":
                return CookiesJsonAsync(driver);
            case "bless":
                return driver.BlessAsync(Text(root, "intent"));
            default:
                throw new NotSupportedException("Unknown test driver call '" + op + "'.");
        }
    }

    // The WebDriver serialization of cookies.
    private static async Task<string> CookiesJsonAsync(ITestDriver driver)
    {
        var list = new System.Text.Json.Nodes.JsonArray();
        foreach (RecursiveAI.OneWebRuntime.Cookies.Cookie c in await driver.GetCookiesAsync().ConfigureAwait(false))
        {
            var o = new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = c.Name, ["value"] = c.Value, ["path"] = c.Path, ["domain"] = c.HostOnly ? c.Domain : "." + c.Domain,
                ["secure"] = c.Secure, ["httpOnly"] = c.HttpOnly,
                ["sameSite"] = c.SameSite == RecursiveAI.OneWebRuntime.Cookies.CookieSameSite.Unspecified ? "Lax" : c.SameSite.ToString(),
            };
            if (c.Expires is { } expires)
            {
                o["expiry"] = expires.ToUnixTimeSeconds();
            }

            list.Add((System.Text.Json.Nodes.JsonNode)o);
        }

        return list.ToJsonString();
    }

    private static List<Element> Elements(JsRealm js, JsValue array)
    {
        var list = new List<Element>();
        if (array.AsObject is not { } arr)
        {
            return list;
        }
        int n = (int)Math.Min(js.ToNumber(js.Get(arr, "length")), 1024);
        for (int i = 0; i < n; i++)
        {
            JsValue item = js.Get(arr, i.ToString(CultureInfo.InvariantCulture));
            list.Add((item.AsObject as JsHostObject)?.Target as Element ?? throw new ArgumentException("An element argument was not an element."));
        }
        return list;
    }

    private static Element Single(List<Element> elements) => elements.Count == 1 ? elements[0] : throw new ArgumentException("Expected one element.");

    private static double Number(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : 0;

    private static string Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static List<TestDriverActionSource> Sources(JsonElement root, List<Element> elements)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("An action sequence is an array of input sources.");
        }
        var sources = new List<TestDriverActionSource>();
        int total = 0;
        foreach (JsonElement s in root.EnumerateArray())
        {
            if (sources.Count == MaxSources)
            {
                throw new ArgumentException("An action sequence may have at most " + MaxSources.ToString(CultureInfo.InvariantCulture) + " input sources.");
            }
            string? pointerType = s.TryGetProperty("parameters", out JsonElement p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("pointerType", out JsonElement pt) && pt.ValueKind == JsonValueKind.String ? pt.GetString() : null;
            var actions = new List<TestDriverAction>();
            if (s.TryGetProperty("actions", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement a in list.EnumerateArray())
                {
                    if (++total > MaxActions)
                    {
                        throw new ArgumentException("An action sequence may have at most " + MaxActions.ToString(CultureInfo.InvariantCulture) + " actions.");
                    }
                    actions.Add(Action(a, elements));
                }
            }
            sources.Add(new TestDriverActionSource(Text(s, "type"), Text(s, "id"), pointerType, actions));
        }
        return sources;
    }

    private static TestDriverAction Action(JsonElement a, List<Element> elements)
    {
        TestDriverOrigin origin = new(TestDriverOriginKind.Viewport);
        if (a.TryGetProperty("origin", out JsonElement o))
        {
            if (o.ValueKind == JsonValueKind.String)
            {
                origin = o.GetString() == "pointer" ? new(TestDriverOriginKind.PointerPosition) : new(TestDriverOriginKind.Viewport);
            }
            else if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("element", out JsonElement idx) && idx.TryGetInt32(out int i) && i >= 0 && i < elements.Count)
            {
                origin = new(TestDriverOriginKind.Element, elements[i]);
            }
        }
        return new TestDriverAction
        {
            Type = Text(a, "type"),
            Duration = Math.Max(0, Number(a, "duration")),
            Value = a.TryGetProperty("value", out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null,
            Button = (int)Number(a, "button"),
            X = Number(a, "x"),
            Y = Number(a, "y"),
            DeltaX = Number(a, "deltaX"),
            DeltaY = Number(a, "deltaY"),
            Width = Number(a, "width"),
            Height = Number(a, "height"),
            Pressure = Number(a, "pressure"),
            TangentialPressure = Number(a, "tangentialPressure"),
            TiltX = Number(a, "tiltX"),
            TiltY = Number(a, "tiltY"),
            Twist = Number(a, "twist"),
            Origin = origin,
        };
    }
}

/// <summary>
/// The default <see cref="ITestDriver"/>: clicks, key presses, pointer moves and wheel turns go through the page's <see cref="HeadlessPage.Input"/>,
/// each as a user-interaction task on the page's loop, and ticks that last take that long on the page's manual clock. It does mouse, pen
/// and touch pointers, the wheel and the keyboard; permissions are not supported and reject.
/// </summary>
/// <remarks>
/// A pointer move with a duration moves in one step at the start of its tick (no intermediate positions), then the tick waits.
/// Key code points follow WebDriver's table (U+E000 to U+E05D); modifier keys stay held until released by U+E000 or the end of the sequence.
/// </remarks>
public class PageTestDriver : ITestDriver
{
    private readonly HeadlessPage _page;

    /// <summary>Creates the driver over a page.</summary>
    /// <param name="page">The page whose input to drive.</param>
    public PageTestDriver(HeadlessPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        _page = page;
    }

    // A test may ask for input while the document is still being parsed; the page's layout exists once the root element has been
    // measured, as it would for a user acting on a partly parsed page.
    private PageInput Input
    {
        get
        {
            _ = _page.DomDocument.DocumentElement?.GetBoundingClientRect();
            return _page.Input;
        }
    }

    /// <inheritdoc/>
    public virtual Task SetPermissionAsync(string name, string state)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(state);
        if (_page.PermissionStore is not { } store)
        {
            throw new NotSupportedException("set_permission() needs the page's own permission store; the options named another.");
        }

        store.Set(name, state switch
        {
            "granted" => RecursiveAI.OneWebRuntime.Host.PermissionState.Granted,
            "prompt" => RecursiveAI.OneWebRuntime.Host.PermissionState.Prompt,
            _ => RecursiveAI.OneWebRuntime.Host.PermissionState.Denied,
        });
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public virtual Task DeleteAllCookiesAsync()
    {
        _page.Cookies.Clear();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public virtual Task<IReadOnlyList<RecursiveAI.OneWebRuntime.Cookies.Cookie>> GetCookiesAsync() =>
        Task.FromResult(_page.Cookies.GetCookies(_page.Url, new RecursiveAI.OneWebRuntime.Cookies.CookieContext(), _page.Clock.UtcNow));

    /// <inheritdoc/>
    public virtual Task BlessAsync(string intent) => OnUserTask(() => _page.Script.NotifyUserActivation());

    /// <inheritdoc/>
    public virtual Task ClickAsync(Element element, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(element);
        return OnUserTask(() => Input.ClickAt(x, y));
    }

    /// <inheritdoc/>
    public virtual async Task SendKeysAsync(Element element, string keys)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(keys);
        await OnUserTask(() =>
        {
            if (element is HTMLElement html)
            {
                html.Focus();
            }
            InputModifiers held = InputModifiers.None;
            var down = new List<string>();
            foreach (string key in KeyList(keys))
            {
                if (key == "\uE000")
                {
                    ReleaseAll(down, ref held);
                    continue;
                }
                string name = KeyName(key);
                InputModifiers mod = ModifierOf(name);
                if (mod != InputModifiers.None)
                {
                    held ^= mod;
                    if ((held & mod) != 0)
                    {
                        Input.KeyDown(name, held);
                        down.Add(name);
                    }
                    else
                    {
                        Input.KeyUp(name, held);
                        down.Remove(name);
                    }
                    continue;
                }
                Input.PressKey(name, held);
            }
            ReleaseAll(down, ref held);
        });
    }

    /// <inheritdoc/>
    public virtual async Task ActionSequenceAsync(IReadOnlyList<TestDriverActionSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var state = new Dictionary<string, SourceState>(StringComparer.Ordinal);
        int ticks = 0;
        foreach (TestDriverActionSource s in sources)
        {
            ticks = Math.Max(ticks, s.Actions.Count);
            state[s.Id] = new SourceState();
            if (s.Type == "pointer" && s.PointerType is "pen" or "touch")
            {
                // Pointer ids: 1 is the mouse; each pen or finger of the sequence gets the next.
                state[s.Id].Device = new PointerDevice(s.PointerType, ++_nextPointerId);
            }
        }
        var held = InputModifiers.None;
        for (int tick = 0; tick < ticks; tick++)
        {
            double duration = 0;
            var current = new List<(TestDriverActionSource Source, TestDriverAction Action)>();
            foreach (TestDriverActionSource s in sources)
            {
                if (tick < s.Actions.Count)
                {
                    current.Add((s, s.Actions[tick]));
                    duration = Math.Max(duration, s.Actions[tick].Duration);
                }
            }
            InputModifiers modifiers = held;
            await OnUserTask(() =>
            {
                foreach ((TestDriverActionSource source, TestDriverAction action) in current)
                {
                    Perform(source, action, state[source.Id], ref modifiers);
                }
            });
            held = modifiers;
            if (duration > 0)
            {
                await Delay(duration);
            }
        }
        // Keys and buttons still down at the end are released by the end of the sequence (WebDriver "Release Actions"), in reverse order.
        await OnUserTask(() =>
        {
            foreach (SourceState s in state.Values)
            {
                for (int i = s.Keys.Count - 1; i >= 0; i--)
                {
                    Input.KeyUp(s.Keys[i], InputModifiers.None);
                }
                for (int i = s.Buttons.Count - 1; i >= 0; i--)
                {
                    if (s.Device is { } device)
                    {
                        Input.Release(device, Button(s.Buttons[i]));
                    }
                    else
                    {
                        Input.ReleaseButton((PointerButton)s.Buttons[i]);
                    }
                }
            }
        });
    }

    private sealed class SourceState
    {
        public List<string> Keys { get; } = [];
        public List<int> Buttons { get; } = [];

        /// <summary>The pen or finger of a pen or touch source; null for the mouse and the other sources.</summary>
        public PointerDevice? Device { get; set; }
    }

    private int _nextPointerId = 1;

    private void Perform(TestDriverActionSource source, TestDriverAction action, SourceState state, ref InputModifiers modifiers)
    {
        PageInput input = Input;
        switch (action.Type)
        {
            case "pause":
                break;
            case "keyDown":
            {
                string name = KeyName(action.Value ?? "");
                InputModifiers mod = ModifierOf(name);
                modifiers |= mod;
                input.KeyDown(name, modifiers);
                state.Keys.Add(name);
                break;
            }
            case "keyUp":
            {
                string name = KeyName(action.Value ?? "");
                input.KeyUp(name, modifiers);
                modifiers &= ~ModifierOf(name);
                state.Keys.Remove(name);
                break;
            }
            case "pointerMove":
            {
                if (state.Device is { } moving)
                {
                    Describe(moving, action);
                    (double px, double py) = Resolve(action, moving.X, moving.Y);
                    input.MoveTo(moving, px, py, modifiers);
                    break;
                }
                (double x, double y) = Resolve(action, input);
                input.MoveTo(x, y, modifiers);
                break;
            }
            case "pointerDown":
                state.Buttons.Add(action.Button);
                if (state.Device is { } down)
                {
                    Describe(down, action);
                    input.Press(down, Button(action.Button), modifiers);
                    break;
                }
                input.PressButton(Button(action.Button), modifiers);
                break;
            case "pointerUp":
                state.Buttons.Remove(action.Button);
                if (state.Device is { } up)
                {
                    Describe(up, action);
                    input.Release(up, Button(action.Button), modifiers);
                    break;
                }
                input.ReleaseButton(Button(action.Button), modifiers);
                break;
            case "pointerCancel":
                state.Buttons.Clear();
                if (state.Device is { } canceled)
                {
                    input.Cancel(canceled);
                    break;
                }
                input.CancelPointer();
                break;
            case "scroll":
            {
                (double x, double y) = Resolve(action, input);
                input.Wheel(x, y, action.DeltaX, action.DeltaY, modifiers);
                break;
            }
            default:
                throw new NotSupportedException("The action type '" + action.Type + "' is not supported.");
        }
        _ = source;
    }

    // The contact properties a WebDriver pointer action carries become those of the pen or finger until the next action says otherwise.
    private static void Describe(PointerDevice device, TestDriverAction a)
    {
        device.Width = a.Width;
        device.Height = a.Height;
        device.Pressure = a.Pressure;
        device.TangentialPressure = a.TangentialPressure;
        device.TiltX = a.TiltX;
        device.TiltY = a.TiltY;
        device.Twist = a.Twist;
    }

    private static (double X, double Y) Resolve(TestDriverAction a, double currentX, double currentY) => a.Origin.Kind switch
    {
        TestDriverOriginKind.PointerPosition => (currentX + a.X, currentY + a.Y),
        TestDriverOriginKind.Element => ElementCentre(a),
        _ => (a.X, a.Y),
    };

    private static (double X, double Y) ElementCentre(TestDriverAction a)
    {
        DOMRect r = a.Origin.Element!.GetBoundingClientRect();
        return (r.X + (r.Width / 2) + a.X, r.Y + (r.Height / 2) + a.Y);
    }

    private static PointerButton Button(int b) => b switch { 1 => PointerButton.Auxiliary, 2 => PointerButton.Secondary, _ => PointerButton.Primary };

    private static (double X, double Y) Resolve(TestDriverAction a, PageInput input)
    {
        switch (a.Origin.Kind)
        {
            case TestDriverOriginKind.PointerPosition:
                return (input.PointerPosition.X + a.X, input.PointerPosition.Y + a.Y);
            case TestDriverOriginKind.Element:
            {
                // WebDriver: the centre of the element's in-view bounding box; the box is clipped to the viewport by the caller's scroll.
                DOMRect r = a.Origin.Element!.GetBoundingClientRect();
                return (r.X + (r.Width / 2) + a.X, r.Y + (r.Height / 2) + a.Y);
            }
            default:
                return (a.X, a.Y);
        }
    }

    // WebDriver key code points (§17.4.2 "Keyboard actions") to the UI Events key values.
    private static string KeyName(string value) => value switch
    {
        "\uE003" => "Backspace",
        "\uE004" => "Tab",
        "\uE005" => "Clear",
        "\uE006" or "\uE007" => "Enter",
        "\uE008" => "Shift",
        "\uE009" => "Control",
        "\uE00A" => "Alt",
        "\uE00B" => "Pause",
        "\uE00C" => "Escape",
        "\uE00D" => " ",
        "\uE00E" => "PageUp",
        "\uE00F" => "PageDown",
        "\uE010" => "End",
        "\uE011" => "Home",
        "\uE012" => "ArrowLeft",
        "\uE013" => "ArrowUp",
        "\uE014" => "ArrowRight",
        "\uE015" => "ArrowDown",
        "\uE016" => "Insert",
        "\uE017" => "Delete",
        "\uE03D" => "Meta",
        _ when value.Length == 1 && value[0] >= '\uE031' && value[0] <= '\uE03C' => "F" + ((value[0] - '\uE031') + 1).ToString(CultureInfo.InvariantCulture),
        _ => value,
    };

    private static InputModifiers ModifierOf(string key) => key switch
    {
        "Shift" => InputModifiers.Shift,
        "Control" => InputModifiers.Control,
        "Alt" => InputModifiers.Alt,
        "Meta" => InputModifiers.Meta,
        _ => InputModifiers.None,
    };

    private void ReleaseAll(List<string> down, ref InputModifiers held)
    {
        for (int i = down.Count - 1; i >= 0; i--)
        {
            held &= ~ModifierOf(down[i]);
            Input.KeyUp(down[i], held);
        }
        down.Clear();
        held = InputModifiers.None;
    }

    // Splits at code points: a surrogate pair is one key.
    private static IEnumerable<string> KeyList(string keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            yield return char.IsHighSurrogate(keys[i]) && i + 1 < keys.Length ? keys.Substring(i++, 2) : keys[i].ToString();
        }
    }

    // The completion sources run their continuations inline: completion happens on the page's thread, and a continuation handed to the
    // pool could queue its next task after the run had already found the page idle.
    // One user-interaction task on the page's loop; the returned task completes after the task and its microtasks ran.
    private Task OnUserTask(Action steps)
    {
        var done = new TaskCompletionSource();
        _page.Script.Loop.QueueTask(TaskSource.UserInteraction, () =>
        {
            try
            {
                steps();
                done.TrySetResult();
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        });
        return done.Task;
    }

    // Time passes on the page's manual clock, so a tick that lasts 100 ms lets 100 ms of timers run.
    private Task Delay(double milliseconds)
    {
        var done = new TaskCompletionSource();
        _page.Clock.Schedule(TimeSpan.FromMilliseconds(milliseconds), () => done.TrySetResult());
        return done.Task;
    }
}
