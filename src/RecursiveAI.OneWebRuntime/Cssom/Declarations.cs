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
}

/// <summary>A backing over a <see cref="DeclarationBlock"/>; the subclass says how a change reaches the rest of the system.</summary>
internal abstract class BlockBacking : DeclarationBacking
{
    /// <summary>The up-to-date block.</summary>
    public abstract DeclarationBlock Block { get; }

    /// <summary>Called after the block changed.</summary>
    public abstract void Modified();

    public override string CssText
    {
        get => Block.Serialize();
        set
        {
            if (value.Length > CssStrings.MaxTextLength)
            {
                throw new DomException("The declaration text is too large.", "SyntaxError");
            }

            Block.ReplaceWith(DeclarationBlock.Parse(value));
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
        if (Block.Set(property, value, important) || Block.Version != before)
        {
            Modified();
        }
    }

    public override string Remove(string property)
    {
        int before = Block.Version;
        string old = Block.Remove(property);
        if (Block.Version != before)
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

    public override void Modified() => owner.Changed();
}

/// <summary>The <c>style</c> attribute of an element, parsed again whenever the attribute text differs from what was last parsed.</summary>
internal sealed class InlineBacking(Element element) : BlockBacking
{
    private string? _text;
    private DeclarationBlock _block = new();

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
        Node.Run(() => element.MNode.SetAttribute("style", text));
    }
}

/// <summary>The resolved values of an element (CSSOM §9 <c>getComputedStyle</c>), read-only and live: every read looks at the document's current style.</summary>
internal sealed class ComputedBacking(StyleHost host, Element element, string? pseudo) : DeclarationBacking
{
    private static readonly string[] s_longhands = BuildLonghands();

    private static string[] BuildLonghands()
    {
        var list = new List<string>();
        foreach (PropertyInfo p in PropertyTable.All)
        {
            if (!p.IsShorthand && p.LegacyAliasOf is null)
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

    private ComputedStyle? Style => host.GetComputedStyle(element, pseudo);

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
        return host.ResolvedValue(element, pseudo, name, style);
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
        if (!name.StartsWith("--", StringComparison.Ordinal) && !PropertyTable.TryGet(name, out _))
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
}

public partial class CSSFontFaceDescriptors
{
    internal CSSFontFaceDescriptors(DeclarationBacking backing)
        : base(backing)
    {
    }
}
