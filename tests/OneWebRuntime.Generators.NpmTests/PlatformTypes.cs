#nullable enable
// The generated web API surface is its own part of the library. Until a project can reference it, these empty types stand in for the
// platform types Shoelace's declarations name (the elements, events and enums its members use), so the generated proxies can be compiled
// and their member surface checked. HTMLElement, FocusOptions, ValidityState, HTMLFormElement, HTMLButtonElement, HTMLLinkElement and
// the two event bases come from the sample project's PlatformStubs.cs, which this project links.
namespace RecursiveAI.OneWebRuntime.Animations
{
    public enum FillMode { None }
    public enum PlaybackDirection { Normal }
}

namespace RecursiveAI.OneWebRuntime.Cssom
{
    public enum ScrollBehavior { Auto }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public class Node { }
    public class Element : Node { }
    public class ChildNode { }
    public class DocumentFragment : Node { }
    public class MutationObserver { }
    public class MutationRecord { }
}

namespace RecursiveAI.OneWebRuntime.Events
{
    public class KeyboardEvent : Dom.Event { }
    public class MouseEvent : Dom.Event { }
}

namespace RecursiveAI.OneWebRuntime.Geometry
{
    public class DOMRect { }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public class HTMLDetailsElement : HTMLElement { }
    public class HTMLDivElement : HTMLElement { }
    public class HTMLImageElement : HTMLElement { }
    public class HTMLInputElement : HTMLElement { }
    public class HTMLOutputElement : HTMLElement { }
    public class HTMLSlotElement : HTMLElement { }
    public class HTMLTextAreaElement : HTMLElement { }
}

namespace RecursiveAI.OneWebRuntime.Observers
{
    public class ResizeObserverEntry { }
}

namespace RecursiveAI.OneWebRuntime.Svg
{
    public class SVGElement { }
    public class SVGCircleElement : SVGElement { }
}
