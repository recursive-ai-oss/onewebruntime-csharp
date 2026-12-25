using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// A live <c>NodeList</c> (the kind <c>childNodes</c> returns, DOM §4.2.10.1). The list is made again only after a change of its owner's children,
/// so repeated reads cost nothing and a changed list is seen at once.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class LiveNodeList : NodeList, ILiveMembers
{
    private readonly Node _owner;
    private readonly List<MutableNode> _items = [];
    private Freshness _freshness;
    private MemberKeys _keys;

    internal LiveNodeList(Node owner) => _owner = owner;

    /// <summary>How many times the tree was walked; for tests.</summary>
    internal int Walks { get; private set; }

    private List<MutableNode> Items
    {
        get
        {
            var ctx = _owner.Ctx;
            if (!_freshness.IsCurrent(ctx, this))
            {
                _freshness.Begin(ctx);
                _items.Clear();
                _keys.Clear();
                for (var c = _owner.MNode.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    _items.Add(c);
                }
                _freshness.Made(_items.Count);
                Walks++;
            }
            return _items;
        }
    }

    bool ILiveMembers.Affects(in Change change) => change.Kind switch
    {
        ChangeKind.Removed => _keys.Contains(_items, change.Node),
        ChangeKind.Inserted => IsChild(change.Node),
        ChangeKind.Moved => _keys.Contains(_items, change.Node) || IsChild(change.Node),
        _ => false,
    };

    private bool IsChild(MutableNode node) => !node.IsStale && node.Parent == _owner.MNode;

    /// <summary>
    /// The supported property names (DOM §4.2.10.2): the non-empty <c>id</c> of each element and, for HTML elements, its non-empty <c>name</c>,
    /// in tree order without duplicates.
    /// </summary>
    public override IReadOnlyList<string> SupportedPropertyNames
    {
        get
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in Items)
            {
                if (n.GetAttribute("id") is { Length: > 0 } id && seen.Add(id))
                {
                    names.Add(id);
                }

                if (n.Namespace == ElementNamespace.Html && n.GetAttribute("name") is { Length: > 0 } name && seen.Add(name))
                {
                    names.Add(name);
                }
            }

            return names;
        }
    }

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)Items.Count;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public override Node? Item(uint index) => index < (uint)Items.Count ? _owner.Ctx.Wrap(Items[(int)index]) : null;

    /// <inheritdoc/>
    public override IEnumerator<Node> GetEnumerator()
    {
        for (uint i = 0; i < Length; i++)
        {
            yield return Item(i)!;
        }
    }
}

/// <summary>A static <c>NodeList</c> (the result of <c>querySelectorAll</c>): fixed at the time it was made.</summary>
internal sealed class StaticNodeList : NodeList
{
    private readonly List<Node> _items;

    internal StaticNodeList(List<Node> items) => _items = items;

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)_items.Count;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public override Node? Item(uint index) => index < (uint)_items.Count ? _items[(int)index] : null;

    /// <inheritdoc/>
    public override IEnumerator<Node> GetEnumerator() => _items.GetEnumerator();
}

/// <summary>The live <c>NodeList</c> that <c>getElementsByName</c> returns, over the elements a collection finds.</summary>
internal sealed class NamedElementList(LiveHtmlCollection source) : NodeList
{
    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => source.Length;

    /// <summary>Implements <c>item(index)</c>.</summary>
    public override Node? Item(uint index) => source.Item(index);

    /// <inheritdoc/>
    public override IEnumerator<Node> GetEnumerator()
    {
        for (uint i = 0; i < Length; i++)
        {
            yield return source.Item(i)!;
        }
    }
}

/// <summary>
/// A live <c>HTMLCollection</c> (DOM §4.2.10.2): the element children of a node, or the descendant elements that match a name, class
/// list or <c>name</c> attribute. Like <see cref="LiveNodeList"/> it is made again only after a change that can alter its members.
/// </summary>
internal sealed class LiveHtmlCollection : HTMLCollection, ILiveMembers
{
    private readonly Node _root;
    private readonly bool _childrenOnly;
    private readonly Func<MutableNode, bool> _filter;

    // The attributes the filter reads.
    private readonly string[] _reads;
    private Func<List<MutableNode>>? _compute;
    private readonly List<MutableNode> _items = [];
    private Freshness _freshness;
    private MemberKeys _keys;

    // A custom element can become a listed one without the tree changing.
    private bool _listedOnly;

    // The first element of each name, made at the second lookup by name of unchanged members and names. Script reaches the named getter for members
    // such as length too, so a loop over a collection looks a name up at every turn.
    private readonly Dictionary<string, MutableNode> _byName = new(StringComparer.Ordinal);
    private (int Walks, long Ids, long Names) _lookedUp;
    private (int Walks, long Ids, long Names) _gathered;

    /// <summary>How many times the names were gathered; tests use it to show that lookups do not search the members one by one.</summary>
    internal int NameGathers { get; private set; }

    /// <summary>How many times the tree was walked; for tests.</summary>
    internal int Walks { get; private set; }

    private LiveHtmlCollection(Node root, bool childrenOnly, Func<MutableNode, bool> filter, params string[] reads)
    {
        _root = root;
        _childrenOnly = childrenOnly;
        _filter = filter;
        _reads = reads;
    }

    internal static LiveHtmlCollection ForChildren(Node parent) => new(parent, true, static _ => true);

    /// <summary>The element children of <paramref name="parent"/> that pass <paramref name="filter"/>.</summary>
    internal static LiveHtmlCollection ForChildFilter(Node parent, Func<MutableNode, bool> filter) => new(parent, true, filter);

    /// <summary>
    /// A collection whose members and order come from <paramref name="compute"/> (the table <c>rows</c> order is not tree order).
    /// <paramref name="isMember"/> says whether a descendant element of <paramref name="root"/> is one of them; it must read no attribute.
    /// </summary>
    internal static LiveHtmlCollection ForComputed(Node root, Func<List<MutableNode>> compute, Func<MutableNode, bool> isMember) =>
        new(root, false, isMember) { _compute = compute };

    /// <summary>The listed elements under <paramref name="root"/> that pass <paramref name="filter"/> (HTML §4.10.2).</summary>
    internal static LiveHtmlCollection ForListed(Node root, Func<MutableNode, bool> filter) => new(root, false, filter) { _listedOnly = true };

    internal static LiveHtmlCollection ForTagName(Node root, string qualifiedName)
    {
        // DOM §4.9 getElementsByTagName: "*" matches all; in an HTML document an HTML element matches the lower-cased name and
        // any other element the name as given.
        if (qualifiedName == "*")
        {
            return new(root, false, static _ => true);
        }
        string lower = qualifiedName.ToLowerInvariantAscii();
        bool xml = root.Doc.IsXmlDocument;
        return new(root, false, n => (!xml && n.Namespace == ElementNamespace.Html ? lower : qualifiedName) == n.QualifiedName);
    }

    /// <summary>DOM §4.9 getElementsByTagNameNS: <c>*</c> matches any namespace or any local name; no namespace is the empty string.</summary>
    internal static LiveHtmlCollection ForTagNameNS(Node root, string? @namespace, string localName)
    {
        string? ns = string.IsNullOrEmpty(@namespace) ? null : @namespace;
        bool anyNs = ns == "*";
        bool anyLocal = localName == "*";
        return new(root, false, n => (anyNs || n.NamespaceUri == ns) && (anyLocal || n.LocalName == localName));
    }

    private const int MaxSelectorClassNames = 1024;

    internal static LiveHtmlCollection ForClassName(Node root, string classNames)
    {
        var wanted = TokenList.ParseSet(classNames);
        if (wanted.Count == 0)
        {
            return new(root, false, static _ => false);
        }

        // The selector matcher reads an element's classes where they are, so a walk of the whole document makes no strings; it also compares
        // them ASCII case-insensitively in a quirks-mode document, as DOM §4.5 getElementsByClassName asks. Very long lists, and a NUL, which
        // a selector cannot hold, are compared here.
        if (classNames.Length <= MaxSelectorClassNames && !classNames.Contains('\0', StringComparison.Ordinal))
        {
            var selector = new StringBuilder();
            foreach (var w in wanted)
            {
                selector.Append('.').Append(CssSerializer.SerializeIdentifier(w));
            }
            SelectorList compiled = SelectorList.Parse(selector.ToString());
            return new(root, false, n => n.Matches(compiled), "class");
        }
        return new(root, false, n =>
        {
            var have = TokenList.ParseSet(n.GetAttribute("class") ?? string.Empty);
            foreach (var w in wanted)
            {
                if (!have.Contains(w))
                {
                    return false;
                }
            }
            return true;
        }, "class");
    }

    /// <summary>A live collection of the descendant elements of <paramref name="root"/> that satisfy <paramref name="filter"/>.</summary>
    /// <param name="root">The node whose descendants are searched.</param>
    /// <param name="filter">Whether an element is a member; it may read the element's name, namespace and the attributes named in <paramref name="reads"/>.</param>
    /// <param name="reads">The attributes the filter reads, of those <see cref="ChangeLog"/> records.</param>
    internal static LiveHtmlCollection ForFilter(Node root, Func<MutableNode, bool> filter, params string[] reads) => new(root, false, filter, reads);

    internal static LiveHtmlCollection ForName(Node root, string name) =>
        new(root, false, n => n.Namespace == ElementNamespace.Html && n.GetAttribute("name") == name, "name");

    internal List<MutableNode> Items
    {
        get
        {
            var ctx = _root.Ctx;
            bool current = _listedOnly && ctx.FormAssociatedDefined ? _freshness.IsSameTree(ctx) : _freshness.IsCurrent(ctx, this);
            if (!current)
            {
                _freshness.Begin(ctx);
                _items.Clear();
                _keys.Clear();
                var scope = _root.MNode;
                int visited = 0;
                if (_compute is not null)
                {
                    _items.AddRange(_compute());
                    visited = _items.Count;
                }
                else if (_childrenOnly)
                {
                    for (var c = scope.FirstChild; !c.IsNull; c = c.NextSibling)
                    {
                        Consider(c);
                        visited++;
                    }
                }
                else
                {
                    for (var n = DomHost.NextInTree(scope, scope); !n.IsNull; n = DomHost.NextInTree(n, scope))
                    {
                        Consider(n);
                        visited++;
                    }
                }
                _freshness.Made(visited);
                Walks++;
            }
            return _items;
        }
    }

    private void Consider(MutableNode n)
    {
        if (n.Kind == NodeKind.Element && _filter(n))
        {
            _items.Add(n);
        }
    }

    bool ILiveMembers.Affects(in Change change) => change.IsElement && change.Kind switch
    {
        ChangeKind.Removed => _keys.Contains(_items, change.Node),
        ChangeKind.Inserted => IsMember(change.Node),
        ChangeKind.Moved => _keys.Contains(_items, change.Node) || IsMember(change.Node),
        _ => Array.IndexOf(_reads, change.Attribute) >= 0 && _keys.Contains(_items, change.Node) != IsMember(change.Node),
    };

    private bool IsMember(MutableNode node)
    {
        if (node.IsStale)
        {
            return false;
        }

        var scope = _root.MNode;
        var parent = node.Parent;
        if (!_childrenOnly)
        {
            while (!parent.IsNull && parent != scope)
            {
                parent = parent.Parent;
            }
        }

        return parent == scope && _filter(node);
    }

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)Items.Count;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public override Element? Item(uint index) => index < (uint)Items.Count ? (Element)_root.Ctx.Wrap(Items[(int)index])! : null;

    /// <summary>
    /// Implements <c>namedItem(name)</c> (DOM §4.2.10.2): the first element whose <c>id</c> is the name, or whose <c>name</c>
    /// attribute is the name when it is an HTML element; null for the empty string and when none match.
    /// </summary>
    public override Element? NamedItem(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
        {
            return null;
        }
        var ctx = _root.Ctx;
        var members = Items;
        var names = (Walks, ctx.Document.GetAttributeVersion("id"), ctx.Document.GetAttributeVersion("name"));
        if (_gathered != names)
        {
            if (_lookedUp != names)
            {
                // One lookup after a change is the common case: search, and keep nothing.
                _lookedUp = names;
                foreach (var n in members)
                {
                    if (n.GetAttribute("id") == name || (n.Namespace == ElementNamespace.Html && n.GetAttribute("name") == name))
                    {
                        return (Element)ctx.Wrap(n)!;
                    }
                }
                return null;
            }

            _byName.Clear();
            foreach (var n in members)
            {
                if (n.GetAttribute("id") is { Length: > 0 } id)
                {
                    _byName.TryAdd(id, n);
                }
                if (n.Namespace == ElementNamespace.Html && n.GetAttribute("name") is { Length: > 0 } named)
                {
                    _byName.TryAdd(named, n);
                }
            }
            _gathered = names;
            NameGathers++;
        }
        return _byName.TryGetValue(name, out var found) ? (Element)ctx.Wrap(found)! : null;
    }
}

/// <summary>
/// A <c>DOMTokenList</c> over one attribute of an element (DOM §7.1), such as <c>classList</c>. Every mutator follows the spec's
/// "update steps", so even an add that changes nothing sets the attribute and queues its mutation record.
/// </summary>
internal sealed class TokenList : DOMTokenList
{
    internal override Html.CustomElementsHost? ReactionHost => _element.ReactionHost;

    private readonly Element _element;
    private readonly string _attribute;

    internal TokenList(Element element, string attribute)
    {
        _element = element;
        _attribute = attribute;
    }

    /// <summary>The ordered set of tokens of a string (DOM §2.5 ordered set parser): split on ASCII white space, first occurrence kept.</summary>
    internal static List<string> ParseSet(string value)
    {
        var set = new List<string>();
        int i = 0;
        while (i < value.Length)
        {
            while (i < value.Length && IsSpace(value[i]))
            {
                i++;
            }
            int start = i;
            while (i < value.Length && !IsSpace(value[i]))
            {
                i++;
            }
            if (i > start)
            {
                var token = value.Substring(start, i - start);
                if (!set.Contains(token))
                {
                    set.Add(token);
                }
            }
        }
        return set;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    // The set as last parsed, and the attribute value it came from. Scripts ask contains() far more often than the attribute changes.
    private string _parsedFrom = string.Empty;
    private List<string> _parsed = [];

    private List<string> Parsed
    {
        get
        {
            string value = _element.MNode.GetAttribute(_attribute) ?? string.Empty;
            if (!string.Equals(value, _parsedFrom, StringComparison.Ordinal))
            {
                _parsed = ParseSet(value);
                _parsedFrom = value;
            }
            return _parsed;
        }
    }

    // A copy, for the mutators.
    private List<string> Tokens => [.. Parsed];

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)Parsed.Count;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public override string? Item(uint index)
    {
        var t = Parsed;
        return index < (uint)t.Count ? t[(int)index] : null;
    }

    /// <summary>Implements <c>contains(token)</c>.</summary>
    public override bool Contains(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Parsed.Contains(token);
    }

    /// <summary>Implements <c>add(...tokens)</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> for an empty token, <c>InvalidCharacterError</c> for one with white space; nothing changes.</exception>
    protected override void AddCore(params IReadOnlyList<string> tokens)
    {
        foreach (var t in tokens)
        {
            Validate(t);
        }
        var set = Tokens;
        foreach (var t in tokens)
        {
            if (!set.Contains(t))
            {
                set.Add(t);
            }
        }
        Update(set);
    }

    /// <summary>Implements <c>remove(...tokens)</c>.</summary>
    protected override void RemoveCore(params IReadOnlyList<string> tokens)
    {
        foreach (var t in tokens)
        {
            Validate(t);
        }
        var set = Tokens;
        foreach (var t in tokens)
        {
            set.Remove(t);
        }
        Update(set);
    }

    /// <summary>Implements <c>toggle(token, force)</c>.</summary>
    protected override bool ToggleCore(string token, bool? force)
    {
        Validate(token);
        var set = Tokens;
        if (set.Contains(token))
        {
            if (force != true)
            {
                set.Remove(token);
                Update(set);
                return false;
            }
            return true;
        }
        if (force != false)
        {
            set.Add(token);
            Update(set);
            return true;
        }
        return false;
    }

    /// <summary>Implements <c>replace(token, newToken)</c>.</summary>
    protected override bool ReplaceCore(string token, string newToken)
    {
        // DOM §7.1: both arguments are checked for empty first, then both for white space.
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(newToken);
        if (token.Length == 0 || newToken.Length == 0)
        {
            throw new DomException("The token must not be empty.", "SyntaxError");
        }
        Validate(token);
        Validate(newToken);
        var set = Tokens;
        int index = set.IndexOf(token);
        if (index < 0)
        {
            return false;
        }
        int existing = set.IndexOf(newToken);
        set[index] = newToken;
        if (existing >= 0 && existing != index)
        {
            // The ordered set "replace": the new token takes the first of the two positions and the other is dropped.
            set.RemoveAt(existing < index ? index : existing);
        }
        Update(set);
        return true;
    }

    /// <summary>Implements <c>supports(token)</c>: <c>rel</c> of <c>link</c>, <c>a</c>, <c>area</c> and <c>form</c> (HTML §4.6.7) and <c>sandbox</c> of <c>iframe</c> (HTML §4.8.5) have supported tokens; other lists have none.</summary>
    /// <exception cref="ArgumentException">Always: the platform's TypeError.</exception>
    public override bool Supports(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        string? element = _element.MNode.Namespace == OneHtml.ElementNamespace.Html && _attribute == "rel" ? _element.MNode.LocalName : null;
        if (_attribute == "sandbox" && _element.MNode.LocalName == "iframe" && _element.MNode.Namespace == OneHtml.ElementNamespace.Html)
        {
            return token.ToLowerInvariant() is "allow-downloads" or "allow-forms" or "allow-modals" or "allow-pointer-lock" or "allow-popups"
                or "allow-popups-to-escape-sandbox" or "allow-same-origin" or "allow-scripts" or "allow-storage-access-by-user-activation" or "allow-top-navigation" or "allow-top-navigation-by-user-activation";
        }

        return element switch
        {
            "link" when _attribute == "rel" => token.ToLowerInvariant() is "alternate" or "modulepreload" or "prefetch" or "preload" or "stylesheet",
            "a" or "area" or "form" when _attribute == "rel" => token.ToLowerInvariant() is "noopener" or "noreferrer" or "opener",
            _ => throw new ArgumentException("The attribute '" + _attribute + "' has no supported tokens."),
        };
    }

    /// <summary>Implements <c>value</c>: the attribute's value, or the empty string.</summary>
    protected override string ValueCore
    {
        get => _element.MNode.GetAttribute(_attribute) ?? string.Empty;
        set => _element.SetAttribute(_attribute, value);
    }

    /// <inheritdoc/>
    public override IEnumerator<string> GetEnumerator() => Tokens.GetEnumerator();

    private static void Validate(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Length == 0)
        {
            throw new DomException("The token must not be empty.", "SyntaxError");
        }
        foreach (char c in token)
        {
            if (IsSpace(c))
            {
                throw new DomException("The token '" + token + "' contains white space.", "InvalidCharacterError");
            }
        }
    }

    private void Update(List<string> set)
    {
        if (!_element.MNode.HasAttribute(_attribute) && set.Count == 0)
        {
            return;
        }
        _element.SetAttribute(_attribute, string.Join(' ', set));
    }
}

/// <summary><c>HTMLElement.dataset</c> (HTML §3.2.6.6): the <c>data-*</c> attributes as camel-cased properties.</summary>
internal sealed class DomStringMapImpl : DOMStringMap
{
    internal override Html.CustomElementsHost? ReactionHost => _element.ReactionHost;

    private readonly Element _element;

    internal DomStringMapImpl(Element element) => _element = element;

    /// <summary>The value of the property; setting adds the attribute.</summary>
    /// <exception cref="KeyNotFoundException">The name is not a supported property name (the named getter has no such property).</exception>
    /// <exception cref="DomException"><c>SyntaxError</c> when the name has a hyphen followed by an ASCII lower-case letter.</exception>
    public override string this[string name]
    {
        get => TryGet(name) ?? throw new KeyNotFoundException(name);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _element.SetAttribute(AttributeNameOf(name, validate: true), value);
        }
    }

    /// <summary>The value of the property, or null when the element has no such <c>data-</c> attribute.</summary>
    public string? TryGet(string name)
    {
        // HTML 3.2.6.6: a name with a hyphen before a lower-case letter is not a supported property name.
        for (int i = 0; i + 1 < name.Length; i++)
        {
            if (name[i] == '-' && name[i + 1] is >= 'a' and <= 'z')
            {
                return null;
            }
        }

        return _element.MNode.GetAttribute(AttributeNameOf(name, validate: false));
    }

    /// <summary>Implements the named deleter: removes the attribute.</summary>
    protected override void DeleteNamedCore(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        _element.RemoveAttribute(AttributeNameOf(name, validate: false));
    }

    /// <summary>The supported property names (what script enumerates).</summary>
    public override IReadOnlyList<string> SupportedPropertyNames => Names;

    /// <summary>The supported property names: each <c>data-</c> attribute without an upper-case letter, camel-cased, in order.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            var names = new List<string>();
            foreach (var a in _element.MNode.Attributes)
            {
                if (a.Namespace == AttributeNamespace.None && a.LocalName.StartsWith("data-", StringComparison.Ordinal) && !HasUpper(a.LocalName))
                {
                    names.Add(CamelCase(a.LocalName.Substring(5)));
                }
            }
            return names;
        }
    }

    private static bool HasUpper(string s)
    {
        foreach (char c in s)
        {
            if (c is >= 'A' and <= 'Z')
            {
                return true;
            }
        }
        return false;
    }

    private static string CamelCase(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '-' && i + 1 < s.Length && s[i + 1] is >= 'a' and <= 'z')
            {
                sb.Append((char)(s[i + 1] - 32));
                i++;
            }
            else
            {
                sb.Append(s[i]);
            }
        }
        return sb.ToString();
    }

    private static string AttributeNameOf(string name, bool validate)
    {
        ArgumentNullException.ThrowIfNull(name);
        var sb = new StringBuilder("data-", name.Length + 5);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '-' && i + 1 < name.Length && name[i + 1] is >= 'a' and <= 'z')
            {
                if (validate)
                {
                    throw new DomException("The property name '" + name + "' has a hyphen before a lower-case letter.", "SyntaxError");
                }
                sb.Append('-');
            }
            else if (c is >= 'A' and <= 'Z')
            {
                sb.Append('-').Append((char)(c + 32));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
