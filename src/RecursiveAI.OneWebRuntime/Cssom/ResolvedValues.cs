using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RecursiveAI.OneHtml.Css;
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

        if (!PropertyTable.TryGet(name, out PropertyInfo? info))
        {
            return string.Empty;
        }

        info = PropertyTable.ResolveAlias(info);
        var reader = new Reader(this, element, pseudo, style, computedOnly);
        return info.IsShorthand ? reader.Shorthand(info) : reader.Longhand(info);
    }

    private readonly struct Reader(StyleHost host, Element element, string? pseudo, ComputedStyle style, bool computedOnly)
    {
        private string Get(string name) =>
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
            if (!computedOnly && element.MNode.IsConnected && host._host.Services.Provider is IAnimationLayout animated
                && animated.GetAnimatedValue(element.MNode, pseudo, name) is { } driven)
            {
                return driven;
            }

            // The renderer knows the used sizes, its own style sheet's defaults and the serialization of what it computes.
            string value = FromRenderer(name) ?? style.GetComputedValue(name);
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
            if (name == "-webkit-line-clamp" && value == "auto")
            {
                value = "none";
            }

            return name is "min-width" or "min-height" && !computedOnly && style.GetComputedValue(name) == "auto" ? MinimumAuto(value) : value;
        }

        // CSS Sizing 4 §5: an automatic minimum size resolves to 0px where no box is generated, and stays auto on a box with an aspect ratio.
        private string MinimumAuto(string value)
        {
            if (host._host.Layout is null)
            {
                return value;
            }

            for (Element? e = element; e is not null; e = e.ParentElement)
            {
                if (host.GetComputedStyle(e, null)?.GetComputedValue("display") == "none")
                {
                    return "0px";
                }
            }

            return style.GetComputedValue("aspect-ratio") is "auto" or "" ? value : "auto";
        }

        private static readonly string[] s_math = ["calc(", "calc-mix(", "min(", "max(", "clamp(", "sign(", "abs(", "round(", "mod(", "rem(", "pow(", "sqrt(", "hypot(", "exp(", "log(", "sin(", "cos(", "tan(", "progress("];

        // The properties whose resolved value is the used one (CSSOM §9), and those the renderer serializes as browsers do or computes from
        // its own default style sheet. Every other property is the cascade's computed value, which needs no layout.
        private string? FromRenderer(string name)
        {
            string computed = style.GetComputedValue(name);
            bool layout = name is "width" or "height" or "margin-top" or "margin-right" or "margin-bottom" or "margin-left" or "padding-top"
                or "padding-right" or "padding-bottom" or "padding-left" or "top" or "right" or "bottom" or "left" or "transform" or "transform-origin"
                or "perspective-origin" or "grid-template-columns" or "grid-template-rows" or "min-width" or "min-height" or "line-height";

            // Of an image list or a cursor the renderer adds only the absolute form of its addresses.
            if (name is "background-image" or "mask-image" or "list-style-image" or "cursor" && !computed.Contains("url(", StringComparison.Ordinal))
            {
                return null;
            }

            // The renderer does not see properties registered by script.
            bool other = host.Registrations.Count == 0
                && (name is "display" or "float" or "font-family" or "word-spacing" or "outline-width" or "background-image" or "filter" or "backdrop-filter"
                        or "cursor" or "mask-image" or "list-style-image" or "text-wrap-mode" or "white-space-collapse" or "color" or "fill" or "stroke"
                    || name.EndsWith("-color", StringComparison.Ordinal));
            // A math function the cascade could not work out: the renderer, which knows the font and the box sizes, does.
            bool math = Array.Exists(s_math, f => computed.Contains(f, StringComparison.Ordinal));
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
                string borderStyle = style.GetComputedValue(name[..^5] + "style").Trim();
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
            string mode = style.GetComputedValue("writing-mode");
            bool rtl = style.GetComputedValue("direction") == "rtl";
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
                case "column-rule" or "row-rule" or "-webkit-text-stroke" or "flex":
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
                case "flex-flow":
                    return Sparse(parts);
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
                    return Used(name) ?? Get("text-align-all");
                case "vertical-align":
                    {
                        string shift = Get("baseline-shift");
                        return shift is "0px" or "0" or "" ? Get("alignment-baseline") : shift;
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
                    {
                        if (Get("grid-template-areas") is not ("none" or "")
                            || (name == "grid" && (Get("grid-auto-flow") != "row" || Get("grid-auto-rows") != "auto" || Get("grid-auto-columns") != "auto")))
                        {
                            return string.Empty;
                        }

                        string rows = Get("grid-template-rows");
                        string columns = Get("grid-template-columns");
                        return rows == "none" && columns == "none" ? "none" : rows + " / " + columns;
                    }

                case "line-clamp" or "-webkit-line-clamp":
                    return Get("max-lines") is "auto" or "none" or "" ? "none" : Sparse(parts);
                case "border-image" or "mask-border" or "-webkit-mask-box-image":
                    return Get(parts.Length > 0 ? parts[0] : name) is "none" ? "none" : Sparse(parts);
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
                List<string> pair = Split(corners[i], ' ');
                across[i] = pair[0];
                down[i] = pair[^1];
            }

            string h = Box(across);
            string v = Box(down);
            return h == v ? h : h + " / " + v;
        }

        // Splits at a separator outside parentheses and quotes.
        private static List<string> Split(string text, char separator)
        {
            var parts = new List<string>();
            int depth = 0;
            int start = 0;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\')
                {
                    i++;
                }
                else if (quote != '\0')
                {
                    quote = c == quote ? '\0' : quote;
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c is '(' or ')')
                {
                    depth += c == '(' ? 1 : -1;
                }
                else if (c == separator && depth == 0)
                {
                    parts.Add(text[start..i].Trim());
                    start = i + 1;
                }
            }

            parts.Add(text[start..].Trim());
            return parts;
        }

        // Coordinated list properties (CSS Values 4 §3.3): one entry per layer of the first list, shorter lists repeating.
        private string Layers(string[] names, string allInitial)
        {
            List<string>[] lists = [.. Values(names).Select(v => Split(v, ','))];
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
                    if (v.Length > 0 && keep && !(names[i] == "animation-duration" && v == "auto"))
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
            List<string> images = Split(Get("background-image"), ',');
            string[] names = ["background-repeat", "background-attachment", "background-position", "background-size", "background-origin", "background-clip"];
            List<string>[] lists = [.. Values(names).Select(v => Split(v, ','))];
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
            Add(Get("font-stretch") is "100%" ? "normal" : Get("font-stretch"), "normal");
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
        _snapshot is not null && !_snapshot.Document.DocumentElement.IsNull && _styles is not null
            ? _styles.GetStyle(_snapshot.Document.DocumentElement).FontSizePx
            : 16;
}
