using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// An <c>Attr</c> (DOM §4.9.2) over an attribute node of the mutable layer. It is a <c>Node</c> by interface only: it has no place in a
/// tree. One object exists per attribute node while something references it, so <c>el.attributes[0] === el.attributes[0]</c>; it follows
/// its attribute through value changes, stays valid, detached and keeping its value, when the attribute is removed, and moves with its
/// element when the element is adopted into another document.
/// </summary>
internal sealed class AttrImpl : Attr
{
    private MutableAttrNode _attr;

    internal AttrImpl(DomHost host, MutableAttrNode attr)
    {
        Ctx = host;
        _attr = attr;
    }

    internal MutableAttrNode Handle => _attr;

    // An attribute a script keeps still names its element, so it holds that element's object, and with it the element's tree.
    private Node? _heldOwner;

    internal void HoldOwner()
    {
        MutableNode owner = _attr.OwnerElement;
        _heldOwner = owner.IsNull ? null : Ctx.Wrap(owner);
    }

    internal void Rebind(DomHost host, MutableAttrNode attr)
    {
        Ctx = host;
        _attr = attr;
    }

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
    public override string LocalName => _attr.LocalName;

    /// <summary>Implements <c>name</c>: the qualified name.</summary>
    public override string Name => _attr.Name;

    /// <summary>Implements <c>namespaceURI</c>.</summary>
    public override string? NamespaceURI => _attr.NamespaceUri;

    /// <summary>Implements <c>prefix</c>.</summary>
    public override string? Prefix => _attr.Prefix;

    /// <summary>Implements <c>ownerElement</c>: null once the attribute was removed.</summary>
    public override Element? OwnerElement
    {
        get
        {
            var owner = _attr.OwnerElement;
            return owner.IsNull ? null : (Element)Ctx.Wrap(owner)!;
        }
    }

    /// <summary>Implements <c>specified</c>: always true.</summary>
    public override bool Specified => true;

    /// <summary>Implements <c>value</c>; setting it goes through the owner element like <c>setAttribute</c>.</summary>
    protected override string ValueCore
    {
        get => _attr.Value;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Run(() => _attr.Value = value);
        }
    }

    // ---- Node members: an attribute has no children, siblings or parent (DOM §4.9.2) ----

    /// <summary>Implements <c>baseURI</c>.</summary>
    public override string BaseURI => ((Document)Ctx.Wrap(Doc.Root)!).BaseUrl;

    /// <summary>Implements <c>isConnected</c>: false.</summary>
    public override bool IsConnected => false;

    /// <summary>Implements <c>ownerDocument</c>.</summary>
    public override Document? OwnerDocument => (Document)Ctx.Wrap(Doc.Root)!;

    /// <summary>Implements <c>parentNode</c>: null.</summary>
    public override Node? ParentNode => null;

    /// <summary>Implements <c>parentElement</c>: null.</summary>
    public override Element? ParentElement => null;

    /// <summary>Implements <c>firstChild</c>: null.</summary>
    public override Node? FirstChild => null;

    /// <summary>Implements <c>lastChild</c>: null.</summary>
    public override Node? LastChild => null;

    /// <summary>Implements <c>previousSibling</c>: null.</summary>
    public override Node? PreviousSibling => null;

    /// <summary>Implements <c>nextSibling</c>: null.</summary>
    public override Node? NextSibling => null;

    /// <summary>Implements <c>hasChildNodes()</c>: false.</summary>
    public override bool HasChildNodes() => false;

    private NodeList? _noChildren;

    /// <summary>Implements <c>childNodes</c>: always empty.</summary>
    public override NodeList ChildNodes => _noChildren ??= new StaticNodeList([]);

    /// <summary>Implements <c>getRootNode()</c>: the attribute itself.</summary>
    public override Node GetRootNode(GetRootNodeOptions? options) => this;

    /// <summary>Implements <c>normalize()</c>: nothing to do.</summary>
    protected override void NormalizeCore()
    {
    }

    /// <summary>Implements <c>cloneNode()</c>: a detached attribute with the same name, namespace, prefix and value.</summary>
    protected override Node CloneNodeCore(bool subtree) => Run(() => Ctx.WrapAttr(_attr.CloneNode()));

    /// <summary>Implements <c>contains(other)</c>.</summary>
    public override bool Contains(Node? other) => ReferenceEquals(this, other);

    /// <summary>Implements <c>isEqualNode(otherNode)</c> (DOM §4.4): same namespace, local name and value.</summary>
    public override bool IsEqualNode(Node? otherNode) => otherNode is AttrImpl o && _attr.IsEqualNode(o._attr);

    /// <summary>Implements <c>compareDocumentPosition(other)</c>.</summary>
    public override ushort CompareDocumentPosition(Node other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other is AttrImpl o ? (ushort)_attr.CompareDocumentPosition(o._attr) : (ushort)_attr.CompareDocumentPosition(other.MNode);
    }

    /// <summary>Implements <c>lookupPrefix(namespace)</c> (DOM §4.4 "locate a namespace prefix" for an attribute: its owner element).</summary>
    public override string? LookupPrefix(string? @namespace) => _attr.LookupPrefix(@namespace);

    /// <summary>Implements <c>lookupNamespaceURI(prefix)</c>.</summary>
    public override string? LookupNamespaceURI(string? prefix) => _attr.LookupNamespaceUri(prefix);

    /// <summary>Implements <c>isDefaultNamespace(namespace)</c>.</summary>
    public override bool IsDefaultNamespace(string? @namespace) => _attr.IsDefaultNamespace(@namespace);

    private static DomException NoChildren() => new("This node type does not support this method.", "HierarchyRequestError");

    /// <summary>Implements <c>insertBefore</c>: an attribute takes no children.</summary>
    protected override Node InsertBeforeCore(Node node, Node? child) => throw NoChildren();

    /// <summary>Implements <c>appendChild</c>: an attribute takes no children.</summary>
    protected override Node AppendChildCore(Node node) => throw NoChildren();

    /// <summary>Implements <c>replaceChild</c>: an attribute takes no children.</summary>
    protected override Node ReplaceChildCore(Node node, Node child) => throw NoChildren();

    /// <summary>Implements <c>removeChild</c>: an attribute has no children.</summary>
    protected override Node RemoveChildCore(Node child) => throw new DomException("The node to be removed is not a child of this node.", "NotFoundError");
}

/// <summary><c>Element.attributes</c> (DOM §4.9.1): a live <c>NamedNodeMap</c> over the element's attributes.</summary>
internal sealed class AttributeMap : NamedNodeMap
{
    internal override Html.CustomElementsHost? ReactionHost => _element.ReactionHost;

    private readonly Element _element;

    internal AttributeMap(Element element) => _element = element;

    /// <summary>The supported property names (DOM §4.9.1): the qualified names of the attributes, in order, without duplicates and, for an HTML element in an HTML document, without those that have upper-case letters.</summary>
    public override IReadOnlyList<string> SupportedPropertyNames
    {
        get
        {
            var names = new List<string>();
            bool lowerOnly = _element.MNode.Namespace == ElementNamespace.Html && !_element.Doc.IsXmlDocument;
            for (int i = 0; i < _element.MNode.AttributeCount; i++)
            {
                string qualified = _element.MNode.AttributeNodeAt(i).Name;
                if ((!lowerOnly || !HasUpper(qualified)) && !names.Contains(qualified))
                {
                    names.Add(qualified);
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

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)_element.MNode.AttributeCount;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public override Attr? Item(uint index) => index >= (uint)_element.MNode.AttributeCount ? null : _element.AttrFor(_element.MNode.AttributeNodeAt((int)index));

    /// <summary>Implements <c>getNamedItem(qualifiedName)</c>.</summary>
    public override Attr? GetNamedItem(string qualifiedName) => _element.GetAttributeNode(qualifiedName);

    /// <summary>Implements <c>getNamedItemNS(namespace, localName)</c>.</summary>
    public override Attr? GetNamedItemNS(string? @namespace, string localName) => _element.GetAttributeNodeNS(@namespace, localName);

    /// <summary>Implements <c>setNamedItem(attr)</c>.</summary>
    protected override Attr? SetNamedItemCore(Attr attr) => _element.SetAttributeNode(attr);

    /// <summary>Implements <c>setNamedItemNS(attr)</c>.</summary>
    protected override Attr? SetNamedItemNSCore(Attr attr) => _element.SetAttributeNodeNS(attr);

    /// <summary>Implements <c>removeNamedItem(qualifiedName)</c> (DOM §4.9.1).</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> when there is no such attribute.</exception>
    protected override Attr RemoveNamedItemCore(string qualifiedName)
    {
        var attr = _element.GetAttributeNode(qualifiedName) ?? throw new DomException("No attribute '" + qualifiedName + "'.", "NotFoundError");
        return _element.RemoveAttributeNode(attr);
    }

    /// <summary>Implements <c>removeNamedItemNS(namespace, localName)</c>.</summary>
    protected override Attr RemoveNamedItemNSCore(string? @namespace, string localName)
    {
        var attr = _element.GetAttributeNodeNS(@namespace, localName) ?? throw new DomException("No attribute '" + localName + "'.", "NotFoundError");
        return _element.RemoveAttributeNode(attr);
    }
}
