using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// Reflection of content attributes in IDL attributes (HTML §2.6.1). The IDL marks plain reflection with <c>[Reflect]</c>,
/// <c>[ReflectURL]</c>, <c>[ReflectNonNegative]</c>, <c>[ReflectPositive]</c>, <c>[ReflectPositiveWithFallback]</c>,
/// <c>[ReflectDefault]</c> and <c>[ReflectRange]</c>; those attributes are emitted here as implementations over
/// <c>Html.Reflect</c>. Enumerated attributes are not marked in the IDL (their keywords live in prose), so they come from the table
/// below, transcribed from the content attribute definitions of the HTML Standard. <c>[ReflectSetter]</c> attributes keep a
/// hand-written getter and are not emitted.
/// </summary>
internal static class Reflection
{
    private const string R = "global::RecursiveAI.OneWebRuntime.Html.Reflect.";

    /// <summary>One enumerated attribute: the content attribute, its keywords, and the states for a missing and an invalid value.</summary>
    /// <param name="Content">The content attribute name.</param>
    /// <param name="Keywords">Canonical keywords; the IDL getter returns the canonical keyword (HTML "limited to only known values").</param>
    /// <param name="Missing">The IDL value when the attribute is absent; null for the IDL null of a nullable attribute.</param>
    /// <param name="Invalid">The IDL value for a value that matches no keyword; null for the IDL null; <c>"#missing"</c> for "same as missing".</param>
    /// <param name="Aliases">Keywords that map onto a canonical keyword (attribute value, canonical).</param>
    internal sealed record Enumerated(string Content, string[] Keywords, string? Missing, string? Invalid, (string, string)[]? Aliases = null);

    /// <summary>Enumerated attributes by <c>Interface.attribute</c>. Overrides of the generic rules live here, one row each.</summary>
    internal static readonly Dictionary<string, Enumerated> EnumeratedAttributes = new(StringComparer.Ordinal)
    {
        ["HTMLElement.dir"] = new("dir", ["ltr", "rtl", "auto"], "", ""),
        ["HTMLElement.enterKeyHint"] = new("enterkeyhint", ["enter", "done", "go", "next", "previous", "search", "send"], "", ""),
        ["HTMLElement.inputMode"] = new("inputmode", ["none", "text", "tel", "email", "url", "numeric", "decimal", "search"], "", ""),
        ["HTMLElement.writingSuggestions"] = new("writingsuggestions", ["true", "false"], "true", "true"),
        ["HTMLElement.popover"] = new("popover", ["auto", "manual", "hint"], null, "manual", [("", "auto")]),
        ["HTMLAnchorElement.referrerPolicy"] = ReferrerPolicy(),
        ["HTMLAreaElement.referrerPolicy"] = ReferrerPolicy(),
        ["HTMLImageElement.referrerPolicy"] = ReferrerPolicy(),
        ["HTMLIFrameElement.referrerPolicy"] = ReferrerPolicy(),
        ["HTMLLinkElement.referrerPolicy"] = ReferrerPolicy(),
        ["HTMLScriptElement.referrerPolicy"] = ReferrerPolicy(),
        ["HTMLImageElement.crossOrigin"] = CrossOrigin(),
        ["HTMLLinkElement.crossOrigin"] = CrossOrigin(),
        ["HTMLScriptElement.crossOrigin"] = CrossOrigin(),
        ["HTMLMediaElement.crossOrigin"] = CrossOrigin(),
        ["HTMLImageElement.decoding"] = new("decoding", ["sync", "async", "auto"], "auto", "auto"),
        ["HTMLImageElement.loading"] = new("loading", ["lazy", "eager"], "eager", "eager"),
        ["HTMLImageElement.fetchPriority"] = FetchPriority(),
        ["HTMLLinkElement.fetchPriority"] = FetchPriority(),
        ["HTMLScriptElement.fetchPriority"] = FetchPriority(),
        ["HTMLIFrameElement.loading"] = new("loading", ["lazy", "eager"], "eager", "eager"),
        ["HTMLMediaElement.loading"] = new("loading", ["lazy", "eager"], "eager", "eager"),
        ["HTMLFormElement.method"] = new("method", ["get", "post", "dialog"], "get", "get"),
        ["HTMLFormElement.enctype"] = FormEnctype(),
        ["HTMLInputElement.formMethod"] = new("formmethod", ["get", "post", "dialog"], "", "get"),
        ["HTMLInputElement.formEnctype"] = FormEnctypeAttr(),
        ["HTMLButtonElement.formMethod"] = new("formmethod", ["get", "post", "dialog"], "", "get"),
        ["HTMLButtonElement.formEnctype"] = FormEnctypeAttr(),
        ["HTMLButtonElement.type"] = new("type", ["submit", "reset", "button"], "submit", "submit"),
        ["HTMLOListElement.type"] = new("type", ["1", "a", "A", "i", "I"], "", ""),
        ["HTMLTrackElement.kind"] = new("kind", ["subtitles", "captions", "descriptions", "chapters", "metadata"], "subtitles", "metadata"),
        ["HTMLMediaElement.preload"] = new("preload", ["none", "metadata", "auto"], "metadata", "metadata", [("", "auto")]),
        ["HTMLDialogElement.closedBy"] = new("closedby", ["any", "closerequest", "none"], "auto", "auto"),
        ["HTMLButtonElement.popoverTargetAction"] = PopoverAction(),
        ["HTMLInputElement.popoverTargetAction"] = PopoverAction(),
        ["HTMLTableCellElement.scope"] = new("scope", ["row", "col", "rowgroup", "colgroup"], "", ""),
        ["HTMLLinkElement.as"] = new("as", ["fetch", "audio", "audioworklet", "document", "embed", "font", "frame", "iframe", "image", "json", "manifest", "object", "paintworklet", "report", "script", "serviceworker", "sharedworker", "style", "track", "video", "webidentity", "worker", "xslt"], "", ""),
        ["HTMLTemplateElement.shadowRootMode"] = new("shadowrootmode", ["open", "closed"], "", ""),
        ["HTMLTemplateElement.shadowRootSlotAssignment"] = new("shadowrootslotassignment", ["named", "manual"], "named", "named"),
        ["HTMLElement.autocapitalize"] = new("autocapitalize", ["none", "sentences", "words", "characters"], "", "sentences",
            [("off", "none"), ("on", "sentences")]),
    };

    /// <summary>Attributes whose limit is stated in the specification's prose rather than in the IDL: key, reflection kind, default.</summary>
    internal static readonly Dictionary<string, (string Kind, string Default)> ProseRules = new(StringComparer.Ordinal)
    {
        // HTML §4.10.5.? : size is limited to only non-negative numbers greater than zero with fallback.
        ["HTMLInputElement.size"] = ("ReflectPositiveWithFallback", "20"),
    };

    private static Enumerated ReferrerPolicy() =>
        new("referrerpolicy", ["", "no-referrer", "no-referrer-when-downgrade", "same-origin", "origin", "strict-origin", "origin-when-cross-origin", "strict-origin-when-cross-origin", "unsafe-url"], "", "");

    private static Enumerated CrossOrigin() => new("crossorigin", ["anonymous", "use-credentials"], null, "anonymous", [("", "anonymous")]);

    private static Enumerated FetchPriority() => new("fetchpriority", ["high", "low", "auto"], "auto", "auto");

    private static Enumerated FormEnctype() =>
        new("enctype", ["application/x-www-form-urlencoded", "multipart/form-data", "text/plain"], "application/x-www-form-urlencoded", "application/x-www-form-urlencoded");

    private static Enumerated FormEnctypeAttr() =>
        new("formenctype", ["application/x-www-form-urlencoded", "multipart/form-data", "text/plain"], "", "application/x-www-form-urlencoded");

    private static Enumerated PopoverAction() => new("popovertargetaction", ["toggle", "show", "hide"], "toggle", "toggle");

    /// <summary>
    /// Builds the accessor text for an attribute, or null when the attribute is not reflected (or not reflected by the generator).
    /// </summary>
    /// <param name="iface">The interface being emitted (the including interface for mixin members).</param>
    /// <param name="a">The attribute.</param>
    /// <param name="type">The mapped C# type.</param>
    public static string? Accessors(string iface, IdlAttribute a, string type)
    {
        if (a.IsStatic)
        {
            return null;
        }
        if (EnumeratedAttributes.TryGetValue(iface + "." + a.Name, out var e) && a.Type.Is("DOMString"))
        {
            return EnumeratedAccessors(e, a.Type.Nullable);
        }
        if (a.HasExtAttr("ReflectSetter"))
        {
            return null;
        }
        IdlExtAttr? reflect = null;
        foreach (var x in a.ExtAttrs)
        {
            if (x.Name is "Reflect" or "ReflectURL" or "ReflectNonNegative" or "ReflectPositive" or "ReflectPositiveWithFallback")
            {
                reflect = x;
                break;
            }
        }
        if (reflect is null)
        {
            return null;
        }
        string? prose = null;
        if (ProseRules.TryGetValue(iface + "." + a.Name, out var rule))
        {
            reflect = new IdlExtAttr(rule.Kind, ExtAttrForm.NoArgs, [], []);
            prose = rule.Default;
        }
        string content = reflect.Value ?? a.Name.ToLowerInvariant();
        string q = Quote(content);
        string? deflt = prose ?? a.GetExtAttr("ReflectDefault")?.Value;
        var range = a.GetExtAttr("ReflectRange");
        bool nonNeg = reflect.Name == "ReflectNonNegative";
        bool positive = reflect.Name == "ReflectPositive";
        bool fallback = reflect.Name == "ReflectPositiveWithFallback";
        string name = a.Type.Name;
        if (iface == "ElementInternals")
        {
            // ARIAMixin on ElementInternals holds the element's default ARIA values (HTML 4.13.7.1), not content attributes: the type keeps them.
            if (a.Type.Is("DOMString"))
            {
                return " { get => GetDefaultAria(" + q + "); set => SetDefaultAria(" + q + ", value); }";
            }
            if (a.Type.Is("Element"))
            {
                return " { get => GetDefaultAriaElement(" + q + "); set => SetDefaultAriaElement(" + q + ", value); }";
            }
            return a.Type.Name == "FrozenArray" && a.Type.Arguments[0].Is("Element")
                ? " { get => GetDefaultAriaElements(" + q + "); set => SetDefaultAriaElements(" + q + ", value); }"
                : null;
        }
        if (a.Type.Is("DOMTokenList"))
        {
            return " => " + R + "TokenList(this, " + q + ");";
        }
        if (a.Type.Is("DOMString") || a.Type.Is("USVString"))
        {
            if (reflect.Name == "ReflectURL")
            {
                return " { get => " + R + "GetUrl(this, " + q + "); set => " + R + "SetString(this, " + q + ", value); }";
            }
            if (a.Type.Nullable)
            {
                return " { get => " + R + "GetStringOrNull(this, " + q + "); set => " + R + "SetStringOrNull(this, " + q + ", value); }";
            }
            return " { get => " + R + "GetString(this, " + q + "); set => " + R + "SetString(this, " + q + ", value); }";
        }
        if (a.Type.Is("boolean"))
        {
            return " { get => " + R + "GetBool(this, " + q + "); set => " + R + "SetBool(this, " + q + ", value); }";
        }
        if (a.Type.Is("Element"))
        {
            return " { get => " + R + "GetElement(this, " + q + "); set => " + R + "SetElement(this, " + q + ", value); }";
        }
        if (a.Type.Name == "FrozenArray" && a.Type.Arguments[0].Is("Element"))
        {
            return " { get => " + R + "GetElements(this, " + q + "); set => " + R + "SetElements(this, " + q + ", value); }";
        }
        if (a.Type.Is("long") || a.Type.Is("unsigned long"))
        {
            bool unsigned = a.Type.Is("unsigned long");
            long d = deflt is null ? (nonNeg ? -1 : 0) : long.Parse(deflt, CultureInfo.InvariantCulture);
            long min = unsigned ? 0 : int.MinValue;
            long max = unsigned ? 2147483647 : int.MaxValue;
            bool clamp = false;
            if (range is not null && range.Values.Count == 2)
            {
                min = long.Parse(range.Values[0], CultureInfo.InvariantCulture);
                max = long.Parse(range.Values[1], CultureInfo.InvariantCulture);
                clamp = true;
            }
            string kind = nonNeg ? "NonNegative" : positive ? "Positive" : fallback ? "PositiveWithFallback" : clamp ? "Clamped" : unsigned ? "Unsigned" : "Signed";
            string args = q + ", " + d.ToString(CultureInfo.InvariantCulture) + "L, " + min.ToString(CultureInfo.InvariantCulture) + "L, " + max.ToString(CultureInfo.InvariantCulture) + "L, " + "global::RecursiveAI.OneWebRuntime.Html.Limit." + kind;
            string cast = unsigned ? "(uint)" : "(int)";
            return " { get => " + cast + R + "GetInteger(this, " + args + "); set => " + R + "SetInteger(this, " + q + ", value, " + args.Substring(q.Length + 2) + "); }";
        }
        if (a.Type.Is("double"))
        {
            string d = deflt ?? "0";
            if (!d.Contains('.', StringComparison.Ordinal))
            {
                d += ".0";
            }
            string kind = positive ? "Positive" : "Any";
            return " { get => " + R + "GetDouble(this, " + q + ", " + d + ", " + "global::RecursiveAI.OneWebRuntime.Html.Limit." + kind + "); set => " + R + "SetDouble(this, " + q + ", value, " + "global::RecursiveAI.OneWebRuntime.Html.Limit." + kind + "); }";
        }
        _ = name;
        _ = type;
        return null;
    }

    private static string EnumeratedAccessors(Enumerated e, bool nullable)
    {
        var kw = new StringBuilder("[");
        for (int i = 0; i < e.Keywords.Length; i++)
        {
            kw.Append(i == 0 ? "" : ", ").Append(Quote(e.Keywords[i]));
        }
        kw.Append(']');
        var al = new StringBuilder();
        if (e.Aliases is { Length: > 0 })
        {
            al.Append('[');
            for (int i = 0; i < e.Aliases.Length; i++)
            {
                al.Append(i == 0 ? "" : ", ").Append('(').Append(Quote(e.Aliases[i].Item1)).Append(", ").Append(Quote(e.Aliases[i].Item2)).Append(')');
            }
            al.Append(']');
        }
        else
        {
            al.Append("null");
        }
        string missing = e.Missing is null ? "null" : Quote(e.Missing);
        string invalid = e.Invalid is null ? "null" : Quote(e.Invalid);
        string q = Quote(e.Content);
        string getter = R + "GetEnumerated(this, " + q + ", " + kw + ", " + al + ", " + missing + ", " + invalid + ")";
        string cast = nullable ? "" : "!";
        return " { get => " + getter + cast + "; set => " + R + (nullable ? "SetStringOrNull" : "SetString") + "(this, " + q + ", value); }";
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
