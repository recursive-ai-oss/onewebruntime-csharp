using System.Text.Json.Nodes;
using OneApp;
using OnePlatform;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.OneApp;

namespace RecursiveAI.OneWebRuntime.Samples;

/// <summary>
/// A OneApp window as an <see cref="IAppDriver"/>: the window's own input injector and the window's turns run by the caller, so every call has finished
/// when it returns a completed task. This is the code the sample hosts' <c>Settle</c>, <c>Pump</c>, <c>Click</c>, <c>Type</c> and <c>Press</c> hold, written
/// once for the tours and tests that run on both backends.
/// </summary>
internal sealed class WindowDriver(AppHost host, OneAppWebRuntime runtime, object shell, List<string> log, bool typeByKeys = false, Func<IReadOnlyList<string>>? shellLog = null) : IAppDriver
{
    private WebPage Web => runtime.Web;

    public Document Document => Web.Document;

    public IReadOnlyList<string> Log => log;

    public object? Shell => shell;

    public IReadOnlyList<string> ShellLog => shellLog?.Invoke() ?? [];

    public bool CanCapture => true;

    public Task SettleAsync()
    {
        Settle();
        return Task.CompletedTask;
    }

    private void Settle()
    {
        for (int i = 0; i < 6; i++)
        {
            host.Step(0);
            Web.RenderingOpportunity();
        }
    }

    public Task PumpAsync(Func<bool> done, int timeoutMilliseconds = 10_000)
    {
        long end = Environment.TickCount64 + timeoutMilliseconds;
        while (!done())
        {
            if (Environment.TickCount64 > end)
            {
                throw new TimeoutException("The page did not reach the expected state in " + timeoutMilliseconds + " ms.");
            }

            host.Step(5);
        }

        return Task.CompletedTask;
    }

    public Task PauseAsync(int milliseconds)
    {
        long end = Environment.TickCount64 + milliseconds;
        return PumpAsync(() => Environment.TickCount64 >= end, milliseconds + 10_000);
    }

    public async Task<T> AwaitAsync<T>(Task<T> task)
    {
        await PumpAsync(() => task.IsCompleted).ConfigureAwait(true);
        return task.GetAwaiter().GetResult();
    }

    public async Task AwaitAsync(Task task)
    {
        await PumpAsync(() => task.IsCompleted).ConfigureAwait(true);
        task.GetAwaiter().GetResult();
    }

    public JsonNode? Facts() => JsonNode.Parse(Evaluate("JSON.stringify(window.__facts())"));

    public string Evaluate(string expression) => Web.Script.Engine.ToDisplayString(Web.Script.Engine.Evaluate(expression));

    public void RunScript(string script) => Web.RunScript(script);

    public Task WaitForAsync(string expression, int timeoutMilliseconds = 10_000) =>
        PumpAsync(() => Evaluate("String(!!(" + expression + "))") == "true", timeoutMilliseconds);

    private int Id => host.Window.Id;

    private static (double X, double Y) Centre(Element element)
    {
        RecursiveAI.OneWebRuntime.Geometry.DOMRect r = element.GetBoundingClientRect();
        return (r.X + (r.Width / 2), r.Y + (r.Height / 2));
    }

    public Task ClickAsync(Element element)
    {
        (double x, double y) = Centre(element);
        return ClickAtAsync(x, y);
    }

    public Task ClickAtAsync(double x, double y)
    {
        var injector = host.Platform.Injector;
        injector.PointerMove(Id, (float)x, (float)y);
        injector.PointerButton(Id, MouseButton.Left, true);
        injector.PointerButton(Id, MouseButton.Left, false);
        Settle();
        return Task.CompletedTask;
    }

    public Task MoveToAsync(double x, double y)
    {
        host.Platform.Injector.PointerMove(Id, (float)x, (float)y);
        Settle();
        return Task.CompletedTask;
    }

    public Task HoverAsync(Element element)
    {
        (double x, double y) = Centre(element);
        return MoveToAsync(x, y);
    }

    public Task WheelAsync(double x, double y, double notches)
    {
        var injector = host.Platform.Injector;
        injector.PointerMove(Id, (float)x, (float)y);
        // The injector counts notches the other way: positive is up.
        injector.Wheel(Id, 0, (float)-notches);
        Settle();
        return Task.CompletedTask;
    }

    public Task DragAsync(double fromX, double fromY, double toX, double toY)
    {
        var injector = host.Platform.Injector;
        injector.PointerMove(Id, (float)fromX, (float)fromY);
        injector.PointerButton(Id, MouseButton.Left, true);
        for (int i = 1; i <= 4; i++)
        {
            injector.PointerMove(Id, (float)(fromX + ((toX - fromX) * i / 4)), (float)(fromY + ((toY - fromY) * i / 4)));
        }

        injector.PointerButton(Id, MouseButton.Left, false);
        Settle();
        return Task.CompletedTask;
    }

    public Task TypeAsync(string text)
    {
        var injector = host.Platform.Injector;
        if (!typeByKeys)
        {
            injector.Text(Id, text);
            Settle();
            return Task.CompletedTask;
        }

        foreach (char c in text)
        {
            (Key key, bool shift) = KeyOf(c);
            if (Web.Document.ActiveElement is RecursiveAI.OneWebRuntime.Html.HTMLInputElement or RecursiveAI.OneWebRuntime.Html.HTMLTextAreaElement)
            {
                // A text field takes the character as text that follows its key.
                injector.Key(Id, key, true);
                injector.Text(Id, c.ToString());
                injector.Key(Id, key, false);
                Settle();
            }
            else
            {
                // The keys go to the window's queue at once and the loop runs afterwards, as a fast typist's keystrokes arrive.
                if (shift)
                {
                    injector.Key(Id, Key.LeftShift, true);
                }

                injector.KeyPress(Id, key);
                if (shift)
                {
                    injector.Key(Id, Key.LeftShift, false);
                }

                host.Step(0);
            }
        }

        Settle();
        return Task.CompletedTask;
    }

    private static (Key Key, bool Shift) KeyOf(char c) => c switch
    {
        >= 'a' and <= 'z' => ((Key)((int)Key.A + (c - 'a')), false),
        >= 'A' and <= 'Z' => ((Key)((int)Key.A + (c - 'A')), true),
        >= '1' and <= '9' => ((Key)((int)Key.Digit1 + (c - '1')), false),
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

    public Task PressAsync(string key, params string[] modifiers)
    {
        var injector = host.Platform.Injector;
        Key[] held = [.. modifiers.Select(ModifierOf)];
        foreach (Key m in held)
        {
            injector.Key(Id, m, true);
        }

        injector.KeyPress(Id, KeyNamed(key));
        foreach (Key m in held.Reverse())
        {
            injector.Key(Id, m, false);
        }

        Settle();
        return Task.CompletedTask;
    }

    private static Key ModifierOf(string name) => name switch
    {
        "Control" => Key.LeftControl,
        "Shift" => Key.LeftShift,
        "Alt" => Key.LeftAlt,
        "Meta" => Key.LeftMeta,
        _ => throw new ArgumentException("Not a modifier: " + name),
    };

    // KeyboardEvent.key names are the enum's for the named keys; a letter names its key in either case.
    private static Key KeyNamed(string key) =>
        key.Length == 1 && char.IsLetter(key[0]) ? (Key)((int)Key.A + (char.ToUpperInvariant(key[0]) - 'A')) : Enum.Parse<Key>(key, ignoreCase: false);

    public void Capture(string path) => host.CaptureRasterized().SavePng(path);
}
