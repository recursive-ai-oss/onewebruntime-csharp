using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Parsing and serializing the CSS values the 2D context takes: colors (HTML §4.12.5.1 <c>fillStyle</c>) and the <c>font</c> shorthand.</summary>
internal static class CanvasStyleValues
{
    /// <summary>Parses a CSS color; <paramref name="currentColor"/> answers <c>currentcolor</c>. False when the text is not a color.</summary>
    internal static bool TryParseColor(string text, CanvasColor currentColor, out CanvasColor color)
    {
        color = default;
        if (text.Length > 4096)
        {
            return false;
        }

        if (!CssColor.TryParse(text.Trim(), out CssColor c))
        {
            return false;
        }

        if (c.IsCurrentColor)
        {
            color = currentColor;
            return true;
        }

        (byte r, byte g, byte b, double a) = c.ToRgba8();
        color = new CanvasColor(r, g, b, Math.Clamp(a, 0, 1));
        return true;
    }

    /// <summary>The serialization of a color (HTML §4.12.5.1 "serialize a CSS color"): <c>#rrggbb</c> when opaque, else <c>rgba(r, g, b, a)</c>.</summary>
    internal static string Serialize(in CanvasColor c)
    {
        if (c.A >= 1)
        {
            return "#" + c.R.ToString("x2", CultureInfo.InvariantCulture) + c.G.ToString("x2", CultureInfo.InvariantCulture) + c.B.ToString("x2", CultureInfo.InvariantCulture);
        }

        // The shortest of two or three decimals that rounds back to the same 8-bit alpha (CSS Color 4 §15.2).
        int a8 = (int)Math.Round(c.A * 255);
        string alpha = (a8 / 255.0).ToString("0.##", CultureInfo.InvariantCulture);
        if ((int)Math.Round(double.Parse(alpha, CultureInfo.InvariantCulture) * 255) != a8)
        {
            alpha = (a8 / 255.0).ToString("0.###", CultureInfo.InvariantCulture);
        }

        return "rgba(" + c.R.ToString(CultureInfo.InvariantCulture) + ", " + c.G.ToString(CultureInfo.InvariantCulture) + ", " + c.B.ToString(CultureInfo.InvariantCulture) + ", " + alpha + ")";
    }

    private static readonly string[] s_sizeKeywords = ["xx-small", "x-small", "small", "medium", "large", "x-large", "xx-large", "xxx-large"];
    private static readonly double[] s_sizeKeywordPx = [9, 10, 13, 16, 18, 24, 32, 48];

    /// <summary>
    /// Parses the <c>font</c> shorthand (CSS Fonts 4 §6.? as the 2D context restricts it: no <c>inherit</c>, no system fonts, the line height is accepted and
    /// ignored). Relative sizes resolve against <paramref name="baseSizePx"/>. Returns the font and its serialization, or false when the value is invalid.
    /// </summary>
    internal static bool TryParseFont(string text, double baseSizePx, out CanvasFont font, out string serialized)
    {
        font = null!;
        serialized = "";
        if (text.Length > 4096)
        {
            return false;
        }

        List<string>? tokens = Tokenize(text);
        if (tokens is null || tokens.Count < 2)
        {
            return false;
        }

        bool italic = false, smallCaps = false;
        double weight = 400, stretch = 100;
        string? styleText = null, weightText = null, stretchText = null;
        int i = 0;
        double size = 0;
        bool haveSize = false;
        int seenStyle = 0, seenVariant = 0, seenWeight = 0, seenStretch = 0;
        for (; i < tokens.Count; i++)
        {
            string tok = tokens[i];
            string lower = tok.ToLowerInvariant();
            if (lower == "normal")
            {
                continue;
            }

            if (lower is "italic" or "oblique" && seenStyle++ == 0)
            {
                italic = true;
                styleText = lower;
                continue;
            }

            if (lower == "small-caps" && seenVariant++ == 0)
            {
                smallCaps = true;
                continue;
            }

            if (TryWeight(lower, out double w) && seenWeight++ == 0)
            {
                weight = w;
                weightText = lower;
                continue;
            }

            if (TryStretch(lower, out double st) && seenStretch++ == 0)
            {
                stretch = st;
                stretchText = lower;
                continue;
            }

            // The size, optionally followed by /line-height.
            string sizePart = tok;
            int slash = tok.IndexOf('/', StringComparison.Ordinal);
            if (slash >= 0)
            {
                sizePart = tok[..slash];
                if (!TryLength(tok[(slash + 1)..], baseSizePx, baseSizePx, true, out _) && !double.TryParse(tok[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out _) && tok[(slash + 1)..] != "normal")
                {
                    return false;
                }
            }

            if (!TrySize(sizePart.ToLowerInvariant(), baseSizePx, out size))
            {
                return false;
            }

            haveSize = true;
            i++;
            if (slash < 0 && i < tokens.Count && tokens[i].StartsWith('/'))
            {
                // "12px / 1.5 family" or "12px /1.5 family": the line height may be a separate token.
                string lh = tokens[i].Length > 1 ? tokens[i][1..] : (++i < tokens.Count ? tokens[i] : "");
                if (lh.Length == 0)
                {
                    return false;
                }

                i++;
            }

            break;
        }

        if (!haveSize || i >= tokens.Count || size < 0)
        {
            return false;
        }

        var families = new List<string>();
        var famText = new StringBuilder();
        // The family list: comma separated, each a quoted string or a sequence of identifiers.
        var current = new List<string>();
        void FlushFamily()
        {
            if (current.Count == 0)
            {
                return;
            }

            string name = string.Join(' ', current);
            bool quoted = current.Count == 1 && current[0].Length >= 2 && (current[0][0] is '"' or '\'');
            string plain = quoted ? current[0][1..^1] : name;
            families.Add(quoted ? plain : plain.ToLowerInvariant() is "serif" or "sans-serif" or "monospace" or "cursive" or "fantasy" or "system-ui" or "ui-serif" or "ui-sans-serif" or "ui-monospace" or "ui-rounded" or "math" or "emoji" or "fangsong" ? plain.ToLowerInvariant() : plain);
            if (famText.Length > 0)
            {
                famText.Append(", ");
            }

            famText.Append(quoted ? "\"" + plain.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : plain);
            current.Clear();
        }

        for (; i < tokens.Count; i++)
        {
            if (tokens[i] == ",")
            {
                if (current.Count == 0)
                {
                    return false;
                }

                FlushFamily();
                continue;
            }

            current.Add(tokens[i]);
        }

        if (current.Count == 0)
        {
            return false;
        }

        FlushFamily();
        if (families.Count == 0 || families.Count > 64)
        {
            return false;
        }

        font = new CanvasFont([.. families], size, weight, italic, stretch, smallCaps);
        var sb = new StringBuilder();
        if (styleText is not null)
        {
            sb.Append(styleText).Append(' ');
        }

        if (smallCaps)
        {
            sb.Append("small-caps ");
        }

        if (weightText is not null && weight != 400)
        {
            sb.Append(weight == 700 ? "bold" : weight.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ');
        }

        if (stretchText is not null && stretch != 100)
        {
            sb.Append(stretchText).Append(' ');
        }

        sb.Append(size.ToString("0.####", CultureInfo.InvariantCulture)).Append("px ").Append(famText);
        serialized = sb.ToString();
        return true;
    }

    // Splits on whitespace, keeping quoted strings whole and "," as its own token. Null on an unterminated string.
    private static List<string>? Tokenize(string text)
    {
        var list = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == ',')
            {
                list.Add(",");
                i++;
            }
            else if (c is '"' or '\'')
            {
                int end = i + 1;
                while (end < text.Length && text[end] != c)
                {
                    end += text[end] == '\\' ? 2 : 1;
                }

                if (end >= text.Length)
                {
                    return null;
                }

                list.Add(text[i..(end + 1)]);
                i = end + 1;
            }
            else
            {
                int end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != ',' && text[end] is not ('"' or '\''))
                {
                    end++;
                }

                list.Add(text[i..end]);
                i = end;
            }
        }

        return list;
    }

    private static bool TryWeight(string t, out double w)
    {
        w = 400;
        switch (t)
        {
            case "bold":
                w = 700;
                return true;
            case "bolder":
                w = 700;
                return true;
            case "lighter":
                w = 300;
                return true;
        }

        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && n >= 1 && n <= 1000 && !t.Contains('e', StringComparison.Ordinal))
        {
            w = n;
            return true;
        }

        return false;
    }

    private static bool TryStretch(string t, out double s)
    {
        s = t switch
        {
            "ultra-condensed" => 50,
            "extra-condensed" => 62.5,
            "condensed" => 75,
            "semi-condensed" => 87.5,
            "semi-expanded" => 112.5,
            "expanded" => 125,
            "extra-expanded" => 150,
            "ultra-expanded" => 200,
            _ => 0,
        };
        return s != 0;
    }

    private static bool TrySize(string t, double basePx, out double px)
    {
        px = 0;
        int k = Array.IndexOf(s_sizeKeywords, t);
        if (k >= 0)
        {
            px = s_sizeKeywordPx[k];
            return true;
        }

        if (t == "smaller")
        {
            px = basePx / 1.2;
            return true;
        }

        if (t == "larger")
        {
            px = basePx * 1.2;
            return true;
        }

        return TryLength(t, basePx, basePx, false, out px);
    }

    private static bool TryLength(string t, double basePx, double percentBase, bool allowUnitless, out double px)
    {
        px = 0;
        int i = 0;
        while (i < t.Length && (char.IsAsciiDigit(t[i]) || t[i] is '.' or '+' or '-'))
        {
            i++;
        }

        if (i == 0 || !double.TryParse(t.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n))
        {
            return false;
        }

        string unit = t[i..];
        double mult;
        switch (unit)
        {
            case "px":
                mult = 1;
                break;
            case "pt":
                mult = 4.0 / 3.0;
                break;
            case "pc":
                mult = 16;
                break;
            case "in":
                mult = 96;
                break;
            case "cm":
                mult = 96 / 2.54;
                break;
            case "mm":
                mult = 96 / 25.4;
                break;
            case "q":
                mult = 96 / 101.6;
                break;
            case "em" or "rem":
                mult = basePx;
                break;
            case "ex":
                mult = basePx / 2;
                break;
            case "ch":
                mult = basePx / 2;
                break;
            case "%":
                mult = percentBase / 100;
                break;
            case "":
                if (!allowUnitless && n != 0)
                {
                    return false;
                }

                mult = 1;
                break;
            default:
                return false;
        }

        px = n * mult;
        return true;
    }

    /// <summary>Parses a CSS length such as <c>letterSpacing</c> takes (<c>"2px"</c>); false when it is not one.</summary>
    internal static bool TryParseLength(string text, double baseSizePx, out double px)
    {
        px = 0;
        string t = text.Trim().ToLowerInvariant();
        return t.Length > 0 && t.Length < 64 && !t.EndsWith('%') && TryLength(t, baseSizePx, 0, false, out px);
    }
}
