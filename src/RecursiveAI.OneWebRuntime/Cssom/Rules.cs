using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml.Css;
using OneHtmlMediaQueryList = RecursiveAI.OneHtml.Css.MediaQueryList;
using RecursiveAI.OneHtml.Selectors;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// The rules of one rule list (a style sheet's, or a grouping rule's) with the one <see cref="CSSRuleList"/> object that shows them
/// (CSSOM §6.4.2: <c>cssRules</c> is the same live object each time).
/// </summary>
internal sealed class RuleList
{
    public RuleList(CSSRule? owner, CSSStyleSheet? sheet)
    {
        Owner = owner;
        Sheet = sheet;
        View = new CSSRuleList(this);
    }

    public CSSRule? Owner { get; }

    public CSSStyleSheet? Sheet { get; }

    public List<CSSRule> Items { get; } = [];

    public CSSRuleList View { get; }

    public void Add(CSSRule rule)
    {
        rule.Attach(Owner, Sheet);
        Items.Add(rule);
    }

    public void Insert(int index, CSSRule rule)
    {
        rule.Attach(Owner, Sheet);
        Items.Insert(index, rule);
    }

    public void RemoveAt(int index)
    {
        CSSRule r = Items[index];
        Items.RemoveAt(index);
        r.Detach();
    }

    public void Clear()
    {
        foreach (CSSRule r in Items)
        {
            r.Detach();
        }

        Items.Clear();
    }
}

public partial class CSSRuleList
{
    private readonly RuleList? _list;

    internal CSSRuleList(RuleList list)
        : this()
    {
        _list = list;
    }

    /// <summary>The number of rules (CSSOM §6.4.2 <c>length</c>).</summary>
    public virtual partial uint Length => (uint)(_list?.Items.Count ?? 0);

    /// <summary>The rule at <paramref name="index"/>, or null when out of range (CSSOM §6.4.2 <c>item</c>).</summary>
    /// <param name="index">Zero-based index.</param>
    public virtual partial CSSRule? Item(uint index) => _list is not null && index < _list.Items.Count ? _list.Items[(int)index] : null;
}

/// <summary>What the rule parser needs to know about where a rule sits.</summary>
internal readonly record struct RuleContext(bool InsideStyleRule, bool InsideGroup, bool Constructed);

public partial class CSSRule
{
    internal CSSRule? ParentCore;
    internal CSSStyleSheet? SheetCore;

    internal CSSStyleSheet? OwnerSheet
    {
        get
        {
            for (CSSRule? r = this; r is not null; r = r.ParentCore)
            {
                if (r.SheetCore is not null)
                {
                    return r.SheetCore;
                }
            }

            return null;
        }
    }

    internal void Attach(CSSRule? parent, CSSStyleSheet? sheet)
    {
        ParentCore = parent;
        SheetCore = parent is null ? sheet : null;
    }

    internal void Detach()
    {
        ParentCore = null;
        SheetCore = null;
    }

    /// <summary>Tells the owning sheet its rules changed so the cascade sees the new text.</summary>
    internal void Changed() => OwnerSheet?.RulesChanged();

    /// <summary>Writes the rule's CSSOM serialization (CSSOM §6.7.2 "serialize a CSS rule") at the given nesting depth.</summary>
    internal virtual void Write(StringBuilder sb, int depth) => throw new NotSupportedException();

    internal string Serialized(int depth = 0)
    {
        var sb = new StringBuilder();
        Write(sb, depth);
        return sb.ToString();
    }

    /// <summary>Implements <c>cssText</c> (CSSOM §6.4.3): the serialization; setting has no effect.</summary>
    public virtual partial string CssText
    {
        get => Serialized();
        set { _ = value; }
    }

    /// <summary>Implements <c>parentRule</c>.</summary>
    public virtual partial CSSRule? ParentRule => ParentCore;

    /// <summary>Implements <c>parentStyleSheet</c>.</summary>
    public virtual partial CSSStyleSheet? ParentStyleSheet => OwnerSheet;

    /// <summary>Implements the historical <c>type</c>: the numeric code of the rule's kind, 0 for kinds without one.</summary>
    public virtual partial ushort Type => 0;

    internal static void Indent(StringBuilder sb, int depth) => sb.Append(' ', depth * 2);

    /// <summary>Writes <c>{ ... }</c> for a block of child rules: one rule per line, two spaces deeper (CSSOM §6.7.2 for grouping rules).</summary>
    internal static void WriteBlock(StringBuilder sb, RuleList children, int depth)
    {
        sb.Append(" {\n");
        foreach (CSSRule r in children.Items)
        {
            Indent(sb, depth + 1);
            r.Write(sb, depth + 1);
            sb.Append('\n');
        }

        Indent(sb, depth);
        sb.Append('}');
    }

    /// <summary>Whether the media or conditions around this rule currently hold, for <c>matches</c>.</summary>
    internal OneHtml.Css.MediaFeatures Features => OwnerSheet?.Features ?? OneHtml.Css.MediaFeatures.Default;
}

public partial class CSSGroupingRule
{
    internal RuleList Children = null!;

    internal CSSGroupingRule Init()
    {
        Children = new RuleList(this, null);
        return this;
    }

    /// <summary>Implements <c>cssRules</c>.</summary>
    public virtual partial CSSRuleList CssRules => Children.View;

    /// <summary>Implements <c>insertRule</c> (CSSOM §6.4.4 "insert a CSS rule" with this rule as the parent).</summary>
    /// <param name="rule">The rule text.</param>
    /// <param name="index">Where to insert it; not more than the number of rules.</param>
    /// <exception cref="WebDomException"><c>SyntaxError</c>, <c>IndexSizeError</c> or <c>HierarchyRequestError</c>.</exception>
    public virtual partial uint InsertRule(string rule, uint index) => RuleParser.InsertRule(rule, index, Children, this, OwnerSheet?.IsConstructed ?? false);

    /// <summary>Implements <c>deleteRule</c> (CSSOM §6.4.4 "remove a CSS rule").</summary>
    /// <param name="index">The rule's index.</param>
    /// <exception cref="WebDomException"><c>IndexSizeError</c> when out of range.</exception>
    public virtual partial void DeleteRule(uint index) => RuleParser.DeleteRule(index, Children, this);
}

public partial class CSSStyleRule
{
    private string _selector = string.Empty;
    private DeclarationBlock _block = new();
    private CSSStyleProperties? _style;

    internal static CSSStyleRule Create(string selector, DeclarationBlock block)
    {
        var r = new CSSStyleRule { _selector = selector, _block = block };
        r.Init();
        return r;
    }

    /// <summary>Implements the historical <c>type</c>: 1.</summary>
    public override ushort Type => StyleRule;

    /// <summary>Implements <c>selectorText</c> (CSSOM §6.4.5): the serialized selector list; the setter ignores text that is not a selector list.</summary>
    public virtual partial string SelectorText
    {
        get => _selector;
        set
        {
            string? s = RuleParser.NormalizeSelector(value, ParentCore is not null);
            if (s is not null && s != _selector)
            {
                _selector = s;
                Changed();
            }
        }
    }

    /// <summary>Implements <c>style</c>: the rule's declaration block, the same object each time.</summary>
    public virtual partial CSSStyleProperties Style => _style ??= new CSSStyleProperties(new RuleBacking(this, _block));

    internal DeclarationBlock Block => _block;

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append(_selector).Append(" {");
        string decls = _block.Serialize();
        if (Children.Items.Count == 0)
        {
            sb.Append(decls.Length == 0 ? " }" : " " + decls + " }");
            return;
        }

        // Observed in Chrome: with nested rules the block goes multi-line, the declarations first, then each nested rule on its own line.
        sb.Append('\n');
        if (decls.Length > 0)
        {
            Indent(sb, depth + 1);
            sb.Append(decls).Append('\n');
        }

        foreach (CSSRule r in Children.Items)
        {
            Indent(sb, depth + 1);
            r.Write(sb, depth + 1);
            sb.Append('\n');
        }

        Indent(sb, depth);
        sb.Append('}');
    }
}

public partial class CSSNestedDeclarations
{
    private DeclarationBlock _block = new();
    private CSSStyleProperties? _style;

    internal static CSSNestedDeclarations Create(DeclarationBlock block) => new() { _block = block };

    /// <summary>Implements <c>style</c> (CSS Nesting §6).</summary>
    public virtual partial CSSStyleProperties Style => _style ??= new CSSStyleProperties(new RuleBacking(this, _block));

    internal override void Write(StringBuilder sb, int depth) => sb.Append(_block.Serialize());
}

public partial class CSSImportRule
{
    private string _href = string.Empty;
    private string? _layer;
    private string? _supports;
    private MediaList _media = null!;

    internal static CSSImportRule Create(string href, string media, string? layer, string? supports)
    {
        var r = new CSSImportRule { _href = href, _layer = layer, _supports = supports };
        r._media = new MediaList(media, r.Changed);
        return r;
    }

    /// <summary>Implements the historical <c>type</c>: 3.</summary>
    public override ushort Type => ImportRule;

    /// <summary>Implements <c>href</c>: the URL as written.</summary>
    public virtual partial string Href => _href;

    /// <summary>Implements <c>media</c>.</summary>
    public virtual partial MediaList Media => _media;

    /// <summary>Implements <c>styleSheet</c>: the imported sheet when it has been loaded for the owner document, else null.</summary>
    public virtual partial CSSStyleSheet? StyleSheet => ImportedSheet;

    /// <summary>The sheet fetched for this rule (CSSOM §6.4.2); set by the style host when the resource has arrived.</summary>
    internal CSSStyleSheet? ImportedSheet;

    /// <summary>Implements <c>layerName</c>: null without <c>layer</c>, the empty string for an anonymous layer.</summary>
    public virtual partial string? LayerName => _layer;

    /// <summary>Implements <c>supportsText</c>.</summary>
    public virtual partial string? SupportsText => _supports;

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@import url(").Append(CssSerializer.SerializeString(_href)).Append(')');
        if (_layer is not null)
        {
            sb.Append(_layer.Length == 0 ? " layer" : " layer(" + _layer + ")");
        }

        if (_supports is not null)
        {
            sb.Append(" supports(").Append(_supports).Append(')');
        }

        string media = _media.MediaText;
        if (media.Length > 0)
        {
            sb.Append(' ').Append(media);
        }

        sb.Append(';');
    }
}

public partial class CSSConditionRule
{
    private protected string Condition = string.Empty;

    /// <summary>Implements <c>conditionText</c>.</summary>
    public virtual partial string ConditionText => Condition;
}

public partial class CSSMediaRule
{
    private MediaList _media = null!;

    internal static CSSMediaRule Create(string media)
    {
        var r = new CSSMediaRule();
        r.Init();
        r._media = new MediaList(media, r.Changed);
        return r;
    }

    /// <summary>Implements the historical <c>type</c>: 4.</summary>
    public override ushort Type => MediaRule;

    /// <summary>Implements <c>conditionText</c>: the media query list.</summary>
    public override string ConditionText => _media.MediaText;

    /// <summary>Implements <c>media</c>.</summary>
    public virtual partial MediaList Media => _media;

    /// <summary>Implements <c>matches</c>: whether the query list matches the owner document's media now.</summary>
    public virtual partial bool Matches => OneHtmlMediaQueryList.Parse(_media.MediaText).Matches(Features);

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@media ").Append(_media.MediaText);
        WriteBlock(sb, Children, depth);
    }
}

public partial class CSSSupportsRule
{
    internal static CSSSupportsRule Create(string condition)
    {
        var r = new CSSSupportsRule { Condition = condition };
        r.Init();
        return r;
    }

    /// <summary>Implements the historical <c>type</c>: 12.</summary>
    public override ushort Type => SupportsRule;

    /// <summary>Implements <c>matches</c>: whether the condition is supported.</summary>
    public virtual partial bool Matches => SupportsCondition.Parse(Condition).Evaluate();

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@supports ").Append(Condition);
        WriteBlock(sb, Children, depth);
    }
}

public partial class CSSContainerRule
{
    private string _name = string.Empty;
    private string _query = string.Empty;

    internal static CSSContainerRule Create(string name, string query, string prelude)
    {
        var r = new CSSContainerRule { _name = name, _query = query, Condition = prelude };
        r.Init();
        return r;
    }

    /// <summary>Implements <c>containerName</c>.</summary>
    public virtual partial string ContainerName => _name;

    /// <summary>Implements <c>containerQuery</c>.</summary>
    public virtual partial string ContainerQuery => _query;

    /// <summary>Implements <c>conditions</c>: the parsed query conditions are not modelled; the list is empty.</summary>
    public virtual partial IReadOnlyList<CSSContainerCondition> Conditions => [];

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@container ").Append(Condition);
        WriteBlock(sb, Children, depth);
    }
}

public partial class CSSLayerBlockRule
{
    private string _name = string.Empty;

    internal static CSSLayerBlockRule Create(string name)
    {
        var r = new CSSLayerBlockRule { _name = name };
        r.Init();
        return r;
    }

    /// <summary>Implements <c>name</c>: empty for an anonymous layer.</summary>
    public virtual partial string Name => _name;

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@layer");
        if (_name.Length > 0)
        {
            sb.Append(' ').Append(_name);
        }

        WriteBlock(sb, Children, depth);
    }
}

public partial class CSSLayerStatementRule
{
    private IReadOnlyList<string> _names = [];

    internal static CSSLayerStatementRule Create(IReadOnlyList<string> names) => new() { _names = names };

    /// <summary>Implements <c>nameList</c>.</summary>
    public virtual partial IReadOnlyList<string> NameList => _names;

    internal override void Write(StringBuilder sb, int depth) => sb.Append("@layer ").Append(string.Join(", ", _names)).Append(';');
}

public partial class CSSScopeRule
{
    private string? _start;
    private string? _end;

    internal static CSSScopeRule Create(string? start, string? end)
    {
        var r = new CSSScopeRule { _start = start, _end = end };
        r.Init();
        return r;
    }

    /// <summary>Implements <c>start</c>.</summary>
    public virtual partial string? Start => _start;

    /// <summary>Implements <c>end</c>.</summary>
    public virtual partial string? End => _end;

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@scope");
        if (_start is not null)
        {
            sb.Append(" (").Append(_start).Append(')');
        }

        if (_end is not null)
        {
            sb.Append(" to (").Append(_end).Append(')');
        }

        WriteBlock(sb, Children, depth);
    }
}

public partial class CSSFontFaceRule
{
    private DeclarationBlock _block = new();
    private CSSFontFaceDescriptors? _style;

    internal static CSSFontFaceRule Create(DeclarationBlock block) => new() { _block = block };

    /// <summary>Implements the historical <c>type</c>: 5.</summary>
    public override ushort Type => FontFaceRule;

    /// <summary>Implements <c>style</c>.</summary>
    public virtual partial CSSFontFaceDescriptors Style => _style ??= new CSSFontFaceDescriptors(new RuleBacking(this, _block));

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@font-face {");
        string d = _block.Serialize();
        sb.Append(d.Length == 0 ? " }" : " " + d + " }");
    }
}

public partial class CSSPageRule
{
    private string _selector = string.Empty;
    private DeclarationBlock _block = new();
    private CSSPageDescriptors? _style;

    internal static CSSPageRule Create(string selector, DeclarationBlock block)
    {
        var r = new CSSPageRule { _selector = selector, _block = block };
        r.Init();
        return r;
    }

    /// <summary>Implements the historical <c>type</c>: 6.</summary>
    public override ushort Type => PageRule;

    /// <summary>Implements <c>selectorText</c>.</summary>
    public virtual partial string SelectorText
    {
        get => _selector;
        set
        {
            string t = value.Trim();
            if (t != _selector)
            {
                _selector = t;
                Changed();
            }
        }
    }

    /// <summary>Implements <c>style</c>.</summary>
    public virtual partial CSSPageDescriptors Style => _style ??= new CSSPageDescriptors(new RuleBacking(this, _block));

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@page");
        if (_selector.Length > 0)
        {
            sb.Append(' ').Append(_selector);
        }

        sb.Append(" {");
        string d = _block.Serialize();
        sb.Append(d.Length == 0 ? " }" : " " + d + " }");
    }
}

public partial class CSSNamespaceRule
{
    private string _uri = string.Empty;
    private string _prefix = string.Empty;

    internal static CSSNamespaceRule Create(string prefix, string uri) => new() { _prefix = prefix, _uri = uri };

    /// <summary>Implements the historical <c>type</c>: 10.</summary>
    public override ushort Type => NamespaceRule;

    /// <summary>Implements <c>namespaceURI</c>.</summary>
    public virtual partial string NamespaceURI => _uri;

    /// <summary>Implements <c>prefix</c>: empty for the default namespace.</summary>
    public virtual partial string Prefix => _prefix;

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@namespace ");
        if (_prefix.Length > 0)
        {
            sb.Append(_prefix).Append(' ');
        }

        sb.Append("url(").Append(CssSerializer.SerializeString(_uri)).Append(");");
    }
}

public partial class CSSPropertyRule
{
    private DeclarationBlock _block = new();
    private string _name = string.Empty;

    internal static CSSPropertyRule Create(string name, DeclarationBlock block) => new() { _name = name, _block = block };

    internal DeclarationBlock Block => _block;

    /// <summary>Implements <c>name</c>.</summary>
    public virtual partial string Name => _name;

    /// <summary>Implements <c>syntax</c>: the descriptor's string without its quotes.</summary>
    public virtual partial string Syntax => Unquote(_block.GetValue("syntax"));

    /// <summary>Implements <c>inherits</c>.</summary>
    public virtual partial bool Inherits => _block.GetValue("inherits") == "true";

    /// <summary>Implements <c>initialValue</c>: null when the descriptor is absent.</summary>
    public virtual partial string? InitialValue => _block.Items.Any("initial-value") ? _block.GetValue("initial-value") : null;

    private static string Unquote(string s) => s.Length >= 2 && s[0] is '"' or '\'' && s[^1] == s[0] ? s[1..^1] : s;

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@property ").Append(_name).Append(" {");
        string d = _block.Serialize();
        sb.Append(d.Length == 0 ? " }" : " " + d + " }");
    }
}

public partial class CSSKeyframesRule
{
    private string _name = string.Empty;
    private RuleList _children = null!;

    internal static CSSKeyframesRule Create(string name)
    {
        var r = new CSSKeyframesRule { _name = name };
        r._children = new RuleList(r, null);
        return r;
    }

    internal RuleList Children => _children;

    /// <summary>Implements the historical <c>type</c>: 7.</summary>
    public override ushort Type => KeyframesRule;

    /// <summary>Implements <c>name</c>.</summary>
    public virtual partial string Name
    {
        get => _name;
        set
        {
            if (value != _name)
            {
                _name = value;
                Changed();
            }
        }
    }

    /// <summary>Implements <c>cssRules</c>.</summary>
    public virtual partial CSSRuleList CssRules => _children.View;

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => (uint)_children.Items.Count;

    /// <summary>Implements the indexer over the keyframes.</summary>
    /// <param name="index">The index.</param>
    public virtual partial CSSKeyframeRule this[uint index] => (CSSKeyframeRule)_children.Items[(int)index];

    /// <summary>Implements <c>appendRule</c> (CSS Animations §6.2): parses a keyframe rule and appends it; an invalid rule is ignored.</summary>
    /// <param name="rule">The keyframe rule text.</param>
    public virtual partial void AppendRule(string rule)
    {
        CSSRule? parsed = RuleParser.ParseKeyframe(rule);
        if (parsed is not null)
        {
            _children.Add(parsed);
            Changed();
        }
    }

    /// <summary>Implements <c>deleteRule</c>: removes the last keyframe rule whose key text matches <paramref name="select"/>.</summary>
    /// <param name="select">A key such as <c>50%</c> or <c>from</c>.</param>
    public virtual partial void DeleteRule(string select)
    {
        int i = FindIndex(select);
        if (i >= 0)
        {
            _children.RemoveAt(i);
            Changed();
        }
    }

    /// <summary>Implements <c>findRule</c>: the last keyframe rule whose key text matches.</summary>
    /// <param name="select">A key.</param>
    public virtual partial CSSKeyframeRule? FindRule(string select)
    {
        int i = FindIndex(select);
        return i < 0 ? null : (CSSKeyframeRule)_children.Items[i];
    }

    private int FindIndex(string select)
    {
        string key = RuleParser.NormalizeKeyText(select) ?? select;
        for (int i = _children.Items.Count - 1; i >= 0; i--)
        {
            if (((CSSKeyframeRule)_children.Items[i]).KeyText == key)
            {
                return i;
            }
        }

        return -1;
    }

    internal override void Write(StringBuilder sb, int depth)
    {
        // Observed in Chrome: a space follows the opening brace before the line break.
        sb.Append("@keyframes ").Append(_name).Append(" { \n");
        foreach (CSSRule r in _children.Items)
        {
            Indent(sb, depth + 1);
            r.Write(sb, depth + 1);
            sb.Append('\n');
        }

        Indent(sb, depth);
        sb.Append('}');
    }
}

public partial class CSSKeyframeRule
{
    private string _key = string.Empty;
    private DeclarationBlock _block = new();
    private CSSStyleProperties? _style;

    internal static CSSKeyframeRule Create(string key, DeclarationBlock block) => new() { _key = key, _block = block };

    /// <summary>Implements the historical <c>type</c>: 8.</summary>
    public override ushort Type => KeyframeRule;

    /// <summary>Implements <c>keyText</c>: the keyframe selector; the setter ignores an invalid one.</summary>
    public virtual partial string KeyText
    {
        get => _key;
        set
        {
            string? k = RuleParser.NormalizeKeyText(value);
            if (k is not null && k != _key)
            {
                _key = k;
                Changed();
            }
        }
    }

    /// <summary>Implements <c>style</c>.</summary>
    public virtual partial CSSStyleProperties Style => _style ??= new CSSStyleProperties(new RuleBacking(this, _block));

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append(_key).Append(" {");
        string d = _block.Serialize();
        sb.Append(d.Length == 0 ? " }" : " " + d + " }");
    }
}

public partial class CSSMarginRule
{
    private string _name = string.Empty;
    private DeclarationBlock _block = new();
    private CSSStyleDeclaration? _style;

    internal static CSSMarginRule Create(string name, DeclarationBlock block) => new() { _name = name, _block = block };

    /// <summary>Implements the historical <c>type</c>: 9.</summary>
    public override ushort Type => MarginRule;

    /// <summary>Implements <c>name</c>: the margin at-rule's name without <c>@</c>.</summary>
    public virtual partial string Name => _name;

    /// <summary>Implements <c>style</c>.</summary>
    public virtual partial CSSStyleDeclaration Style => _style ??= new CSSStyleProperties(new RuleBacking(this, _block));

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append('@').Append(_name).Append(" {");
        string d = _block.Serialize();
        sb.Append(d.Length == 0 ? " }" : " " + d + " }");
    }
}

public partial class CSSStartingStyleRule
{
    internal static CSSStartingStyleRule Create()
    {
        var r = new CSSStartingStyleRule();
        r.Init();
        return r;
    }

    internal override void Write(StringBuilder sb, int depth)
    {
        sb.Append("@starting-style");
        WriteBlock(sb, Children, depth);
    }
}

internal static class DeclarationExtensions
{
    public static bool Any(this IReadOnlyList<Declaration> items, string name)
    {
        foreach (Declaration d in items)
        {
            if (d.Name == name)
            {
                return true;
            }
        }

        return false;
    }
}
