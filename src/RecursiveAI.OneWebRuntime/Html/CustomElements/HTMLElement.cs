namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The custom element members of <c>HTMLElement</c> (HTML 4.13.7).</summary>
public partial class HTMLElement
{
    /// <summary>
    /// The custom element machinery of the document this element belongs to. Set by the document's DOM behaviour when it makes or binds the
    /// element's object; null for an object that belongs to no document.
    /// </summary>
    internal CustomElementsHost? CustomElementsHost { get; set; }

    /// <summary>
    /// Implements <c>attachInternals</c>: the element's <see cref="ElementInternals"/>, for a custom element class to take part in forms,
    /// validation, accessibility defaults and custom states. Throws <c>NotSupportedError</c> when the element is not a custom element or is
    /// still being created by a customized built-in, when its definition disables internals, or when internals were already attached.
    /// </summary>
    public virtual partial ElementInternals AttachInternals()
    {
        var host = CustomElementsHost ?? throw new System.InvalidOperationException("The element does not belong to a document.");
        return host.AttachInternals(this);
    }
}
