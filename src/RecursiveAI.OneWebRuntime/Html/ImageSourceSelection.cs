using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>One image candidate of a <c>srcset</c> (HTML §4.8.4.3 "image candidate string").</summary>
/// <param name="Url">The URL string as written.</param>
/// <param name="Width">The <c>w</c> descriptor, or 0 when absent.</param>
/// <param name="Density">The <c>x</c> descriptor; 1 when absent.</param>
internal readonly record struct ImageCandidate(string Url, int Width, double Density);

/// <summary>
/// The pure steps of choosing an image: parse a <c>srcset</c> attribute, parse <c>sizes</c>, and select the source (HTML §4.8.4.3,
/// "parse a srcset attribute", "parse a sizes attribute", "select an image source from a source set"). No document state.
/// </summary>
internal static class ImageSourceSelection
{
    /// <summary>Most candidates one <c>srcset</c> may yield, a bound on untrusted input.</summary>
    internal const int MaxCandidates = 4096;

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    /// <summary>HTML "parse a srcset attribute".</summary>
    internal static List<ImageCandidate> ParseSrcset(string input)
    {
        var result = new List<ImageCandidate>();
        int pos = 0;
        while (result.Count < MaxCandidates)
        {
            // Step 4: skip whitespace and commas.
            while (pos < input.Length && (IsSpace(input[pos]) || input[pos] == ','))
            {
                pos++;
            }

            if (pos >= input.Length)
            {
                break;
            }

            int start = pos;
            while (pos < input.Length && !IsSpace(input[pos]))
            {
                pos++;
            }

            string url = input[start..pos];
            var descriptors = new List<string>();
            if (url.EndsWith(','))
            {
                url = url.TrimEnd(',');
            }
            else
            {
                Tokenize(input, ref pos, descriptors);
            }

            if (url.Length == 0)
            {
                continue;
            }

            if (ParseDescriptors(descriptors, out int w, out double x))
            {
                result.Add(new ImageCandidate(url, w, x));
            }
        }

        return result;
    }

    // The descriptor tokenizer of "parse a srcset attribute", step 8.
    private static void Tokenize(string input, ref int pos, List<string> descriptors)
    {
        var current = new StringBuilder();
        bool inParens = false, after = false;
        while (true)
        {
            if (pos >= input.Length)
            {
                if (current.Length > 0)
                {
                    descriptors.Add(current.ToString());
                }

                return;
            }

            char c = input[pos];
            if (inParens)
            {
                current.Append(c);
                if (c == ')')
                {
                    inParens = false;
                }

                pos++;
            }
            else if (after)
            {
                if (IsSpace(c))
                {
                    pos++;
                }
                else
                {
                    after = false;
                }
            }
            else if (IsSpace(c))
            {
                if (current.Length > 0)
                {
                    descriptors.Add(current.ToString());
                    current.Clear();
                }

                after = true;
                pos++;
            }
            else if (c == ',')
            {
                pos++;
                if (current.Length > 0)
                {
                    descriptors.Add(current.ToString());
                }

                return;
            }
            else
            {
                if (c == '(')
                {
                    inParens = true;
                }

                current.Append(c);
                pos++;
            }
        }
    }

    private static bool ParseDescriptors(List<string> descriptors, out int width, out double density)
    {
        width = 0;
        density = 1;
        bool hasW = false, hasX = false, hasH = false;
        foreach (string d in descriptors)
        {
            char suffix = d[^1];
            string value = d[..^1];
            switch (suffix)
            {
                case 'w':
                    if (hasW || hasX || !IsValidInteger(value) || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out width) || width <= 0)
                    {
                        return false;
                    }

                    hasW = true;
                    break;
                case 'x':
                    if (hasW || hasX || hasH || !IsValidFloat(value) || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out density) || density < 0)
                    {
                        return false;
                    }

                    hasX = true;
                    break;
                case 'h':
                    if (hasX || hasH || !IsValidInteger(value))
                    {
                        return false;
                    }

                    hasH = true;
                    break;
                default:
                    return false;
            }
        }

        // The future-compat-h descriptor needs a width descriptor beside it.
        return !(hasH && !hasW);
    }

    private static bool IsValidInteger(string s)
    {
        if (s.Length == 0)
        {
            return false;
        }

        foreach (char c in s)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    // "Valid floating-point number" (HTML §2.3.4.3): optional minus, digits with an optional fraction, optional exponent.
    private static bool IsValidFloat(string s)
    {
        int i = 0;
        if (i < s.Length && s[i] == '-')
        {
            i++;
        }

        int digits = 0;
        while (i < s.Length && s[i] is >= '0' and <= '9')
        {
            i++;
            digits++;
        }

        if (i < s.Length && s[i] == '.')
        {
            i++;
            int frac = 0;
            while (i < s.Length && s[i] is >= '0' and <= '9')
            {
                i++;
                frac++;
            }

            if (frac == 0)
            {
                return false;
            }

            digits += frac;
        }

        if (digits == 0)
        {
            return false;
        }

        if (i < s.Length && s[i] is 'e' or 'E')
        {
            i++;
            if (i < s.Length && s[i] is '+' or '-')
            {
                i++;
            }

            int e = 0;
            while (i < s.Length && s[i] is >= '0' and <= '9')
            {
                i++;
                e++;
            }

            if (e == 0)
            {
                return false;
            }
        }

        return i == s.Length;
    }

    /// <summary>
    /// HTML "parse a sizes attribute": the first entry whose media condition matches gives the source size in CSS px; none gives <c>100vw</c>.
    /// </summary>
    /// <param name="sizes">The attribute value, or null.</param>
    /// <param name="matches">Evaluates a media condition.</param>
    /// <param name="viewportWidth">The viewport width in CSS px.</param>
    internal static double SourceSize(string? sizes, Func<string, bool> matches, double viewportWidth)
    {
        if (!string.IsNullOrWhiteSpace(sizes))
        {
            foreach (string entry in SplitTopLevel(sizes, ','))
            {
                string e = entry.Trim();
                if (e.Length == 0)
                {
                    continue;
                }

                // The size is the last top-level component; what precedes it is the media condition.
                int cut = LastTopLevelSpace(e);
                string condition = cut < 0 ? string.Empty : e[..cut].Trim();
                string value = cut < 0 ? e : e[(cut + 1)..].Trim();
                if (!TryLength(value, viewportWidth, out double px) || px < 0)
                {
                    continue; // an invalid entry is skipped
                }

                if (condition.Length == 0 || matches(condition))
                {
                    return px;
                }
            }
        }

        return viewportWidth;
    }

    private static int LastTopLevelSpace(string s)
    {
        int depth = 0;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            if (s[i] == ')')
            {
                depth++;
            }
            else if (s[i] == '(')
            {
                depth--;
            }
            else if (depth == 0 && IsSpace(s[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<string> SplitTopLevel(string s, char separator)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '(')
            {
                depth++;
            }
            else if (s[i] == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (s[i] == separator && depth == 0)
            {
                parts.Add(s[start..i]);
                start = i + 1;
            }
        }

        parts.Add(s[start..]);
        return parts;
    }

    // A <source-size-value>: a length or calc() over lengths and numbers (CSS Values 4 §5, §10). Font-relative units use 16px.
    private static bool TryLength(string text, double vw, out double px)
    {
        var p = new LengthParser(text, vw);
        return p.Parse(out px);
    }

    private ref struct LengthParser
    {
        private readonly string _s;
        private readonly double _vw;
        private int _i;

        public LengthParser(string s, double vw)
        {
            _s = s;
            _vw = vw;
            _i = 0;
        }

        public bool Parse(out double px)
        {
            px = 0;
            SkipSpace();
            if (!Value(out double v, 0))
            {
                return false;
            }

            SkipSpace();
            if (_i != _s.Length)
            {
                return false;
            }

            px = v;
            return true;
        }

        private void SkipSpace()
        {
            while (_i < _s.Length && IsSpace(_s[_i]))
            {
                _i++;
            }
        }

        private bool Value(out double v, int depth)
        {
            v = 0;
            if (depth > 16 || _i >= _s.Length)
            {
                return false;
            }

            if (_s.AsSpan(_i).StartsWith("calc(", StringComparison.OrdinalIgnoreCase))
            {
                _i += 5;
                if (!Sum(out v, depth + 1))
                {
                    return false;
                }

                SkipSpace();
                if (_i >= _s.Length || _s[_i] != ')')
                {
                    return false;
                }

                _i++;
                return true;
            }

            // CSS Values §10.2: the comparison functions, whose arguments are sums.
            foreach (string name in (ReadOnlySpan<string>)["min(", "max(", "clamp("])
            {
                if (_s.AsSpan(_i).StartsWith(name, StringComparison.OrdinalIgnoreCase))
                {
                    _i += name.Length;
                    return Comparison(name, out v, depth + 1);
                }
            }

            return Dimension(out v);
        }

        private bool Comparison(string name, out double v, int depth)
        {
            v = 0;
            var clamp = new double[3];
            for (int count = 0; ; count++)
            {
                if (!Sum(out double next, depth) || (name == "clamp(" && count > 2))
                {
                    return false;
                }

                if (name == "clamp(")
                {
                    clamp[count] = next;
                }
                else
                {
                    v = count == 0 ? next : name == "min(" ? Math.Min(v, next) : Math.Max(v, next);
                }

                SkipSpace();
                if (_i >= _s.Length || _s[_i] is not (',' or ')'))
                {
                    return false;
                }

                if (_s[_i++] == ')')
                {
                    if (name != "clamp(")
                    {
                        return true;
                    }

                    // clamp(MIN, VAL, MAX) is max(MIN, min(VAL, MAX)).
                    v = Math.Max(clamp[0], Math.Min(clamp[1], clamp[2]));
                    return count == 2;
                }
            }
        }

        private bool Sum(out double v, int depth)
        {
            SkipSpace();
            if (!Product(out v, depth))
            {
                return false;
            }

            while (true)
            {
                SkipSpace();
                if (_i < _s.Length && _s[_i] is '+' or '-' && _i + 1 < _s.Length && IsSpace(_s[_i + 1]))
                {
                    char op = _s[_i++];
                    SkipSpace();
                    if (!Product(out double r, depth))
                    {
                        return false;
                    }

                    v = op == '+' ? v + r : v - r;
                }
                else
                {
                    return true;
                }
            }
        }

        private bool Product(out double v, int depth)
        {
            if (!Operand(out v, depth))
            {
                return false;
            }

            while (true)
            {
                SkipSpace();
                if (_i < _s.Length && _s[_i] is '*' or '/')
                {
                    char op = _s[_i++];
                    SkipSpace();
                    if (!Operand(out double r, depth))
                    {
                        return false;
                    }

                    if (op == '/' && r == 0)
                    {
                        return false;
                    }

                    v = op == '*' ? v * r : v / r;
                }
                else
                {
                    return true;
                }
            }
        }

        private bool Operand(out double v, int depth)
        {
            v = 0;
            if (depth <= 16 && _i < _s.Length && _s[_i] == '(')
            {
                _i++;
                if (!Sum(out v, depth + 1))
                {
                    return false;
                }

                SkipSpace();
                if (_i >= _s.Length || _s[_i] != ')')
                {
                    return false;
                }

                _i++;
                return true;
            }

            return Value(out v, depth);
        }

        private bool Dimension(out double v)
        {
            v = 0;
            int start = _i;
            if (_i < _s.Length && _s[_i] is '+' or '-')
            {
                _i++;
            }

            while (_i < _s.Length && (_s[_i] is >= '0' and <= '9' || _s[_i] == '.'))
            {
                _i++;
            }

            if (_i == start || !double.TryParse(_s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double n))
            {
                return false;
            }

            int u = _i;
            while (_i < _s.Length && char.IsAsciiLetter(_s[_i]))
            {
                _i++;
            }

            string unit = _s[u.._i].ToLowerInvariant();
            double scale;
            switch (unit)
            {
                case "px":
                    scale = 1;
                    break;
                case "em":
                case "rem":
                    scale = 16;
                    break;
                case "ex":
                case "ch":
                    scale = 8;
                    break;
                case "vw":
                case "vi":
                case "svw":
                case "lvw":
                case "dvw":
                    scale = _vw / 100;
                    break;
                case "cm":
                    scale = 96 / 2.54;
                    break;
                case "mm":
                    scale = 96 / 25.4;
                    break;
                case "q":
                    scale = 96 / 101.6;
                    break;
                case "in":
                    scale = 96;
                    break;
                case "pt":
                    scale = 96.0 / 72;
                    break;
                case "pc":
                    scale = 16;
                    break;
                case "":
                    // A bare number is a length only when it is zero (CSS Values 4 §5.1); inside calc() it is a multiplier.
                    v = n;
                    return true;
                default:
                    return false; // vh, vmin, vmax and the rest need a viewport height the sizes attribute does not receive here
            }

            v = n * scale;
            return true;
        }
    }

    /// <summary>
    /// HTML "select an image source from a source set": every candidate gets a density (a <c>w</c> candidate's width over the source
    /// size), and the one with the smallest density at or above <paramref name="devicePixelRatio"/> wins; failing that, the largest.
    /// </summary>
    internal static bool Select(List<ImageCandidate> candidates, double sourceSize, double devicePixelRatio, out ImageCandidate chosen, out double density)
    {
        chosen = default;
        density = 1;
        bool found = false, haveAtOrAbove = false;
        double best = 0;
        foreach (ImageCandidate c in candidates)
        {
            double d;
            if (c.Width > 0)
            {
                // "Update the source set": a width descriptor becomes a density against the slot size; an x candidate keeps its own.
                d = sourceSize > 0 ? c.Width / sourceSize : double.PositiveInfinity;
            }
            else
            {
                d = c.Density;
            }

            if (double.IsInfinity(d) || double.IsNaN(d))
            {
                continue;
            }

            bool above = d >= devicePixelRatio;
            bool better;
            if (!found)
            {
                better = true;
            }
            else if (above && !haveAtOrAbove)
            {
                better = true;
            }
            else if (above && haveAtOrAbove)
            {
                better = d < best; // ties keep the earlier entry
            }
            else if (!above && !haveAtOrAbove)
            {
                better = d > best;
            }
            else
            {
                better = false;
            }

            if (better)
            {
                found = true;
                haveAtOrAbove = above;
                best = d;
                chosen = c;
                density = d;
            }
        }

        return found;
    }
}
