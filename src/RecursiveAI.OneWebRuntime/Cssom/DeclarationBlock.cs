using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RecursiveAI.OneHtml.Css;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>One declaration of a block as the CSSOM keeps it: a longhand, a custom property, or a shorthand with the longhands it set.</summary>
internal sealed class Declaration
{
    public Declaration(string name, string value, bool important)
    {
        Name = name;
        Value = value;
        Important = important;
    }

    /// <summary>The property name: lower case, an alias replaced by its standard name; custom properties keep their case.</summary>
    public string Name { get; }

    /// <summary>The serialized value.</summary>
    public string Value { get; }

    /// <summary>Whether it carries <c>!important</c>.</summary>
    public bool Important { get; }

    /// <summary>For a shorthand the library can split: the longhands and their values, in order. Null otherwise.</summary>
    public (string Name, string Value)[]? Expanded { get; init; }

    /// <summary>For a shorthand whose value holds <c>var()</c>: the longhands it will set, whose values are not known yet.</summary>
    public string[]? PendingLonghands { get; init; }

    public IEnumerable<string> LonghandNames()
    {
        if (Expanded is not null)
        {
            foreach ((string n, _) in Expanded)
            {
                yield return n;
            }
        }
        else if (PendingLonghands is not null)
        {
            foreach (string n in PendingLonghands)
            {
                yield return n;
            }
        }
        else
        {
            yield return Name;
        }
    }
}

/// <summary>
/// The declarations of a CSS declaration block in the order the CSSOM keeps them (CSSOM §6.6 "CSS declaration blocks"): parsing, the
/// property operations behind <c>setProperty</c>/<c>removeProperty</c>/<c>getPropertyValue</c>, and the "serialize a CSS declaration block"
/// algorithm. A shorthand written whole stays one entry and is split into longhands when one of them is changed on its own; longhands
/// that together make a box-style shorthand are written back as that shorthand.
/// </summary>
internal sealed class DeclarationBlock
{
    private readonly List<Declaration> _items = [];

    // Every name an entry of a long block has or sets (names since removed may stay), so that adding a property the block does not
    // hold looks at no other. A theme sheet declares thousands of custom properties in one rule.
    private HashSet<string>? _names;
    private const int IndexedCount = 16;

    public int Version
    {
        get => _version;
        private set
        {
            _version = value;
            _serialized = null;
        }
    }

    private int _version;

    // The serialization of this version: one change through CSSOM asks for it before and after.
    private string? _serialized;

    /// <summary>True for the block of an at-rule with descriptors (<c>@font-face</c>, <c>@page</c>, <c>@property</c>): names are not checked against the property table and values are kept as written.</summary>
    public bool IsDescriptors { get; private init; }

    public IReadOnlyList<Declaration> Items => _items;

    // The shorthands whose value can be rebuilt from their longhands: four-sided boxes and pairs.
    private static readonly Dictionary<string, string[]> s_composable = new(StringComparer.Ordinal)
    {
        ["margin"] = ["margin-top", "margin-right", "margin-bottom", "margin-left"],
        ["padding"] = ["padding-top", "padding-right", "padding-bottom", "padding-left"],
        ["inset"] = ["top", "right", "bottom", "left"],
        ["border-width"] = ["border-top-width", "border-right-width", "border-bottom-width", "border-left-width"],
        ["border-style"] = ["border-top-style", "border-right-style", "border-bottom-style", "border-left-style"],
        ["border-color"] = ["border-top-color", "border-right-color", "border-bottom-color", "border-left-color"],
        ["scroll-margin"] = ["scroll-margin-top", "scroll-margin-right", "scroll-margin-bottom", "scroll-margin-left"],
        ["scroll-padding"] = ["scroll-padding-top", "scroll-padding-right", "scroll-padding-bottom", "scroll-padding-left"],
        ["overflow"] = ["overflow-x", "overflow-y"],
        ["gap"] = ["row-gap", "column-gap"],
        ["place-content"] = ["align-content", "justify-content"],
        ["place-items"] = ["align-items", "justify-items"],
        ["place-self"] = ["align-self", "justify-self"],
        ["margin-block"] = ["margin-block-start", "margin-block-end"],
        ["margin-inline"] = ["margin-inline-start", "margin-inline-end"],
        ["padding-block"] = ["padding-block-start", "padding-block-end"],
        ["padding-inline"] = ["padding-inline-start", "padding-inline-end"],
        ["inset-block"] = ["inset-block-start", "inset-block-end"],
        ["inset-inline"] = ["inset-inline-start", "inset-inline-end"],
    };

    /// <summary>Parses declaration text (CSS Syntax "parse a list of declarations"); invalid declarations are dropped, later ones win.</summary>
    /// <param name="text">The text of a style attribute or a rule body.</param>
    public static DeclarationBlock Parse(string text)
    {
        var block = new DeclarationBlock();
        if (text.Length == 0)
        {
            return block;
        }

        CssTree tree = CssTree.ParseDeclarationList(text);
        block.AddAll(tree.Root.Children);
        block.Version = 0;
        return block;
    }

    /// <summary>Builds a block from the declaration nodes of a rule body.</summary>
    /// <param name="declarations">Declaration nodes.</param>
    public static DeclarationBlock From(IEnumerable<CssNode> declarations)
    {
        var block = new DeclarationBlock();
        block.AddAll(declarations);
        block.Version = 0;
        return block;
    }

    // Observed in Chrome: a parsed block keeps its normal declarations in order and puts the !important ones after them.
    private void AddAll(IEnumerable<CssNode> declarations)
    {
        List<CssNode>? important = null;
        foreach (CssNode n in declarations)
        {
            if (n.Kind != CssNodeKind.Declaration)
            {
                continue;
            }

            if (n.IsImportant)
            {
                (important ??= []).Add(n);
            }
            else
            {
                SetParsed(n.Name, n.Value, false);
            }
        }

        if (important is not null)
        {
            foreach (CssNode n in important)
            {
                SetParsed(n.Name, n.Value, true);
            }
        }
    }

    /// <summary>Adds the declaration a parsed node stands for, as <c>setProperty</c> would; an invalid one is dropped.</summary>
    /// <param name="node">A declaration node.</param>
    public void AddParsed(CssNode node) => SetParsed(node.Name, node.Value, node.IsImportant);

    /// <summary>Builds a block of at-rule descriptors (<c>@font-face</c>, <c>@page</c>, <c>@property</c>): names lower-cased, values kept as written because they are not property values.</summary>
    /// <param name="declarations">Declaration nodes.</param>
    public static DeclarationBlock FromDescriptors(IEnumerable<CssNode> declarations)
    {
        var block = new DeclarationBlock { IsDescriptors = true };
        foreach (CssNode n in declarations)
        {
            if (n.Kind == CssNodeKind.Declaration)
            {
                string name = n.Name.StartsWith("--", StringComparison.Ordinal) ? n.Name : CssStrings.AsciiLower(n.Name);
                block.Put(new Declaration(name, CssStrings.Normalize(CssSerializer.Serialize(n.Value).Trim(), false), n.IsImportant));
            }
        }

        block.Version = 0;
        return block;
    }

    /// <summary>A copy that can change without touching this block.</summary>
    public DeclarationBlock Clone()
    {
        var copy = new DeclarationBlock();
        copy._items.AddRange(_items);
        return copy;
    }

    /// <summary>Replaces every declaration with those of <paramref name="other"/>.</summary>
    /// <param name="other">The new content.</param>
    public void ReplaceWith(DeclarationBlock other)
    {
        _items.Clear();
        _names = null;
        _items.AddRange(other._items);
        Version++;
    }

    private static string CanonicalName(string name)
    {
        if (name.StartsWith("--", StringComparison.Ordinal))
        {
            return name;
        }

        string lower = CssStrings.AsciiLower(name);
        return PropertyTable.TryGet(lower, out PropertyInfo? info) ? PropertyTable.ResolveAlias(info).Name : lower;
    }

    private bool SetParsed(string rawName, ComponentValueList value, bool important)
    {
        string name = CanonicalName(rawName);
        if (!DeclarationSupport.IsSupported(name, value))
        {
            return false;
        }

        string text = CssStrings.SerializeValue(name, value);
        // CSS Transforms 2: the rotate property takes an <angle>; a unitless zero is only allowed inside the transform functions (observed in Chrome).
        if (name == "rotate" && text == "0")
        {
            return false;
        }

        Declaration? decl;
        if (!name.StartsWith("--", StringComparison.Ordinal) && PropertyTable.TryGet(name, out PropertyInfo? info) && info.IsShorthand)
        {
            ShorthandExpansion ex = Shorthands.Expand(name, value);
            switch (ex.Status)
            {
                case ShorthandStatus.Invalid:
                    return false;
                case ShorthandStatus.Expanded:
                    var pairs = new (string, string)[ex.Longhands.Count];
                    for (int i = 0; i < pairs.Length; i++)
                    {
                        ExpandedLonghand l = ex.Longhands[i];
                        pairs[i] = (l.Name, l.Keyword != CssWideKeyword.None ? CssWideKeywords.ToCss(l.Keyword) : CssStrings.SerializeValue(l.Name, l.Value));
                    }

                    decl = new Declaration(name, text, important) { Expanded = pairs };
                    break;
                case ShorthandStatus.PendingSubstitution:
                    var names = new string[ex.Longhands.Count];
                    for (int i = 0; i < names.Length; i++)
                    {
                        names[i] = ex.Longhands[i].Name;
                    }

                    decl = new Declaration(name, text, important) { PendingLonghands = names };
                    break;
                default:
                    decl = new Declaration(name, text, important) { Expanded = LocalShorthands.Expand(name, text) };
                    break;
            }

            if (decl.Expanded is not null && s_composable.ContainsKey(name))
            {
                decl = new Declaration(name, Compose(name, n => Find(decl.Expanded, n)) ?? text, important) { Expanded = decl.Expanded };
            }
        }
        else
        {
            decl = new Declaration(name, text, important);
        }

        Put(decl);
        return true;
    }

    private static string? Find((string Name, string Value)[] pairs, string name)
    {
        foreach ((string n, string v) in pairs)
        {
            if (n == name)
            {
                return v;
            }
        }

        return null;
    }

    // Puts a declaration at the end after removing every longhand it sets (a later declaration of a property wins and moves to the end).
    public void Put(Declaration decl)
    {
        if (IsNew(decl))
        {
            _items.Add(decl);
            Index(decl);
            Version++;
            return;
        }

        Index(decl);
        if (decl.Expanded is null && decl.PendingLonghands is null && TryReplaceInPlace(decl))
        {
            Version++;
            return;
        }

        var covered = new HashSet<string>(decl.LonghandNames(), StringComparer.Ordinal);
        covered.Add(decl.Name);
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            Declaration d = _items[i];
            if (d.Name == decl.Name)
            {
                _items.RemoveAt(i);
                continue;
            }

            bool overlaps = false;
            foreach (string n in d.LonghandNames())
            {
                if (covered.Contains(n))
                {
                    overlaps = true;
                    break;
                }
            }

            if (overlaps)
            {
                // CSS Variables 1 §3.2: a shorthand with var() is held as pending-substitution values for all of its longhands. A later
                // declaration of some of them only replaces those; the shorthand stays, ahead of it, for the longhands it still sets. Only a
                // declaration that covers every one of them makes the entry dead.
                if (d.PendingLonghands is not null && !d.PendingLonghands.All(covered.Contains))
                {
                    continue;
                }

                if (d.Expanded is not null || d.PendingLonghands is not null)
                {
                    SplitAt(i, covered);
                }
                else
                {
                    _items.RemoveAt(i);
                }
            }
        }

        _items.Add(decl);
        Version++;
    }

    // True when the block is long and no entry has or sets any of the declaration's names.
    private bool IsNew(Declaration decl)
    {
        if (_items.Count < IndexedCount)
        {
            return false;
        }

        if (_names is null)
        {
            _names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Declaration d in _items)
            {
                Index(d);
            }
        }

        if (_names.Contains(decl.Name))
        {
            return false;
        }

        foreach (string n in decl.LonghandNames())
        {
            if (_names.Contains(n))
            {
                return false;
            }
        }

        return true;
    }

    private void Index(Declaration decl)
    {
        if (_names is not null)
        {
            _names.Add(decl.Name);
            foreach (string n in decl.LonghandNames())
            {
                _names.Add(n);
            }
        }
    }

    // CSSOM "set a CSS declaration": a property already in the block keeps its place; a longhand held by a shorthand entry splits the entry first.
    private bool TryReplaceInPlace(Declaration decl)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Name == decl.Name)
            {
                _items[i] = decl;
                return true;
            }
        }

        for (int i = 0; i < _items.Count; i++)
        {
            Declaration d = _items[i];
            if (d.Expanded is not null && Find(d.Expanded, decl.Name) is not null)
            {
                SplitAt(i, []);
                return TryReplaceInPlace(decl);
            }
        }

        return false;
    }

    // Replaces the shorthand at index with its longhands, minus the ones in `drop`.
    private void SplitAt(int index, HashSet<string> drop)
    {
        Declaration d = _items[index];
        _items.RemoveAt(index);
        if (d.Expanded is null)
        {
            return;
        }

        int at = index;
        foreach ((string n, string v) in d.Expanded)
        {
            if (!drop.Contains(n))
            {
                _items.Insert(at++, new Declaration(n, v, d.Important));
            }
        }
    }

    /// <summary>The value of a property (empty when not set); a shorthand that is not stored whole is rebuilt from its longhands when all are set with one priority.</summary>
    /// <param name="rawName">The property name.</param>
    public string GetValue(string rawName)
    {
        string name = CanonicalName(rawName);
        foreach (Declaration d in _items)
        {
            if (d.Name == name)
            {
                return d.Value;
            }
        }

        foreach (Declaration d in _items)
        {
            if (d.Expanded is not null)
            {
                string? v = Find(d.Expanded, name);
                if (v is not null)
                {
                    return v;
                }
            }
        }

        if (s_composable.ContainsKey(name))
        {
            return Compose(name, LonghandValue) ?? string.Empty;
        }

        if (LocalShorthands.Compose(name, LonghandValue) is { } composed)
        {
            return composed;
        }

        return string.Empty;
    }

    private string? LonghandValue(string name)
    {
        foreach (Declaration d in _items)
        {
            if (d.Name == name)
            {
                return d.Value;
            }

            if (d.Expanded is not null && Find(d.Expanded, name) is { } v)
            {
                return v;
            }
        }

        return null;
    }

    private bool? LonghandImportant(string name)
    {
        foreach (Declaration d in _items)
        {
            if (d.Name == name || (d.Expanded is not null && Find(d.Expanded, name) is not null))
            {
                return d.Important;
            }
        }

        return null;
    }

    /// <summary>"important" or the empty string.</summary>
    /// <param name="rawName">The property name.</param>
    public string GetPriority(string rawName)
    {
        string name = CanonicalName(rawName);
        if (LonghandImportant(name) is { } direct)
        {
            return direct ? "important" : string.Empty;
        }

        if (s_composable.TryGetValue(name, out string[]? parts))
        {
            bool? all = null;
            foreach (string p in parts)
            {
                bool? imp = LonghandImportant(p);
                if (imp is null || (all is not null && all != imp))
                {
                    return string.Empty;
                }

                all = imp;
            }

            return all == true ? "important" : string.Empty;
        }

        return string.Empty;
    }

    /// <summary>CSSOM "set a CSS declaration": returns false when the value is invalid for the property (nothing changes).</summary>
    /// <param name="rawName">The property name.</param>
    /// <param name="valueText">The value, without priority.</param>
    /// <param name="important">The priority.</param>
    public bool Set(string rawName, string valueText, bool important)
    {
        if (IsDescriptors)
        {
            string dname = rawName.StartsWith("--", StringComparison.Ordinal) ? rawName : CssStrings.AsciiLower(rawName);
            Put(new Declaration(dname, CssStrings.Normalize(valueText.Trim(), false), important));
            return true;
        }

        CssTree tree = CssTree.ParseComponentValueList(valueText);
        return SetParsed(rawName, tree.Values, important);
    }

    /// <summary>CSSOM "remove a CSS declaration": returns the previous value (empty when none).</summary>
    /// <param name="rawName">The property name.</param>
    public string Remove(string rawName)
    {
        string name = CanonicalName(rawName);
        string old = GetValue(name);
        var names = new HashSet<string>(StringComparer.Ordinal) { name };
        if (s_composable.TryGetValue(name, out string[]? parts) && !HasDirect(name))
        {
            foreach (string p in parts)
            {
                names.Add(p);
            }
        }
        else if (PropertyTable.TryGet(name, out PropertyInfo? info) && info.IsShorthand && !HasDirect(name))
        {
            foreach (string l in info.Longhands)
            {
                names.Add(l);
            }
        }

        bool changed = false;
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            Declaration d = _items[i];
            if (names.Contains(d.Name))
            {
                _items.RemoveAt(i);
                changed = true;
                continue;
            }

            if (d.Expanded is not null)
            {
                foreach ((string n, _) in d.Expanded)
                {
                    if (names.Contains(n))
                    {
                        SplitAt(i, names);
                        changed = true;
                        break;
                    }
                }
            }
        }

        if (changed)
        {
            Version++;
        }

        return old;
    }

    private bool HasDirect(string name)
    {
        foreach (Declaration d in _items)
        {
            if (d.Name == name)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The property names <c>item(index)</c> counts: every longhand, shorthands that cannot be split, and custom properties, once each, in declaration order.</summary>
    public List<string> PropertyNames()
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Declaration d in _items)
        {
            foreach (string n in d.LonghandNames())
            {
                if (seen.Add(n))
                {
                    names.Add(n);
                }
            }
        }

        return names;
    }

    /// <summary>CSSOM §6.7.2 "serialize a CSS declaration block".</summary>
    public string Serialize() => _serialized ??= Write();

    private string Write()
    {
        var sb = new StringBuilder();
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (Declaration d in _items)
        {
            if (d.Expanded is null && d.PendingLonghands is null && !d.Name.StartsWith("--", StringComparison.Ordinal))
            {
                string? group = RegroupInto(d.Name, done);
                if (group is not null)
                {
                    Append(sb, group, Compose(group, LonghandValue)!, LonghandImportant(s_composable[group][0]) == true);
                    continue;
                }
            }

            if (d.Expanded is not null)
            {
                bool allDone = true;
                foreach ((string n, _) in d.Expanded)
                {
                    allDone &= done.Contains(n);
                }

                if (allDone)
                {
                    continue;
                }
            }

            if (done.Contains(d.Name))
            {
                continue;
            }

            Append(sb, d.Name, d.Value, d.Important);
            // A shorthand with var() does not settle its longhands: one declared after it still overrides it and is written.
            if (d.PendingLonghands is null)
            {
                foreach (string n in d.LonghandNames())
                {
                    done.Add(n);
                }
            }
            else
            {
                done.Add(d.Name);
            }
        }

        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string name, string value, bool important)
    {
        if (sb.Length > 0)
        {
            sb.Append(' ');
        }

        sb.Append(name.StartsWith("--", StringComparison.Ordinal) ? CssSerializer.SerializeIdentifier(name[2..]).Insert(0, "--") : name)
            .Append(": ").Append(value);
        if (important)
        {
            sb.Append(" !important");
        }

        sb.Append(';');
    }

    // If `longhand` belongs to a composable shorthand all of whose longhands are present (as longhands, one priority), mark them done and return it.
    private string? RegroupInto(string longhand, HashSet<string> done)
    {
        foreach (string shorthand in PropertyTable.GetShorthandsOf(longhand))
        {
            if (!s_composable.TryGetValue(shorthand, out string[]? parts) || done.Contains(shorthand))
            {
                continue;
            }

            bool? imp = null;
            bool ok = true;
            foreach (string p in parts)
            {
                bool? pi = LonghandImportant(p);
                if (pi is null || done.Contains(p) || (imp is not null && imp != pi) || HasWideKeywordMix(parts))
                {
                    ok = false;
                    break;
                }

                imp = pi;
            }

            if (ok && Compose(shorthand, LonghandValue) is not null)
            {
                foreach (string p in parts)
                {
                    done.Add(p);
                }

                done.Add(shorthand);
                return shorthand;
            }
        }

        return null;
    }

    private bool HasWideKeywordMix(string[] parts)
    {
        int wide = 0;
        foreach (string p in parts)
        {
            string? v = LonghandValue(p);
            if (v is not null && (v is "initial" or "inherit" or "unset" or "revert" or "revert-layer" || v.Contains("var(", StringComparison.Ordinal)))
            {
                wide++;
            }
        }

        return wide != 0 && wide != parts.Length;
    }

    // Builds the shorthand's value from its longhands: one to four values for boxes, one or two for pairs; null when a longhand is missing.
    private static string? Compose(string shorthand, Func<string, string?> longhand)
    {
        string[] parts = s_composable[shorthand];
        var values = new string[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string? v = longhand(parts[i]);
            if (v is null)
            {
                return null;
            }

            values[i] = v;
        }

        if (values.Length == 4)
        {
            if (values[1] == values[3])
            {
                if (values[0] == values[2])
                {
                    return values[0] == values[1] ? values[0] : values[0] + " " + values[1];
                }

                return values[0] + " " + values[1] + " " + values[2];
            }

            return string.Join(' ', values);
        }

        return values[0] == values[1] ? values[0] : values[0] + " " + values[1];
    }
}
