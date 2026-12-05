using System;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Selectors;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Cssom;

public static partial class CSS
{
    private static readonly SupportsOptions s_supportsOptions = new() { SelectorSupported = s => SelectorList.IsValidComplexSelector(s) };

    /// <summary>Implements <c>CSS.escape</c> (CSSOM §8.1): the CSSOM "serialize an identifier" of <paramref name="ident"/>.</summary>
    /// <param name="ident">Any text.</param>
    public static partial string Escape(string ident)
    {
        ArgumentNullException.ThrowIfNull(ident);
        return CssSerializer.SerializeIdentifier(ident);
    }

    /// <summary>
    /// Implements <c>CSS.supports(property, value)</c> (CSS Conditional 3 §7.1): whether the declaration is supported. A custom property
    /// takes any value; <c>!important</c> in the value makes it unsupported.
    /// </summary>
    /// <param name="property">A property name.</param>
    /// <param name="value">A value.</param>
    public static partial bool Supports(string property, string value)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        string name = property.StartsWith("--", StringComparison.Ordinal) ? property : CssStrings.AsciiLower(property);
        if (name.StartsWith("--", StringComparison.Ordinal) && value.Trim().Length == 0)
        {
            return false;
        }

        CssTree tree = CssTree.ParseDeclaration(name + ":" + value);
        foreach (CssNode n in tree.Root.Children)
        {
            if (n.Kind == CssNodeKind.Declaration && !n.IsImportant && n.Name == name)
            {
                return DeclarationSupport.IsSupported(name, n.Value);
            }
        }

        return false;
    }

    /// <summary>Implements <c>CSS.supports(conditionText)</c> (CSS Conditional 3 §7.1): parses the text as a supports condition, and when that fails again inside parentheses, so <c>display: flex</c> works.</summary>
    /// <param name="conditionText">A <c>@supports</c> condition.</param>
    public static partial bool Supports(string conditionText)
    {
        ArgumentNullException.ThrowIfNull(conditionText);
        SupportsCondition plain = SupportsCondition.Parse(conditionText, s_supportsOptions);
        if (plain.IsValid)
        {
            return plain.Evaluate();
        }

        SupportsCondition wrapped = SupportsCondition.Parse("(" + conditionText + ")", s_supportsOptions);
        return wrapped.IsValid && wrapped.Evaluate();
    }

    /// <summary>
    /// Implements <c>CSS.registerProperty</c> (CSS Properties and Values API §3.1): checks the definition and records it for the current
    /// document. The cascade does not yet apply registered properties (inheritance, initial value and typed computation), so registering
    /// only makes later registrations of the same name fail.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <exception cref="WebDomException"><c>SyntaxError</c> for a bad name, syntax or initial value; <c>InvalidModificationError</c> when the name is registered.</exception>
    /// <exception cref="InvalidOperationException">No document is current on this thread.</exception>
    public static partial void RegisterProperty(PropertyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        DomHost host = DomHost.Current ?? throw new InvalidOperationException("CSS.registerProperty needs a current document.");
        if (!definition.Name.StartsWith("--", StringComparison.Ordinal) || definition.Name.Length < 3)
        {
            throw new WebDomException("The property name must start with two dashes.", "SyntaxError");
        }

        string syntax = definition.Syntax.Trim();
        if (syntax.Length == 0)
        {
            throw new WebDomException("The syntax is empty.", "SyntaxError");
        }

        if (syntax != "*" && string.IsNullOrWhiteSpace(definition.InitialValue))
        {
            throw new WebDomException("A registered property with a syntax needs an initial value.", "SyntaxError");
        }

        if (!host.Styles.RegisteredProperties.Add(definition.Name))
        {
            throw new WebDomException("The property is already registered.", "InvalidModificationError");
        }
    }
}
