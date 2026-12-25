using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Text;
using ElementNamespace = RecursiveAI.OneHtml.ElementNamespace;
using NodeKind = RecursiveAI.OneHtml.NodeKind;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Cssom;

// The resolved values of CSSOM §9, what getComputedStyle returns: longhands from the renderer or the cascade in their canonical form, and
// shorthands put back together from them (CSSOM §6.7.2). Where the specifications leave a form open it is the one observed in Chrome.
internal sealed partial class StyleHost
{
    /// <summary>The resolved value of a property; with <paramref name="computedOnly"/> the computed value (CSS Typed OM §3.1), which keeps percentages and <c>auto</c>.</summary>
    public string ResolvedValue(Element element, string? pseudo, string name, ComputedStyle style, bool computedOnly = false)
    {
        if (name.StartsWith("--", StringComparison.Ordinal))
        {
            return style.TryGetCustomProperty(name, out string v) ? v : string.Empty;
        }

        var reader = new Reader(this, element, pseudo, style, computedOnly);
        string value = reader.Get(name);
        return value.Length == 0 ? reader.Prefixed(name) : value;
    }

    // Writing a computed value out looks its name up and allocates, and one read of a resolved value asks for several. A ComputedStyle
    // never changes, so what it said once it says again; the entry goes when the style does.
    private readonly ConditionalWeakTable<ComputedStyle, Dictionary<string, string>> _written = [];

    internal string Written(ComputedStyle style, string name)
    {
        Dictionary<string, string> values = _written.GetValue(style, static _ => new(StringComparer.Ordinal));
        if (!values.TryGetValue(name, out string? value))
        {
            values[name] = value = style.GetComputedValue(name);
        }

        return value;
    }

    private readonly struct Reader(StyleHost host, Element element, string? pseudo, ComputedStyle style, bool computedOnly)
    {
        private string Computed(string name) => host.Written(style, name);

        public string Prefixed(string name)
        {
            if (BrowserProperties.Constants.TryGetValue(name, out string? constant))
            {
                return constant;
            }

            if (!BrowserProperties.Aliases.TryGetValue(name, out string? standard))
            {
                return string.Empty;
            }

            string value = Get(standard);
            if (standard == "border-spacing")
            {
                List<string> pair = CssStrings.SplitTopLevel(value, ' ');
                return name.Contains("horizontal", StringComparison.Ordinal) ? pair[0] : pair[^1];
            }

            return value;
        }

        public string Get(string name) =>
            PropertyTable.TryGet(name, out PropertyInfo? info)
                ? PropertyTable.ResolveAlias(info) is { IsShorthand: true } s ? Shorthand(s) : Longhand(PropertyTable.ResolveAlias(info))
                : string.Empty;

        public string Longhand(PropertyInfo info)
        {
            if (info.IsLogical && Physical(info.Name) is { } physical && PropertyTable.TryGet(physical, out PropertyInfo? mapped))
            {
                info = mapped;
            }

            string name = info.Name;

            // An animation or transition that drives the property decides its value (Web Animations 1 §4.4.18 / CSS Transitions: computed values include the animated ones).
            bool unsettled = false;
            if (!computedOnly && element.MNode.IsConnected && host._host.Services.Provider is IAnimationLayout animated
                // A value that takes a layout anyway is asked for as it stands: finding out whether it may be animated would cost more.
                && (unsettled = animated is not IStyleLayout kept || (IsUsedSize(name) && NeedsBox(name, Computed(name))) || host.MayBeAnimated(kept, element.MNode, pseudo, style, name))
                && animated.GetAnimatedValue(element.MNode, pseudo, name) is { } driven)
            {
                return driven;
            }

            // The renderer knows the used sizes, its own style sheet's defaults and the serialization of what it computes.
            string value = FromRenderer(name, unsettled) ?? Computed(name);
            if (value.Length == 0)
            {
                value = Used(name) ?? string.Empty;
            }

            if (value.Length == 0 && info.InitialKind == PropertyInitialKind.Value)
            {
                value = info.InitialText!;
            }

            if (value.Length == 0)
            {
                // Rows of the property table that give no initial value, and a prefixed name it lists on its own.
                value = name switch { "stop-color" => "rgb(0, 0, 0)", "stop-opacity" => "1", "-webkit-user-select" => Get("user-select"), _ => value };
            }

            value = Canonical(info, value);
            value = computedOnly ? value : Spelled(name, value);

            return name is "min-width" or "min-height" && !computedOnly && Computed(name) == "auto" ? MinimumAuto() : value;
        }

        // The forms Chrome reports where they differ from the value as written or computed (observed).
        private string Spelled(string name, string value) => name switch
        {
            // CSSOM "serialize a string": double quotes, however the sheet wrote it.
            "content" or "quotes" when value.Contains('\'') => DoubleQuoteStrings(value),
            "-webkit-line-clamp" when value == "auto" => "none",
            "box-sizing" when value == "content-box" && IsQuirksTextControl() => "border-box",
            "color-interpolation" or "color-interpolation-filters" => value.ToLowerInvariant(),
            "caret-color" when value == "auto" => Get("color"),
            _ when value == "currentcolor" && name != "color" && name.EndsWith("-color", StringComparison.Ordinal) => Get("color"),
            "justify-items" when value == "legacy" => "normal",
            // Chrome's initial value.
            "text-autospace" when value == "normal" => "no-autospace",
            "column-rule-width" or "row-rule-width" => value switch { "thin" => "1px", "medium" => "3px", "thick" => "5px", _ => value },
            "mask-border-slice" or "-webkit-mask-box-image-slice" when value == "0" => "0 fill",
            "ruby-position" when value == "alternate" => "over",
            "speak" when value == "auto" => "normal",
            "text-emphasis-position" when value == "over right" => "over",
            "offset-rotate" when value == "auto" => "auto 0deg",
            "view-transition-name" when value == "none" && element.ParentElement is null => "root",
            "cursor" => string.Join(", ", CssStrings.SplitTopLevel(value, ',')),
            "font-family" => QuoteFamilies(value),
            "stroke-width" or "stroke-dashoffset" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => value + "px",
            _ when name.Contains("-rule-inset", StringComparison.Ordinal) && value == "0" => "0px",
            _ when name.StartsWith("corner-", StringComparison.Ordinal) => value switch
            {
                "round" => "superellipse(1)",
                "squircle" => "superellipse(2)",
                "square" => "superellipse(infinity)",
                "bevel" => "superellipse(0)",
                "scoop" => "superellipse(-1)",
                "notch" => "superellipse(-infinity)",
                _ => value,
            },
            _ => value == "-0px" ? "0px" : value,
        };

        // HTML §15.3 "quirks mode" styles: inputs and text areas are sized by their border box. The renderer's style sheet lacks the rule.
        private bool IsQuirksTextControl() => element.LocalName is "input" or "textarea" && element.OwnerDocument?.CompatMode == "BackCompat"
            && style.GetSpecified("box-sizing").Origin != StyleOrigin.Author;

        private static string DoubleQuoteStrings(string value)
        {
            var result = new StringBuilder(value.Length);
            var text = new StringBuilder();
            for (int i = 0; i < value.Length;)
            {
                char quote = value[i];
                if (quote is not ('"' or '\''))
                {
                    result.Append(quote);
                    i++;
                    continue;
                }

                int end = i + 1;
                while (end < value.Length && value[end] != quote)
                {
                    end += value[end] == '\\' ? 2 : 1;
                }

                end = Math.Min(end, value.Length);
                text.Clear();
                for (int k = i + 1; k < end; k++)
                {
                    if (value[k] != '\\' || k + 1 >= end)
                    {
                        text.Append(value[k]);
                        continue;
                    }

                    // CSS Syntax §4.3.7 "consume an escaped code point".
                    int hex = ++k;
                    while (hex < end && hex - k < 6 && char.IsAsciiHexDigit(value[hex]))
                    {
                        hex++;
                    }

                    if (hex == k)
                    {
                        text.Append(value[k]);
                        continue;
                    }

                    int code = int.Parse(value.AsSpan(k, hex - k), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    text.Append(Rune.TryCreate(code, out Rune rune) && code != 0 ? rune.ToString() : "\uFFFD");
                    k = hex < end && value[hex] == ' ' ? hex : hex - 1;
                }

                result.Append(CssSerializer.SerializeString(text.ToString()));
                i = end + 1;
            }

            return result.ToString();
        }

        // CSSOM "serialize a font-family": a name that is more than one word is written as a string.
        private static string QuoteFamilies(string value) => string.Join(", ", CssStrings.SplitTopLevel(value, ',').Select(family =>
            family.Contains(' ') && family[0] is not ('"' or '\'') && !family.Contains('(') ? "\"" + family + "\"" : family));

        // CSS Sizing 4 §5: an automatic minimum size resolves to 0px where no box is generated, and stays auto on a box with an aspect ratio.
        private string MinimumAuto()
        {
            if (host._host.Layout is null)
            {
                return "auto";
            }

            if (IsWithoutBox())
            {
                return "0px";
            }

            return Computed("aspect-ratio") is not ("auto" or "") || IsFlexOrGridItem() ? "auto" : "0px";
        }

        private static bool IsBorderWidthOrStyle(string name) => name.StartsWith("border-", StringComparison.Ordinal)
            && !name.StartsWith("border-image-", StringComparison.Ordinal)
            && (name.EndsWith("-width", StringComparison.Ordinal) || name.EndsWith("-style", StringComparison.Ordinal));

        private static readonly System.Buffers.SearchValues<string> s_anyMath = System.Buffers.SearchValues.Create(["calc(", "calc-mix(", "min(", "max(", "clamp(", "sign(", "abs(", "round(", "mod(", "rem(", "pow(", "sqrt(", "hypot(", "exp(", "log(", "sin(", "cos(", "tan(", "progress("], StringComparison.Ordinal);

        // The properties whose resolved value is the used one (CSSOM §9), and those the renderer serializes as browsers do or computes from
        // its own default style sheet. Every other property is the cascade's computed value, which needs no layout.
        // The properties CSSOM §9 resolves to a used size or position where the element has a box.
        private static bool IsUsedSize(string name) => name is "width" or "height" or "margin-top" or "margin-right" or "margin-bottom"
            or "margin-left" or "padding-top" or "padding-right" or "padding-bottom" or "padding-left" or "top" or "right" or "bottom" or "left"
            or "transform-origin" or "perspective-origin" or "grid-template-columns" or "grid-template-rows";

        private string? FromRenderer(string name, bool unsettled)
        {
            string computed = Computed(name);
            bool layout = IsUsedSize(name) || name is "transform" or "min-width" or "min-height" or "line-height";

            // Of an image list or a cursor the renderer adds only the absolute form of its addresses.
            if (name is "background-image" or "mask-image" or "list-style-image" or "cursor" && !computed.Contains("url(", StringComparison.Ordinal))
            {
                return null;
            }

            // The renderer does not see properties registered by script.
            bool other = host.Registrations.Count == 0
                && (name is "display" or "float" or "font-family" or "word-spacing" or "outline-width" or "background-image" or "filter" or "backdrop-filter"
                        or "cursor" or "mask-image" or "list-style-image" or "text-wrap-mode" or "white-space-collapse" or "color" or "counter-increment" or "counter-reset" or "counter-set" or "fill" or "stroke"
                    || name.EndsWith("-color", StringComparison.Ordinal)
                    // The border attribute of a table or an image is the renderer's to apply.
                    || IsBorderWidthOrStyle(name));
            // A math function the cascade could not work out: the renderer, which knows the font and the box sizes, does.
            bool math = computed.AsSpan().ContainsAny(s_anyMath);
            // Asking the renderer lays the page out. Where it keeps the styles just read, most of what it would say is already in them.
            // An animation changes what other properties compute to (var(), inheritance).
            if (!math && !unsettled && !layout && other && !RendererAdds(name, computed))
            {
                return null;
            }

            // (The renderer also works out what the cascade left in a math function.)
            if (!math && !unsettled && layout && KeepsStyles && !NeedsBox(name, computed) && CascadeIsEnough(name, computed))
            {
                return name == "line-height" ? UsedLineHeight(computed) : null;
            }

            if (!layout && !other && !math)
            {
                return null;
            }

            string? used = Used(name);
            if (used is null)
            {
                return null;
            }

            // Where the renderer kept a function the cascade has worked out, or fell back to its generic family, the cascade is nearer.
            bool worse = computed.Length > 0
                && ((used.Contains("calc(", StringComparison.Ordinal) && !computed.Contains("calc(", StringComparison.Ordinal))
                    || (name == "font-family" && used == "serif" && computed != "serif")
                    || (math && used == "none"));
            return worse ? null : used;
        }

        private bool KeepsStyles => host._host.Seams.ResolvedStyles is null && host._host.CreatedLayout is IStyleLayout;

        // True when the renderer's answer may differ from the styles it keeps: it applies some attributes itself, makes addresses
        // absolute, blockifies, and writes some values as browsers do.
        private bool RendererAdds(string name, string computed)
        {
            if (!KeepsStyles || computed.Contains("url(", StringComparison.Ordinal))
            {
                return true;
            }

            return name switch
            {
                "display" => element.LocalName is "noscript" or "audio"
                    || ((computed.StartsWith("inline", StringComparison.Ordinal) || computed.StartsWith("table-", StringComparison.Ordinal))
                        && (IsOutOfFlow() || Computed("float") != "none" || IsFlexOrGridItem())),
                "float" => computed != "none" && IsOutOfFlow(),
                "filter" or "backdrop-filter" or "counter-increment" or "counter-reset" or "counter-set" => computed != "none",
                "text-wrap-mode" or "white-space-collapse" => element.LocalName is "input" or "textarea" or "select",
                "color" or "fill" or "stroke" => IsOtherColor(computed),
                // The border attribute of a table or an image is the renderer's to apply.
                _ when IsBorderWidthOrStyle(name) => element.LocalName is "img" or "table" or "tr" or "td" or "th" or "thead" or "tbody" or "tfoot" or "col" or "colgroup",
                // The renderer paints controls with border colors of its own.
                _ => name.EndsWith("-color", StringComparison.Ordinal) && (IsOtherColor(computed)
                    || (name.StartsWith("border-", StringComparison.Ordinal) && element.LocalName is "input" or "textarea" or "select" or "button")),
            };

            static bool IsOtherColor(string value) => !value.StartsWith("rgb", StringComparison.Ordinal) && value is not ("currentcolor" or "auto" or "none");
        }

        // CSSOM §9 "resolved value": these are the used value only for an element that has the box the property applies to, and
        // otherwise, or when the two are the same, the computed value, which takes no layout.
        private bool NeedsBox(string name, string computed)
        {
            // min-width and min-height are not used values at all (see MinimumAuto); line-height needs no box.
            if (name is "line-height" or "min-width" or "min-height" || IsWithoutBox())
            {
                return false;
            }

            return name switch
            {
                "transform" => computed != "none",
                "top" or "right" or "bottom" or "left" => Computed("position") != "static",
                "width" or "height" => !IsInlineBox(),
                "grid-template-columns" or "grid-template-rows" => Computed("display").EndsWith("grid", StringComparison.Ordinal),
                _ => true,
            };
        }

        // Without a box the value is the computed one. The cascade has it as it stands only for keywords, zero and percentages: it
        // computes math functions in rem or em alone as pixels, leaves units such as lh and dvh, and knows no width or height attributes.
        private bool CascadeIsEnough(string name, string computed) => name switch
        {
            "transform" => true,
            // The renderer knows that buttons among inputs keep a normal line height.
            "line-height" => element.LocalName != "input",
            "width" or "height" when element.HasAttribute(name) => false,
            _ => computed is "auto" or "none" or "0px" || computed.EndsWith('%'),
        };

        private bool IsWithoutBox() => Computed("display") is "none" or "contents"
            || (pseudo is "::before" or "::after" or ":before" or ":after" && Computed("content") is "none" or "normal")
            || host.IsInHiddenTree(element.MNode);

        // A box width and height do not apply to.
        private bool IsInlineBox() => Computed("display") == "inline" && !IsOutOfFlow() && Computed("float") == "none"
            && element.MNode.Namespace == ElementNamespace.Html
            && (pseudo is not (null or "") || element.LocalName is not ("img" or "video" or "canvas" or "iframe" or "embed" or "object" or "input" or "textarea" or "select" or "button" or "audio"))
            && !IsFlexOrGridItem();

        private string? UsedLineHeight(string computed)
        {
            bool percent = computed.EndsWith('%');
            if (!double.TryParse(computed.AsSpan(0, computed.Length - (percent ? 1 : 0)), NumberStyles.Float, CultureInfo.InvariantCulture, out double factor))
            {
                return null;
            }

            string size = Computed("font-size");
            return size.EndsWith("px", StringComparison.Ordinal) && double.TryParse(size.AsSpan(0, size.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double pixels)
                ? (pixels * (percent ? factor / 100 : factor)).ToString("0.####", CultureInfo.InvariantCulture) + "px"
                : null;
        }

        private bool IsOutOfFlow() => Computed("position") is "absolute" or "fixed";

        private bool IsFlexOrGridItem()
        {
            MutableNode n = pseudo is null or "" ? element.MNode.Parent : element.MNode;
            while (!n.IsNull)
            {
                if (n.Kind != NodeKind.Element)
                {
                    n = n.Host;
                    continue;
                }

                // Slotted into a tree this walk does not follow.
                if (pseudo is null or "" && n == element.MNode.Parent && !n.ShadowRoot.IsNull)
                {
                    return true;
                }

                string display = host._host.Wrap(n) is Element parent && host.GetComputedStyle(parent, null) is { } around ? host.Written(around, "display") : "";
                if (display != "contents")
                {
                    return display.EndsWith("flex", StringComparison.Ordinal) || display.EndsWith("grid", StringComparison.Ordinal);
                }

                n = n.Parent;
            }

            return false;
        }

        // The renderer knows the used sizes, its own style sheet's defaults and the serialization of what it computes.
        private string? Used(string name)
        {
            if (computedOnly)
            {
                return null;
            }

            string? used = host._host.Seams.ResolvedStyles?.GetResolvedValue(element, pseudo, name)
                ?? (element.MNode.IsConnected ? host._host.Layout?.GetResolvedValue(element.MNode, pseudo, name) : null);
            return used is { Length: > 0 } ? used : null;
        }

        private string Canonical(PropertyInfo info, string value)
        {
            string name = info.Name;
            if (name.StartsWith("border-", StringComparison.Ordinal) && name.EndsWith("-width", StringComparison.Ordinal) && name != "border-image-width")
            {
                // CSS Backgrounds 3 §4.1: a border with style none or hidden has a computed width of 0; keyword widths are thin 1px, medium 3px, thick 5px.
                string side = name[..^5] + "style";
                string borderStyle = (Used(side) ?? Computed(side)).Trim();
                value = borderStyle is "" or "none" or "hidden" ? "0px" : value switch { "thin" => "1px", "medium" => "3px", "thick" => "5px", _ => value };
            }

            // A plain pixel length is already in its final form (a very large one is written with an exponent).
            if (CssStrings.IsLengthProperty(name) && !IsPixels(value))
            {
                MediaFeatures f = host.Features;
                value = CssStrings.Normalize(CssStrings.ResolveLengths(value, style.FontSizePx, host.RootFontSize(), f.Width, f.Height), zeroToPx: true);
            }

            string syntax = info.Syntax ?? string.Empty;
            if (value == "0" && syntax.Contains("<length", StringComparison.Ordinal) && !syntax.Contains("<number", StringComparison.Ordinal))
            {
                value = "0px";
            }

            // CSS Color 4 §15 "serializing <color> values": a computed colour is written as rgb()/rgba() however it was written. Only a
            // value that is one colour is rewritten: keywords such as auto, and lists such as box-shadow, stay as they are.
            bool isColor = name == "color" || name.EndsWith("-color", StringComparison.Ordinal) || name is "fill" or "stroke"
                || syntax.Contains("<color>", StringComparison.Ordinal);
            if (isColor && value.Length > 0 && CssColor.TryParse(value, out CssColor color) && !color.IsCurrentColor && color.SystemName is null)
            {
                value = color.ToCss();
            }

            // CSS Color 4 §9.2: currentcolor computes to itself but resolves, for getComputedStyle, to the used colour.
            if (!computedOnly && value.Equals("currentcolor", StringComparison.OrdinalIgnoreCase) && name != "color")
            {
                return Get("color");
            }

            return value;
        }

        private static bool IsPixels(string value) =>
            value.EndsWith("px", StringComparison.Ordinal)
            && double.TryParse(value.AsSpan(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        // CSS Logical Properties 1 §4: the physical property a flow-relative one stands for, from the element's writing-mode and direction.
        private string? Physical(string name)
        {
            string mode = Computed("writing-mode");
            bool rtl = Computed("direction") == "rtl";
            bool vertical = mode.StartsWith("vertical", StringComparison.Ordinal) || mode.StartsWith("sideways", StringComparison.Ordinal);
            bool blocksFromRight = mode is "vertical-rl" or "sideways-rl";
            bool inlineDownward = (mode != "sideways-lr") != rtl;
            string Side(bool block, bool start) =>
                !vertical ? block ? start ? "top" : "bottom" : start != rtl ? "left" : "right"
                : block ? start == blocksFromRight ? "right" : "left" : start == inlineDownward ? "top" : "bottom";

            string[] p = name.Split('-');

            // Corners name the block side first, then the inline side.
            if (name.StartsWith("border-", StringComparison.Ordinal) && name.EndsWith("-radius", StringComparison.Ordinal) && p.Length == 4
                && p[1] is "start" or "end" && p[2] is "start" or "end")
            {
                string a = Side(true, p[1] == "start");
                string b = Side(false, p[2] == "start");
                (string v, string h) = a is "top" or "bottom" ? (a, b) : (b, a);
                return "border-" + v + "-" + h + "-radius";
            }

            var result = new List<string>(p.Length);
            for (int i = 0; i < p.Length; i++)
            {
                bool block = p[i] == "block";
                if (!block && p[i] != "inline")
                {
                    result.Add(p[i]);
                }
                else if (i + 1 < p.Length && p[i + 1] is "start" or "end")
                {
                    string side = Side(block, p[++i] == "start");
                    if (result is ["inset"])
                    {
                        result.Clear();
                    }

                    result.Add(side);
                }
                else if (name.EndsWith("size", StringComparison.Ordinal))
                {
                    // block-size, min-inline-size, contain-intrinsic-block-size: the block axis is the height unless the writing is vertical.
                    string dimension = block != vertical ? "height" : "width";
                    if (p[^1] == "size" && i == p.Length - 2)
                    {
                        result.Add(dimension);
                        i++;
                    }
                    else
                    {
                        return null;
                    }
                }
                else
                {
                    result.Add(block != vertical ? "y" : "x");
                }
            }

            return string.Join('-', result);
        }

        private string Initial(string longhand) =>
            PropertyTable.TryGet(longhand, out PropertyInfo? info) && info.InitialKind == PropertyInitialKind.Value
                ? Canonical(info, info.InitialText!)
                : string.Empty;

        public string Shorthand(PropertyInfo info)
        {
            string name = info.Name;
            string[] parts = info.Longhands;
            switch (name)
            {
                case "all":
                    return string.Empty;
                case "animation-delay":
                    // The animation shorthand sets this name itself; its start and end longhands are not filled in by the cascade.
                    return Computed(name) is { Length: > 0 } delay ? delay : "0s";
                case "background-position":
                    {
                        List<string> x = CssStrings.SplitTopLevel(Get(parts[0]), ',');
                        List<string> y = CssStrings.SplitTopLevel(Get(parts[1]), ',');
                        return string.Join(", ", x.Select((v, i) => v + " " + y[i % y.Count]));
                    }

                case "offset":
                    return Join(Values(["offset-path", "offset-distance", "offset-rotate"]));
                case "container":
                    return Get("container-type") is "normal" or "" ? Get("container-name") : Get("container-name") + " / " + Get("container-type");
                case "position-try":
                    return Get("position-try-order") is "normal" or "" ? Get("position-try-fallbacks") : Sparse(parts);
                case "text-box" when Get("text-box-trim") is "none" or "" && Get("text-box-edge") is "auto" or "":
                    return "normal";
                case "text-emphasis":
                    return Join(Values(parts));
                case "margin" or "padding" or "inset" or "border-width" or "border-style" or "border-color" or "scroll-margin"
                    or "scroll-padding" or "overflow-clip-margin":
                    return Box(Values(parts));
                case "border-radius":
                    return Radius(Values(["border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius"]));
                case "border" or "border-block" or "border-inline":
                    {
                        // One value only when every side agrees.
                        string[] sides = name == "border" ? ["border-top", "border-right", "border-bottom", "border-left"] : [name + "-start", name + "-end"];
                        string first = Get(sides[0]);
                        foreach (string side in sides)
                        {
                            if (Get(side) != first)
                            {
                                return string.Empty;
                            }
                        }

                        return first;
                    }

                case "border-top" or "border-right" or "border-bottom" or "border-left" or "border-block-start" or "border-block-end"
                    or "border-inline-start" or "border-inline-end":
                    return Join(Values([name + "-width", name + "-style", name + "-color"]));
                case "outline":
                    return Join([Get("outline-color"), Get("outline-style"), Get("outline-width")]);
                case "column-rule" or "row-rule":
                    return Join([.. Values([name + "-width", name + "-style", name + "-color"]).Where((v, i) => i != 1 || v != "none")]);
                case "rule":
                    return Get("column-rule") is var column && column == Get("row-rule") ? column : string.Empty;
                case "-webkit-text-stroke" or "flex" or "flex-flow":
                    return Join(Values(parts));
                case "font-synthesis":
                    {
                        string[] on = Values(parts);
                        string kept = string.Join(' ', parts.Where((_, i) => on[i] == "auto").Select(p => p["font-synthesis-".Length..]));
                        return kept.Length > 0 ? kept : "none";
                    }

                case "columns":
                    {
                        string set = string.Join(' ', Values(["column-width", "column-count"]).Where(v => v is not ("auto" or "")));
                        return set.Length > 0 ? set : "auto";
                    }

                case "timeline-trigger" when Get("timeline-trigger-name") is "none" or "":
                    return "none";
                case "timeline-trigger-range":
                    return Get("timeline-trigger-activation-range");
                case "background":
                    return Background();
                case "font":
                    return Font();
                case "white-space":
                    return (Get("white-space-collapse"), Get("text-wrap-mode")) switch
                    {
                        ("collapse", "wrap") => "normal",
                        ("collapse", "nowrap") => "nowrap",
                        ("preserve", "nowrap") => "pre",
                        ("preserve", "wrap") => "pre-wrap",
                        ("preserve-breaks", "wrap") => "pre-line",
                        ("break-spaces", "wrap") => "break-spaces",
                        var (collapse, wrap) => collapse + " " + wrap,
                    };
                case "text-align":
                    // The renderer computes this one under the shorthand's name.
                    // The renderer writes the side that match-parent came to.
                    return Computed("text-align-all") == "match-parent" && Used(name) == "left" ? "start" : Used(name) ?? Get("text-align-all");
                case "vertical-align":
                    {
                        if (Used(name) is { } aligned && aligned != "baseline")
                        {
                            return aligned;
                        }

                        string shift = Get("baseline-shift");
                        return shift is not ("0px" or "0" or "") ? shift : Get("alignment-baseline");
                    }

                case "box-shadow":
                    return Used(name) ?? (Get("box-shadow-offset") is "none" or "" ? "none" : Sparse(parts));
                case "text-decoration":
                    return Sparse(["text-decoration-line", "text-decoration-thickness", "text-decoration-style", "text-decoration-color"]);
                case "list-style":
                    return Join(Values(["list-style-position", "list-style-image", "list-style-type"]));
                case "transition":
                    return Layers(["transition-property", "transition-duration", "transition-timing-function", "transition-delay", "transition-behavior"], "all");
                case "animation":
                    return Layers(
                        ["animation-duration", "animation-timing-function", "animation-delay", "animation-iteration-count", "animation-direction", "animation-fill-mode", "animation-play-state", "animation-name"],
                        "none");
                case "mask":
                    return Sparse(parts);
                case "grid-area" or "grid-row" or "grid-column":
                    {
                        List<string> lines = [.. Values(parts)];
                        while (lines.Count > 1 && lines[^1] == "auto")
                        {
                            lines.RemoveAt(lines.Count - 1);
                        }

                        return string.Join(" / ", lines);
                    }

                case "grid-template" or "grid" or "grid-lanes":
                    return GridTemplate(name);
                case "line-clamp" or "-webkit-line-clamp":
                    return Get("max-lines") is "auto" or "none" or "" ? "none" : Sparse(parts);
                case "border-image" or "mask-border" or "-webkit-mask-box-image":
                    return Get(parts.Length > 0 ? parts[0] : name) is "none" ? "none" : Sparse(parts);
            }

            // The inset and corner shorthands of one value for all write it once.
            if ((name.Contains("rule-inset", StringComparison.Ordinal) || name.StartsWith("corner-", StringComparison.Ordinal) || name == "rule-width")
                && Values(parts) is { Length: > 1 } all && all.Distinct().Count() == 1)
            {
                return all[0];
            }

            // Two longhands for the two sides or axes of the same thing: one value when they agree.
            if (parts.Length == 2 && IsPair(parts[0], parts[1]))
            {
                string a = Get(parts[0]);
                string b = Get(parts[1]);
                return a == b ? a : a.Length == 0 || b.Length == 0 ? string.Empty : a + " " + b;
            }

            return Sparse(parts);
        }

        // CSS Grid 2 §7.4 and §7.8: "rows / columns", each row written after its area string when the grid names areas. The grid
        // shorthand has no form for both areas or an explicit grid and automatic tracks, and then reads as empty.
        private string GridTemplate(string name)
        {
            if (name == "grid" && (Get("grid-auto-flow") != "row" || Get("grid-auto-rows") != "auto" || Get("grid-auto-columns") != "auto"))
            {
                return string.Empty;
            }

            string areas = Get("grid-template-areas");
            string rows = Get("grid-template-rows");
            string columns = Get("grid-template-columns");
            if (areas is "none" or "")
            {
                return rows == "none" && columns == "none" ? "none" : rows + " / " + columns;
            }

            List<string> strings = CssStrings.SplitTopLevel(areas, ' ');
            List<string> tracks = CssStrings.SplitTopLevel(rows, ' ');
            var sb = new StringBuilder();
            int next = 0;
            foreach (string area in strings)
            {
                while (next < tracks.Count && tracks[next].StartsWith('['))
                {
                    sb.Append(tracks[next++]).Append(' ');
                }

                sb.Append(area).Append(' ');
                if (next < tracks.Count && tracks[next] != "none")
                {
                    sb.Append(tracks[next++]).Append(' ');
                }
            }

            while (next < tracks.Count && tracks[next].StartsWith('['))
            {
                sb.Append(tracks[next++]).Append(' ');
            }

            // Rows without a string, or a repetition, cannot be written this way.
            if ((next < tracks.Count && tracks[next] != "none") || rows.Contains("repeat(", StringComparison.Ordinal) || columns.Contains("repeat(", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            string written = sb.ToString().TrimEnd();
            return columns == "none" ? written : written + " / " + columns;
        }

        private static bool IsPair(string a, string b)
        {
            static string Neutral(string s) => s.Replace("-start", "-*", StringComparison.Ordinal).Replace("-end", "-*", StringComparison.Ordinal)
                .Replace("row-", "*-", StringComparison.Ordinal).Replace("column-", "*-", StringComparison.Ordinal)
                .Replace("align-", "*-", StringComparison.Ordinal).Replace("justify-", "*-", StringComparison.Ordinal);
            return Neutral(a) == Neutral(b)
                || (a.EndsWith("-x", StringComparison.Ordinal) && b.EndsWith("-y", StringComparison.Ordinal));
        }

        private string[] Values(string[] names)
        {
            var values = new string[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                values[i] = Get(names[i]);
            }

            return values;
        }

        // Every value, or nothing when one is unknown.
        private static string Join(string[] values) => Array.Exists(values, v => v.Length == 0) ? string.Empty : string.Join(' ', values);

        // CSSOM §6.7.2: the shortest form, which leaves out what has its initial value; the first longhand stands for "all initial".
        private string Sparse(string[] names)
        {
            var sb = new StringBuilder();
            string first = string.Empty;
            foreach (string longhand in names)
            {
                string v = Get(longhand);
                if (first.Length == 0)
                {
                    first = v;
                }

                if (v.Length > 0 && v != Initial(longhand))
                {
                    sb.Append(sb.Length > 0 ? " " : string.Empty).Append(v);
                }
            }

            return sb.Length > 0 ? sb.ToString() : first;
        }

        private static string Box(string[] v)
        {
            if (Array.Exists(v, s => s.Length == 0))
            {
                return string.Empty;
            }

            return v[1] != v[3] ? string.Join(' ', v)
                : v[0] != v[2] ? v[0] + " " + v[1] + " " + v[2]
                : v[0] != v[1] ? v[0] + " " + v[1]
                : v[0];
        }

        private static string Radius(string[] corners)
        {
            if (Array.Exists(corners, s => s.Length == 0))
            {
                return string.Empty;
            }

            var across = new string[4];
            var down = new string[4];
            for (int i = 0; i < 4; i++)
            {
                List<string> pair = CssStrings.SplitTopLevel(corners[i], ' ');
                across[i] = pair[0];
                down[i] = pair[^1];
            }

            string h = Box(across);
            string v = Box(down);
            return h == v ? h : h + " / " + v;
        }

        // Coordinated list properties (CSS Values 4 §3.3): one entry per layer of the first list, shorter lists repeating.
        private string Layers(string[] names, string allInitial)
        {
            List<string>[] lists = [.. Values(names).Select(v => CssStrings.SplitTopLevel(v, ','))];
            int lead = Math.Max(0, Array.FindIndex(names, n => n is "transition-property" or "animation-name"));
            var result = new StringBuilder();
            for (int layer = 0; layer < lists[lead].Count; layer++)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < names.Length; i++)
                {
                    string v = lists[i][layer % lists[i].Count];

                    // A delay after an omitted duration would read as the duration.
                    bool keep = v != (names[i].EndsWith("-delay", StringComparison.Ordinal) ? "0s" : Initial(names[i]))
                        || (names[i].EndsWith("-duration", StringComparison.Ordinal) && lists[Array.FindIndex(names, n => n.EndsWith("-delay", StringComparison.Ordinal))] is var delays
                            && delays[layer % delays.Count] != "0s");
                    // A duration of 0s is as good as none unless a delay follows it.
                    if (names[i] == "animation-duration" && v is "auto" or "0s")
                    {
                        keep = v == "0s" && lists[Array.IndexOf(names, "animation-delay")] is var later && later[layer % later.Count] != "0s";
                    }

                    if (v.Length > 0 && keep)
                    {
                        sb.Append(sb.Length > 0 ? " " : string.Empty).Append(v);
                    }
                }

                result.Append(layer > 0 ? ", " : string.Empty).Append(sb.Length > 0 ? sb.ToString() : allInitial);
            }

            return result.ToString();
        }

        private string Background()
        {
            List<string> images = CssStrings.SplitTopLevel(Get("background-image"), ',');
            string[] names = ["background-repeat", "background-attachment", "background-position", "background-size", "background-origin", "background-clip"];
            List<string>[] lists = [.. Values(names).Select(v => CssStrings.SplitTopLevel(v, ','))];
            var result = new StringBuilder();
            for (int layer = 0; layer < images.Count; layer++)
            {
                string At(int i) => lists[i][layer % lists[i].Count];
                result.Append(layer > 0 ? ", " : string.Empty);
                if (layer == images.Count - 1)
                {
                    result.Append(Get("background-color")).Append(' ');
                }

                result.Append(images[layer]).Append(' ').Append(At(0)).Append(' ').Append(At(1)).Append(' ').Append(At(2))
                    .Append(" / ").Append(At(3)).Append(' ').Append(At(4)).Append(' ').Append(At(5));
            }

            return result.ToString();
        }

        private string Font()
        {
            var sb = new StringBuilder();
            void Add(string value, string initial)
            {
                if (value.Length > 0 && value != initial)
                {
                    sb.Append(value).Append(' ');
                }
            }

            Add(Get("font-style"), "normal");
            Add(Get("font-variant-caps"), "normal");
            Add(Get("font-weight") is "400" ? "normal" : Get("font-weight"), "normal");
            // CSS Fonts 4 §2.3: the shorthand takes the width keywords, not percentages.
            string stretch = Get("font-stretch") switch
            {
                "50%" => "ultra-condensed",
                "62.5%" => "extra-condensed",
                "75%" => "condensed",
                "87.5%" => "semi-condensed",
                "100%" => "normal",
                "112.5%" => "semi-expanded",
                "125%" => "expanded",
                "150%" => "extra-expanded",
                "200%" => "ultra-expanded",
                var other => other,
            };
            Add(stretch, "normal");
            sb.Append(Get("font-size"));
            string line = Get("line-height");
            if (line is not ("normal" or ""))
            {
                sb.Append(" / ").Append(line);
            }

            return sb.Append(' ').Append(Get("font-family")).ToString();
        }
    }

    private double RootFontSize() =>
        _read is not null && !_read.Document.DocumentElement.IsNull
            ? _read.GetStyle(_read.Document.DocumentElement).FontSizePx
            : 16;
}
