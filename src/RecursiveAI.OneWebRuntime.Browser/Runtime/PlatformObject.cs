using System;
using System.Runtime.InteropServices.JavaScript;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// Base class of every web platform object in the browser backend: a C# object standing for one object of the page the program runs in.
/// The object is the page's own DOM node, event or style declaration; nothing is copied. Each live page object has one C# instance,
/// so <see cref="object.ReferenceEquals(object, object)"/> and script's <c>===</c> agree for as long as the C# object is reachable.
/// </summary>
/// <remarks>
/// Threading: the browser runs managed code and script on one thread; platform objects are used on it only.
/// The same type exists in the engine package for native hosts; app code written against one compiles against the other.
/// </remarks>
public abstract class PlatformObject
{
    private JSObject? _handle;

    /// <summary>Creates the object; the runtime attaches the page object after the factory made it.</summary>
    protected PlatformObject()
    {
    }

    /// <summary>
    /// The names of the object's supported named properties, for interfaces with a named property getter. Always empty here: the page answers
    /// named lookups itself.
    /// </summary>
    public virtual System.Collections.Generic.IReadOnlyList<string> SupportedPropertyNames => [];

    /// <summary>The page object this C# object stands for.</summary>
    internal JSObject Handle => _handle ?? throw new InvalidOperationException(GetType().Name + " has no page object: it was not made by the runtime or constructed from script.");

    internal void Attach(JSObject handle) => _handle = handle;
}
