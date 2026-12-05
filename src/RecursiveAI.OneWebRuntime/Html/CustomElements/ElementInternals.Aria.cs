using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

// ARIAMixin on ElementInternals (HTML 4.13.7.1, ARIA in the Accessibility API mappings): the values a custom element's class sets here are
// the element's default accessibility values; a content attribute of the same name on the element wins. The string-valued members are
// generated over these two helpers; they hold the value in the internals, never in an attribute.
public partial class ElementInternals
{
    private Dictionary<string, string>? _defaultAria;

    /// <summary>The default value stored for the ARIA content attribute <paramref name="attribute"/> (<c>role</c>, <c>aria-label</c>, ...), or null.</summary>
    internal string? GetDefaultAria(string attribute) =>
        _defaultAria is not null && _defaultAria.TryGetValue(attribute, out string? value) ? value : null;

    private void SetDefaultAria(string attribute, string? value)
    {
        if (value is null)
        {
            _defaultAria?.Remove(attribute);
            return;
        }

        (_defaultAria ??= new Dictionary<string, string>(StringComparer.Ordinal))[attribute] = value;
    }

    private Dictionary<string, Element>? _defaultAriaElement;
    private Dictionary<string, IReadOnlyList<Element>>? _defaultAriaElements;

    internal Element? GetDefaultAriaElement(string attribute) =>
        _defaultAriaElement is not null && _defaultAriaElement.TryGetValue(attribute, out var value) ? value : null;

    private void SetDefaultAriaElement(string attribute, Element? value)
    {
        if (value is null)
        {
            _defaultAriaElement?.Remove(attribute);
            return;
        }

        (_defaultAriaElement ??= new Dictionary<string, Element>(StringComparer.Ordinal))[attribute] = value;
    }

    internal IReadOnlyList<Element>? GetDefaultAriaElements(string attribute) =>
        _defaultAriaElements is not null && _defaultAriaElements.TryGetValue(attribute, out var value) ? value : null;

    private void SetDefaultAriaElements(string attribute, IReadOnlyList<Element>? value)
    {
        if (value is null)
        {
            _defaultAriaElements?.Remove(attribute);
            return;
        }

        (_defaultAriaElements ??= new Dictionary<string, IReadOnlyList<Element>>(StringComparer.Ordinal))[attribute] = new List<Element>(value).AsReadOnly();
    }
}
