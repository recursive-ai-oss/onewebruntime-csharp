using System;
using System.Collections.Generic;
using System.Globalization;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>The third argument of <c>window.open</c> (HTML §7.2.2.1, "tokenize the features argument" and the rules that read it).</summary>
internal sealed record WindowFeatures(bool NoOpener, bool NoReferrer, bool Popup, int? Width, int? Height, int? Left, int? Top)
{
    internal static WindowFeatures Parse(string features)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        while (i < features.Length)
        {
            while (i < features.Length && IsSeparator(features[i]))
            {
                i++;
            }

            int start = i;
            while (i < features.Length && !IsSeparator(features[i]))
            {
                i++;
            }

            string name = Normalize(features[start..i].ToLowerInvariant());
            while (i < features.Length && features[i] != '=' && features[i] != ',' && IsSeparator(features[i]))
            {
                i++;
            }

            string value = string.Empty;
            if (i < features.Length && features[i] == '=')
            {
                while (i < features.Length && features[i] != ',' && IsSeparator(features[i]))
                {
                    i++;
                }

                start = i;
                while (i < features.Length && !IsSeparator(features[i]))
                {
                    i++;
                }

                value = features[start..i].ToLowerInvariant();
            }

            if (name.Length > 0)
            {
                map[name] = value;
            }
        }

        bool noReferrer = IsOn(map, "noreferrer") == true;
        bool noOpener = noReferrer || IsOn(map, "noopener") == true;
        // "Check if a popup window is requested": features that leave out the browser's own controls ask for one.
        bool popup = false;
        bool any = false;
        foreach (string name in map.Keys)
        {
            any |= name is not ("noopener" or "noreferrer");
        }

        if (any)
        {
            popup = IsOn(map, "popup") ?? ((IsOn(map, "location") != true && IsOn(map, "toolbar") != true)
                || IsOn(map, "menubar") != true || IsOn(map, "resizable") == false || IsOn(map, "scrollbars") != true || IsOn(map, "status") != true);
        }

        return new WindowFeatures(noOpener, noReferrer, popup, Number(map, "width"), Number(map, "height"), Number(map, "left"), Number(map, "top"));
    }

    private static bool IsSeparator(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r' or '=' or ',';

    private static string Normalize(string name) => name switch
    {
        "screenx" => "left",
        "screeny" => "top",
        "innerwidth" => "width",
        "innerheight" => "height",
        _ => name,
    };

    private static bool? IsOn(Dictionary<string, string> map, string name) =>
        !map.TryGetValue(name, out string? value) ? null : value is "" or "yes" or "true" || Integer(value) is { } n && n != 0;

    private static int? Number(Dictionary<string, string> map, string name) => map.TryGetValue(name, out string? value) ? Integer(value) : null;

    // "Rules for parsing integers": what follows the digits is ignored.
    private static int? Integer(string value)
    {
        int end = value.Length > 0 && value[0] is '-' or '+' ? 1 : 0;
        while (end < value.Length && char.IsAsciiDigit(value[end]))
        {
            end++;
        }

        return int.TryParse(value.AsSpan(0, end), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int result) ? result : null;
    }
}
