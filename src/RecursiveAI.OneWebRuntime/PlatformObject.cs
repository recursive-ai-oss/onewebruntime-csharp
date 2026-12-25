using System;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// Base class of every web platform object: every type generated from a Web IDL interface derives from it, directly or through its
/// parent interface. A platform object is one C# instance for its whole life; each realm that sees it creates one script wrapper for
/// it, cached for as long as the object lives, so <c>el === el</c> in script and <see cref="object.ReferenceEquals"/> in C# describe the
/// same fact. Script-side expando properties live on that wrapper.
/// </summary>
/// <remarks>
/// Threading: platform objects belong to the event-loop thread of their document and are not thread-safe. The class carries no state of
/// its own beyond the reference to its script object (see <see cref="Hosting.WebRealm.Wrap"/>); identity comes from the instance.
/// A copy made with <see cref="object.MemberwiseClone"/> is another object with a script object of its own, but it carries the
/// reference and so keeps the original and the original's script engine in memory until the copy is wrapped or dropped.
/// </remarks>
public abstract class PlatformObject
{
    // The script object in the page's own world, set once by WebRealm.Keep, and who may hand it out: the agent whose page realms share it,
    // or the one realm of no document that made it. Read it only
    // through WebRealm: any other realm would give its script objects of another origin or of an isolated world.
    //
    // The reference is strong on purpose. Script can link wrappers through objects that hold one another in .NET (an element and its class list),
    // and with the wrappers only in weak tables the collector needs one pass over every table per link, quadratic time with all threads stopped.
    // It also means a platform object must not be kept in a static field: it would keep the first page that saw it, and give it to later ones.
    internal object? WrapperGroup;

    internal RecursiveAI.OneEcma.JsHostObject? Wrapper;

    /// <summary>Creates the object.</summary>
    protected PlatformObject()
    {
        // A C# custom element class is constructed while the registry is making its element: the object binds itself to that element
        // before the class's own constructor body runs (HTML 3.2.8.1, the step where the HTMLElement constructor returns the element).
        Html.ElementConstruction.Intercept(this);
    }

    /// <summary>
    /// The names of the object's supported named properties, for interfaces with a named property getter (Web IDL "supported property names"): script
    /// sees them as own properties, in this order. Empty unless the behaviour overrides it.
    /// </summary>
    public virtual System.Collections.Generic.IReadOnlyList<string> SupportedPropertyNames => [];

    /// <summary>
    /// The custom elements machinery whose reactions bracket (HTML 4.13.6) the generated members with <c>[CEReactions]</c> open around their
    /// behaviour; null (the default) when the object has no document, or its document has no custom element registry yet, which costs a call and a
    /// null check.
    /// </summary>
    internal virtual Html.CustomElementsHost? ReactionHost => null;
}
