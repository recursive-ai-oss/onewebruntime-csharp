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
        public virtual partial global::RecursiveAI.OneWebRuntime.Html.CustomElementRegistry? CustomElementRegistry => Ctx?.CustomElements?.RegistryOf(MNode);
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Document
    {
        /// <summary>Implements <c>customElementRegistry</c> (DOM §4.5): the document's registry; null for a document with no browsing context.</summary>
        public virtual partial global::RecursiveAI.OneWebRuntime.Html.CustomElementRegistry? CustomElementRegistry => Ctx?.CustomElements?.RegistryOf(MNode);
    }

    public partial class ShadowRoot
    {
        /// <summary>Implements <c>customElementRegistry</c> (DOM §4.8): the registry the root was given, else the document's.</summary>
        public virtual partial global::RecursiveAI.OneWebRuntime.Html.CustomElementRegistry? CustomElementRegistry => Ctx?.CustomElements?.RegistryOf(MNode);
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

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Document
    {
        /// <summary>Implements <c>getSelection()</c> (Selection API §7): the document's selection; null for a document with no browsing context.</summary>
        public virtual partial Selection? GetSelection() => Ctx.Loop is null ? null : Ctx.Selection;
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Window
    {
        /// <summary>Implements <c>getSelection()</c> (Selection API §7): the selection of the window's document.</summary>
        public virtual partial Dom.Selection? GetSelection() => Scripting.Dom?.Selection;
    }
}
