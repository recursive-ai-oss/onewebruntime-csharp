using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RecursiveAI.OneHtml.Css;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>One property attribute of <see cref="CSSStyleProperties"/> (CSSOM §6.7.1): the name script uses and the CSS property it reads and writes.</summary>
/// <param name="Name">The attribute name: camel-cased (<c>backgroundColor</c>), webkit-cased (<c>webkitMask</c>) or dashed (<c>background-color</c>).</param>
/// <param name="Property">The CSS property name (<c>background-color</c>).</param>
public readonly record struct CssPropertyName(string Name, string Property);

/// <summary>
/// The property attributes of <c>CSSStyleProperties</c> (CSSOM §6.7.1 "the CSSStyleProperties interface"): for each supported CSS
/// property, a camel-cased attribute, a webkit-cased attribute for <c>-webkit-</c> properties, and a dashed attribute. They are not in
/// the Web IDL, so this table is what a binding layer uses to expose them. The list is built on first use from OneHtml's property table
/// (the properties the cascade supports) and never changes afterwards.
/// </summary>
/// <remarks>Threading: immutable once built; safe from any thread. <c>float</c> reads as <c>float</c> here and as the IDL attribute <c>cssFloat</c>.</remarks>
public static class CssPropertyNames
{
    private static readonly object s_gate = new();
    private static CssPropertyName[]? s_all;
    private static Dictionary<string, string>? s_byName;

    private static readonly string[] s_descriptors =
    [
        "additive-symbols", "ascent-override", "base-palette", "descent-override", "fallback", "font-display", "inherits", "initial-value",
        "line-gap-override", "navigation", "negative", "override-colors", "pad", "page-orientation", "prefix", "range", "result", "size-adjust",
        "src", "suffix", "symbols", "syntax", "system", "types", "unicode-range",
    ];

    /// <summary>Every property attribute, ordered by property name then camel-cased, webkit-cased, dashed.</summary>
    public static IReadOnlyList<CssPropertyName> All => Build();

    /// <summary>The CSS property an attribute name stands for.</summary>
    /// <param name="attribute">An attribute name such as <c>backgroundColor</c>, <c>webkitMask</c> or <c>background-color</c>; case-sensitive.</param>
    /// <param name="property">The CSS property name.</param>
    /// <returns>False when the name is not a property attribute.</returns>
    public static bool TryGetProperty(string attribute, out string property)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        Build();
        return s_byName!.TryGetValue(attribute, out property!);
    }

    /// <summary>CSSOM §6.7.1 "CSS property to IDL attribute": the camel-cased attribute of a property (or the webkit-cased one for <c>-webkit-</c> names).</summary>
    /// <param name="property">A CSS property name in lower case.</param>
    public static string ToCamelCase(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        var sb = new StringBuilder(property.Length);
        bool upper = false;
        string p = property.StartsWith("-webkit-", StringComparison.Ordinal) ? property[1..] : property;
        foreach (char c in p)
        {
            if (c == '-')
            {
                upper = true;
            }
            else
            {
                sb.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
        }

        return sb.ToString();
    }

    private static CssPropertyName[] Build()
    {
        if (s_all is { } done)
        {
            return done;
        }

        lock (s_gate)
        {
            if (s_all is { } again)
            {
                return again;
            }

            var names = new List<string>();
            foreach (PropertyInfo p in PropertyTable.All)
            {
                names.Add(p.Name);
            }

            foreach (string name in BrowserProperties.Aliases.Keys.Concat(BrowserProperties.Constants.Keys))
            {
                if (!PropertyTable.TryGet(name, out _))
                {
                    names.Add(name);
                }
            }

            // At-rule descriptors, which browsers also give every style object as attributes (pages test for them); on an element's style they
            // read as empty and take no value.
            names.AddRange(s_descriptors.Where(n => !PropertyTable.TryGet(n, out _)));

            names.Sort(StringComparer.Ordinal);
            var list = new List<CssPropertyName>(names.Count * 2);
            var map = new Dictionary<string, string>(names.Count * 3, StringComparer.Ordinal);
            foreach (string name in names)
            {
                if (name.StartsWith("--", StringComparison.Ordinal) || name.EndsWith("-tbd", StringComparison.Ordinal))
                {
                    continue;
                }

                // Attributes are listed camel-cased (also webkit-cased), then dashed; a name without a dash is all three at once.
                string camel = ToCamelCase(name);
                if (map.TryAdd(camel, name))
                {
                    list.Add(new CssPropertyName(camel, name));
                }

                // A -webkit- property has both casings: webkitLineClamp, and WebkitLineClamp as the leading dash gives it (what React writes).
                if (name.StartsWith("-webkit-", StringComparison.Ordinal))
                {
                    string capital = "W" + camel[1..];
                    if (map.TryAdd(capital, name))
                    {
                        list.Add(new CssPropertyName(capital, name));
                    }
                }

                if (map.TryAdd(name, name))
                {
                    list.Add(new CssPropertyName(name, name));
                }
            }

            s_byName = map;
            s_all = [.. list];
            return s_all;
        }
    }
}

public partial class CSSStyleProperties
{
    /// <summary>
    /// Reads a property attribute (CSSOM §6.7.1): the getter of <c>backgroundColor</c>, <c>webkitMask</c> or <c>background-color</c>.
    /// Bindings use it for every name in <see cref="CssPropertyNames.All"/>.
    /// </summary>
    /// <param name="attribute">An attribute name.</param>
    /// <param name="value">The property's serialized value, or the empty string.</param>
    /// <returns>False when <paramref name="attribute"/> is not a property attribute.</returns>
    public bool TryGetPropertyAttribute(string attribute, out string value)
    {
        if (CssPropertyNames.TryGetProperty(attribute, out string property))
        {
            value = GetPropertyValue(property);
            return true;
        }

        value = string.Empty;
        return false;
    }

    /// <summary>
    /// Writes a property attribute (CSSOM §6.7.1): the setter of <c>backgroundColor</c> and the like, which is <c>setProperty(property, value, "")</c>.
    /// </summary>
    /// <param name="attribute">An attribute name.</param>
    /// <param name="value">The new value; the empty string removes the property.</param>
    /// <returns>False when <paramref name="attribute"/> is not a property attribute.</returns>
    /// <exception cref="Dom.DomException"><c>NoModificationAllowedError</c> on a computed style.</exception>
    public bool TrySetPropertyAttribute(string attribute, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!CssPropertyNames.TryGetProperty(attribute, out string property))
        {
            return false;
        }

        SetProperty(property, value, string.Empty);
        return true;
    }
}
