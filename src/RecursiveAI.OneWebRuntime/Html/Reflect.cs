using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>How an integer attribute is limited (HTML §2.6.1 "limited to only non-negative numbers" and its siblings).</summary>
internal enum Limit
{
    /// <summary>A signed <c>long</c> with no limit.</summary>
    Signed,
    /// <summary>An <c>unsigned long</c>: values up to 2147483647 are kept, others become the default.</summary>
    Unsigned,
    /// <summary>Clamped to a range; the getter and the setter both clamp.</summary>
    Clamped,
    /// <summary>Only non-negative numbers: the setter throws <c>IndexSizeError</c> for a negative value.</summary>
    NonNegative,
    /// <summary>Only positive numbers: the setter throws <c>IndexSizeError</c> for zero (and below, for a double).</summary>
    Positive,
    /// <summary>Only positive numbers, with the default used for anything else.</summary>
    PositiveWithFallback,
    /// <summary>A double with no limit.</summary>
    Any,
}

/// <summary>
/// The reflection helpers behind generated attributes (HTML §2.6.1 "Reflecting content attributes in IDL attributes"): each reads or
/// writes one content attribute with the conversion the specification names. Writes go through <see cref="Element.SetAttribute"/>, so
/// custom element reactions and mutation records happen as for a script <c>setAttribute</c>.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal static class Reflect
{
    /// <summary>A string attribute: the content attribute's value, or the empty string when absent.</summary>
    public static string GetString(Element e, string attr) => e.MNode.GetAttribute(attr) ?? string.Empty;

    /// <summary>Sets the content attribute to <paramref name="value"/>.</summary>
    public static void SetString(Element e, string attr, string value) => e.SetAttribute(attr, value);

    /// <summary>A nullable string attribute: null when the content attribute is absent.</summary>
    public static string? GetStringOrNull(Element e, string attr) => e.MNode.GetAttribute(attr);

    /// <summary>Sets the content attribute, or removes it for null.</summary>
    public static void SetStringOrNull(Element e, string attr, string? value)
    {
        if (value is null)
        {
            e.RemoveAttribute(attr);
        }
        else
        {
            e.SetAttribute(attr, value);
        }
    }

    /// <summary>A boolean attribute: true when the content attribute is present.</summary>
    public static bool GetBool(Element e, string attr) => e.MNode.HasAttribute(attr);

    /// <summary>Sets the boolean attribute to the empty string, or removes it.</summary>
    public static void SetBool(Element e, string attr, bool value)
    {
        if (value)
        {
            if (!e.MNode.HasAttribute(attr))
            {
                e.SetAttribute(attr, string.Empty);
            }
        }
        else
        {
            e.RemoveAttribute(attr);
        }
    }

    /// <summary>A URL attribute (HTML §2.6.1, "reflect ... URL"): absent gives the empty string, a value that parses is returned resolved against the document's base URL, anything else is returned as written.</summary>
    public static string GetUrl(Element e, string attr)
    {
        var v = e.MNode.GetAttribute(attr);
        if (v is null)
        {
            return string.Empty;
        }
        return UrlResolution.Resolve(v, e.NodeDocument.BaseUrl, e.NodeDocument.UrlEncoding) ?? v;
    }

    /// <summary>An enumerated attribute (HTML §2.6.1 "limited to only known values"): the canonical keyword, or the missing or invalid default.</summary>
    /// <param name="e">The element.</param>
    /// <param name="attr">The content attribute.</param>
    /// <param name="keywords">Canonical keywords.</param>
    /// <param name="aliases">Extra (value, canonical keyword) pairs, or null.</param>
    /// <param name="missing">The value when absent (null is the IDL null).</param>
    /// <param name="invalid">The value for an unknown keyword.</param>
    public static string? GetEnumerated(Element e, string attr, string[] keywords, (string, string)[]? aliases, string? missing, string? invalid)
    {
        var v = e.MNode.GetAttribute(attr);
        if (v is null)
        {
            return missing;
        }
        if (aliases is not null)
        {
            foreach (var (from, to) in aliases)
            {
                if (AsciiEqualsIgnoreCase(from, v))
                {
                    return to;
                }
            }
        }
        foreach (var k in keywords)
        {
            if (AsciiEqualsIgnoreCase(k, v))
            {
                return k;
            }
        }
        return invalid;
    }

    internal static bool AsciiEqualsIgnoreCase(string a, string b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        for (int i = 0; i < a.Length; i++)
        {
            char x = a[i], y = b[i];
            if (x >= 'A' && x <= 'Z')
            {
                x = (char)(x + 32);
            }
            if (y >= 'A' && y <= 'Z')
            {
                y = (char)(y + 32);
            }
            if (x != y)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>HTML §2.3.4.2 "rules for parsing integers": null on error. A value beyond ±2^53 saturates (every caller range-checks).</summary>
    public static long? ParseInteger(string? s)
    {
        if (s is null)
        {
            return null;
        }
        int i = 0;
        while (i < s.Length && IsSpace(s[i]))
        {
            i++;
        }
        if (i >= s.Length)
        {
            return null;
        }
        bool neg = false;
        if (s[i] == '-')
        {
            neg = true;
            i++;
        }
        else if (s[i] == '+')
        {
            i++;
        }
        if (i >= s.Length || s[i] < '0' || s[i] > '9')
        {
            return null;
        }
        long v = 0;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9')
        {
            if (v < (1L << 53))
            {
                v = checked(v * 10 + (s[i] - '0'));
            }
            i++;
        }
        return neg ? -v : v;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    /// <summary>The getter of an integer attribute with its default, bounds and limit.</summary>
    public static long GetInteger(Element e, string attr, long def, long min, long max, Limit limit)
    {
        var parsed = ParseInteger(e.MNode.GetAttribute(attr));
        if (parsed is null)
        {
            return def;
        }
        long v = parsed.Value;
        switch (limit)
        {
            case Limit.Clamped:
                // HTML §2.6.1: clamped unsigned long: parsed as a non-negative integer, so a negative value is a parse failure (the default).
                return v < 0 ? def : Math.Clamp(v, min, max);
            case Limit.NonNegative:
                return v < 0 || v > max ? def : v;
            case Limit.Positive:
            case Limit.PositiveWithFallback:
                return v <= 0 || v > max ? def : v;
            default:
                return v < min || v > max ? def : v;
        }
    }

    /// <summary>The setter of an integer attribute.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> for a negative value of a non-negative attribute and for zero of a positive one.</exception>
    public static void SetInteger(Element e, string attr, long value, long def, long min, long max, Limit limit)
    {
        switch (limit)
        {
            case Limit.NonNegative:
                if (value < 0)
                {
                    throw new DomException("The value provided (" + value.ToString(CultureInfo.InvariantCulture) + ") is negative.", "IndexSizeError");
                }
                break;
            case Limit.Positive:
            case Limit.PositiveWithFallback:
                if (value <= 0)
                {
                    throw new DomException("The value provided (" + value.ToString(CultureInfo.InvariantCulture) + ") is not positive.", "IndexSizeError");
                }
                break;
            case Limit.Clamped:
                // "On setting, it behaves the same as a regular reflected unsigned integer": written as is up to 2147483647, else the default.
                if (value < 0 || value > int.MaxValue)
                {
                    value = def;
                }
                e.SetAttribute(attr, value.ToString(CultureInfo.InvariantCulture));
                return;
        }
        if (value > max || value < min)
        {
            value = def;
        }
        e.SetAttribute(attr, value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>HTML §2.3.4.3 "rules for parsing floating-point number values": null on error.</summary>
    public static double? ParseDouble(string? s)
    {
        if (s is null)
        {
            return null;
        }
        int i = 0;
        while (i < s.Length && IsSpace(s[i]))
        {
            i++;
        }
        int start = i;
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
        {
            i++;
        }
        int digitsStart = i;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9')
        {
            i++;
        }
        bool intDigits = i > digitsStart;
        bool fracDigits = false;
        if (i < s.Length && s[i] == '.')
        {
            int f = i + 1;
            int fs = f;
            while (f < s.Length && s[f] >= '0' && s[f] <= '9')
            {
                f++;
            }
            if (f > fs)
            {
                fracDigits = true;
                i = f;
            }
            else if (!intDigits)
            {
                return null;
            }
        }
        if (!intDigits && !fracDigits)
        {
            return null;
        }
        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            int x = i + 1;
            if (x < s.Length && (s[x] == '-' || s[x] == '+'))
            {
                x++;
            }
            int xs = x;
            while (x < s.Length && s[x] >= '0' && s[x] <= '9')
            {
                x++;
            }
            if (x > xs)
            {
                i = x;
            }
        }
        if (!double.TryParse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || double.IsInfinity(d))
        {
            return null;
        }
        return d;
    }

    /// <summary>The getter of a double attribute.</summary>
    public static double GetDouble(Element e, string attr, double def, Limit limit)
    {
        var d = ParseDouble(e.MNode.GetAttribute(attr));
        if (d is null || (limit == Limit.Positive && d.Value <= 0))
        {
            return def;
        }
        return d.Value;
    }

    /// <summary>The setter of a double attribute.</summary>
    public static void SetDouble(Element e, string attr, double value, Limit limit)
    {
        if (limit == Limit.Positive && value <= 0)
        {
            // HTML §2.6.1, "limited to only positive numbers" on a double: a value that is not greater than zero leaves the attribute as it was.
            return;
        }
        e.SetAttribute(attr, NumberToString(value));
    }

    /// <summary>HTML §2.3.4.3 "best representation of the number as a floating-point number": the ECMAScript Number-to-String form.</summary>
    public static string NumberToString(double v)
    {
        if (double.IsNaN(v))
        {
            return "NaN";
        }
        if (double.IsInfinity(v))
        {
            return v > 0 ? "Infinity" : "-Infinity";
        }
        string r = v.ToString("R", CultureInfo.InvariantCulture);
        int ePos = r.IndexOf('E', StringComparison.Ordinal);
        if (ePos < 0)
        {
            return r == "-0" ? "0" : r;
        }
        // "1E-07" and "1.5E+21" become the script forms "1e-7" and "1.5e+21"; mid-range exponents print in full in script.
        string mant = r.Substring(0, ePos);
        int exp = int.Parse(r.AsSpan(ePos + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        if (exp >= -7 && exp < 21)
        {
            return ((decimal)v).ToString(CultureInfo.InvariantCulture);
        }
        return mant + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A reflected <c>DOMTokenList</c>: one list per element and attribute ([SameObject]).</summary>
    public static DOMTokenList TokenList(Element e, string attr)
    {
        e.ReflectedLists ??= new Dictionary<string, DOMTokenList>(StringComparer.Ordinal);
        if (!e.ReflectedLists.TryGetValue(attr, out var list))
        {
            list = new TokenList(e, attr);
            e.ReflectedLists[attr] = list;
        }
        return list;
    }

    /// <summary>
    /// A reflected element reference (HTML §2.6.1 "reflecting ... element references"): the explicitly set element while it is still in
    /// a tree the attribute can see, else the first element in the tree with the id the attribute names.
    /// </summary>
    public static Element? GetElement(Element e, string attr)
    {
        var value = e.MNode.GetAttribute(attr);
        if (value is null)
        {
            return null;
        }
        if (e.ExplicitReferences is not null && e.ExplicitReferences.TryGetValue(attr, out var explicitElement))
        {
            return VisibleFrom(e, explicitElement) ? explicitElement : null;
        }
        if (value.Length == 0)
        {
            return null;
        }
        var root = e.GetRootNode(null);
        return root switch
        {
            Dom.Document d => d.GetElementById(value),
            ShadowRoot s => s.GetElementById(value),
            DocumentFragment f => f.GetElementById(value),
            _ => null,
        };
    }

    /// <summary>Sets the attribute to the empty string and remembers the element; null removes the attribute.</summary>
    public static void SetElement(Element e, string attr, Element? value)
    {
        if (value is null)
        {
            e.ExplicitReferences?.Remove(attr);
            e.RemoveAttribute(attr);
            return;
        }
        e.ExplicitReferences ??= new Dictionary<string, Element>(StringComparer.Ordinal);
        e.ExplicitReferences[attr] = value;
        e.SetAttribute(attr, string.Empty);
    }

    private static readonly char[] AsciiWhitespace = [' ', '\t', '\n', '\f', '\r'];

    /// <summary>
    /// Reflects an element-list attribute (HTML 2.6.1, "attr-associated elements"): the explicitly set elements that are still visible from
    /// <paramref name="e"/> when script set the property, else the elements the space-separated ids in the content attribute name; null when
    /// the attribute is absent.
    /// </summary>
    public static IReadOnlyList<Element>? GetElements(Element e, string attr)
    {
        var value = e.MNode.GetAttribute(attr);
        if (value is null)
        {
            return null;
        }
        var result = new List<Element>();
        if (e.ExplicitReferenceLists is not null && e.ExplicitReferenceLists.TryGetValue(attr, out var explicitList))
        {
            foreach (var target in explicitList)
            {
                if (VisibleFrom(e, target))
                {
                    result.Add(target);
                }
            }
            return result.AsReadOnly();
        }
        var root = e.GetRootNode(null);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in value.Split(AsciiWhitespace, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!seen.Add(id))
            {
                continue;
            }
            Element? found = root switch
            {
                Dom.Document d => d.GetElementById(id),
                ShadowRoot s => s.GetElementById(id),
                DocumentFragment f => f.GetElementById(id),
                _ => null,
            };
            if (found is not null)
            {
                result.Add(found);
            }
        }
        return result.AsReadOnly();
    }

    /// <summary>Sets the attribute to the empty string and remembers the elements; null removes the attribute and forgets them.</summary>
    public static void SetElements(Element e, string attr, IReadOnlyList<Element>? value)
    {
        if (value is null)
        {
            e.ExplicitReferenceLists?.Remove(attr);
            e.RemoveAttribute(attr);
            return;
        }
        e.ExplicitReferenceLists ??= new Dictionary<string, IReadOnlyList<Element>>(StringComparer.Ordinal);
        e.ExplicitReferenceLists[attr] = new List<Element>(value).AsReadOnly();
        e.SetAttribute(attr, string.Empty);
    }

    // HTML §2.6.1 "attr-associated element": the target must be in the element's tree, or in a tree whose root is a shadow-including ancestor of it.
    private static bool VisibleFrom(Element from, Element target)
    {
        var targetRoot = target.GetRootNode(null);
        Node root = from.GetRootNode(null);
        for (int depth = 0; depth < 1024; depth++)
        {
            if (ReferenceEquals(root, targetRoot))
            {
                return true;
            }
            if (root is ShadowRoot sr)
            {
                root = sr.Host.GetRootNode(null);
            }
            else
            {
                return false;
            }
        }
        return false;
    }
}
