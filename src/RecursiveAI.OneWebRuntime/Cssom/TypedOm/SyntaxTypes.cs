using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Css;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>The kinds of typed value a property's grammar takes in place of a keyword (CSS Typed OM §3 "match a grammar").</summary>
[Flags]
internal enum ValueKinds
{
    None = 0,
    Length = 1,
    Percent = 2,
    Number = 4,
    Angle = 8,
    Time = 16,
    Frequency = 32,
    Resolution = 64,
    Flex = 128,
    Transform = 256,
    LengthPercentage = Length | Percent,
}

/// <summary>
/// Reads a property's value syntax (the property table's grammar text) for the numeric and transform types it accepts, so a typed value of a kind the
/// grammar lacks is refused before the CSSOM's more permissive text check sees it.
/// </summary>
internal static class SyntaxTypes
{
    private static readonly ConcurrentDictionary<string, ValueKinds> s_cache = new(StringComparer.Ordinal);

    // Types the grammar texts name without defining; each stands for the kinds it can start with at the top level of a value.
    private static readonly Dictionary<string, ValueKinds> s_named = new(StringComparer.Ordinal)
    {
        ["length"] = ValueKinds.Length,
        ["percentage"] = ValueKinds.Percent,
        ["length-percentage"] = ValueKinds.LengthPercentage,
        ["number"] = ValueKinds.Number,
        ["integer"] = ValueKinds.Number,
        ["ratio"] = ValueKinds.Number,
        ["number-or-percentage"] = ValueKinds.Number | ValueKinds.Percent,
        ["opacity-value"] = ValueKinds.Number | ValueKinds.Percent,
        ["alpha-value"] = ValueKinds.Number | ValueKinds.Percent,
        ["angle"] = ValueKinds.Angle,
        ["time"] = ValueKinds.Time,
        ["frequency"] = ValueKinds.Frequency,
        ["resolution"] = ValueKinds.Resolution,
        ["flex"] = ValueKinds.Flex,
        ["line-width"] = ValueKinds.Length,
        ["box-size"] = ValueKinds.LengthPercentage,
        ["inset-value"] = ValueKinds.LengthPercentage,
        ["bg-size"] = ValueKinds.LengthPercentage,
        ["bg-position"] = ValueKinds.LengthPercentage,
        ["position"] = ValueKinds.LengthPercentage,
        ["border-radius"] = ValueKinds.LengthPercentage,
        ["track-size"] = ValueKinds.LengthPercentage | ValueKinds.Flex,
        ["track-list"] = ValueKinds.LengthPercentage | ValueKinds.Flex,
        ["explicit-track-list"] = ValueKinds.LengthPercentage | ValueKinds.Flex,
        ["auto-track-list"] = ValueKinds.LengthPercentage | ValueKinds.Flex,
        ["font-weight-absolute"] = ValueKinds.Number,
        ["single-animation-iteration-count"] = ValueKinds.Number,
        ["transform-list"] = ValueKinds.Transform,
        ["transform-function"] = ValueKinds.Transform,
        ["line-height"] = ValueKinds.Number | ValueKinds.LengthPercentage,
    };

    /// <summary>The numeric and transform kinds the property accepts at the top level of a value; <see cref="ValueKinds.None"/> for a property that takes keywords and other types only.</summary>
    public static ValueKinds Of(string property) => s_cache.GetOrAdd(property, static p => Scan(p, 0));

    private static ValueKinds Scan(string property, int depth)
    {
        if (depth > 8 || !PropertyTable.TryGet(property, out PropertyInfo? info) || info.Syntax is not { } syntax)
        {
            return ValueKinds.None;
        }

        ValueKinds kinds = ValueKinds.None;
        int paren = 0;
        for (int i = 0; i < syntax.Length; i++)
        {
            char c = syntax[i];
            if (c == '(')
            {
                paren++;
            }
            else if (c == ')')
            {
                paren--;
            }
            else if (c == '<' && paren == 0)
            {
                int end = syntax.IndexOf('>', i);
                if (end < 0)
                {
                    break;
                }

                string name = syntax.Substring(i + 1, end - i - 1);
                i = end;
                if (name.StartsWith('\'') && name.EndsWith('\''))
                {
                    kinds |= Scan(name.Substring(1, name.Length - 2), depth + 1);
                    continue;
                }

                int space = name.IndexOf(' ');
                if (space > 0)
                {
                    name = name.Substring(0, space);
                }

                if (s_named.TryGetValue(name, out ValueKinds k))
                {
                    kinds |= k;
                }
            }
        }

        return kinds;
    }

    /// <summary>The kind a numeric value stands for, or <see cref="ValueKinds.None"/> for a type no property takes alone (such as length times time).</summary>
    public static ValueKinds KindOf(CSSNumericValue value)
    {
        NumType t = value.NType;
        if (t.IsNumber())
        {
            return ValueKinds.Number;
        }

        if (t.Matches(BaseType.Length))
        {
            // A length with a percentage resolved against it (hint) is a <length-percentage>.
            return t.Hint is BaseType.Length ? ValueKinds.LengthPercentage : ValueKinds.Length;
        }

        if (t.Matches(BaseType.Percent))
        {
            return ValueKinds.Percent;
        }

        if (t.Hint is { } h && t.Matches(h))
        {
            return h switch
            {
                BaseType.Angle => ValueKinds.Angle | ValueKinds.Percent,
                BaseType.Time => ValueKinds.Time | ValueKinds.Percent,
                _ => ValueKinds.None,
            };
        }

        return t.Matches(BaseType.Angle) ? ValueKinds.Angle
            : t.Matches(BaseType.Time) ? ValueKinds.Time
            : t.Matches(BaseType.Frequency) ? ValueKinds.Frequency
            : t.Matches(BaseType.Resolution) ? ValueKinds.Resolution
            : t.Matches(BaseType.Flex) ? ValueKinds.Flex
            : ValueKinds.None;
    }

    /// <summary>True when the property's grammar accepts a value of this kind (every part of a combined kind must be accepted).</summary>
    public static bool Accepts(string property, ValueKinds needed)
    {
        if (needed == ValueKinds.None)
        {
            return false;
        }

        return (Of(property) & needed) == needed;
    }
}
