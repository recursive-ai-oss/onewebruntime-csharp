using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// Maps the tag names of custom elements to the typed C# classes generated for them, so the object that stands for an element made from
/// markup, <c>createElement</c>, <c>innerHTML</c> or a script constructor is the typed proxy itself: one element, one C# instance, the
/// same one script sees (HTML §4.13 custom elements; the typed class is an <c>HTMLElement</c> subclass).
/// </summary>
/// <remarks>
/// <para>The generator registers every element class of a package from a module initializer, so a project only has to reference the
/// generated code. Registration is by tag name and process-wide; it is cheap and read-only once the app is running.</para>
/// <para>Threading: <see cref="Register"/> may be called from any thread; lookups are lock-free.</para>
/// </remarks>
public static class JsElementRegistry
{
    private static readonly Lock s_gate = new();
    private static Dictionary<string, Func<HTMLElement>> s_factories = new(StringComparer.Ordinal);

    /// <summary>Registers the class that stands for elements with <paramref name="tagName"/> (an HTML-namespace local name).</summary>
    /// <param name="tagName">The custom element name, such as <c>tab-container</c>.</param>
    /// <param name="create">Makes a new, unbound instance of the class: <c>() =&gt; new MyElement()</c>. The runtime binds it to the element.</param>
    /// <exception cref="ArgumentException"><paramref name="tagName"/> is empty.</exception>
    public static void Register(string tagName, Func<HTMLElement> create)
    {
        ArgumentException.ThrowIfNullOrEmpty(tagName);
        ArgumentNullException.ThrowIfNull(create);
        lock (s_gate)
        {
            var copy = new Dictionary<string, Func<HTMLElement>>(s_factories, StringComparer.Ordinal) { [tagName] = create };
            Volatile.Write(ref s_factories, copy);
        }
    }

    /// <summary>Whether a class is registered for <paramref name="tagName"/>.</summary>
    /// <param name="tagName">The element's local name.</param>
    public static bool IsRegistered(string tagName) => Volatile.Read(ref s_factories).ContainsKey(tagName);

    /// <summary>Makes an instance of the class registered for <paramref name="tagName"/>; false when there is none.</summary>
    internal static bool TryCreate(string tagName, out HTMLElement element)
    {
        if (Volatile.Read(ref s_factories).TryGetValue(tagName, out Func<HTMLElement>? create))
        {
            element = create();
            return true;
        }
        element = null!;
        return false;
    }
}
