using System;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Element
    {
        /// <summary>
        /// Implements <c>customElementRegistry</c> (DOM §4.9): the registry the element's document uses for custom elements, or null when the
        /// document has no browsing context (no event loop).
        /// </summary>
        public virtual partial global::RecursiveAI.OneWebRuntime.Html.CustomElementRegistry? CustomElementRegistry => Ctx?.CustomElements?.Registry;
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Window
    {
        /// <summary>Implements <c>customElements</c> (HTML §4.13.4): the document's custom element registry.</summary>
        /// <exception cref="InvalidOperationException">The window's environment has no document.</exception>
        public virtual partial CustomElementRegistry CustomElements =>
            Scripting.Dom?.CustomElements?.Registry ?? throw new InvalidOperationException("This window has no document, so it has no custom element registry.");
    }
}
