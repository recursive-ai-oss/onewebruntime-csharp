using System;
using System.Collections.Generic;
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
    /// document. The cascade then computes the property typed by its syntax, inherits it only when told to, and starts it from its initial
    /// value on every element; later registrations of the same name fail.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <exception cref="DomException"><c>SyntaxError</c> for a bad name, syntax or initial value; <c>InvalidModificationError</c> when the name is registered.</exception>
    /// <exception cref="InvalidOperationException">No document is current on this thread.</exception>
    public static partial void RegisterProperty(PropertyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        DomHost host = DomHost.Current ?? throw new InvalidOperationException("CSS.registerProperty needs a current document.");
        if (!definition.Name.StartsWith("--", StringComparison.Ordinal) || definition.Name.Length < 3)
        {
            throw new DomException("The property name must start with two dashes.", "SyntaxError");
        }

        // Steps 2-4: the syntax and the initial value are checked by the cascade's definition of registered properties.
        if (!RegisteredProperty.TryCreate(definition.Name, definition.Syntax.Trim(), definition.Inherits, definition.InitialValue, out RegisteredProperty? property, out string? error))
        {
            throw new DomException(error ?? "The registration is not valid.", "SyntaxError");
        }

        host.Styles.Register(property!);
    }
}
