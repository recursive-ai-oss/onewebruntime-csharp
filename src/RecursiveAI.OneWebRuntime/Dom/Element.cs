using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;
using OneShadowRootInit = RecursiveAI.OneHtml.Mutation.ShadowRootInit;
using OneShadowRootMode = RecursiveAI.OneHtml.ShadowRootMode;
using OneSlotAssignmentMode = RecursiveAI.OneHtml.SlotAssignmentMode;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>The behaviour of <c>Element</c> (DOM §4.9), ParentNode, ChildNode and NonDocumentTypeChildNode on elements, and the HTML parsing and serialization members (HTML §8.5).</summary>
public partial class Element
{
    internal const string HtmlNamespace = "http://www.w3.org/1999/xhtml";
    internal const string SvgNamespace = "http://www.w3.org/2000/svg";
    internal const string MathMlNamespace = "http://www.w3.org/1998/Math/MathML";

    private TokenList? _classList;
    private TokenList? _partList;
    private AttributeMap? _attributes;
    private List<AttrImpl>? _attrKeep;

    /// <summary>Implements <c>namespaceURI</c>.</summary>
    public virtual partial string? NamespaceURI => MNode.NamespaceUri;

    /// <summary>Implements <c>prefix</c>.</summary>
    public virtual partial string? Prefix => MNode.Prefix;

    /// <summary>Implements <c>localName</c>.</summary>
    public virtual partial string LocalName => MNode.LocalName;

    /// <summary>Implements <c>tagName</c>: the qualified name, upper-cased for an HTML element in an HTML document (DOM §4.9 "HTML-uppercased qualified name").</summary>
    public virtual partial string TagName => MNode.TagName;

    /// <summary>Implements <c>id</c>.</summary>
    protected virtual partial string IdCore
    {
        get => MNode.GetAttribute("id") ?? string.Empty;
        set => SetAttribute("id", value);
    }

    /// <summary>Implements <c>className</c>.</summary>
    protected virtual partial string ClassNameCore
    {
        get => MNode.GetAttribute("class") ?? string.Empty;
        set => SetAttribute("class", value);
    }

    /// <summary>Implements <c>slot</c>.</summary>
    protected virtual partial string SlotCore
    {
        get => MNode.GetAttribute("slot") ?? string.Empty;
        set => SetAttribute("slot", value);
    }

    /// <summary>Implements <c>classList</c>: one list per element.</summary>
    public virtual partial DOMTokenList ClassList => _classList ??= new TokenList(this, "class");

    /// <summary>Implements <c>part</c> (CSS Shadow Parts §3): one live token list over the <c>part</c> attribute per element.</summary>
    public virtual partial DOMTokenList Part => _partList ??= new TokenList(this, "part");

    /// <summary>Implements <c>attributes</c>: one live map per element.</summary>
    public virtual partial NamedNodeMap Attributes => _attributes ??= new AttributeMap(this);

    /// <summary>Implements <c>children</c>.</summary>
    public virtual partial HTMLCollection Children => ChildrenCore;

    /// <summary>Implements <c>firstElementChild</c>.</summary>
    public virtual partial Element? FirstElementChild => FirstElementChildCore;

    /// <summary>Implements <c>lastElementChild</c>.</summary>
    public virtual partial Element? LastElementChild => LastElementChildCore;

    /// <summary>Implements <c>childElementCount</c>.</summary>
    public virtual partial uint ChildElementCount => ChildElementCountCore;

    /// <summary>Implements <c>previousElementSibling</c>.</summary>
    public virtual partial Element? PreviousElementSibling => PreviousElementSiblingCore;

    /// <summary>Implements <c>nextElementSibling</c>.</summary>
    public virtual partial Element? NextElementSibling => NextElementSiblingCore;

    /// <summary>Implements <c>hasAttributes()</c>.</summary>
    public virtual partial bool HasAttributes() => MNode.Attributes.Count > 0;

    /// <summary>Implements <c>getAttributeNames()</c>: qualified names in order.</summary>
    public virtual partial IReadOnlyList<string> GetAttributeNames()
    {
        int count = MNode.AttributeCount;
        var names = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            names.Add(MNode.AttributeNodeAt(i).Name);
        }
        return names;
    }

    /// <summary>Implements <c>getAttribute(qualifiedName)</c>; null when absent.</summary>
    public virtual partial string? GetAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        // DOM 4.9 "get an attribute by name": the first attribute with this qualified name, whatever its namespace. The plain lookup
        // covers attributes without a namespace; the attribute node lookup is only needed when the element has others.
        return MNode.GetAttribute(qualifiedName) ?? (MNode.AttributeCount > 0 && MNode.GetAttributeNode(qualifiedName) is { IsNull: false } node ? node.Value : null);
    }

    /// <summary>Implements <c>getAttributeNS(namespace, localName)</c>.</summary>
    public virtual partial string? GetAttributeNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return MNode.GetAttributeNS(@namespace, localName);
    }

    /// <summary>Implements <c>hasAttribute(qualifiedName)</c>.</summary>
    public virtual partial bool HasAttribute(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return MNode.HasAttribute(qualifiedName) || (MNode.AttributeCount > 0 && !MNode.GetAttributeNode(qualifiedName).IsNull);
    }

    /// <summary>Implements <c>hasAttributeNS(namespace, localName)</c>.</summary>
    public virtual partial bool HasAttributeNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return MNode.HasAttributeNS(@namespace, localName);
    }

    /// <summary>
    /// <c>setAttribute(qualifiedName, value)</c>. The generated surface leaves it out until the trusted-types unions are mapped; this member
    /// is the hand-written one.
    /// </summary>
    /// <exception cref="DomException"><c>InvalidCharacterError</c> for a name that is not valid.</exception>
    protected virtual partial void SetAttributeCore(string qualifiedName, string value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        Run(() => MNode.SetAttribute(qualifiedName, value));
    }

    /// <summary>Implements <c>removeAttribute(qualifiedName)</c>.</summary>
    protected virtual partial void RemoveAttributeCore(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        Run(() => MNode.RemoveAttribute(qualifiedName));
    }

    /// <summary>Implements <c>removeAttributeNS(namespace, localName)</c>.</summary>
    protected virtual partial void RemoveAttributeNSCore(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        Run(() => MNode.RemoveAttributeNS(@namespace, localName));
    }

    /// <summary>Implements <c>setAttributeNS(namespace, qualifiedName, value)</c> (DOM §4.9: validate and extract, then set).</summary>
    /// <exception cref="DomException"><c>InvalidCharacterError</c> or <c>NamespaceError</c> for a name or namespace the DOM refuses.</exception>
    protected virtual partial void SetAttributeNSCore(string? @namespace, string qualifiedName, string value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ArgumentNullException.ThrowIfNull(value);
        Run(() => MNode.SetAttributeNS(@namespace, qualifiedName, value));
    }

    /// <summary>Implements <c>toggleAttribute(qualifiedName, force)</c>.</summary>
    protected virtual partial bool ToggleAttributeCore(string qualifiedName, bool? force)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return Run(() => MNode.ToggleAttribute(qualifiedName, force));
    }

    /// <summary>Implements <c>getAttributeNode(qualifiedName)</c>: the element's one attr object for that attribute, or null.</summary>
    public virtual partial Attr? GetAttributeNode(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return AttrOf(MNode.GetAttributeNode(qualifiedName));
    }

    /// <summary>Implements <c>getAttributeNodeNS(namespace, localName)</c>.</summary>
    public virtual partial Attr? GetAttributeNodeNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return AttrOf(MNode.GetAttributeNodeNS(@namespace, localName));
    }

    /// <summary>Implements <c>setAttributeNode(attr)</c> (DOM §4.9 "set an attribute"): the replaced attr, or null.</summary>
    /// <exception cref="DomException"><c>InUseAttributeError</c> when the attr belongs to another element.</exception>
    protected virtual partial Attr? SetAttributeNodeCore(Attr attr)
    {
        ArgumentNullException.ThrowIfNull(attr);
        var impl = (AttrImpl)attr;
        Attr? replaced = AttrOf(Run(() => MNode.SetAttributeNode(impl.Handle)));
        impl.HoldOwner();
        return replaced;
    }

    /// <summary>Implements <c>setAttributeNodeNS(attr)</c>: the same operation as <c>setAttributeNode</c>.</summary>
    protected virtual partial Attr? SetAttributeNodeNSCore(Attr attr) => SetAttributeNodeCore(attr);

    /// <summary>Implements <c>removeAttributeNode(attr)</c>: the attr stays valid, detached, with its value.</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> when the attr is not in this element.</exception>
    protected virtual partial Attr RemoveAttributeNodeCore(Attr attr)
    {
        ArgumentNullException.ThrowIfNull(attr);
        var impl = (AttrImpl)attr;
        Run(() => MNode.RemoveAttributeNode(impl.Handle));
        return attr;
    }

    /// <summary>Implements <c>getElementsByTagNameNS(namespace, localName)</c>.</summary>
    public virtual partial HTMLCollection GetElementsByTagNameNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return LiveHtmlCollection.ForTagNameNS(this, @namespace, localName);
    }

    private AttrImpl? AttrOf(MutableAttrNode node) => node.IsNull ? null : AttrFor(node);

    internal AttrImpl AttrFor(MutableAttrNode node)
    {
        var attr = Ctx.WrapAttr(node);
        _attrKeep ??= [];
        if (!_attrKeep.Contains(attr))
        {
            _attrKeep.Add(attr);
        }
        return attr;
    }

    // ---- insertAdjacent* and HTML parsing (DOM Parsing, HTML §8.5) ----

    /// <summary>Implements <c>insertAdjacentElement(where, element)</c>; null when the position is beside a missing parent.</summary>
    protected virtual partial Element? InsertAdjacentElementCore(string where, Element element)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(element);
        return InsertAdjacent(PositionOf(where), element.MNode) ? element : null;
    }

    /// <summary>Implements <c>insertAdjacentText(where, data)</c>.</summary>
    public virtual partial void InsertAdjacentText(string where, string data)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(data);
        InsertAdjacent(PositionOf(where), Doc.CreateTextNode(data));
    }

    private bool InsertAdjacent(InsertPosition position, MutableNode node)
    {
        var parent = MNode.Parent;
        switch (position)
        {
            case InsertPosition.BeforeBegin:
                if (parent.IsNull)
                {
                    return false;
                }
                Run(() => parent.InsertBefore(node, MNode));
                return true;
            case InsertPosition.AfterBegin:
                Run(() => MNode.InsertBefore(node, MNode.FirstChild));
                return true;
            case InsertPosition.BeforeEnd:
                Run(() => MNode.AppendChild(node));
                return true;
            default:
                if (parent.IsNull)
                {
                    return false;
                }
                Run(() => parent.InsertBefore(node, MNode.NextSibling));
                return true;
        }
    }

    private static InsertPosition PositionOf(string position) => position.ToLowerInvariantAscii() switch
    {
        "beforebegin" => InsertPosition.BeforeBegin,
        "afterbegin" => InsertPosition.AfterBegin,
        "beforeend" => InsertPosition.BeforeEnd,
        "afterend" => InsertPosition.AfterEnd,
        _ => throw new DomException("'" + position + "' is not one of beforebegin, afterbegin, beforeend, afterend.", "SyntaxError"),
    };

    /// <summary><c>insertAdjacentHTML(position, text)</c> (DOM Parsing §2.4);.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> for an unknown position; <c>NoModificationAllowedError</c> beside a root.</exception>
    protected virtual partial void InsertAdjacentHTMLCore(string position, string @string)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(@string);
        var p = PositionOf(position);
        if (p is InsertPosition.BeforeBegin or InsertPosition.AfterEnd && (MNode.Parent.IsNull || MNode.Parent.Kind == NodeKind.Document))
        {
            throw new DomException("The element has no element parent to insert beside.", "NoModificationAllowedError");
        }
        RunInert(() => MarkupFragments.InsertAdjacent(Doc, MNode, p, @string));
    }

    /// <summary><c>innerHTML</c> (HTML §8.5): the serialization of the children (shadow roots are not written)..</summary>
    protected virtual partial string InnerHTMLCore
    {
        get => Run(() => MarkupFragments.SerializeChildren(Doc, MNode));
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            RunInert(() => MarkupFragments.SetInner(Doc, MNode, value));
        }
    }

    /// <summary><c>outerHTML</c>.</summary>
    protected virtual partial string OuterHTMLCore
    {
        get => Run(() => MarkupFragments.SerializeNode(Doc, MNode));
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var parent = MNode.Parent;
            if (parent.IsNull)
            {
                return;
            }
            if (parent.Kind == NodeKind.Document)
            {
                throw new DomException("The element's parent is the document.", "NoModificationAllowedError");
            }
            RunInert(() =>
            {
                var context = parent.Kind == NodeKind.Element ? parent : Doc.CreateElement("body");
                var fragment = MarkupFragments.Parse(Doc, value, context);
                parent.ReplaceChild(fragment, MNode);
            });
        }
    }

    /// <summary>Implements <c>getHTML(options)</c>.</summary>
    public virtual partial string GetHTML(GetHTMLOptions? options)
    {
        if (Doc.IsXmlDocument)
        {
            // HTML §13.3 fragment serializing algorithm: the XML syntax in an XML document; declarative shadow roots do not exist there.
            return Run(() => MNode.SerializeChildrenToXml(true));
        }

        List<MutableNode>? roots = null;
        if (options is { ShadowRoots.Count: > 0 })
        {
            roots = new List<MutableNode>(options.ShadowRoots.Count);
            foreach (var r in options.ShadowRoots)
            {
                roots.Add(r.MNode);
            }
        }
        return MNode.GetHtml(options?.SerializableShadowRoots ?? false, roots);
    }

    // ---- ParentNode, ChildNode ----

    /// <summary>Implements <c>prepend(...nodes)</c>.</summary>
    protected virtual partial void PrependCore(params IReadOnlyList<Union<Node, string>> nodes) => PrependImpl(nodes);

    /// <summary>Implements <c>append(...nodes)</c>.</summary>
    protected virtual partial void AppendCore(params IReadOnlyList<Union<Node, string>> nodes) => AppendImpl(nodes);

    /// <summary>Implements <c>replaceChildren(...nodes)</c>.</summary>
    protected virtual partial void ReplaceChildrenCore(params IReadOnlyList<Union<Node, string>> nodes) => ReplaceChildrenImpl(nodes);

    /// <summary>Implements <c>querySelector(selectors)</c>.</summary>
    public virtual partial Element? QuerySelector(string selectors) => QuerySelectorCore(selectors);

    /// <summary>Implements <c>querySelectorAll(selectors)</c>: a static list.</summary>
    public virtual partial NodeList QuerySelectorAll(string selectors) => QuerySelectorAllCore(selectors);

    /// <summary>Implements <c>before(...nodes)</c>.</summary>
    protected virtual partial void BeforeCore(params IReadOnlyList<Union<Node, string>> nodes) => BeforeImpl(nodes);

    /// <summary>Implements <c>after(...nodes)</c>.</summary>
    protected virtual partial void AfterCore(params IReadOnlyList<Union<Node, string>> nodes) => AfterImpl(nodes);

    /// <summary>Implements <c>replaceWith(...nodes)</c>.</summary>
    protected virtual partial void ReplaceWithCore(params IReadOnlyList<Union<Node, string>> nodes) => ReplaceWithImpl(nodes);

    /// <summary>Implements <c>remove()</c>.</summary>
    protected virtual partial void RemoveCore() => RemoveImpl();

    /// <summary>Implements <c>closest(selectors)</c>.</summary>
    public virtual partial Element? Closest(string selectors) => ClosestCore(selectors);

    /// <summary>Implements <c>matches(selectors)</c>.</summary>
    public virtual partial bool Matches(string selectors) => MatchesCore(selectors);

    /// <summary>Implements <c>webkitMatchesSelector(selectors)</c>, an alias of <c>matches</c>.</summary>
    public virtual partial bool WebkitMatchesSelector(string selectors) => MatchesCore(selectors);

    /// <summary>Implements <c>getElementsByTagName(qualifiedName)</c>: a live collection of the descendants.</summary>
    public virtual partial HTMLCollection GetElementsByTagName(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return LiveHtmlCollection.ForTagName(this, qualifiedName);
    }

    /// <summary>Implements <c>getElementsByClassName(classNames)</c>.</summary>
    public virtual partial HTMLCollection GetElementsByClassName(string classNames)
    {
        ArgumentNullException.ThrowIfNull(classNames);
        return LiveHtmlCollection.ForClassName(this, classNames);
    }

    // ---- Shadow DOM (DOM §4.2.2, §4.9) ----

    /// <summary>Implements <c>attachShadow(init)</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> when the element cannot host a root or already has one.</exception>
    public virtual partial ShadowRoot AttachShadow(ShadowRootInit init)
    {
        ArgumentNullException.ThrowIfNull(init);
        var inner = new OneShadowRootInit(init.Mode == ShadowRootMode.Closed ? OneShadowRootMode.Closed : OneShadowRootMode.Open)
        {
            DelegatesFocus = init.DelegatesFocus,
            Serializable = init.Serializable,
            Clonable = init.Clonable,
            ReferenceTarget = init.ReferenceTarget,
            SlotAssignment = init.SlotAssignment == SlotAssignmentMode.Manual ? OneSlotAssignmentMode.Manual : OneSlotAssignmentMode.Named,
            // DOM attachShadow: a given registry becomes the root's; absent, the root has the document's. The binding cannot tell an explicit
            // null (a null registry) from an absent member, so null counts as absent.
            CustomElementRegistry = init.CustomElementRegistry?.Core,
            CustomElementRegistryIsSet = init.CustomElementRegistry is not null,
        };
        return Run(() =>
        {
            // A declarative root that is taken over is emptied without the hooks running.
            bool hadRoot = !MNode.ShadowRoot.IsNull;
            var root = (ShadowRoot)Ctx.Wrap(MNode.AttachShadow(inner))!;
            if (hadRoot)
            {
                Ctx.Changes.Reset();
            }
            return root;
        });
    }

    /// <summary>Implements <c>shadowRoot</c>: the root of an <i>open</i> shadow tree; null for a closed root and for an element with none.</summary>
    public virtual partial ShadowRoot? ShadowRoot
    {
        get
        {
            var root = MNode.ShadowRoot;
            return root.IsNull || root.ShadowRootMode == OneShadowRootMode.Closed ? null : (ShadowRoot)Ctx.Wrap(root)!;
        }
    }

    /// <summary>The element's shadow root in either mode, for code that owns the element (the C# face of a component), not for script.</summary>
    public ShadowRoot? ShadowRootInternal => (ShadowRoot?)Ctx.Wrap(MNode.ShadowRoot);

    /// <summary>
    /// Implements <c>assignedSlot</c> (Slottable, DOM §4.2.9): the slot the node is assigned to when that slot is in an <i>open</i> root;
    /// null for a slot in a closed root.
    /// </summary>
    public virtual partial HTMLSlotElement? AssignedSlot => (HTMLSlotElement?)Ctx.Wrap(MNode.GetAssignedSlot(openOnly: true));
}
