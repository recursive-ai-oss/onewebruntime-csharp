using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The names of event handler content attributes (HTML §8.1.8.1 "event handler content attributes"): <c>GlobalEventHandlers</c> on every
/// HTML and SVG element, and <c>WindowEventHandlers</c> on <c>body</c> and <c>frameset</c>. Only a name in these sets compiles as a
/// handler; any other <c>on…</c> attribute is an ordinary attribute.
/// </summary>
internal static class EventHandlerNames
{
    // GlobalEventHandlers and its partials in the app tier (HTML, UI Events' Pointer Events, CSS Animations/Transitions, Selection API).
    private static readonly HashSet<string> s_global = new(StringComparer.Ordinal)
    {
        "onabort", "onauxclick", "onbeforeinput", "onbeforematch", "onbeforetoggle", "onblur", "oncancel", "oncanplay", "oncanplaythrough",
        "onchange", "onclick", "onclose", "oncommand", "oncontextlost", "oncontextmenu", "oncontextrestored", "oncopy", "oncuechange", "oncut",
        "ondblclick", "ondrag", "ondragend", "ondragenter", "ondragleave", "ondragover", "ondragstart", "ondrop", "ondurationchange",
        "onemptied", "onended", "onerror", "onfocus", "onformdata", "oninput", "oninvalid", "onkeydown", "onkeypress", "onkeyup", "onload",
        "onloadeddata", "onloadedmetadata", "onloadstart", "onmousedown", "onmouseenter", "onmouseleave", "onmousemove", "onmouseout",
        "onmouseover", "onmouseup", "onpaste", "onpause", "onplay", "onplaying", "onprogress", "onratechange", "onreset", "onresize",
        "onscroll", "onscrollend", "onsecuritypolicyviolation", "onseeked", "onseeking", "onselect", "onslotchange", "onstalled", "onsubmit",
        "onsuspend", "ontimeupdate", "ontoggle", "onvolumechange", "onwaiting", "onwebkitanimationend", "onwebkitanimationiteration",
        "onwebkitanimationstart", "onwebkittransitionend", "onwheel",
        "ongotpointercapture", "onlostpointercapture", "onpointerdown", "onpointermove", "onpointerrawupdate", "onpointerup",
        "onpointercancel", "onpointerover", "onpointerout", "onpointerenter", "onpointerleave",
        "onanimationstart", "onanimationiteration", "onanimationend", "onanimationcancel",
        "ontransitionrun", "ontransitionstart", "ontransitionend", "ontransitioncancel",
        "onselectstart", "onselectionchange",
    };

    private static readonly HashSet<string> s_window = new(StringComparer.Ordinal)
    {
        "onafterprint", "onbeforeprint", "onbeforeunload", "onhashchange", "onlanguagechange", "onmessage", "onmessageerror", "onoffline",
        "ononline", "onpagehide", "onpagereveal", "onpageshow", "onpageswap", "onpopstate", "onrejectionhandled", "onstorage",
        "onunhandledrejection", "onunload",
    };

    // HTML §8.1.8.1: the GlobalEventHandlers a body element reflects to its Window ("window-reflecting body element event handler set").
    private static readonly HashSet<string> s_reflectedGlobal = new(StringComparer.Ordinal)
    {
        "onblur", "onerror", "onfocus", "onload", "onresize", "onscroll",
    };

    /// <summary>Whether <paramref name="attribute"/> is an event handler content attribute of an element with the given local name.</summary>
    /// <param name="attribute">The attribute's local name.</param>
    /// <param name="elementName">The element's local name.</param>
    public static bool IsContentAttribute(string attribute, string elementName) =>
        s_global.Contains(attribute) || (elementName is "body" or "frameset" && s_window.Contains(attribute));

    /// <summary>Whether a body or frameset element forwards the handler for <paramref name="type"/> to its Window (HTML §8.1.8.1 "determine the target of an event handler").</summary>
    /// <param name="type">The event type, without <c>on</c>.</param>
    public static bool IsWindowReflecting(string type)
    {
        string name = "on" + type;
        return s_window.Contains(name) || s_reflectedGlobal.Contains(name);
    }
}
