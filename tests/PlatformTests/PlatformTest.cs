using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.PlatformTests;

/// <summary>
/// What a shared test needs from its host: a document with the stage markup below inside <c>#root</c>, and a way to let the host's event
/// loop run. The native tests and the browser tests supply one each; the test bodies are the same source compiled against either backend.
/// </summary>
public interface IPlatformFixture
{
    /// <summary>The document the test works on, fresh for each test.</summary>
    Document Document { get; }

    /// <summary>Lets queued tasks and microtasks of the host run.</summary>
    Task SettleAsync();
}

/// <summary>One shared test: a name, whether the native backend runs it too, and the body.</summary>
/// <param name="Name">The test's name, <c>area.what</c>.</param>
/// <param name="Native">False for a test that needs the page's own layout, style cascade or event loop.</param>
/// <param name="Run">The body; throws <see cref="CheckFailedException"/> (or any exception) to fail.</param>
public sealed record PlatformTest(string Name, bool Native, Func<IPlatformFixture, Task> Run);

/// <summary>A failed check.</summary>
public sealed class CheckFailedException(string message) : Exception(message);

/// <summary>Small assertions, so the tests need no test framework and run in the browser as they are.</summary>
public static class Check
{
    /// <summary>The stage markup every test starts from, inside <c>#root</c>.</summary>
    public const string Stage = "<div id=\"a\" class=\"x y\"><p id=\"p1\">one</p><p id=\"p2\">two</p></div>";

    /// <summary>Fails unless the value is true.</summary>
    public static void True(bool value, string what)
    {
        if (!value)
        {
            throw new CheckFailedException(what);
        }
    }

    /// <summary>Fails unless the two values are equal.</summary>
    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailedException(what + ": expected <" + expected + "> but was <" + actual + ">");
        }
    }

    // A collection expression would bind to Equal<T> and compare two lists by reference, so lists have their own name.
    /// <summary>Fails unless the two lists have the same items in the same order.</summary>
    public static void EqualList(IReadOnlyList<string> expected, IReadOnlyList<string> actual, string what) =>
        Equal(string.Join(" | ", expected), string.Join(" | ", actual), what);

    /// <summary>Fails unless both are the same object (identity: one C# instance per platform object).</summary>
    public static void Same(object? expected, object? actual, string what)
    {
        if (!ReferenceEquals(expected, actual))
        {
            throw new CheckFailedException(what + ": not the same instance");
        }
    }

    /// <summary>Fails unless the action throws.</summary>
    public static void Throws(Action action, string what)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            return;
        }
        throw new CheckFailedException(what + ": nothing was thrown");
    }
}
