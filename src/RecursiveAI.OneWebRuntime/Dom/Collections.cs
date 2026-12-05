using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// A live <c>NodeList</c> (the kind <c>childNodes</c> returns, DOM §4.2.10.1). The list is recomputed only when the document's tree
/// version changed since the last read, so repeated reads of an unchanged tree cost nothing and a changed tree is seen at once.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class LiveNodeList : NodeList
{
    private readonly Node _owner;
    private readonly List<MutableNode> _items = [];
    private long _version = -1;

    internal LiveNodeList(Node owner) => _owner = owner;

    private List<MutableNode> Items
    {
        get
        {
            var doc = _owner.Ctx.Document;
            if (_version != doc.TreeVersion)
            {
                _items.Clear();
                for (var c = _owner.MNode.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    _items.Add(c);
                }
                _version = doc.TreeVersion;
            }
            return _items;
        }
    }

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
/// list or <c>name</c> attribute. Cached against the document's tree version like <see cref="LiveNodeList"/>.
/// </summary>
internal sealed class LiveHtmlCollection : HTMLCollection
{
    private readonly Node _root;
    private readonly bool _childrenOnly;
    private readonly Func<MutableNode, bool> _filter;
    private Func<List<MutableNode>>? _compute;
    private readonly List<MutableNode> _items = [];
    private long _version = -1;

    private LiveHtmlCollection(Node root, bool childrenOnly, Func<MutableNode, bool> filter)
    {
        _root = root;
        _childrenOnly = childrenOnly;
        _filter = filter;
    }

    internal static LiveHtmlCollection ForChildren(Node parent) => new(parent, true, static _ => true);

    /// <summary>The element children of <paramref name="parent"/> that pass <paramref name="filter"/>.</summary>
    internal static LiveHtmlCollection ForChildFilter(Node parent, Func<MutableNode, bool> filter) => new(parent, true, filter);

    /// <summary>A collection whose members and order come from <paramref name="compute"/>, re-run when the tree changes (the table <c>rows</c> order is not tree order).</summary>
    internal static LiveHtmlCollection ForComputed(Node root, Func<List<MutableNode>> compute) => new(root, false, static _ => true) { _compute = compute };

    internal static LiveHtmlCollection ForTagName(Node root, string qualifiedName)
    {
        // DOM §4.9 getElementsByTagName: "*" matches all; in an HTML document an HTML element matches the lower-cased name and
        // any other element the name as given.
        if (qualifiedName == "*")
        {
            return new(root, false, static _ => true);
        }
        string lower = qualifiedName.ToLowerInvariantAscii();
        return new(root, false, n => n.Namespace == ElementNamespace.Html ? n.LocalName == lower : n.LocalName == qualifiedName);
    }

    internal static LiveHtmlCollection ForClassName(Node root, string classNames)
    {
        var wanted = TokenList.ParseSet(classNames);
        if (wanted.Count == 0)
        {
            return new(root, false, static _ => false);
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
        });
    }

    /// <summary>A live collection of the descendant elements of <paramref name="root"/> that satisfy <paramref name="filter"/>.</summary>
    internal static LiveHtmlCollection ForFilter(Node root, Func<MutableNode, bool> filter) => new(root, false, filter);

    internal static LiveHtmlCollection ForName(Node root, string name) =>
        new(root, false, n => n.Namespace == ElementNamespace.Html && n.GetAttribute("name") == name);

    private List<MutableNode> Items
    {
        get
        {
            var ctx = _root.Ctx;
            if (_version != ctx.Document.TreeVersion)
            {
                _items.Clear();
                var scope = _root.MNode;
                if (_compute is not null)
                {
                    _items.AddRange(_compute());
                }
                else if (_childrenOnly)
                {
                    for (var c = scope.FirstChild; !c.IsNull; c = c.NextSibling)
                    {
                        Consider(ctx, c);
                    }
                }
                else
                {
                    for (var n = DomHost.NextInTree(scope, scope); !n.IsNull; n = DomHost.NextInTree(n, scope))
                    {
                        Consider(ctx, n);
                    }
                }
                _version = ctx.Document.TreeVersion;
            }
            return _items;
        }
    }

    private void Consider(DomHost ctx, MutableNode n)
    {
        if (n.Kind == NodeKind.Element && _filter(n))
        {
            _items.Add(n);
        }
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
        foreach (var n in Items)
        {
            if (n.GetAttribute("id") == name || (n.Namespace == ElementNamespace.Html && n.GetAttribute("name") == name))
            {
                return (Element)_root.Ctx.Wrap(n)!;
            }
        }
        return null;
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

    private List<string> Tokens => ParseSet(_element.MNode.GetAttribute(_attribute) ?? string.Empty);

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)Tokens.Count;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public override string? Item(uint index)
    {
        var t = Tokens;
        return index < (uint)t.Count ? t[(int)index] : null;
    }

    /// <summary>Implements <c>contains(token)</c>.</summary>
    public override bool Contains(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Tokens.Contains(token);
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

    /// <summary>Implements <c>supports(token)</c>. The attributes this list serves define no supported tokens, so it throws as the DOM says.</summary>
    /// <exception cref="ArgumentException">Always: the platform's TypeError.</exception>
    public override bool Supports(string token) =>
        throw new ArgumentException("The attribute '" + _attribute + "' has no supported tokens.");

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

    /// <summary>The value of the property (empty string when absent through the indexer's getter semantics of the binding), setting adds the attribute.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> when the name has a hyphen followed by an ASCII lower-case letter.</exception>
    public override string this[string name]
    {
        get => _element.MNode.GetAttribute(AttributeNameOf(name, validate: false)) ?? string.Empty;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _element.SetAttribute(AttributeNameOf(name, validate: true), value);
        }
    }

    /// <summary>The value of the property, or null when the element has no such <c>data-</c> attribute.</summary>
    public string? TryGet(string name) => _element.MNode.GetAttribute(AttributeNameOf(name, validate: false));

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

/// <summary>
/// An <c>Attr</c> (DOM §4.9.2) of an element. The mutable layer stores attributes as name/value pairs, so the attr object is a view
/// the element caches: one per attribute for as long as the element lives, reading and writing through to the element. It is a
/// <c>Node</c> by interface only: it has no place in a tree.
/// </summary>
internal sealed class AttrImpl : Attr
{
    private readonly AttributeNamespace _ns;
    private readonly Element _owner;
    private string? _detachedValue;

    internal AttrImpl(Element owner, AttributeNamespace ns, string localName)
    {
        _owner = owner;
        _ns = ns;
        LocalNameValue = localName;
    }

    private string LocalNameValue { get; }

    internal static string? NamespaceOf(AttributeNamespace ns) => ns switch
    {
        AttributeNamespace.XLink => "http://www.w3.org/1999/xlink",
        AttributeNamespace.Xml => "http://www.w3.org/XML/1998/namespace",
        AttributeNamespace.Xmlns => "http://www.w3.org/2000/xmlns/",
        _ => null,
    };

    /// <summary>Implements <c>nodeType</c>.</summary>
    public override ushort NodeType => AttributeNode;

    /// <summary>Implements <c>nodeName</c>.</summary>
    public override string NodeName => Name;

    /// <summary>Implements <c>nodeValue</c>.</summary>
    protected override string? NodeValueCore
    {
        get => Value;
        set => Value = value ?? string.Empty;
    }

    /// <summary>Implements <c>textContent</c>.</summary>
    protected override string? TextContentCore
    {
        get => Value;
        set => Value = value ?? string.Empty;
    }

    /// <summary>Implements <c>localName</c>.</summary>
    public override string LocalName => LocalNameValue;

    /// <summary>Implements <c>name</c>: the qualified name.</summary>
    public override string Name => Element.QualifiedName(new MutableAttr(_ns, LocalNameValue, string.Empty));

    /// <summary>Implements <c>namespaceURI</c>.</summary>
    public override string? NamespaceURI => NamespaceOf(_ns);

    /// <summary>Implements <c>prefix</c>.</summary>
    public override string? Prefix => _ns switch
    {
        AttributeNamespace.XLink => "xlink",
        AttributeNamespace.Xml => "xml",
        AttributeNamespace.Xmlns => LocalNameValue == "xmlns" ? null : "xmlns",
        _ => null,
    };

    /// <summary>Implements <c>ownerElement</c>: null once the attribute was removed.</summary>
    public override Element? OwnerElement => Present ? _owner : null;

    /// <summary>Implements <c>specified</c>: always true.</summary>
    public override bool Specified => true;

    private bool Present
    {
        get
        {
            foreach (var a in _owner.MNode.Attributes)
            {
                if (a.Namespace == _ns && a.LocalName == LocalNameValue)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Implements <c>value</c>. Setting a removed attribute's value keeps it on the attr only.</summary>
    protected override string ValueCore
    {
        get
        {
            foreach (var a in _owner.MNode.Attributes)
            {
                if (a.Namespace == _ns && a.LocalName == LocalNameValue)
                {
                    return a.Value;
                }
            }
            return _detachedValue ?? string.Empty;
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Present)
            {
                Run(() => _owner.MNode.SetAttribute(_ns, LocalNameValue, value));
            }
            else
            {
                _detachedValue = value;
            }
        }
    }

    internal void Detach(string lastValue) => _detachedValue = lastValue;
}

/// <summary><c>Element.attributes</c> (DOM §4.9.1): a live <c>NamedNodeMap</c> over the element's attributes.</summary>
internal sealed class AttributeMap : NamedNodeMap
{
    internal override Html.CustomElementsHost? ReactionHost => _element.ReactionHost;

    private readonly Element _element;

    internal AttributeMap(Element element) => _element = element;

    /// <summary>The supported property names (DOM §4.2.10.2 for <c>NamedNodeMap</c>): the qualified names of the attributes, without duplicates.</summary>
    public override IReadOnlyList<string> SupportedPropertyNames
    {
        get
        {
            var names = new List<string>();
            foreach (var a in _element.MNode.Attributes)
            {
                string qualified = _element.AttrFor(a.Namespace, a.LocalName).Name;
                if (!names.Contains(qualified))
                {
                    names.Add(qualified);
                }
            }

            return names;
        }
    }

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)_element.MNode.Attributes.Count;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public override Attr? Item(uint index)
    {
        var attrs = _element.MNode.Attributes;
        if (index >= (uint)attrs.Count)
        {
            return null;
        }
        var a = attrs[(int)index];
        return _element.AttrFor(a.Namespace, a.LocalName);
    }

    /// <summary>Implements <c>getNamedItem(qualifiedName)</c>.</summary>
    public override Attr? GetNamedItem(string qualifiedName) => _element.GetAttributeNode(qualifiedName);

    /// <summary>Implements <c>getNamedItemNS(namespace, localName)</c>.</summary>
    public override Attr? GetNamedItemNS(string? @namespace, string localName) => _element.GetAttributeNodeNS(@namespace, localName);

    /// <summary>Implements <c>removeNamedItem(qualifiedName)</c>.</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> when there is no such attribute.</exception>
    protected override Attr RemoveNamedItemCore(string qualifiedName)
    {
        var attr = (AttrImpl?)_element.GetAttributeNode(qualifiedName) ?? throw new DomException("No attribute '" + qualifiedName + "'.", "NotFoundError");
        attr.Detach(attr.Value);
        _element.RemoveAttribute(qualifiedName);
        return attr;
    }

    /// <summary>Implements <c>removeNamedItemNS(namespace, localName)</c>.</summary>
    protected override Attr RemoveNamedItemNSCore(string? @namespace, string localName)
    {
        var attr = (AttrImpl?)_element.GetAttributeNodeNS(@namespace, localName) ?? throw new DomException("No attribute '" + localName + "'.", "NotFoundError");
        return RemoveNamedItem(attr.Name);
    }
}
