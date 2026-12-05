using System;
using System.Globalization;

namespace RecursiveAI.OneWebRuntime.Animations;

/// <summary>
/// Whether text is a CSS <c>&lt;easing-function&gt;</c> (CSS Easing Functions 1 §2 to §4): the keywords, <c>cubic-bezier()</c> with x values in 0 to 1,
/// <c>steps()</c> with a positive count (at least 2 for <c>jump-none</c>) and <c>linear()</c> with number stops. The animation constructors
/// throw a <c>TypeError</c> for anything else (Web Animations 1 §6.5.1 "normalize specified timing").
/// </summary>
internal static class EasingSyntax
{
    internal static bool IsValid(string text)
    {
        string s = text.Trim().ToLowerInvariant();
        if (s is "linear" or "ease" or "ease-in" or "ease-out" or "ease-in-out" or "step-start" or "step-end")
        {
            return true;
        }
        int open = s.IndexOf('(', StringComparison.Ordinal);
        if (!s.EndsWith(')') || open < 1)
        {
            return false;
        }
        string name = s[..open];
        string[] args = s[(open + 1)..^1].Split(',');
        switch (name)
        {
            case "cubic-bezier":
                if (args.Length != 4)
                {
                    return false;
                }
                double[] v = new double[4];
                for (int i = 0; i < 4; i++)
                {
                    if (!double.TryParse(args[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i]))
                    {
                        return false;
                    }
                }
                return v[0] is >= 0 and <= 1 && v[2] is >= 0 and <= 1;
            case "steps":
                if (args.Length is < 1 or > 2 || !int.TryParse(args[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1)
                {
                    return false;
                }
                string position = args.Length == 2 ? args[1].Trim() : "end";
                return position switch
                {
                    "start" or "end" or "jump-start" or "jump-end" or "jump-both" => true,
                    "jump-none" => n >= 2,
                    _ => false,
                };
            case "linear":
                foreach (string stop in args)
                {
                    string[] parts = stop.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length is < 1 or > 3 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d))
                    {
                        return false;
                    }
                    for (int i = 1; i < parts.Length; i++)
                    {
                        if (!parts[i].EndsWith('%') || !double.TryParse(parts[i].AsSpan(0, parts[i].Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                        {
                            return false;
                        }
                    }
                }
                return true;
            default:
                return false;
        }
    }
}
