using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>The behaviour of <c>Document</c> (DOM §4.5) and the ParentNode members on documents.</summary>
public partial class Document
{
    internal static Document NewDocument() => new(default(InheritanceToken));

    /// <summary>
    /// Implements <c>createEvent(interface)</c> (DOM §4.5): an uninitialized event of the interface named case-insensitively, among those this
    /// platform has (<c>Event</c>, <c>UIEvent</c>, <c>MouseEvent</c>, <c>KeyboardEvent</c>, <c>FocusEvent</c>, <c>CompositionEvent</c>, <c>CustomEvent</c>
    /// and their legacy plural names). Initialize it with the matching <c>init…Event</c> method before dispatching.
    /// </summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for any other name.</exception>
    public virtual partial Event CreateEvent(string @interface)
    {
        ArgumentNullException.ThrowIfNull(@interface);
        Event e = Events.UiEventFactory.CreateByName(@interface) ?? throw new DomException("The provided event type ('" + @interface + "') is invalid.", "NotSupportedError");
        e.BindHost(Ctx);
        return e;
    }

    /// <summary>Implements <c>contentType</c>.</summary>
    public virtual partial string ContentType => "text/html";

    /// <summary>Implements <c>documentElement</c>.</summary>
    public virtual partial Element? DocumentElement => (Element?)Ctx.Wrap(Doc.DocumentElement);

    /// <summary>Implements <c>doctype</c>: no document type nodes exist in the mutable layer yet.</summary>
    public virtual partial DocumentType? Doctype => null;

    private MutableNode HtmlChild(string name, bool frameset)
    {
        var root = Doc.DocumentElement;
        if (root.IsNull || root.Namespace != ElementNamespace.Html || root.LocalName != "html")
        {
            return default;
        }
        for (var c = root.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.Namespace == ElementNamespace.Html && (c.LocalName == name || (frameset && c.LocalName == "frameset")))
            {
                return c;
            }
        }
        return default;
    }

    /// <summary>Implements <c>head</c>: the first <c>head</c> child of the document element.</summary>
    public virtual partial HTMLHeadElement? Head => (HTMLHeadElement?)Ctx.Wrap(HtmlChild("head", frameset: false));

    /// <summary>Implements <c>body</c> (HTML §3.1.3): the first <c>body</c> or <c>frameset</c> child of the <c>html</c> document element; the setter replaces it.</summary>
    /// <exception cref="DomException"><c>HierarchyRequestError</c> for a node that is not a body or frameset, or when there is no document element.</exception>
    protected virtual partial HTMLElement? BodyCore
    {
        get => (HTMLElement?)Ctx.Wrap(HtmlChild("body", frameset: true));
        set
        {
            if (value is null || value.MNode.Kind != NodeKind.Element || value.LocalName is not ("body" or "frameset"))
            {
                throw new DomException("The new body must be a body or frameset element.", "HierarchyRequestError");
            }
            var current = HtmlChild("body", frameset: true);
            if (current == value.MNode)
            {
                return;
            }
            var root = Doc.DocumentElement;
            if (root.IsNull)
            {
                throw new DomException("The document has no document element.", "HierarchyRequestError");
            }
            Run(() =>
            {
                if (current.IsNull)
                {
                    root.AppendChild(value.MNode);
                }
                else
                {
                    root.ReplaceChild(value.MNode, current);
                }
            });
        }
    }

    /// <summary>Implements <c>title</c> (HTML §3.1.3): the first <c>title</c> element's text, white space stripped and collapsed.</summary>
    protected virtual partial string TitleCore
    {
        get
        {
            var title = FindTitle();
            if (title.IsNull)
            {
                return string.Empty;
            }
            var text = title.TextContent;
            var sb = new System.Text.StringBuilder(text.Length);
            bool pendingSpace = false;
            foreach (char c in text)
            {
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    pendingSpace = sb.Length > 0;
                }
                else
                {
                    if (pendingSpace)
                    {
                        sb.Append(' ');
                        pendingSpace = false;
                    }
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var title = FindTitle();
            if (title.IsNull)
            {
                var head = HtmlChild("head", frameset: false);
                if (head.IsNull)
                {
                    return;
                }
                title = Doc.CreateElement("title");
                Run(() => head.AppendChild(title));
            }
            Run(() => title.SetTextContent(value));
        }
    }

    private MutableNode FindTitle()
    {
        var root = Doc.DocumentElement;
        for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == "title")
            {
                return n;
            }
        }
        return default;
    }

    /// <summary>Implements <c>createElement(localName, options)</c>: the name is lower-cased in an HTML document.</summary>
    /// <exception cref="DomException"><c>InvalidCharacterError</c> for a name that is not a valid element local name.</exception>
    protected virtual partial Element CreateElementCore(string localName, Union<string, ElementCreationOptions>? options)
    {
        ArgumentNullException.ThrowIfNull(localName);
        string? isValue = options is { } u && u.Is2 ? u.As2().Is : null; // DOM createElement: "is" comes from a dictionary argument only
        return Run(() => (Element)Ctx.Wrap(Doc.CreateElement(localName.ToLowerInvariantAscii(), ElementNamespace.Html, isValue))!);
    }

    /// <summary>Implements <c>createElementNS(namespace, qualifiedName, options)</c> for the HTML, SVG and MathML namespaces and unprefixed names.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for another namespace or a prefixed name (the mutable layer has no prefixes yet).</exception>
    protected virtual partial Element CreateElementNSCore(string? @namespace, string qualifiedName, Union<string, ElementCreationOptions>? options)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ElementNamespace? ns = @namespace switch
        {
            Element.HtmlNamespace => ElementNamespace.Html,
            Element.SvgNamespace => ElementNamespace.Svg,
            Element.MathMlNamespace => ElementNamespace.MathMl,
            _ => null,
        };
        if (ns is null || qualifiedName.Contains(':', StringComparison.Ordinal))
        {
            throw new DomException("Only unprefixed names in the HTML, SVG and MathML namespaces can be created yet.", "NotSupportedError");
        }
        string? isValue = options is { } u && u.Is2 ? u.As2().Is : null;
        return Run(() => (Element)Ctx.Wrap(Doc.CreateElement(qualifiedName, ns.Value, isValue))!);
    }

    /// <summary>Implements <c>createTextNode(data)</c>.</summary>
    public virtual partial Text CreateTextNode(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Run(() => (Text)Ctx.Wrap(Doc.CreateTextNode(data))!);
    }

    /// <summary>Implements <c>createComment(data)</c>.</summary>
    public virtual partial Comment CreateComment(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Run(() => (Comment)Ctx.Wrap(Doc.CreateComment(data))!);
    }

    /// <summary>Implements <c>createDocumentFragment()</c>.</summary>
    public virtual partial DocumentFragment CreateDocumentFragment() => (DocumentFragment)Ctx.Wrap(Doc.CreateDocumentFragment())!;

    /// <summary>Implements <c>importNode(node, options)</c> for a node of this document (a copy); nodes of another document wait for adoption in the mutable layer.</summary>
    protected virtual partial Node ImportNodeCore(Node node, Union<bool, ImportNodeOptions> options)
    {
        ArgumentNullException.ThrowIfNull(node);
        bool deep = options.Is1 ? options.As1() : !options.As2().SelfOnly;
        if (!ReferenceEquals(node.Ctx, Ctx))
        {
            throw new DomException("Importing from another document is not supported yet.", "NotSupportedError");
        }
        if (node.MNode.Kind is NodeKind.Document or NodeKind.ShadowRoot)
        {
            throw new DomException("A " + node.MNode.Kind + " node cannot be imported.", "NotSupportedError");
        }
        return node.CloneNode(deep);
    }

    /// <summary>Implements <c>adoptNode(node)</c> for a node of this document: removes it from its parent.</summary>
    protected virtual partial Node AdoptNodeCore(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.Ctx, Ctx))
        {
            throw new DomException("Adopting from another document is not supported yet.", "NotSupportedError");
        }
        if (node.MNode.Kind == NodeKind.Document)
        {
            throw new DomException("A document cannot be adopted.", "NotSupportedError");
        }
        if (node.MNode.Kind == NodeKind.ShadowRoot)
        {
            throw new DomException("A shadow root cannot be adopted.", "HierarchyRequestError");
        }
        if (!node.MNode.Parent.IsNull)
        {
            node.RemoveImpl();
        }
        return node;
    }

    // HTML 7.2.? "named properties of Document": the name of an embed, form, iframe, img or object element with a name attribute, and the id of
    // an object element or of an img element that also has a name. Only elements that are not nested browsing context hosts matter here.
    private static bool NamedByAttributes(MutableNode n, out string? name, out string? id)
    {
        name = null;
        id = null;
        if (n.Kind != NodeKind.Element || n.Namespace != ElementNamespace.Html)
        {
            return false;
        }

        string local = n.LocalName;
        if (local is not ("embed" or "form" or "iframe" or "img" or "object"))
        {
            return false;
        }

        name = n.GetAttribute("name");
        id = local == "object" || (local == "img" && !string.IsNullOrEmpty(name)) ? n.GetAttribute("id") : null;
        return !string.IsNullOrEmpty(name) || !string.IsNullOrEmpty(id);
    }

    /// <summary>The names of the document's named properties, in tree order without duplicates.</summary>
    public override IReadOnlyList<string> SupportedPropertyNames
    {
        get
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var n = Doc.Root; !n.IsNull; n = DomHost.NextInTree(n, Doc.Root))
            {
                if (NamedByAttributes(n, out string? name, out string? id))
                {
                    if (!string.IsNullOrEmpty(name) && seen.Add(name))
                    {
                        names.Add(name);
                    }

                    if (!string.IsNullOrEmpty(id) && seen.Add(id))
                    {
                        names.Add(id);
                    }
                }
            }

            return names;
        }
    }

    /// <summary>Implements the named property getter: the first element in tree order named <paramref name="name"/>, or null when there is none.</summary>
    public virtual partial object this[string name]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(name);
            for (var n = Doc.Root; !n.IsNull; n = DomHost.NextInTree(n, Doc.Root))
            {
                if (NamedByAttributes(n, out string? elementName, out string? id) && (elementName == name || id == name))
                {
                    return Ctx.Wrap(n)!;
                }
            }

            return null!;
        }
    }

    /// <summary>Implements <c>getElementsByName(elementName)</c>: the HTML elements whose <c>name</c> attribute equals it, as a live list.</summary>
    public virtual partial NodeList GetElementsByName(string elementName)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        return new NamedElementList(LiveHtmlCollection.ForName(this, elementName));
    }

    /// <summary>Implements <c>getElementsByTagName(qualifiedName)</c>.</summary>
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

    /// <summary>Implements <c>createRange()</c>: a range collapsed at the start of the document.</summary>
    public virtual partial Range CreateRange() => new RangeImpl(this);

    /// <summary>Implements <c>createNodeIterator(root, whatToShow, filter)</c>.</summary>
    public virtual partial NodeIterator CreateNodeIterator(Node root, uint whatToShow, NodeFilter? filter) => new NodeIteratorImpl(root, whatToShow, filter);

    /// <summary>Implements <c>createTreeWalker(root, whatToShow, filter)</c>.</summary>
    public virtual partial TreeWalker CreateTreeWalker(Node root, uint whatToShow, NodeFilter? filter) => new TreeWalkerImpl(root, whatToShow, filter);

    /// <summary>Implements <c>getElementById(elementId)</c>.</summary>
    public virtual partial Element? GetElementById(string elementId) => GetElementByIdCore(elementId);

    /// <summary>Implements <c>children</c>.</summary>
    public virtual partial HTMLCollection Children => ChildrenCore;

    /// <summary>Implements <c>firstElementChild</c>.</summary>
    public virtual partial Element? FirstElementChild => FirstElementChildCore;

    /// <summary>Implements <c>lastElementChild</c>.</summary>
    public virtual partial Element? LastElementChild => LastElementChildCore;

    /// <summary>Implements <c>childElementCount</c>.</summary>
    public virtual partial uint ChildElementCount => ChildElementCountCore;

    /// <summary>Implements <c>prepend(...nodes)</c>.</summary>
    protected virtual partial void PrependCore(params IReadOnlyList<Union<Node, string>> nodes) => PrependImpl(nodes);

    /// <summary>Implements <c>append(...nodes)</c>.</summary>
    protected virtual partial void AppendCore(params IReadOnlyList<Union<Node, string>> nodes) => AppendImpl(nodes);

    /// <summary>Implements <c>replaceChildren(...nodes)</c>.</summary>
    protected virtual partial void ReplaceChildrenCore(params IReadOnlyList<Union<Node, string>> nodes) => ReplaceChildrenImpl(nodes);

    /// <summary>Implements <c>querySelector(selectors)</c>.</summary>
    public virtual partial Element? QuerySelector(string selectors) => QuerySelectorCore(selectors);

    /// <summary>Implements <c>querySelectorAll(selectors)</c>.</summary>
    public virtual partial NodeList QuerySelectorAll(string selectors) => QuerySelectorAllCore(selectors);
}

public partial class DocumentFragment
{
    internal static DocumentFragment NewDocumentFragment() => new(default(InheritanceToken));

    /// <summary>Implements <c>children</c>.</summary>
    public virtual partial HTMLCollection Children => ChildrenCore;

    /// <summary>Implements <c>firstElementChild</c>.</summary>
    public virtual partial Element? FirstElementChild => FirstElementChildCore;

    /// <summary>Implements <c>lastElementChild</c>.</summary>
    public virtual partial Element? LastElementChild => LastElementChildCore;

    /// <summary>Implements <c>childElementCount</c>.</summary>
    public virtual partial uint ChildElementCount => ChildElementCountCore;

    /// <summary>Implements <c>getElementById(elementId)</c>.</summary>
    public virtual partial Element? GetElementById(string elementId) => GetElementByIdCore(elementId);

    /// <summary>Implements <c>prepend(...nodes)</c>.</summary>
    protected virtual partial void PrependCore(params IReadOnlyList<Union<Node, string>> nodes) => PrependImpl(nodes);

    /// <summary>Implements <c>append(...nodes)</c>.</summary>
    protected virtual partial void AppendCore(params IReadOnlyList<Union<Node, string>> nodes) => AppendImpl(nodes);

    /// <summary>Implements <c>replaceChildren(...nodes)</c>.</summary>
    protected virtual partial void ReplaceChildrenCore(params IReadOnlyList<Union<Node, string>> nodes) => ReplaceChildrenImpl(nodes);

    /// <summary>Implements <c>querySelector(selectors)</c>.</summary>
    public virtual partial Element? QuerySelector(string selectors) => QuerySelectorCore(selectors);

    /// <summary>Implements <c>querySelectorAll(selectors)</c>.</summary>
    public virtual partial NodeList QuerySelectorAll(string selectors) => QuerySelectorAllCore(selectors);
}

public partial class ShadowRoot
{
    internal static ShadowRoot NewShadowRoot() => new();

    /// <summary>Implements <c>mode</c>.</summary>
    public virtual partial ShadowRootMode Mode => MNode.ShadowRootMode == RecursiveAI.OneHtml.ShadowRootMode.Closed ? ShadowRootMode.Closed : ShadowRootMode.Open;

    /// <summary>Implements <c>delegatesFocus</c>.</summary>
    public virtual partial bool DelegatesFocus => MNode.DelegatesFocus;

    /// <summary>Implements <c>serializable</c>.</summary>
    public virtual partial bool Serializable => MNode.Serializable;

    /// <summary>Implements <c>slotAssignment</c>.</summary>
    public virtual partial SlotAssignmentMode SlotAssignment => MNode.SlotAssignment == RecursiveAI.OneHtml.SlotAssignmentMode.Manual ? SlotAssignmentMode.Manual : SlotAssignmentMode.Named;

    /// <summary>Implements <c>clonable</c>.</summary>
    public virtual partial bool Clonable => MNode.Clonable;

    /// <summary>Implements <c>host</c>.</summary>
    public virtual partial Element Host => (Element)Ctx.Wrap(MNode.Host)!;

    /// <summary><c>innerHTML</c> of a shadow root: the serialization of its children; setting parses in the host's context..</summary>
    protected virtual partial string InnerHTMLCore
    {
        get => Doc.SerializeChildren(MNode);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Run(() => MNode.SetInnerHtml(value));
        }
    }

    /// <summary><c>setHTMLUnsafe(html)</c>.</summary>
    public void SetHTMLUnsafe(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        Run(() => MNode.SetHtmlUnsafe(html));
    }
}
