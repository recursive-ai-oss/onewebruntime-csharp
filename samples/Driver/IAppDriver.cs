using System.Text.Json.Nodes;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Corpus;

/// <summary>
/// A mounted corpus app as a tour or a test sees it. A OneApp window implements it with the window's own input and its loop run by the test; the
/// browser test host implements it with events dispatched in the page and the page's own loop. Every member is a task so the same source can run
/// where waiting means yielding to the page: the window's implementation finishes each call before it returns, so a caller may block on the
/// result there, and must <c>await</c> it in the browser.
/// </summary>
public interface IAppDriver
{
    /// <summary>The page's document.</summary>
    Document Document { get; }

    /// <summary>What the page and the C# handlers saw, in order: console output and one line per event.</summary>
    IReadOnlyList<string> Log { get; }

    /// <summary>The component the app's page is made of (the sample's <c>Shell</c>), whose members a test reads.</summary>
    object? Shell { get; }

    /// <summary>What the sample's C# handlers recorded, one line per event, for a sample whose component keeps such a log; otherwise empty.</summary>
    IReadOnlyList<string> ShellLog => [];

    /// <summary>True when <see cref="Capture"/> can write the window as an image (a OneApp window); false in the browser.</summary>
    bool CanCapture { get; }

    /// <summary>Lets frames, timers and promise jobs that are due run.</summary>
    Task SettleAsync();

    /// <summary>Runs the loop until <paramref name="done"/> holds.</summary>
    /// <param name="done">Checked after every turn.</param>
    /// <param name="timeoutMilliseconds">Real time to give up after.</param>
    /// <exception cref="TimeoutException">The condition did not hold in time.</exception>
    Task PumpAsync(Func<bool> done, int timeoutMilliseconds = 10_000);

    /// <summary>Lets the page run for at least this long (real time): between two clicks on one spot that must not count as a double click.</summary>
    Task PauseAsync(int milliseconds);

    /// <summary>Runs the loop until the task completes and returns its result; the task's exception is thrown.</summary>
    Task<T> AwaitAsync<T>(Task<T> task);

    /// <summary>Runs the loop until the task completes; the task's exception is thrown.</summary>
    Task AwaitAsync(Task task);

    /// <summary>What a user can see of the page, as <c>window.__facts()</c> reports it.</summary>
    JsonNode? Facts();

    /// <summary>Evaluates a script expression in the page and returns its string form.</summary>
    string Evaluate(string expression);

    /// <summary>Runs a classic script in the page.</summary>
    void RunScript(string script);

    /// <summary>Runs the loop until the script expression is the string <c>true</c>.</summary>
    Task WaitForAsync(string expression, int timeoutMilliseconds = 10_000);

    /// <summary>Moves the pointer to the centre of the element, presses and releases the primary button.</summary>
    Task ClickAsync(Element element);

    /// <summary>Moves the pointer to a point of the viewport (CSS pixels), presses and releases the primary button.</summary>
    Task ClickAtAsync(double x, double y);

    /// <summary>Moves the pointer to a point of the viewport (CSS pixels).</summary>
    Task MoveToAsync(double x, double y);

    /// <summary>Moves the pointer to the centre of the element.</summary>
    Task HoverAsync(Element element);

    /// <summary>Turns the wheel at a point, in notches of 48 CSS pixels (positive scrolls down).</summary>
    Task WheelAsync(double x, double y, double notches);

    /// <summary>Presses the button at one point, moves to another and releases it.</summary>
    Task DragAsync(double fromX, double fromY, double toX, double toY);

    /// <summary>Types text into the focused element.</summary>
    Task TypeAsync(string text);

    /// <summary>Presses and releases a key while modifiers are held.</summary>
    /// <param name="key">A <c>KeyboardEvent.key</c> value (<c>Enter</c>, <c>ArrowLeft</c>, <c>z</c>).</param>
    /// <param name="modifiers"><c>Control</c>, <c>Shift</c>, <c>Alt</c> or <c>Meta</c>.</param>
    Task PressAsync(string key, params string[] modifiers);

    /// <summary>Writes the window as a PNG (only when <see cref="CanCapture"/>).</summary>
    void Capture(string path);
}

/// <summary>One shared test of a corpus entry: its name and its body, which fails by throwing.</summary>
/// <param name="Name">The test's name.</param>
/// <param name="Run">The body; it gets a freshly mounted app.</param>
/// <param name="NativeOnly">True for a test that needs something only a OneApp window has (a host clock, pixels of the window).</param>
/// <param name="AllowedPageError">Text of the one page error the test provokes on purpose (an error boundary's report); the browser runner ignores errors containing it.</param>
public sealed record CorpusCase(string Name, Func<IAppDriver, Task> Run, bool NativeOnly = false, string? AllowedPageError = null);

/// <summary>A failed expectation of a shared corpus test.</summary>
public sealed class ExpectationException(string message) : Exception(message);

/// <summary>
/// The assertions the shared tests use, with the shapes and names of the usual test framework's so the test bodies read the same on either side
/// and need no framework in the browser.
/// </summary>
public static class Expect
{
    /// <summary>Fails unless the values are equal; two sequences (other than strings) are equal when their items are, in order.</summary>
    public static void Equal<T>(T expected, T actual)
    {
        if (expected is System.Collections.IEnumerable e && actual is System.Collections.IEnumerable a && expected is not string)
        {
            var left = e.Cast<object?>().ToArray();
            var right = a.Cast<object?>().ToArray();
            if (left.Length != right.Length || !left.Zip(right).All(p => ItemsEqual(p.First, p.Second)))
            {
                throw new ExpectationException("expected [" + string.Join(", ", left) + "] but was [" + string.Join(", ", right) + "]");
            }

            return;
        }

        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new ExpectationException("expected <" + expected + "> but was <" + actual + ">");
        }
    }

    private static bool ItemsEqual(object? x, object? y) =>
        x is System.Collections.IEnumerable ex && y is System.Collections.IEnumerable ey && x is not string
            ? ex.Cast<object?>().SequenceEqual(ey.Cast<object?>())
            : Equals(x, y);

    /// <summary>Fails unless the numbers are equal within the tolerance.</summary>
    public static void Equal(double expected, double actual, double tolerance)
    {
        if (Math.Abs(expected - actual) > tolerance)
        {
            throw new ExpectationException("expected <" + expected + "> within " + tolerance + " but was <" + actual + ">");
        }
    }

    /// <summary>Fails unless the sequences have the same items in the same order.</summary>
    public static void Equal<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        T[] e = [.. expected];
        T[] a = [.. actual];
        if (e.Length != a.Length || !e.SequenceEqual(a))
        {
            throw new ExpectationException("expected [" + string.Join(", ", e) + "] but was [" + string.Join(", ", a) + "]");
        }
    }

    /// <summary>Fails unless the condition holds.</summary>
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
        {
            throw new ExpectationException(message ?? "expected true");
        }
    }

    /// <summary>Fails unless the condition is false.</summary>
    public static void False(bool condition, string? message = null)
    {
        if (condition)
        {
            throw new ExpectationException(message ?? "expected false");
        }
    }

    /// <summary>Fails unless the value is null.</summary>
    public static void Null(object? value)
    {
        if (value is not null)
        {
            throw new ExpectationException("expected null but was <" + value + ">");
        }
    }

    /// <summary>Fails when the value is null.</summary>
    public static void NotNull(object? value)
    {
        if (value is null)
        {
            throw new ExpectationException("expected a value but was null");
        }
    }

    /// <summary>Fails unless both are the same object.</summary>
    public static void Same(object? expected, object? actual)
    {
        if (!ReferenceEquals(expected, actual))
        {
            throw new ExpectationException("expected the same instance");
        }
    }

    /// <summary>Fails unless the text contains the fragment (ordinal).</summary>
    public static void Contains(string fragment, string? text)
    {
        if (text is null || !text.Contains(fragment, StringComparison.Ordinal))
        {
            throw new ExpectationException("expected <" + text + "> to contain <" + fragment + ">");
        }
    }

    /// <summary>Fails unless the sequence has the item.</summary>
    public static void Contains<T>(T item, IEnumerable<T> items)
    {
        if (!items.Contains(item))
        {
            throw new ExpectationException("expected [" + string.Join(", ", items) + "] to contain <" + item + ">");
        }
    }

    /// <summary>Fails unless an item of the sequence satisfies the predicate.</summary>
    public static void Contains<T>(IEnumerable<T> items, Predicate<T> match)
    {
        if (!items.Any(i => match(i)))
        {
            throw new ExpectationException("no item of [" + string.Join(", ", items) + "] matched");
        }
    }

    /// <summary>Fails when the text contains the fragment (ordinal).</summary>
    public static void DoesNotContain(string fragment, string? text)
    {
        if (text is not null && text.Contains(fragment, StringComparison.Ordinal))
        {
            throw new ExpectationException("expected <" + text + "> not to contain <" + fragment + ">");
        }
    }

    /// <summary>Fails when the sequence has the item.</summary>
    public static void DoesNotContain<T>(T item, IEnumerable<T> items)
    {
        if (items.Contains(item))
        {
            throw new ExpectationException("expected [" + string.Join(", ", items) + "] not to contain <" + item + ">");
        }
    }

    /// <summary>Fails when an item of the sequence satisfies the predicate.</summary>
    public static void DoesNotContain<T>(IEnumerable<T> items, Predicate<T> match)
    {
        if (items.Any(i => match(i)))
        {
            throw new ExpectationException("an item of [" + string.Join(", ", items) + "] matched");
        }
    }

    /// <summary>Fails unless the text starts with the prefix (ordinal).</summary>
    public static void StartsWith(string prefix, string? text)
    {
        if (text is null || !text.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new ExpectationException("expected <" + text + "> to start with <" + prefix + ">");
        }
    }

    /// <summary>Fails unless the sequence is empty.</summary>
    public static void Empty<T>(IEnumerable<T> items)
    {
        if (items.Any())
        {
            throw new ExpectationException("expected an empty sequence but it had [" + string.Join(", ", items) + "]");
        }
    }

    /// <summary>Fails unless the text is empty.</summary>
    public static void Empty(string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            throw new ExpectationException("expected an empty string but was <" + text + ">");
        }
    }

    /// <summary>Fails unless the text matches the regular expression.</summary>
    public static void Matches(string pattern, string? text)
    {
        if (text is null || !System.Text.RegularExpressions.Regex.IsMatch(text, pattern))
        {
            throw new ExpectationException("expected <" + text + "> to match <" + pattern + ">");
        }
    }

    /// <summary>Fails unless the value is of the type; returns it.</summary>
    public static T IsType<T>(object? value) => value is T t ? t : throw new ExpectationException("expected " + typeof(T).Name + " but was " + (value?.GetType().Name ?? "null"));

    /// <summary>Fails unless the action throws an exception of the type (or one derived); returns it.</summary>
    public static T Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T e)
        {
            return e;
        }

        throw new ExpectationException("expected " + typeof(T).Name + " but nothing was thrown");
    }

    /// <summary>Fails unless the async action throws an exception of the type (or one derived); returns it.</summary>
    public static async Task<T> ThrowsAsync<T>(Func<Task> action)
        where T : Exception
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (T e)
        {
            return e;
        }

        throw new ExpectationException("expected " + typeof(T).Name + " but nothing was thrown");
    }
}

/// <summary>Waits the corpus samples share, written once over <see cref="IAppDriver"/>.</summary>
public static class AppDriverExtensions
{
    /// <summary>Lets the loop run, then until the script expression is truthy, then once more: how a step waits for a page that reports when it is quiet (<c>window.__idle()</c>).</summary>
    /// <param name="app">The app.</param>
    /// <param name="expression">A script expression; it is true when the page is quiet.</param>
    /// <param name="timeoutMilliseconds">Real time to give up after.</param>
    public static async Task WaitIdleAsync(this IAppDriver app, string expression = "window.__idle()", int timeoutMilliseconds = 15_000)
    {
        ArgumentNullException.ThrowIfNull(app);
        await app.SettleAsync().ConfigureAwait(true);
        await app.WaitForAsync(expression, timeoutMilliseconds).ConfigureAwait(true);
        await app.SettleAsync().ConfigureAwait(true);
    }
}
