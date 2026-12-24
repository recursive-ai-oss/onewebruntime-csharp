using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>Where a <see cref="CSSStyleDeclaration"/> keeps its declarations: a rule's block, an element's <c>style</c> attribute, or a computed style.</summary>
internal abstract class DeclarationBacking
{
    public virtual bool IsReadOnly => false;

    public virtual CSSRule? ParentRule => null;

    public abstract string CssText { get; set; }

    public abstract uint Length { get; }

    public abstract string Item(uint index);

    public abstract string GetValue(string property);

    public abstract string GetPriority(string property);

    public abstract void Set(string property, string value, bool important);

    public abstract string Remove(string property);

    /// <summary>True when any property name is accepted (the descriptors of <c>@font-face</c> and <c>@page</c>).</summary>
    public virtual bool AcceptsAnyName => false;
}

/// <summary>A backing over a <see cref="DeclarationBlock"/>; the subclass says how a change reaches the rest of the system.</summary>
internal abstract class BlockBacking : DeclarationBacking
{
    /// <summary>The up-to-date block.</summary>
    public abstract DeclarationBlock Block { get; }

    /// <summary>Called after the block changed.</summary>
    public abstract void Modified();

    /// <summary>
    /// Whether a change that leaves the block's serialization as it was must not reach the owner. CSSOM §6.6.1 "set a CSS declaration" returns whether the
    /// serialization changed, and setProperty only runs "update style attribute for" when it did: an element's <c>style</c> attribute keeps the text
    /// it was given (for example <c>--w:0px;</c>) until the block really changes.
    /// </summary>
    protected virtual bool IgnoresUnchanged => false;

    public override string CssText
    {
        get => Block.Serialize();
        set
        {
            if (value.Length > CssStrings.MaxTextLength)
            {
                throw new DomException("The declaration text is too large.", "SyntaxError");
            }

            Block.ReplaceWith(Block.IsDescriptors ? DeclarationBlock.FromDescriptors(CssTree.ParseDeclarationList(value).Root.Children) : DeclarationBlock.Parse(value));
            Modified();
        }
    }

    public override uint Length => (uint)Block.PropertyNames().Count;

    public override string Item(uint index)
    {
        List<string> names = Block.PropertyNames();
        return index < names.Count ? names[(int)index] : string.Empty;
    }

    public override string GetValue(string property) => Block.GetValue(property);

    public override string GetPriority(string property) => Block.GetPriority(property);

    public override void Set(string property, string value, bool important)
    {
        int before = Block.Version;
        string? text = IgnoresUnchanged ? Block.Serialize() : null;
        if (Block.Set(property, value, important) || Block.Version != before)
        {
            if (text is not null && string.Equals(text, Block.Serialize(), StringComparison.Ordinal))
            {
                return;
            }

            Modified();
        }
    }

    public override string Remove(string property)
    {
        int before = Block.Version;
        string? text = IgnoresUnchanged ? Block.Serialize() : null;
        string old = Block.Remove(property);
        if (Block.Version != before && (text is null || !string.Equals(text, Block.Serialize(), StringComparison.Ordinal)))
        {
            Modified();
        }

        return old;
    }
}

/// <summary>The declaration block of a style rule, keyframe, <c>@font-face</c> and the like.</summary>
internal sealed class RuleBacking(CSSRule owner, DeclarationBlock block) : BlockBacking
{
    public override DeclarationBlock Block => block;

    public override CSSRule? ParentRule => owner;

    public override bool AcceptsAnyName => block.IsDescriptors;

    public override void Modified() => owner.Changed();
}

/// <summary>The <c>style</c> attribute of an element, parsed again whenever the attribute text differs from what was last parsed.</summary>
internal sealed class InlineBacking(Element element) : BlockBacking
{
    private string? _text;
    private DeclarationBlock _block = new();

    protected override bool IgnoresUnchanged => true;

    public override DeclarationBlock Block
    {
        get
        {
            string text = element.MNode.GetAttribute("style") ?? string.Empty;
            if (!string.Equals(text, _text, StringComparison.Ordinal))
            {
                _block = DeclarationBlock.Parse(text);
                _text = text;
            }

            return _block;
        }
    }

    // CSSOM "update style attribute for": the attribute becomes the block's serialization.
    public override void Modified()
    {
        string text = _block.Serialize();
        _text = text;
        // The style declaration setters are [CEReactions]: the attribute change reaches the element's attributeChangedCallback as they return.
        var scope = element.ReactionHost?.EnterReactions();
        try
        {
            Node.Run(() => element.MNode.SetAttribute("style", text));
        }
        finally
        {
            scope?.Dispose();
        }
    }
}

/// <summary>The resolved values of an element (CSSOM §9 <c>getComputedStyle</c>), read-only and live: every read looks at the document's current style.</summary>
internal sealed class ComputedBacking(StyleHost host, Element element, string? pseudo, bool computedOnly = false) : DeclarationBacking
{
    private static readonly string[] s_longhands = BuildLonghands();

    private static string[] BuildLonghands()
    {
        var list = new List<string>();
        foreach (PropertyInfo p in PropertyTable.All)
        {
            if (!p.IsShorthand && p.LegacyAliasOf is null && !p.Name.EndsWith("-tbd", StringComparison.Ordinal))
            {
                list.Add(p.Name);
            }
        }

        list.Sort((a, b) => a[0] == '-' != (b[0] == '-') ? (a[0] == '-' ? 1 : -1) : string.CompareOrdinal(a, b)); // Chrome lists the computed properties alphabetically, prefixed names after the rest.
        return [.. list];
    }

    public override bool IsReadOnly => true;

    public override string CssText
    {
        get => string.Empty;
        set => throw ReadOnly();
    }

    private static RecursiveAI.OneWebRuntime.Dom.DomException ReadOnly() => new("The computed style declaration is read-only.", "NoModificationAllowedError");

    // Computed values (computedStyleMap) come from the cascade's own styles: see GetComputedStyle.
    private ComputedStyle? Style => host.GetComputedStyle(element, pseudo, own: computedOnly);

    public override uint Length => Style is null ? 0u : (uint)s_longhands.Length;

    public override string Item(uint index) => Style is not null && index < s_longhands.Length ? s_longhands[(int)index] : string.Empty;

    public override string GetValue(string property)
    {
        ComputedStyle? style = Style;
        if (style is null)
        {
            return string.Empty;
        }

        string name = property.StartsWith("--", StringComparison.Ordinal) ? property : CssStrings.AsciiLower(property);
        return host.ResolvedValue(element, pseudo, name, style, computedOnly);
    }

    public override string GetPriority(string property) => string.Empty;

    public override void Set(string property, string value, bool important) => throw ReadOnly();

    public override string Remove(string property) => throw ReadOnly();
}

public partial class CSSStyleDeclaration
{
    internal DeclarationBacking Backing = null!;

    internal CSSStyleDeclaration(DeclarationBacking backing)
        : this()
    {
        Backing = backing;
    }

    /// <summary>Implements <c>cssText</c> (CSSOM §6.6.1): the serialized declaration block; the setter replaces every declaration.</summary>
    /// <exception cref="DomException"><c>NoModificationAllowedError</c> on a computed style.</exception>
    protected virtual partial string CssTextCore
    {
        get => Backing.CssText;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Backing.CssText = value;
        }
    }

    /// <summary>Implements <c>length</c>: the number of properties <see cref="Item"/> lists.</summary>
    public virtual partial uint Length => Backing.Length;

    /// <summary>Implements <c>parentRule</c>: the rule that owns the block, or null.</summary>
    public virtual partial CSSRule? ParentRule => Backing.ParentRule;

    /// <summary>Implements <c>item(index)</c>: the property name at <paramref name="index"/>, or the empty string.</summary>
    /// <param name="index">Zero-based index.</param>
    public virtual partial string Item(uint index) => Backing.Item(index);

    /// <summary>Implements <c>getPropertyValue</c> (CSSOM §6.6.1): the serialized value, or the empty string.</summary>
    /// <param name="property">A property name (any case; custom properties are case-sensitive).</param>
    public virtual partial string GetPropertyValue(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Backing.GetValue(property);
    }

    /// <summary>Implements <c>getPropertyPriority</c>: <c>important</c> or the empty string.</summary>
    /// <param name="property">A property name.</param>
    public virtual partial string GetPropertyPriority(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Backing.GetPriority(property);
    }

    /// <summary>
    /// Implements <c>setProperty</c> (CSSOM §6.6.1): an unknown property, an invalid value or a priority other than <c>important</c>
    /// changes nothing; an empty value removes the property.
    /// </summary>
    /// <param name="property">A property name.</param>
    /// <param name="value">The value.</param>
    /// <param name="priority">The empty string or <c>important</c> (any case).</param>
    /// <exception cref="DomException"><c>NoModificationAllowedError</c> on a computed style.</exception>
    protected virtual partial void SetPropertyCore(string property, string value, string priority)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(priority);
        if (Backing.IsReadOnly)
        {
            throw new DomException("The declaration block is read-only.", "NoModificationAllowedError");
        }

        string name = property.StartsWith("--", StringComparison.Ordinal) ? property : CssStrings.AsciiLower(property);
        if (!Backing.AcceptsAnyName && !name.StartsWith("--", StringComparison.Ordinal) && !PropertyTable.TryGet(name, out _))
        {
            return;
        }

        if (value.Length == 0)
        {
            Backing.Remove(name);
            return;
        }

        if (priority.Length != 0 && !priority.Equals("important", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (value.Length > CssStrings.MaxTextLength)
        {
            return;
        }

        Backing.Set(name, value, priority.Length != 0);
    }

    /// <summary>Implements <c>removeProperty</c> (CSSOM §6.6.1): removes the property and returns its old value.</summary>
    /// <param name="property">A property name.</param>
    /// <exception cref="DomException"><c>NoModificationAllowedError</c> on a computed style.</exception>
    protected virtual partial string RemovePropertyCore(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (Backing.IsReadOnly)
        {
            throw new DomException("The declaration block is read-only.", "NoModificationAllowedError");
        }

        return Backing.Remove(property.StartsWith("--", StringComparison.Ordinal) ? property : CssStrings.AsciiLower(property));
    }
}

public partial class CSSStyleProperties
{
    internal CSSStyleProperties(DeclarationBacking backing)
        : base(backing)
    {
    }

    /// <summary>Implements <c>cssFloat</c> (CSSOM §6.6.2): the <c>float</c> property.</summary>
    protected virtual partial string CssFloatCore
    {
        get => GetPropertyValue("float");
        set => SetProperty("float", value, "");
    }
}

public partial class CSSPageDescriptors
{
    internal CSSPageDescriptors(DeclarationBacking backing)
        : base(backing)
    {
    }

    /// <summary>Implements the <c>margin</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string Margin
    {
        get => GetPropertyValue("margin");
        set => SetProperty("margin", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>margin-top</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string MarginTop
    {
        get => GetPropertyValue("margin-top");
        set => SetProperty("margin-top", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>margin-right</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string MarginRight
    {
        get => GetPropertyValue("margin-right");
        set => SetProperty("margin-right", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>margin-bottom</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string MarginBottom
    {
        get => GetPropertyValue("margin-bottom");
        set => SetProperty("margin-bottom", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>margin-left</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string MarginLeft
    {
        get => GetPropertyValue("margin-left");
        set => SetProperty("margin-left", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>size</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string Size
    {
        get => GetPropertyValue("size");
        set => SetProperty("size", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>page-orientation</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string PageOrientation
    {
        get => GetPropertyValue("page-orientation");
        set => SetProperty("page-orientation", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>marks</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string Marks
    {
        get => GetPropertyValue("marks");
        set => SetProperty("marks", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>bleed</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string Bleed
    {
        get => GetPropertyValue("bleed");
        set => SetProperty("bleed", value ?? string.Empty, "");
    }
}

public partial class CSSFontFaceDescriptors
{
    internal CSSFontFaceDescriptors(DeclarationBacking backing)
        : base(backing)
    {
    }

    /// <summary>Implements the <c>src</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string Src
    {
        get => GetPropertyValue("src");
        set => SetProperty("src", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-family</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontFamily
    {
        get => GetPropertyValue("font-family");
        set => SetProperty("font-family", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-style</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontStyle
    {
        get => GetPropertyValue("font-style");
        set => SetProperty("font-style", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-weight</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontWeight
    {
        get => GetPropertyValue("font-weight");
        set => SetProperty("font-weight", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-stretch</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontStretch
    {
        get => GetPropertyValue("font-stretch");
        set => SetProperty("font-stretch", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-width</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontWidth
    {
        get => GetPropertyValue("font-width");
        set => SetProperty("font-width", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-size</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontSize
    {
        get => GetPropertyValue("font-size");
        set => SetProperty("font-size", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>size-adjust</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string SizeAdjust
    {
        get => GetPropertyValue("size-adjust");
        set => SetProperty("size-adjust", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>unicode-range</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string UnicodeRange
    {
        get => GetPropertyValue("unicode-range");
        set => SetProperty("unicode-range", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-feature-settings</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontFeatureSettings
    {
        get => GetPropertyValue("font-feature-settings");
        set => SetProperty("font-feature-settings", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-variation-settings</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontVariationSettings
    {
        get => GetPropertyValue("font-variation-settings");
        set => SetProperty("font-variation-settings", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-named-instance</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontNamedInstance
    {
        get => GetPropertyValue("font-named-instance");
        set => SetProperty("font-named-instance", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-display</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontDisplay
    {
        get => GetPropertyValue("font-display");
        set => SetProperty("font-display", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>font-language-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string FontLanguageOverride
    {
        get => GetPropertyValue("font-language-override");
        set => SetProperty("font-language-override", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>ascent-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string AscentOverride
    {
        get => GetPropertyValue("ascent-override");
        set => SetProperty("ascent-override", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>descent-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string DescentOverride
    {
        get => GetPropertyValue("descent-override");
        set => SetProperty("descent-override", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>line-gap-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string LineGapOverride
    {
        get => GetPropertyValue("line-gap-override");
        set => SetProperty("line-gap-override", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>superscript-position-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string SuperscriptPositionOverride
    {
        get => GetPropertyValue("superscript-position-override");
        set => SetProperty("superscript-position-override", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>subscript-position-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string SubscriptPositionOverride
    {
        get => GetPropertyValue("subscript-position-override");
        set => SetProperty("subscript-position-override", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>superscript-size-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string SuperscriptSizeOverride
    {
        get => GetPropertyValue("superscript-size-override");
        set => SetProperty("superscript-size-override", value ?? string.Empty, "");
    }

    /// <summary>Implements the <c>subscript-size-override</c> descriptor attribute: the value as written, or the empty string.</summary>
    public virtual partial string SubscriptSizeOverride
    {
        get => GetPropertyValue("subscript-size-override");
        set => SetProperty("subscript-size-override", value ?? string.Empty, "");
    }
}
