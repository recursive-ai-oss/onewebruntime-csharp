using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Cssom;

// Property names a browser answers in computed style that the property table does not list: prefixed forms of standard properties, and
// prefixed properties with no effect here, which read as their initial values. All observed in Chrome.
internal static class BrowserProperties
{
    // The standard property a prefixed name stands for.
    public static readonly Dictionary<string, string> Aliases = Build();

    public static readonly Dictionary<string, string> Constants = new(StringComparer.Ordinal)
    {
        ["-webkit-app-region"] = "none",
        ["-webkit-box-reflect"] = "none",
        ["-webkit-font-smoothing"] = "auto",
        ["-webkit-locale"] = "auto",
        ["-webkit-mask-position-x"] = "0%",
        ["-webkit-mask-position-y"] = "0%",
        ["-webkit-rtl-ordering"] = "logical",
        ["-webkit-ruby-position"] = "before",
        ["-webkit-tap-highlight-color"] = "rgba(0, 0, 0, 0.18)",
        ["-webkit-text-combine"] = "none",
        ["-webkit-text-orientation"] = "vertical-right",
        ["-webkit-text-security"] = "none",
        ["-webkit-user-drag"] = "auto",
        ["-webkit-user-modify"] = "read-only",
        ["app-region"] = "none",
        ["buffered-rendering"] = "auto",
        ["color-rendering"] = "auto",
    };

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["-webkit-border-horizontal-spacing"] = "border-spacing",
            ["-webkit-border-vertical-spacing"] = "border-spacing",
            ["-webkit-column-break-after"] = "break-after",
            ["-webkit-column-break-before"] = "break-before",
            ["-webkit-column-break-inside"] = "break-inside",
            ["-webkit-logical-height"] = "block-size",
            ["-webkit-logical-width"] = "inline-size",
            ["-webkit-max-logical-height"] = "max-block-size",
            ["-webkit-max-logical-width"] = "max-inline-size",
            ["-webkit-min-logical-height"] = "min-block-size",
            ["-webkit-min-logical-width"] = "min-inline-size",
            ["-webkit-text-decorations-in-effect"] = "text-decoration-line",
        };
        foreach ((string prefixed, string logical) in new[] { ("after", "block-end"), ("before", "block-start"), ("end", "inline-end"), ("start", "inline-start") })
        {
            map["-webkit-margin-" + prefixed] = "margin-" + logical;
            map["-webkit-padding-" + prefixed] = "padding-" + logical;
            foreach (string part in new[] { "", "-color", "-style", "-width" })
            {
                map["-webkit-border-" + prefixed + part] = "border-" + logical + part;
            }
        }

        // The rest only drop the prefix.
        foreach (string name in new[]
        {
            "border-image", "box-decoration-break", "clip-path", "column-count", "column-gap", "column-rule", "column-rule-color",
            "column-rule-style", "column-rule-width", "column-span", "column-width", "columns", "font-feature-settings", "hyphenate-character",
            "line-break", "opacity", "print-color-adjust", "shape-image-threshold", "shape-margin", "shape-outside", "text-emphasis",
            "text-emphasis-color", "text-emphasis-position", "text-emphasis-style", "writing-mode",
        })
        {
            map["-webkit-" + name] = name;
        }

        return map;
    }
}
