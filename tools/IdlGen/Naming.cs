using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// The rules that turn Web IDL names into C# names. Pure functions with no model access, so every rule is a unit test.
/// The rules and their reasons are written down in <c>docs/naming.md</c>.
/// </summary>
internal static class Naming
{
    private static readonly HashSet<string> s_csharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long",
        "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
        "volatile", "while",
    };

    // Event types whose name is several words run together in the IDL attribute ("ondomcontentloaded"). The default rule only
    // upper-cases the first letter, so these list the readable C# name. Extend this table when the generator meets a new one.
    private static readonly Dictionary<string, string> s_eventNames = new(StringComparer.Ordinal)
    {
        ["afterprint"] = "AfterPrint", ["beforeprint"] = "BeforePrint", ["beforeunload"] = "BeforeUnload",
        ["beforeinput"] = "BeforeInput", ["beforematch"] = "BeforeMatch", ["beforetoggle"] = "BeforeToggle",
        ["canplay"] = "CanPlay", ["canplaythrough"] = "CanPlayThrough", ["contextlost"] = "ContextLost",
        ["contextmenu"] = "ContextMenu", ["contextrestored"] = "ContextRestored", ["copy"] = "Copy",
        ["cuechange"] = "CueChange", ["dblclick"] = "DoubleClick", ["domcontentloaded"] = "DOMContentLoaded",
        ["dragend"] = "DragEnd", ["dragenter"] = "DragEnter", ["dragleave"] = "DragLeave", ["dragover"] = "DragOver",
        ["dragstart"] = "DragStart", ["durationchange"] = "DurationChange", ["focusin"] = "FocusIn", ["focusout"] = "FocusOut",
        ["formdata"] = "FormData", ["gotpointercapture"] = "GotPointerCapture", ["hashchange"] = "HashChange",
        ["keydown"] = "KeyDown", ["keypress"] = "KeyPress", ["keyup"] = "KeyUp", ["languagechange"] = "LanguageChange",
        ["loadeddata"] = "LoadedData", ["loadedmetadata"] = "LoadedMetadata", ["loadend"] = "LoadEnd",
        ["loadstart"] = "LoadStart", ["lostpointercapture"] = "LostPointerCapture", ["messageerror"] = "MessageError",
        ["mousedown"] = "MouseDown", ["mouseenter"] = "MouseEnter", ["mouseleave"] = "MouseLeave", ["mousemove"] = "MouseMove",
        ["mouseout"] = "MouseOut", ["mouseover"] = "MouseOver", ["mouseup"] = "MouseUp", ["pagehide"] = "PageHide",
        ["pagereveal"] = "PageReveal", ["pageshow"] = "PageShow", ["pageswap"] = "PageSwap", ["pointercancel"] = "PointerCancel",
        ["pointerdown"] = "PointerDown", ["pointerenter"] = "PointerEnter", ["pointerleave"] = "PointerLeave",
        ["pointermove"] = "PointerMove", ["pointerout"] = "PointerOut", ["pointerover"] = "PointerOver",
        ["pointerrawupdate"] = "PointerRawUpdate", ["pointerup"] = "PointerUp", ["popstate"] = "PopState",
        ["ratechange"] = "RateChange", ["readystatechange"] = "ReadyStateChange", ["rejectionhandled"] = "RejectionHandled",
        ["scrollend"] = "ScrollEnd", ["scrollsnapchange"] = "ScrollSnapChange", ["scrollsnapchanging"] = "ScrollSnapChanging",
        ["securitypolicyviolation"] = "SecurityPolicyViolation", ["selectionchange"] = "SelectionChange",
        ["selectstart"] = "SelectStart", ["slotchange"] = "SlotChange", ["timeupdate"] = "TimeUpdate",
        ["touchcancel"] = "TouchCancel", ["touchend"] = "TouchEnd", ["touchmove"] = "TouchMove", ["touchstart"] = "TouchStart",
        ["transitioncancel"] = "TransitionCancel", ["transitionend"] = "TransitionEnd", ["transitionrun"] = "TransitionRun",
        ["transitionstart"] = "TransitionStart", ["unhandledrejection"] = "UnhandledRejection",
        ["visibilitychange"] = "VisibilityChange", ["volumechange"] = "VolumeChange", ["animationcancel"] = "AnimationCancel",
        ["animationend"] = "AnimationEnd", ["animationiteration"] = "AnimationIteration", ["animationstart"] = "AnimationStart",
        ["auxclick"] = "AuxClick", ["cancel"] = "Cancel", ["compositionend"] = "CompositionEnd",
        ["compositionstart"] = "CompositionStart", ["compositionupdate"] = "CompositionUpdate", ["fullscreenchange"] = "FullscreenChange",
        ["fullscreenerror"] = "FullscreenError", ["invalid"] = "Invalid", ["offline"] = "Offline", ["online"] = "Online",
        ["storage"] = "Storage", ["submit"] = "Submit", ["toggle"] = "Toggle", ["wheel"] = "Wheel",
    };

    // The spec-group namespace for an IDL file (by shortname without ".idl"). Anything not listed gets the PascalCase of the
    // shortname. Each entry exists so related files share one namespace and so unused groups can trim away as a unit.
    private static readonly Dictionary<string, string> s_groupOverrides = new(StringComparer.Ordinal)
    {
        ["dom"] = "Dom", ["dom-parsing"] = "Dom", ["DOM-Parsing"] = "Dom", ["selection-api"] = "Dom", ["css-shadow"] = "Dom", ["html"] = "Html",
        ["cssom"] = "Cssom", ["cssom-view"] = "Cssom", ["css-typed-om"] = "Cssom", ["css-conditional"] = "Cssom", ["css-conditional-5"] = "Cssom", ["css-cascade"] = "Cssom", ["css-cascade-6"] = "Cssom",
        ["css-nesting"] = "Cssom", ["css-animations"] = "Cssom", ["css-animations-2"] = "Cssom", ["css-transitions"] = "Cssom", ["css-transitions-2"] = "Cssom", ["css-properties-values-api"] = "Cssom", ["css-fonts-5"] = "Cssom",
        ["css-fonts"] = "Cssom", ["css-counter-styles"] = "Cssom", ["mediaqueries-5"] = "Cssom",
        ["uievents"] = "Events", ["pointerevents"] = "Events", ["touch-events"] = "Events", ["input-events"] = "Events",
        ["fetch"] = "Fetch", ["xhr"] = "Fetch", ["websockets"] = "Fetch", ["eventsource"] = "Fetch",
        ["url"] = "Url", ["encoding"] = "Encoding", ["streams"] = "Streams", ["compression"] = "Streams",
        ["storage"] = "Storage", ["webstorage"] = "Storage", ["IndexedDB"] = "IndexedDb", ["service-workers"] = "Workers",
        ["FileAPI"] = "Files", ["webcrypto"] = "Crypto", ["webcrypto-modern-algos"] = "Crypto", ["webcrypto-secure-curves"] = "Crypto", ["svg"] = "Svg", ["SVG"] = "Svg", ["SVG-animation"] = "Svg", ["svg-paths"] = "Svg", ["css-masking"] = "Svg",
        ["CSP"] = "Csp",
        ["cookiestore"] = "CookieStoreApi",
        ["web-animations"] = "Animations", ["web-animations-2"] = "Animations", ["css-font-loading"] = "Fonts", ["webidl"] = "Dom", ["console"] = "Console", ["hr-time"] = "Timing", ["navigation-timing"] = "Timing", ["resource-timing"] = "Timing", ["beacon"] = "Html", ["webdriver"] = "Html", ["screen-orientation"] = "Html", ["geolocation"] = "Html", ["fullscreen"] = "Html", ["requestidlecallback"] = "Html",
        ["performance-timeline"] = "Timing", ["paint-timing"] = "Timing", ["largest-contentful-paint"] = "Timing", ["layout-instability"] = "Timing", ["longtasks"] = "Timing", ["user-timing"] = "Timing", ["resize-observer"] = "Observers",
        ["intersection-observer"] = "Observers", ["mutation-observer"] = "Dom", ["clipboard-apis"] = "Clipboard", ["geometry"] = "Geometry",
        ["permissions"] = "Permissions",
        ["netinfo"] = "Device", ["savedata"] = "Device", ["device-memory"] = "Device", ["battery-status"] = "Device", ["vibration"] = "Device",
        ["scheduling-apis"] = "Scheduling", ["web-locks"] = "Locks", ["reporting"] = "Reporting", ["urlpattern"] = "Url", ["trusted-types"] = "TrustedTypes", ["trusted-types-stand-in"] = "TrustedTypes", ["speech-api"] = "Speech",
        ["screen-wake-lock"] = "Device", ["mediasession"] = "Media", ["mediacapture-streams"] = "Media", ["media-devices-stand-in"] = "Media", ["mediastream-recording"] = "Media", ["css-view-transitions"] = "ViewTransitions",
        ["media-source"] = "Media", ["media-capabilities"] = "Media", ["media-playback-quality"] = "Media",
    };

    /// <summary>The C# name of a member or method: the IDL name with its first letter upper-cased (<c>querySelector</c> → <c>QuerySelector</c>, <c>innerHTML</c> → <c>InnerHTML</c>).</summary>
    public static string MemberName(string idlName)
    {
        if (idlName.Length == 0)
        {
            throw new ArgumentException("empty IDL name", nameof(idlName));
        }
        if (idlName.Contains('-', StringComparison.Ordinal))
        {
            // CSSOM's dashed attributes (margin-top) become PascalCase words (MarginTop).
            return string.Concat(idlName.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
        }
        return char.ToUpperInvariant(idlName[0]) + idlName.Substring(1);
    }

    /// <summary>The C# name of an interface, dictionary, enum, callback or namespace: the IDL name unchanged (<c>HTMLElement</c> stays <c>HTMLElement</c>), so a web developer finds the type by its spec name.</summary>
    public static string TypeName(string idlName) => idlName;

    /// <summary>The C# name of a constant: <c>DOCUMENT_POSITION_PRECEDING</c> → <c>DocumentPositionPreceding</c>.</summary>
    public static string ConstantName(string idlName)
    {
        var sb = new StringBuilder(idlName.Length);
        foreach (var part in idlName.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            sb.Append(char.ToUpperInvariant(part[0]));
            sb.Append(part.AsSpan(1).ToString().ToLowerInvariant());
        }
        return sb.Length == 0 ? "_" : sb.ToString();
    }

    /// <summary>The C# name of an enumeration value: <c>"no-cors"</c> → <c>NoCors</c>, <c>"text/html"</c> → <c>TextHtml</c>, <c>""</c> → <c>Empty</c>, <c>"2d"</c> → <c>_2d</c>.</summary>
    public static string EnumMemberName(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var part in SplitWords(value))
        {
            bool allUpper = part.Length > 1 && part.All(c => !char.IsLetter(c) || char.IsUpper(c));
            sb.Append(char.ToUpperInvariant(part[0]));
            string rest = part.Substring(1);
            sb.Append(allUpper ? rest.ToLowerInvariant() : rest);
        }
        if (sb.Length == 0)
        {
            return "Empty";
        }
        return char.IsDigit(sb[0]) ? "_" + sb : sb.ToString();
    }

    /// <summary>The C# parameter name: the IDL name, with <c>@</c> when it is a C# keyword (<c>object</c> → <c>@object</c>).</summary>
    public static string ParameterName(string idlName) => s_csharpKeywords.Contains(idlName) ? "@" + idlName : idlName;

    /// <summary>Whether <paramref name="attr"/> is an event handler IDL attribute (Web IDL type <c>EventHandler</c> and its two variants, named <c>on…</c>).</summary>
    public static bool IsEventHandlerAttribute(IdlAttribute attr) =>
        !attr.IsStatic && attr.Name.StartsWith("on", StringComparison.Ordinal) && attr.Name.Length > 2 &&
        attr.Type.Kind == IdlTypeKind.Named && attr.Type.Name is "EventHandler" or "OnErrorEventHandler" or "OnBeforeUnloadEventHandler";

    /// <summary>The C# event name for an event handler attribute: <c>onclick</c> → <c>Click</c>, <c>onreadystatechange</c> → <c>ReadyStateChange</c>. When the result collides with another member of the type the generator appends <c>Event</c>.</summary>
    public static string EventName(string handlerAttributeName)
    {
        string type = handlerAttributeName.StartsWith("on", StringComparison.Ordinal) ? handlerAttributeName.Substring(2) : handlerAttributeName;
        return s_eventNames.TryGetValue(type, out var n) ? n : MemberName(type);
    }

    /// <summary>The event type string an event handler attribute listens for: <c>onclick</c> → <c>click</c>.</summary>
    public static string EventType(string handlerAttributeName) =>
        handlerAttributeName.StartsWith("on", StringComparison.Ordinal) ? handlerAttributeName.Substring(2) : handlerAttributeName;

    /// <summary>The C# namespace for the spec group of an IDL file, given its name with or without <c>.idl</c>.</summary>
    public static string GroupNamespace(string idlFileName)
    {
        string shortName = idlFileName.EndsWith(".idl", StringComparison.Ordinal) ? idlFileName.Substring(0, idlFileName.Length - 4) : idlFileName;
        string group = s_groupOverrides.TryGetValue(shortName, out var g) ? g : string.Concat(SplitWords(shortName).Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
        if (group.Length == 0 || char.IsDigit(group[0]))
        {
            group = "G" + group;
        }
        return "RecursiveAI.OneWebRuntime." + group;
    }

    private static IEnumerable<string> SplitWords(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0)
            {
                yield return sb.ToString();
                sb.Clear();
            }
        }
        if (sb.Length > 0)
        {
            yield return sb.ToString();
        }
    }

    /// <summary>Formats a number invariantly for generated text.</summary>
    internal static string Invariant(int n) => n.ToString(CultureInfo.InvariantCulture);
}
