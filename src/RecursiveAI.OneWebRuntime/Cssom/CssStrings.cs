using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RecursiveAI.OneHtml.Css;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// Text rules shared by the CSSOM classes: serializing a CSS value the way <c>cssText</c> shows it (CSSOM §6.7.2 "serialize a CSS value"),
/// property-name conversions, and the limits on what script may hand in.
/// </summary>
internal static class CssStrings
{
    /// <summary>Text over this many UTF-16 units handed to a CSSOM setter or <c>replaceSync</c> is refused (a typed error, never a truncated parse).</summary>
    public const int MaxTextLength = 16 * 1024 * 1024;

    /// <summary>
    /// The serialization of a declaration value: whitespace collapsed, a space after each top-level comma, hex colours as <c>rgb()</c>,
    /// and a lone keyword in lower case when the property takes keywords only. Custom property values are kept as written, trimmed.
    /// </summary>
    /// <param name="property">The lower-cased property name.</param>
    /// <param name="value">The parsed value.</param>
    public static string SerializeValue(string property, ComponentValueList value)
    {
        if (property.StartsWith("--", StringComparison.Ordinal))
        {
            return value.Raw.ToString().Trim();
        }

        string text = ZeroUnits(property, Normalize(CssSerializer.Serialize(value).Trim(), TakesLength(property)));
        if (IsSingleIdent(text) && KeywordsOnly(property))
        {
            text = text.ToLowerInvariant();
        }

        return text;
    }

    // Observed in Chrome: a number is read with at most seven digits after the point, then written with six significant digits, ties to even,
    // in the shortest form (no trailing zeros), and as d.ddddde+XX when its exponent is 6 or more or below -4: 892.8125000000001px is 892.812px,
    // 32.38963984375px is 32.3896px, 0.000123456789px is 0.0001234px, 1234567px is 1.23457e+06px. A plain whole number without a unit (an
    // integer value such as z-index) keeps its digits.
    private static string LimitDigits(string number, bool dimension)
    {
        if (number.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            return number;
        }

        int dot = number.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0 && (!dimension || number.Length <= 6))
        {
            return number;
        }

        string text = dot >= 0 && number.Length - dot - 1 > 7 ? number[..(dot + 8)] : number;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d))
        {
            return number;
        }

        if (d == 0m)
        {
            return "0";
        }

        int e = 0;
        decimal scaled = d;
        while (scaled >= 10m) { scaled /= 10m; e++; }
        while (scaled < 1m) { scaled *= 10m; e--; }
        decimal rounded = Math.Round(scaled, 5, MidpointRounding.ToEven);
        if (rounded >= 10m)
        {
            rounded /= 10m;
            e++;
        }

        if (e >= 6 || e < -4)
        {
            string mantissa = rounded.ToString("0.#####", CultureInfo.InvariantCulture);
            return mantissa + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString("00", CultureInfo.InvariantCulture);
        }

        int decimals = Math.Clamp(5 - e, 0, 28);
        return Math.Round(d, decimals, MidpointRounding.ToEven).ToString("0.############################", CultureInfo.InvariantCulture);
    }

    // A bare zero where only a length (or an angle) can stand is written with its unit: inside the shadows' lengths, the flex basis and the
    // arguments of the translate, perspective, rotate and skew functions (CSS Values 4 "serialize a CSS component value": a dimension is number
    // and unit; a unitless zero is only the parsing shorthand).
    private static string ZeroUnits(string property, string text)
    {
        switch (property)
        {
            case "box-shadow" or "text-shadow":
                return ShadowList(text);
            case "flex":
                return Flex(text);
            case "transform" or "-webkit-transform":
                return TransformFunctionZeros(text);
            case "translate":
                {
                    // Observed in Chrome: trailing components that are 0px are left out ("0 0" is "0px", "1px 2px 0" is "1px 2px").
                    List<string> parts = [.. MapTopLevelZeros(text, "px", allowAt: _ => true).Split(' ')];
                    while (parts.Count > 1 && parts[^1] == "0px")
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }

                    return string.Join(' ', parts);
                }
            case "border-spacing":
                {
                    // Two equal lengths are written once.
                    string[] parts = text.Split(' ');
                    return parts.Length == 2 && parts[0] == parts[1] ? parts[0] : text;
                }
            default:
                return text;
        }
    }

    // CSS Backgrounds 3 "box-shadow" canonical order, observed in Chrome: the colour first, then the lengths, then inset; a bare zero length with
    // its unit. An item with var() or other tokens it cannot place is left as written.
    private static string ShadowList(string text)
    {
        var items = new List<string>();
        foreach (string item in SplitTop(text, ','))
        {
            string trimmed = item.Trim();
            string? colour = null;
            bool inset = false;
            var lengths = new List<string>();
            bool ok = !trimmed.Contains("var(", StringComparison.Ordinal);
            foreach (string token in ok ? SplitTop(trimmed, ' ') : [])
            {
                if (token.Length == 0)
                {
                    continue;
                }

                if (token == "inset")
                {
                    inset = true;
                }
                else if (token == "0")
                {
                    lengths.Add("0px");
                }
                else if (char.IsAsciiDigit(token[0]) || token[0] is '.' or '-' or '+' || token.StartsWith("calc(", StringComparison.Ordinal))
                {
                    lengths.Add(token);
                }
                else if (colour is null)
                {
                    colour = token;
                }
                else
                {
                    ok = false;
                }
            }

            if (!ok)
            {
                items.Add(trimmed);
                continue;
            }

            var parts = new List<string>();
            if (colour is not null)
            {
                parts.Add(colour);
            }

            parts.AddRange(lengths);
            if (inset)
            {
                parts.Add("inset");
            }

            items.Add(string.Join(' ', parts));
        }

        return string.Join(", ", items);
    }

    // Observed in Chrome: the grow and shrink factors are always written, and a basis that was left out is 0%: "flex: 1" is "1 1 0%", "flex: 0 0" is
    // "0 0 0%", "flex: auto" is "1 1 auto", "flex: none" is "0 0 auto"; a basis of bare 0 is 0px.
    private static string Flex(string text)
    {
        string[] parts = text.Split(' ');
        static bool IsNumber(string p) => p.Length > 0 && (char.IsAsciiDigit(p[0]) || p[0] == '.') && p.All(c => char.IsAsciiDigit(c) || c == '.');
        if (parts.Length == 1)
        {
            if (parts[0] == "auto") { return "1 1 auto"; }
            if (parts[0] == "none") { return "0 0 auto"; }
            if (IsNumber(parts[0])) { return parts[0] + " 1 0%"; }
        }
        else if (parts.Length == 2 && IsNumber(parts[0]) && IsNumber(parts[1]))
        {
            return parts[0] + " " + parts[1] + " 0%";
        }
        else if (parts.Length == 3 && parts[2] == "0")
        {
            parts[2] = "0px";
            return string.Join(' ', parts);
        }

        return text;
    }

    // Splits at a separator that is outside parentheses and quotes.
    private static List<string> SplitTop(string text, char separator)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    private static string MapTopLevelZeros(string text, string unit, Func<int, bool> allowAt)
    {
        var sb = new StringBuilder(text.Length + 8);
        int depth = 0, index = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ',')
            {
                index = 0;
            }

            bool start = i == 0 || text[i - 1] == ' ';
            if (depth == 0 && c == '0' && start && (i + 1 >= text.Length || text[i + 1] is ' ' or ','))
            {
                sb.Append(allowAt(index) ? "0" + unit : "0");
                index++;
                continue;
            }

            if (depth == 0 && c == ' ')
            {
                index++;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static string TransformFunctionZeros(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('(', i);
            if (open < 0)
            {
                break;
            }

            int nameStart = open;
            while (nameStart > i && (char.IsAsciiLetterOrDigit(text[nameStart - 1]) || text[nameStart - 1] == '-'))
            {
                nameStart--;
            }

            string name = text.Substring(nameStart, open - nameStart).ToLowerInvariant();
            int close = text.IndexOf(')', open);
            if (close < 0)
            {
                break;
            }

            string args = text.Substring(open + 1, close - open - 1);
            string unit = name switch
            {
                "translate" or "translatex" or "translatey" or "translatez" or "translate3d" or "perspective" => "px",
                "rotate" or "rotatex" or "rotatey" or "rotatez" or "skew" or "skewx" or "skewy" => "deg",
                _ => "",
            };
            sb.Append(text, i, open + 1 - i);
            sb.Append(unit.Length == 0 || args.Contains('(', StringComparison.Ordinal) ? args : MapTopLevelZeros(args.Replace(",", ", ").Replace(",  ", ", "), unit, _ => true));
            sb.Append(')');
            i = close + 1;
        }

        sb.Append(text, i, text.Length - i);
        return sb.ToString();
    }

    // A property that takes lengths and no plain numbers shows a bare 0 as 0px.
    private static bool TakesLength(string property)
    {
        if (!PropertyTable.TryGet(property, out PropertyInfo? info))
        {
            return false;
        }

        string syntax = info.Syntax ?? string.Empty;
        // <box-size> (width, height and their min and max), <bg-position> and <'width'> (flex-basis) are defined through lengths.
        return (syntax.Contains("<length", StringComparison.Ordinal) || syntax.Contains("<line-width", StringComparison.Ordinal) || syntax.Contains("<box-size>", StringComparison.Ordinal)
            || syntax.Contains("<bg-position>", StringComparison.Ordinal) || syntax.Contains("<'width'>", StringComparison.Ordinal) || syntax.Contains("<'height'>", StringComparison.Ordinal))
            && !syntax.Contains("<number", StringComparison.Ordinal) && !syntax.Contains("<integer", StringComparison.Ordinal);
    }

    private static bool IsSingleIdent(string text)
    {
        if (text.Length == 0 || !(char.IsAsciiLetter(text[0]) || text[0] == '-'))
        {
            return false;
        }

        foreach (char c in text)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
            {
                return false;
            }
        }

        return true;
    }

    // A lone identifier is lower-cased when the property's value syntax has no <custom-ident>, <string> or family name in it.
    private static bool KeywordsOnly(string property)
    {
        if (!PropertyTable.TryGet(property, out PropertyInfo? info))
        {
            return false;
        }

        string syntax = info.Syntax ?? string.Empty;
        return !(syntax.Contains("custom-ident", StringComparison.Ordinal) || syntax.Contains("string", StringComparison.Ordinal)
            || syntax.Contains("family", StringComparison.Ordinal) || syntax.Contains("ident", StringComparison.Ordinal)
            || property is "font-family" or "animation-name" or "content" or "quotes" or "counter-reset" or "counter-increment" or "counter-set"
                or "will-change" or "transition-property" or "view-transition-name" or "anchor-name" or "container-name" or "grid-area"
                or "grid-row-start" or "grid-row-end" or "grid-column-start" or "grid-column-end" or "page" or "list-style-type");
    }

    // Browsers show "a, b" for comma lists and "rgb(1, 2, 3)" for function arguments.
    /// <summary>Normalizes the text of a value outside strings: a space after each comma, hex colours as rgb(), lower-case units, quoted url() arguments and, when asked, a bare top-level 0 as 0px.</summary>
    /// <param name="text">Serialized value text.</param>
    /// <param name="zeroToPx">True for properties that take lengths and not numbers.</param>
    public static string Normalize(string text, bool zeroToPx)
    {
        var sb = new StringBuilder(text.Length + 16);
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '"' or '\'')
            {
                int end = i + 1;
                while (end < text.Length && text[end] != c)
                {
                    end += text[end] == '\\' ? 2 : 1;
                }

                end = Math.Min(end, text.Length - 1);
                sb.Append(text, i, end - i + 1);
                i = end;
                continue;
            }

            if ((c is 'u' or 'U') && i + 4 <= text.Length && text.AsSpan(i, 4).Equals("url(", StringComparison.OrdinalIgnoreCase) && (i == 0 || !IsNameChar(text[i - 1])))
            {
                int close = text.IndexOf(')', i + 4);
                if (close > 0)
                {
                    string arg = text.Substring(i + 4, close - i - 4).Trim();
                    sb.Append("url(").Append(arg.Length > 0 && arg[0] is '"' or '\'' ? arg : CssSerializer.SerializeString(arg)).Append(')');
                    i = close;
                    continue;
                }
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ',' && i + 1 < text.Length && text[i + 1] != ' ')
            {
                sb.Append(", ");
                continue;
            }
            else if (c == '#' && (i == 0 || !IsNameChar(text[i - 1])))
            {
                int j = i + 1;
                while (j < text.Length && char.IsAsciiHexDigit(text[j]))
                {
                    j++;
                }

                int len = j - i - 1;
                if ((j >= text.Length || !IsNameChar(text[j])) && len is 3 or 4 or 6 or 8)
                {
                    sb.Append(HexToRgb(text.AsSpan(i + 1, len)));
                    i = j - 1;
                    continue;
                }
            }
            else if (StartsDigits(text, i) || (c is '-' or '+' && StartsDigits(text, i + 1) && (i == 0 || !(IsNameChar(text[i - 1]) || text[i - 1] == '#'))))
            {
                // A sign before the digits is the number's own, not the end of a name.
                int start = c is '-' or '+' ? i + 1 : i;
                if (start == i && i > 0 && (IsNameChar(text[i - 1]) || text[i - 1] == '#'))
                {
                    sb.Append(c);
                    continue;
                }

                int j = start;
                while (j < text.Length && (char.IsAsciiDigit(text[j]) || text[j] == '.'))
                {
                    j++;
                }

                if (j < text.Length && text[j] is 'e' or 'E' && j + 1 < text.Length && (char.IsAsciiDigit(text[j + 1]) || (text[j + 1] is '+' or '-' && j + 2 < text.Length && char.IsAsciiDigit(text[j + 2]))))
                {
                    j += 2;
                    while (j < text.Length && char.IsAsciiDigit(text[j]))
                    {
                        j++;
                    }
                }

                int u = j;
                while (u < text.Length && char.IsAsciiLetter(text[u]))
                {
                    u++;
                }

                string number = LimitDigits(text.Substring(start, j - start), u > j || (j < text.Length && text[j] == '%'));

                // As observed in Chrome, a plus sign is not written, and nor is the minus of a zero.
                if (c == '-' && number != "0")
                {
                    sb.Append('-');
                }

                sb.Append(number);
                if (u > j)
                {
                    sb.Append(AsciiLower(text.Substring(j, u - j)));
                }
                else if (zeroToPx && depth == 0 && number == "0" && (i == 0 || text[i - 1] == ' ') && (u >= text.Length || text[u] == ' '))
                {
                    sb.Append("px");
                }

                i = u - 1;
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>Whether a property takes lengths and no plain numbers (its computed value is then in px).</summary>
    /// <param name="property">A lower-case property name.</param>
    public static bool IsLengthProperty(string property) => TakesLength(property);

    /// <summary>Splits at a separator outside parentheses, brackets and quotes; the parts are trimmed.</summary>
    internal static List<string> SplitTopLevel(string text, char separator)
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
            else if (c is '(' or ')' or '[' or ']')
            {
                depth += c is '(' or '[' ? 1 : -1;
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

    /// <summary>
    /// Turns the top-level lengths of a computed value into px (CSS Values 4 §6 "computed value": relative and absolute units become
    /// absolute lengths): <c>em</c> against the element's font size, <c>rem</c> against the root's, viewport units against the viewport.
    /// </summary>
    /// <param name="text">The value text.</param>
    /// <param name="emPx">The element's font size in px.</param>
    /// <param name="remPx">The root element's font size in px.</param>
    /// <param name="viewportWidth">Viewport width in px.</param>
    /// <param name="viewportHeight">Viewport height in px.</param>
    public static string ResolveLengths(string text, double emPx, double remPx, double viewportWidth, double viewportHeight)
    {
        var sb = new StringBuilder(text.Length + 8);
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '"' or '\'')
            {
                int end = text.IndexOf(c, i + 1);
                end = end < 0 ? text.Length - 1 : end;
                sb.Append(text, i, end - i + 1);
                i = end;
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (depth == 0 && (char.IsAsciiDigit(c) || (c is '-' or '+' or '.' && i + 1 < text.Length && (char.IsAsciiDigit(text[i + 1]) || text[i + 1] == '.'))) && (i == 0 || text[i - 1] == ' '))
            {
                int j = i + 1;
                while (j < text.Length && (char.IsAsciiDigit(text[j]) || text[j] == '.'))
                {
                    j++;
                }

                int u = j;
                while (u < text.Length && char.IsAsciiLetter(text[u]))
                {
                    u++;
                }

                if (u > j && (u >= text.Length || text[u] == ' ') && double.TryParse(text.AsSpan(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                {
                    double? factor = text.Substring(j, u - j).ToLowerInvariant() switch
                    {
                        "em" => emPx,
                        "rem" => remPx,
                        "pt" => 4.0 / 3,
                        "pc" => 16,
                        "in" => 96,
                        "cm" => 96 / 2.54,
                        "mm" => 96 / 25.4,
                        "q" => 96 / 101.6,
                        "vw" => viewportWidth / 100,
                        "vh" => viewportHeight / 100,
                        "vmin" => Math.Min(viewportWidth, viewportHeight) / 100,
                        "vmax" => Math.Max(viewportWidth, viewportHeight) / 100,
                        _ => null,
                    };
                    if (factor is { } f)
                    {
                        sb.Append(Math.Round(v * f, 4).ToString("0.####", CultureInfo.InvariantCulture)).Append("px");
                        i = u - 1;
                        continue;
                    }
                }
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    // A digit, or a point with one after it.
    private static bool StartsDigits(string text, int i) =>
        i < text.Length && (char.IsAsciiDigit(text[i]) || (text[i] == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])));

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c > 127;

    private static int HexDigit(ReadOnlySpan<char> hex, int at) => Convert.ToInt32(hex[at].ToString(), 16);

    private static string HexToRgb(ReadOnlySpan<char> hex)
    {
        int r, g, b, a = 255;
        if (hex.Length <= 4)
        {
            r = HexDigit(hex, 0) * 17;
            g = HexDigit(hex, 1) * 17;
            b = HexDigit(hex, 2) * 17;
            if (hex.Length == 4)
            {
                a = HexDigit(hex, 3) * 17;
            }
        }
        else
        {
            r = HexDigit(hex, 0) * 16 + HexDigit(hex, 1);
            g = HexDigit(hex, 2) * 16 + HexDigit(hex, 3);
            b = HexDigit(hex, 4) * 16 + HexDigit(hex, 5);
            if (hex.Length == 8)
            {
                a = HexDigit(hex, 6) * 16 + HexDigit(hex, 7);
            }
        }

        if (a == 255)
        {
            return "rgb(" + r.ToString(CultureInfo.InvariantCulture) + ", " + g.ToString(CultureInfo.InvariantCulture) + ", " + b.ToString(CultureInfo.InvariantCulture) + ")";
        }

        double alpha = Math.Round(a / 255.0, 2);
        return "rgba(" + r.ToString(CultureInfo.InvariantCulture) + ", " + g.ToString(CultureInfo.InvariantCulture) + ", " + b.ToString(CultureInfo.InvariantCulture)
            + ", " + alpha.ToString("0.##", CultureInfo.InvariantCulture) + ")";
    }

    /// <summary>The dashed property name for a camel-cased IDL attribute name (<c>backgroundColor</c> → <c>background-color</c>; <c>cssFloat</c> → <c>float</c>; a leading <c>webkit</c> gets its dash).</summary>
    /// <param name="camel">The attribute name.</param>
    public static string CamelToDashed(string camel)
    {
        ArgumentNullException.ThrowIfNull(camel);
        if (camel == "cssFloat")
        {
            return "float";
        }

        var sb = new StringBuilder(camel.Length + 4);
        foreach (char c in camel)
        {
            if (char.IsAsciiLetterUpper(c))
            {
                sb.Append('-').Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>The camel-cased attribute name of a dashed property name (<c>background-color</c> → <c>backgroundColor</c>; <c>float</c> → <c>cssFloat</c>).</summary>
    /// <param name="dashed">The property name.</param>
    public static string DashedToCamel(string dashed)
    {
        ArgumentNullException.ThrowIfNull(dashed);
        if (dashed == "float")
        {
            return "cssFloat";
        }

        var sb = new StringBuilder(dashed.Length);
        bool up = false;
        foreach (char c in dashed)
        {
            if (c == '-')
            {
                up = sb.Length > 0 || dashed.StartsWith("-webkit-", StringComparison.Ordinal);
                if (!up)
                {
                    sb.Append(c);
                }

                continue;
            }

            sb.Append(up ? char.ToUpperInvariant(c) : c);
            up = false;
        }

        return sb.ToString();
    }

    /// <summary>ASCII lower case, as the CSSOM lower-cases property names ("ASCII lowercase").</summary>
    /// <param name="s">The text.</param>
    public static string AsciiLower(string s)
    {
        foreach (char c in s)
        {
            if (char.IsAsciiLetterUpper(c))
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int i = 0; i < span.Length; i++)
                    {
                        char ch = src[i];
                        span[i] = char.IsAsciiLetterUpper(ch) ? (char)(ch | 0x20) : ch;
                    }
                });
            }
        }

        return s;
    }
}
