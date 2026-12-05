using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Selectors;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// Builds CSSOM rule objects from parsed CSS and implements the CSSOM algorithms that insert and remove rules (CSSOM §6.4.4
/// "parse a CSS rule", "insert a CSS rule", "remove a CSS rule"). The parse itself is OneHtml's; this turns its nodes into rules.
/// </summary>
internal static class RuleParser
{
    /// <summary>Most rules one list accepts through CSSOM (the cascade's own limit applies to what it reads).</summary>
    private const int MaxRulesPerList = 1_000_000;

    /// <summary>Nesting depth of rules the CSSOM model builds; deeper rules are dropped.</summary>
    private const int MaxDepth = 64;

    /// <summary>Parses the rules of a style sheet's text into <paramref name="into"/>, dropping what is invalid; @import is dropped for a constructed sheet.</summary>
    /// <param name="text">The sheet text.</param>
    /// <param name="into">The empty list to fill.</param>
    /// <param name="constructed">True for a constructed sheet (<c>@import</c> is ignored).</param>
    public static void ParseSheet(string text, RuleList into, bool constructed)
    {
        CssTree tree = CssTree.ParseStylesheet(text);
        var ctx = new RuleContext(false, false, constructed);
        foreach (CssNode n in tree.Root.Children)
        {
            CSSRule? rule = Create(n, ctx, 0);
            if (rule is not null && into.Items.Count < MaxRulesPerList && AllowedAtTopLevel(rule, into.Items, into.Items.Count))
            {
                into.Add(rule);
            }
        }
    }

    // While loading a sheet, rules that break the order rules (an @import after a style rule) are dropped.
    private static bool AllowedAtTopLevel(CSSRule rule, List<CSSRule> existing, int index) =>
        CheckOrder(rule, existing, index) is null;

    private static string? CheckOrder(CSSRule rule, List<CSSRule> existing, int index)
    {
        if (rule is CSSImportRule)
        {
            for (int i = 0; i < index; i++)
            {
                if (existing[i] is not (CSSImportRule or CSSLayerStatementRule))
                {
                    return "HierarchyRequestError";
                }
            }

            return null;
        }

        if (rule is CSSNamespaceRule)
        {
            for (int i = 0; i < index; i++)
            {
                if (existing[i] is not (CSSImportRule or CSSNamespaceRule or CSSLayerStatementRule))
                {
                    return "InvalidStateError";
                }
            }

            for (int i = index; i < existing.Count; i++)
            {
                if (existing[i] is CSSImportRule)
                {
                    return "HierarchyRequestError";
                }
            }

            return null;
        }

        for (int i = index; i < existing.Count; i++)
        {
            if (existing[i] is CSSImportRule or CSSNamespaceRule)
            {
                if (rule is CSSLayerStatementRule)
                {
                    continue;
                }

                return "HierarchyRequestError";
            }
        }

        return null;
    }

    /// <summary>CSSOM "insert a CSS rule": parses <paramref name="text"/> as one rule and inserts it at <paramref name="index"/>.</summary>
    /// <param name="text">The rule text.</param>
    /// <param name="index">The position.</param>
    /// <param name="list">The target list.</param>
    /// <param name="parent">The grouping rule, or null for a sheet's own list.</param>
    /// <param name="constructed">Whether the sheet is constructed.</param>
    /// <returns>The index the rule got.</returns>
    public static uint InsertRule(string text, uint index, RuleList list, CSSRule? parent, bool constructed)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (index > list.Items.Count)
        {
            throw new WebDomException("The index is larger than the number of rules.", "IndexSizeError");
        }

        if (text.Length > CssStrings.MaxTextLength || list.Items.Count >= MaxRulesPerList)
        {
            throw new WebDomException("The rule is too large.", "SyntaxError");
        }

        CssTree tree = CssTree.ParseRule(text);
        if (tree.Error != CssParseError.None || tree.Root.Children.IsEmpty)
        {
            throw new WebDomException("The text is not a single valid rule.", "SyntaxError");
        }

        CssNode node = default;
        foreach (CssNode n in tree.Root.Children)
        {
            node = n;
            break;
        }

        bool inStyle = parent is CSSStyleRule;
        CSSRule? rule = Create(node, new RuleContext(inStyle, parent is not null, constructed), parent is null ? 0 : 1, forInsert: true);
        if (rule is null)
        {
            throw new WebDomException("The text is not a valid rule.", "SyntaxError");
        }

        if (rule is CSSImportRule && constructed)
        {
            throw new WebDomException("A constructed style sheet cannot have an @import rule.", "SyntaxError");
        }

        if (parent is not null && rule is CSSImportRule or CSSNamespaceRule)
        {
            throw new WebDomException("This rule cannot be nested.", "HierarchyRequestError");
        }

        if (parent is null && CheckOrder(rule, list.Items, (int)index) is { } error)
        {
            throw new WebDomException("The rule cannot be placed at this index.", error);
        }

        list.Insert((int)index, rule);
        rule.Changed();
        return index;
    }

    /// <summary>CSSOM "remove a CSS rule".</summary>
    /// <param name="index">The index.</param>
    /// <param name="list">The list.</param>
    /// <param name="parent">The grouping rule or null.</param>
    public static void DeleteRule(uint index, RuleList list, CSSRule? parent)
    {
        if (index >= list.Items.Count)
        {
            throw new WebDomException("The index is not a rule index.", "IndexSizeError");
        }

        CSSRule rule = list.Items[(int)index];
        if (rule is CSSNamespaceRule && list.Items.Count > 1)
        {
            // CSSOM: a @namespace rule can only be removed when no other non-import, non-namespace rule exists.
            foreach (CSSRule other in list.Items)
            {
                if (other is not (CSSImportRule or CSSNamespaceRule or CSSLayerStatementRule))
                {
                    throw new WebDomException("A namespace rule cannot be removed while other rules exist.", "InvalidStateError");
                }
            }
        }

        CSSStyleSheet? sheet = rule.OwnerSheet;
        list.RemoveAt((int)index);
        sheet?.RulesChanged();
    }

    /// <summary>Parses a keyframe rule for <c>appendRule</c>; null when invalid.</summary>
    /// <param name="text">The rule text.</param>
    public static CSSRule? ParseKeyframe(string text)
    {
        CssTree tree = CssTree.ParseRule(text);
        if (tree.Error != CssParseError.None)
        {
            return null;
        }

        foreach (CssNode n in tree.Root.Children)
        {
            return CreateKeyframe(n);
        }

        return null;
    }

    /// <summary>Serializes a selector list; null when it is not valid.</summary>
    /// <param name="text">Selector text.</param>
    /// <param name="nested">True inside a style rule: relative selectors are accepted.</param>
    public static string? NormalizeSelector(string text, bool nested)
    {
        if (SelectorList.TryParse(text, out SelectorList? list) && list is not null)
        {
            return list.ToString();
        }

        // CSS Nesting: a nested rule's selector may be relative or start with &, which a standalone parse refuses; it is kept as written.
        if (nested && text.Trim().Length > 0 && !text.Contains('{', StringComparison.Ordinal))
        {
            string written = CssSerializer.Serialize(CssTree.ParseComponentValueList(text).Values).Trim();
            return written.Contains('&', StringComparison.Ordinal) ? written : "& " + written;
        }

        return null;
    }

    /// <summary>The normal form of a keyframe selector list (<c>from</c>, <c>to</c>, percentages 0 to 100), or null.</summary>
    /// <param name="text">The key text.</param>
    public static string? NormalizeKeyText(string text)
    {
        var parts = new List<string>();
        foreach (string raw in text.Split(','))
        {
            string p = raw.Trim().ToLowerInvariant();
            if (p is "from" or "to")
            {
                parts.Add(p == "from" ? "0%" : "100%");
                continue;
            }

            if (p.EndsWith('%') && double.TryParse(p.AsSpan(0, p.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v is >= 0 and <= 100)
            {
                parts.Add(p);
                continue;
            }

            return null;
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static CSSKeyframeRule? CreateKeyframe(CssNode node)
    {
        if (node.Kind != CssNodeKind.QualifiedRule)
        {
            return null;
        }

        string? key = NormalizeKeyText(CssSerializer.Serialize(node.Prelude.Trimmed()));
        return key is null ? null : CSSKeyframeRule.Create(key, DeclarationBlock.From(node.Declarations));
    }

    private static string Prelude(CssNode node) => CssSerializer.Serialize(node.Prelude.Trimmed()).Trim();

    /// <summary>Builds the rule a node stands for, or null when the node is not a valid rule (CSS Syntax: invalid rules are ignored).</summary>
    private static CSSRule? Create(CssNode node, RuleContext ctx, int depth, bool forInsert = false)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        if (node.Kind == CssNodeKind.QualifiedRule)
        {
            string? selector = NormalizeSelector(Prelude(node), ctx.InsideStyleRule);
            if (selector is null)
            {
                return null;
            }

            CSSStyleRule rule = CSSStyleRule.Create(selector, new DeclarationBlock());
            FillStyleRule(rule, node, depth);
            return rule;
        }

        if (node.Kind != CssNodeKind.AtRule)
        {
            return null;
        }

        string name = CssStrings.AsciiLower(node.Name);
        switch (name)
        {
            case "media":
            {
                if (!node.HasBlock)
                {
                    return null;
                }

                CSSMediaRule r = CSSMediaRule.Create(Prelude(node));
                FillGroup(r.Children, node, ctx, depth);
                return r;
            }

            case "supports":
            {
                if (!node.HasBlock)
                {
                    return null;
                }

                string cond = Prelude(node);
                if (!SupportsCondition.Parse(cond).IsValid)
                {
                    return null;
                }

                CSSSupportsRule r = CSSSupportsRule.Create(cond);
                FillGroup(r.Children, node, ctx, depth);
                return r;
            }

            case "container":
            {
                if (!node.HasBlock)
                {
                    return null;
                }

                string prelude = Prelude(node);
                string cname = string.Empty;
                string query = prelude;
                int space = prelude.IndexOf(' ', StringComparison.Ordinal);
                if (prelude.Length > 0 && prelude[0] != '(' && !prelude.StartsWith("not", StringComparison.OrdinalIgnoreCase) && space > 0)
                {
                    cname = prelude[..space];
                    query = prelude[(space + 1)..].Trim();
                }

                CSSContainerRule r = CSSContainerRule.Create(cname, query, prelude);
                FillGroup(r.Children, node, ctx, depth);
                return r;
            }

            case "layer":
            {
                IReadOnlyList<string> names = node.AsLayer()?.Names ?? [];
                if (!node.HasBlock)
                {
                    if (names.Count == 0 || ctx.InsideStyleRule)
                    {
                        return null;
                    }

                    return CSSLayerStatementRule.Create(names);
                }

                if (names.Count > 1)
                {
                    return null;
                }

                CSSLayerBlockRule r = CSSLayerBlockRule.Create(names.Count == 1 ? names[0] : string.Empty);
                FillGroup(r.Children, node, ctx, depth);
                return r;
            }

            case "scope":
            {
                if (!node.HasBlock)
                {
                    return null;
                }

                string prelude = Prelude(node);
                string? start = null;
                string? end = null;
                int to = prelude.IndexOf(" to ", StringComparison.OrdinalIgnoreCase);
                string startPart = to >= 0 ? prelude[..to] : prelude;
                string? endPart = to >= 0 ? prelude[(to + 4)..] : null;
                if (startPart.StartsWith('(') && startPart.EndsWith(')'))
                {
                    start = startPart[1..^1].Trim();
                }
                else if (startPart.Length > 0 && endPart is null && !startPart.StartsWith("to ", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                if (endPart is not null && endPart.StartsWith('(') && endPart.EndsWith(')'))
                {
                    end = endPart[1..^1].Trim();
                }

                CSSScopeRule r = CSSScopeRule.Create(start, end);
                FillGroup(r.Children, node, ctx with { InsideStyleRule = ctx.InsideStyleRule }, depth);
                return r;
            }

            case "starting-style":
            {
                if (!node.HasBlock)
                {
                    return null;
                }

                CSSStartingStyleRule r = CSSStartingStyleRule.Create();
                FillGroup(r.Children, node, ctx, depth);
                return r;
            }

            case "import":
            {
                if (node.HasBlock || ctx.InsideGroup || ctx.Constructed)
                {
                    return null;
                }

                ImportRule? imp = node.AsImport();
                if (imp is null || imp.Value.Url is null)
                {
                    return null;
                }

                ImportRule i = imp.Value;
                string? sup = i.SupportsRange.IsEmpty ? null : node.Tree.Text.Substring(i.SupportsRange.Start, i.SupportsRange.Length).Trim();
                string? layer = i.HasLayer ? (i.LayerName ?? string.Empty) : null;
                return CSSImportRule.Create(i.Url!, MediaListText(i.MediaText), layer, sup);
            }

            case "namespace":
            {
                if (node.HasBlock || ctx.InsideGroup)
                {
                    return null;
                }

                NamespaceRule? ns = node.AsNamespace();
                return ns is null || ns.Value.Uri is null ? null : CSSNamespaceRule.Create(ns.Value.Prefix ?? string.Empty, ns.Value.Uri);
            }

            case "font-face":
                return node.HasBlock ? CSSFontFaceRule.Create(DeclarationBlockOfDescriptors(node)) : null;
            case "page":
                return node.HasBlock ? CSSPageRule.Create(Prelude(node), DeclarationBlockOfDescriptors(node)) : null;
            case "property":
            {
                string pname = Prelude(node);
                if (!node.HasBlock || !pname.StartsWith("--", StringComparison.Ordinal) || pname.Length < 3)
                {
                    return null;
                }

                return CSSPropertyRule.Create(pname, DeclarationBlockOfDescriptors(node));
            }

            case "keyframes" or "-webkit-keyframes":
            {
                if (!node.HasBlock)
                {
                    return null;
                }

                string kname = Prelude(node);
                if (kname.Length == 0)
                {
                    return null;
                }

                CSSKeyframesRule r = CSSKeyframesRule.Create(kname);
                foreach (CssNode child in node.Children)
                {
                    if (CreateKeyframe(child) is { } k)
                    {
                        r.Children.Add(k);
                    }
                }

                return r;
            }

            default:
                return null;
        }
    }

    private static string MediaListText(string text) => string.IsNullOrWhiteSpace(text) ? string.Empty : MediaList.Normalize(text);

    // Descriptor blocks (@font-face, @page, @property) keep declarations as written: their values are not property values.
    private static DeclarationBlock DeclarationBlockOfDescriptors(CssNode node) => DeclarationBlock.FromDescriptors(node.Declarations);

    private static void FillStyleRule(CSSStyleRule rule, CssNode node, int depth)
    {
        var leading = new List<CssNode>();
        List<CssNode>? pending = null;
        var ctx = new RuleContext(true, true, false);
        foreach (CssNode child in node.Children)
        {
            if (child.Kind == CssNodeKind.Declaration)
            {
                if (rule.Children.Items.Count == 0)
                {
                    leading.Add(child);
                }
                else
                {
                    (pending ??= []).Add(child);
                }

                continue;
            }

            if (pending is not null)
            {
                rule.Children.Add(CSSNestedDeclarations.Create(DeclarationBlock.From(pending)));
                pending = null;
            }

            if (Create(child, ctx, depth + 1) is { } nested)
            {
                rule.Children.Add(nested);
            }
        }

        if (pending is not null)
        {
            rule.Children.Add(CSSNestedDeclarations.Create(DeclarationBlock.From(pending)));
        }

        rule.Block.ReplaceWith(DeclarationBlock.From(leading));
    }

    private static void FillGroup(RuleList into, CssNode node, RuleContext ctx, int depth)
    {
        var inner = new RuleContext(ctx.InsideStyleRule, true, ctx.Constructed);
        List<CssNode>? pending = null;
        foreach (CssNode child in node.Children)
        {
            if (child.Kind == CssNodeKind.Declaration)
            {
                if (ctx.InsideStyleRule)
                {
                    (pending ??= []).Add(child);
                }

                continue;
            }

            if (pending is not null)
            {
                into.Add(CSSNestedDeclarations.Create(DeclarationBlock.From(pending)));
                pending = null;
            }

            if (Create(child, inner, depth + 1) is { } rule && into.Items.Count < MaxRulesPerList)
            {
                into.Add(rule);
            }
        }

        if (pending is not null)
        {
            into.Add(CSSNestedDeclarations.Create(DeclarationBlock.From(pending)));
        }
    }
}
