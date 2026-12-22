using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>
/// The <c>WindowProxy</c> of a browsing context (HTML §7.2.3): one object for the whole life of the context, standing for whichever <see cref="Window"/>
/// its active document has now. Hold it instead of a <see cref="Window"/> when a reference must survive navigation. In script the same holds:
/// the object a page sees as <c>window</c> keeps its identity, and after a navigation it answers for the new document's window.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
public sealed class WindowProxy
{
    internal WindowProxy(Navigable navigable)
    {
        Navigable = navigable;
    }

    /// <summary>The navigable this proxy belongs to.</summary>
    public Navigable Navigable { get; }

    /// <summary>The window of the active document; a different object after every cross-document navigation.</summary>
    public Window Window => Navigable.ActiveWindow;
}
