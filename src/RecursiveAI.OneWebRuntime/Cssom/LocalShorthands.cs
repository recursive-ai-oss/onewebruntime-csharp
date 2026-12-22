using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml.Css;

namespace RecursiveAI.OneWebRuntime.Cssom;

// Shorthands that browsers split into longhands and the cascade keeps whole. Splitting them lets a script read and remove each longhand
// of a declaration block on its own (CSSOM §6.6.1); an omitted part is "initial".
internal static class LocalShorthands
{
    private static readonly Dictionary<string, string[]> s_longhands = new(StringComparer.Ordinal)
    {
        ["-webkit-text-stroke"] = ["-webkit-text-stroke-width", "-webkit-text-stroke-color"],
        ["marker"] = ["marker-start", "marker-mid", "marker-end"],
        ["position-try"] = ["position-try-order", "position-try-fallbacks"],
        ["rule"] = ["column-rule-width", "column-rule-style", "column-rule-color", "row-rule-width", "row-rule-style", "row-rule-color"],
        ["scroll-timeline"] = ["scroll-timeline-name", "scroll-timeline-axis"],
        ["text-emphasis"] = ["text-emphasis-style", "text-emphasis-color"],
        ["view-timeline"] = ["view-timeline-name", "view-timeline-axis", "view-timeline-inset"],
    };

    /// <summary>The longhands a valid value of one of these shorthands sets, or null for any other property or a value with <c>var()</c>.</summary>
    public static (string Name, string Value)[]? Expand(string name, string value)
    {
        if (!s_longhands.TryGetValue(name, out string[]? longhands) || value.Contains("var(", StringComparison.Ordinal))
        {
            return null;
        }

        if (value is "initial" or "inherit" or "unset" or "revert" or "revert-layer")
        {
            return [.. longhands.Select(l => (l, value))];
        }

        var values = new string[longhands.Length];
        List<string> parts = CssStrings.SplitTopLevel(value, ' ');
        switch (name)
        {
            case "marker":
                Array.Fill(values, value);
                break;
            case "-webkit-text-stroke":
                values[0] = string.Join(' ', parts.Where(p => !IsColor(p)));
                values[1] = string.Join(' ', parts.Where(IsColor));
                break;
            case "text-emphasis":
                values[0] = string.Join(' ', parts.Where(p => !IsColor(p)));
                values[1] = string.Join(' ', parts.Where(IsColor));
                break;
            case "position-try":
                bool ordered = parts[0] is "normal" or "most-width" or "most-height" or "most-block-size" or "most-inline-size";
                values[0] = ordered ? parts[0] : "normal";
                values[1] = string.Join(' ', parts.Skip(ordered ? 1 : 0));
                break;
            case "rule":
                values[0] = string.Join(' ', parts.Where(p => !IsColor(p) && !IsLineStyle(p)));
                values[1] = string.Join(' ', parts.Where(IsLineStyle));
                values[2] = string.Join(' ', parts.Where(IsColor));
                for (int i = 0; i < 3; i++)
                {
                    values[i + 3] = values[i];
                }

                break;
            default:
                // A comma-separated list of timelines: a name, then an axis and, for view timelines, an inset.
                var lists = longhands.Select(_ => new List<string>()).ToArray();
                foreach (string item in CssStrings.SplitTopLevel(value, ','))
                {
                    List<string> words = CssStrings.SplitTopLevel(item, ' ');
                    string? axis = words.Skip(1).FirstOrDefault(IsAxis);
                    lists[0].Add(words[0]);
                    lists[1].Add(axis ?? "block");
                    if (lists.Length > 2)
                    {
                        string inset = string.Join(' ', words.Skip(1).Where(w => !IsAxis(w)));
                        lists[2].Add(inset.Length > 0 ? inset : "auto");
                    }
                }

                values = [.. lists.Select(l => string.Join(", ", l))];
                break;
        }

        return [.. longhands.Select((l, i) => (l, values[i].Length > 0 ? values[i] : "initial"))];
    }

    /// <summary>The shorthand's value from longhands set one by one; null for any other property or when one is missing.</summary>
    public static string? Compose(string name, Func<string, string?> longhand)
    {
        if (!s_longhands.TryGetValue(name, out string[]? longhands))
        {
            return null;
        }

        string?[] values = [.. longhands.Select(longhand)];
        if (values.Any(v => v is null))
        {
            return null;
        }

        return name switch
        {
            "marker" => values.Distinct().Count() == 1 ? values[0] : null,
            "rule" => values[0] == values[3] && values[1] == values[4] && values[2] == values[5] ? string.Join(' ', values.Take(3).Where(v => v != "initial")) : null,
            _ when values.Any(v => v!.Contains(',', StringComparison.Ordinal)) => null,
            _ => string.Join(' ', values.Where(v => v is not ("initial" or "auto" or "block" or "normal"))) is { Length: > 0 } set ? set : values[0],
        };
    }

    private static bool IsColor(string part) => CssColor.TryParse(part, out _);

    private static bool IsLineStyle(string part) => part is "none" or "hidden" or "dotted" or "dashed" or "solid" or "double" or "groove" or "ridge" or "inset" or "outset";

    private static bool IsAxis(string word) => word is "block" or "inline" or "x" or "y";
}
