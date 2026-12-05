using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// A live <c>NodeList</c> (the kind <c>childNodes</c> returns, DOM §4.2.10.1). The list is recomputed only when the document's tree
/// version changed since the last read, so repeated reads of an unchanged tree cost nothing and a changed tree is seen at once.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class LiveNodeList : IReadOnlyList<NodeObject>
{
    private readonly NodeObject _owner;
    private readonly List<MutableNode> _items = [];
    private long _version = -1;

    internal LiveNodeList(NodeObject owner) => _owner = owner;

    private List<MutableNode> Items
    {
        get
        {
            var doc = _owner.Host.Document;
            if (_version != doc.TreeVersion)
            {
                _items.Clear();
                for (var c = _owner.Node.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    _items.Add(c);
                }
                _version = doc.TreeVersion;
            }
            return _items;
        }
    }

    /// <summary><c>NodeList.length</c>.</summary>
    public int Count => Items.Count;

    /// <summary><c>NodeList.item(index)</c> and the indexed getter: null past the end.</summary>
    public NodeObject? Item(int index) => (uint)index < (uint)Items.Count ? _owner.Host.Wrap(Items[index]) : null;

    /// <summary>The indexed getter; throws past the end (the script binding calls <see cref="Item"/>).</summary>
    [System.Runtime.CompilerServices.IndexerName("Indexer")]
    public NodeObject this[int index] => Item(index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    /// <inheritdoc/>
    public IEnumerator<NodeObject> GetEnumerator()
    {
        // A snapshot of the items at the time of the call, as the iterator protocol over a live list would see it item by item.
        for (int i = 0; i < Count; i++)
        {
            yield return Item(i)!;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>A static <c>NodeList</c> (the result of <c>querySelectorAll</c>): fixed at the time it was made.</summary>
internal sealed class StaticNodeList : IReadOnlyList<NodeObject>
{
    private readonly List<NodeObject> _items;

    internal StaticNodeList(List<NodeObject> items) => _items = items;

    /// <summary><c>NodeList.length</c>.</summary>
    public int Count => _items.Count;

    /// <summary><c>NodeList.item(index)</c>: null past the end.</summary>
    public NodeObject? Item(int index) => (uint)index < (uint)_items.Count ? _items[index] : null;

    /// <inheritdoc/>
    [System.Runtime.CompilerServices.IndexerName("Indexer")]
    public NodeObject this[int index] => _items[index];

    /// <inheritdoc/>
    public IEnumerator<NodeObject> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A live <c>HTMLCollection</c> (DOM §4.2.10.2): the element children of a node, or the descendant elements that match a name, class
/// list or <c>name</c> attribute. Cached against the document's tree version like <see cref="LiveNodeList"/>.
/// </summary>
internal sealed class LiveHtmlCollection : IReadOnlyList<NodeObject>
{
    private readonly NodeObject _root;
    private readonly bool _childrenOnly;
    private readonly Func<MutableNode, bool> _filter;
    private readonly List<MutableNode> _items = [];
    private long _version = -1;

    private LiveHtmlCollection(NodeObject root, bool childrenOnly, Func<MutableNode, bool> filter)
    {
        _root = root;
        _childrenOnly = childrenOnly;
        _filter = filter;
    }

    internal static LiveHtmlCollection ForChildren(NodeObject parent) => new(parent, true, static _ => true);

    internal static LiveHtmlCollection ForTagName(NodeObject root, string qualifiedName)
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

    internal static LiveHtmlCollection ForClassName(NodeObject root, string classNames)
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

    internal static LiveHtmlCollection ForName(NodeObject root, string name) =>
        new(root, false, n => n.Namespace == ElementNamespace.Html && n.GetAttribute("name") == name);

    private List<MutableNode> Items
    {
        get
        {
            var doc = _root.Host.Document;
            if (_version != doc.TreeVersion)
            {
                _items.Clear();
                var scope = _root.Node;
                if (_childrenOnly)
                {
                    for (var c = scope.FirstChild; !c.IsNull; c = c.NextSibling)
                    {
                        if (c.Kind == NodeKind.Element && _filter(c))
                        {
                            _items.Add(c);
                        }
                    }
                }
                else
                {
                    for (var n = DomHost.NextInTree(scope, scope); !n.IsNull; n = DomHost.NextInTree(n, scope))
                    {
                        if (n.Kind == NodeKind.Element && _filter(n))
                        {
                            _items.Add(n);
                        }
                    }
                }
                _version = doc.TreeVersion;
            }
            return _items;
        }
    }

    /// <summary><c>HTMLCollection.length</c>.</summary>
    public int Count => Items.Count;

    /// <summary><c>HTMLCollection.item(index)</c>: null past the end.</summary>
    public NodeObject? Item(int index) => (uint)index < (uint)Items.Count ? _root.Host.Wrap(Items[index]) : null;

    /// <inheritdoc/>
    [System.Runtime.CompilerServices.IndexerName("Indexer")]
    public NodeObject this[int index] => Item(index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>
    /// <c>HTMLCollection.namedItem(name)</c> (DOM §4.2.10.2): the first element whose <c>id</c> is the name, or whose <c>name</c>
    /// attribute is the name when it is an HTML element; null for the empty string and when none match.
    /// </summary>
    public NodeObject? NamedItem(string name)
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
                return _root.Host.Wrap(n);
            }
        }
        return null;
    }

    /// <inheritdoc/>
    public IEnumerator<NodeObject> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            yield return Item(i)!;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A <c>DOMTokenList</c> over one attribute of an element (DOM §7.1), such as <c>classList</c>. Every mutator follows the spec's
/// "update steps", so even an add that changes nothing sets the attribute and queues its mutation record.
/// </summary>
internal sealed class TokenList
{
    private readonly NodeObject _element;
    private readonly string _attribute;

    internal TokenList(NodeObject element, string attribute)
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

    private List<string> Tokens => ParseSet(_element.Node.GetAttribute(_attribute) ?? string.Empty);

    /// <summary><c>DOMTokenList.length</c>.</summary>
    public int Length => Tokens.Count;

    /// <summary><c>DOMTokenList.item(index)</c>: null past the end.</summary>
    public string? Item(int index)
    {
        var t = Tokens;
        return (uint)index < (uint)t.Count ? t[index] : null;
    }

    /// <summary><c>DOMTokenList.contains(token)</c>.</summary>
    public bool Contains(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Tokens.Contains(token);
    }

    /// <summary><c>DOMTokenList.add(...tokens)</c>.</summary>
    /// <exception cref="WebDomException"><c>SyntaxError</c> for an empty token, <c>InvalidCharacterError</c> for one with white space; nothing changes.</exception>
    public void Add(params ReadOnlySpan<string> tokens)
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

    /// <summary><c>DOMTokenList.remove(...tokens)</c>.</summary>
    public void Remove(params ReadOnlySpan<string> tokens)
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

    /// <summary><c>DOMTokenList.toggle(token, force)</c>.</summary>
    public bool Toggle(string token, bool? force = null)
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

    /// <summary><c>DOMTokenList.replace(token, newToken)</c>.</summary>
    public bool Replace(string token, string newToken)
    {
        // DOM §7.1: both arguments are checked for empty first, then both for white space.
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(newToken);
        if (token.Length == 0 || newToken.Length == 0)
        {
            throw new WebDomException("The token must not be empty.", "SyntaxError");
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
            if (existing < index)
            {
                set.RemoveAt(index);
            }
            else
            {
                set.RemoveAt(existing);
            }
        }
        Update(set);
        return true;
    }

    /// <summary><c>DOMTokenList.supports(token)</c>. The attributes this list serves define no supported tokens, so it throws as the DOM says.</summary>
    /// <exception cref="ArgumentException">Always: the platform's TypeError.</exception>
    public bool Supports(string token) =>
        throw new ArgumentException("The attribute '" + _attribute + "' has no supported tokens.");

    /// <summary><c>DOMTokenList.value</c>: the attribute's value, or the empty string.</summary>
    public string Value
    {
        get => _element.Node.GetAttribute(_attribute) ?? string.Empty;
        set => _element.SetAttribute(_attribute, value);
    }

    /// <inheritdoc/>
    public override string ToString() => Value;

    private static void Validate(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Length == 0)
        {
            throw new WebDomException("The token must not be empty.", "SyntaxError");
        }
        foreach (char c in token)
        {
            if (IsSpace(c))
            {
                throw new WebDomException("The token '" + token + "' contains white space.", "InvalidCharacterError");
            }
        }
    }

    private void Update(List<string> set)
    {
        if (!_element.Node.HasAttribute(_attribute) && set.Count == 0)
        {
            return;
        }
        _element.SetAttribute(_attribute, string.Join(' ', set));
    }
}

/// <summary><c>HTMLElement.dataset</c> (HTML §3.2.6.6): the <c>data-*</c> attributes as camel-cased properties.</summary>
internal sealed class DomStringMap
{
    private readonly NodeObject _element;

    internal DomStringMap(NodeObject element) => _element = element;

    /// <summary>The value of the property, or null when the element has no such <c>data-</c> attribute.</summary>
    public string? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _element.Node.GetAttribute(AttributeNameOf(name, validate: false));
    }

    /// <summary>Sets the property.</summary>
    /// <exception cref="WebDomException"><c>SyntaxError</c> when the name has a hyphen followed by an ASCII lower-case letter; <c>InvalidCharacterError</c> for an invalid attribute name.</exception>
    public void Set(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        _element.SetAttribute(AttributeNameOf(name, validate: true), value);
    }

    /// <summary>Deletes the property; true when it existed.</summary>
    public bool Delete(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var attr = AttributeNameOf(name, validate: false);
        if (!_element.Node.HasAttribute(attr))
        {
            return false;
        }
        _element.RemoveAttribute(attr);
        return true;
    }

    /// <summary>The supported property names: each <c>data-</c> attribute without an upper-case letter, camel-cased, in order.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            var names = new List<string>();
            foreach (var a in _element.Node.Attributes)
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
        var sb = new StringBuilder("data-", name.Length + 5);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '-' && i + 1 < name.Length && name[i + 1] is >= 'a' and <= 'z')
            {
                if (validate)
                {
                    throw new WebDomException("The property name '" + name + "' has a hyphen before a lower-case letter.", "SyntaxError");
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
/// the element caches: one per attribute for as long as the element lives, reading and writing through to the element.
/// </summary>
internal sealed class AttrObject : PlatformObject
{
    private readonly AttributeNamespace _ns;
    private string? _detachedValue;

    internal AttrObject(NodeObject owner, AttributeNamespace ns, string localName)
    {
        OwnerElementObject = owner;
        _ns = ns;
        LocalName = localName;
    }

    internal NodeObject OwnerElementObject { get; private set; }

    /// <summary><c>Attr.localName</c>.</summary>
    public string LocalName { get; }

    /// <summary><c>Attr.name</c>: the qualified name.</summary>
    public string Name => NodeObject.QualifiedName(new MutableAttr(_ns, LocalName, string.Empty));

    /// <summary><c>Attr.namespaceURI</c>.</summary>
    public string? NamespaceUri => _ns switch
    {
        AttributeNamespace.XLink => "http://www.w3.org/1999/xlink",
        AttributeNamespace.Xml => "http://www.w3.org/XML/1998/namespace",
        AttributeNamespace.Xmlns => "http://www.w3.org/2000/xmlns/",
        _ => null,
    };

    /// <summary><c>Attr.prefix</c>.</summary>
    public string? Prefix => _ns switch
    {
        AttributeNamespace.XLink => "xlink",
        AttributeNamespace.Xml => "xml",
        AttributeNamespace.Xmlns => LocalName == "xmlns" ? null : "xmlns",
        _ => null,
    };

    /// <summary><c>Attr.ownerElement</c>: null once the attribute was removed.</summary>
    public NodeObject? OwnerElement => Present ? OwnerElementObject : null;

    /// <summary><c>Attr.specified</c>: always true.</summary>
    public static bool Specified => true;

    private bool Present
    {
        get
        {
            foreach (var a in OwnerElementObject.Node.Attributes)
            {
                if (a.Namespace == _ns && a.LocalName == LocalName)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary><c>Attr.value</c>. Setting a removed attribute's value keeps it on the attr only.</summary>
    public string Value
    {
        get
        {
            foreach (var a in OwnerElementObject.Node.Attributes)
            {
                if (a.Namespace == _ns && a.LocalName == LocalName)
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
                NodeObject.Run(() => OwnerElementObject.Node.SetAttribute(_ns, LocalName, value));
            }
            else
            {
                _detachedValue = value;
            }
        }
    }

    internal void Detach(string lastValue) => _detachedValue = lastValue;
}

/// <summary><c>Element.attributes</c> (DOM §4.9.1): a live <c>AttributeMapObject</c> over the element's attributes.</summary>
internal sealed class AttributeMapObject : IReadOnlyList<AttrObject>
{
    private readonly NodeObject _element;

    internal AttributeMapObject(NodeObject element) => _element = element;

    /// <summary><c>AttributeMapObject.length</c>.</summary>
    public int Count => _element.Node.Attributes.Count;

    /// <summary><c>AttributeMapObject.item(index)</c>: null past the end.</summary>
    public AttrObject? Item(int index)
    {
        var attrs = _element.Node.Attributes;
        if ((uint)index >= (uint)attrs.Count)
        {
            return null;
        }
        var a = attrs[index];
        return _element.AttrFor(a.Namespace, a.LocalName);
    }

    /// <inheritdoc/>
    [System.Runtime.CompilerServices.IndexerName("Indexer")]
    public AttrObject this[int index] => Item(index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary><c>AttributeMapObject.getNamedItem(qualifiedName)</c>.</summary>
    public AttrObject? GetNamedItem(string qualifiedName) => _element.GetAttributeNode(qualifiedName);

    /// <summary><c>AttributeMapObject.removeNamedItem(qualifiedName)</c>.</summary>
    /// <exception cref="WebDomException"><c>NotFoundError</c> when there is no such attribute.</exception>
    public AttrObject RemoveNamedItem(string qualifiedName)
    {
        var attr = _element.GetAttributeNode(qualifiedName) ?? throw new WebDomException("No attribute '" + qualifiedName + "'.", "NotFoundError");
        attr.Detach(attr.Value);
        _element.RemoveAttribute(qualifiedName);
        return attr;
    }

    /// <inheritdoc/>
    public IEnumerator<AttrObject> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            yield return Item(i)!;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
