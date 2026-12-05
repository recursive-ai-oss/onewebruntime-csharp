using OneNode = RecursiveAI.OneHtml.Node;
using OneShadowRootInit = RecursiveAI.OneHtml.Mutation.ShadowRootInit;
using OneShadowRootMode = RecursiveAI.OneHtml.ShadowRootMode;
using OneSlotAssignmentMode = RecursiveAI.OneHtml.SlotAssignmentMode;
using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;

namespace RecursiveAI.OneWebRuntime.Dom;

internal sealed partial class NodeObject
{
    private const string HtmlNamespace = "http://www.w3.org/1999/xhtml";
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string MathMlNamespace = "http://www.w3.org/1998/Math/MathML";

    // ---- Element (DOM §4.9) ----

    /// <summary><c>Element.namespaceURI</c>.</summary>
    public string? NamespaceUri => Node.Kind != NodeKind.Element ? null : Node.Namespace switch
    {
        ElementNamespace.Html => HtmlNamespace,
        ElementNamespace.Svg => SvgNamespace,
        _ => MathMlNamespace,
    };

    /// <summary><c>Element.prefix</c>: always null until namespace-aware creation exists in the mutable layer.</summary>
    public static string? Prefix => null;

    /// <summary><c>Element.localName</c>.</summary>
    public string LocalName => Node.LocalName;

    /// <summary><c>Element.tagName</c>: upper-cased for HTML elements in an HTML document (DOM §4.9 "HTML-uppercased qualified name").</summary>
    public string TagName => Node.Namespace == ElementNamespace.Html ? Node.LocalName.ToUpperInvariantAscii() : Node.LocalName;

    /// <summary><c>Element.id</c>.</summary>
    public string Id
    {
        get => Node.GetAttribute("id") ?? string.Empty;
        set => SetAttribute("id", value);
    }

    /// <summary><c>Element.className</c>.</summary>
    public string ClassName
    {
        get => Node.GetAttribute("class") ?? string.Empty;
        set => SetAttribute("class", value);
    }

    /// <summary><c>Element.slot</c>.</summary>
    public string Slot
    {
        get => Node.GetAttribute("slot") ?? string.Empty;
        set => SetAttribute("slot", value);
    }

    /// <summary><c>Element.classList</c>: one list per element, so <c>e.classList === e.classList</c>.</summary>
    public TokenList ClassList => _classList ??= new TokenList(this, "class");

    private TokenList? _classList;

    /// <summary><c>HTMLElement.dataset</c>.</summary>
    public DomStringMap Dataset => _dataset ??= new DomStringMap(this);

    private DomStringMap? _dataset;

    /// <summary><c>Element.attributes</c>: one live map per element.</summary>
    public AttributeMapObject Attributes => _attributes ??= new AttributeMapObject(this);

    private AttributeMapObject? _attributes;

    internal Dictionary<(AttributeNamespace, string), AttrObject>? AttrObjects;

    /// <summary><c>Element.hasAttributes()</c>.</summary>
    public bool HasAttributes() => Node.Attributes.Count > 0;

    /// <summary><c>Element.getAttributeNames()</c>: qualified names in order.</summary>
    public IReadOnlyList<string> GetAttributeNames()
    {
        var names = new List<string>(Node.Attributes.Count);
        foreach (var a in Node.Attributes)
        {
            names.Add(QualifiedName(a));
        }
        return names;
    }

    internal static string QualifiedName(MutableAttr a) => a.Namespace switch
    {
        AttributeNamespace.XLink => "xlink:" + a.LocalName,
        AttributeNamespace.Xml => "xml:" + a.LocalName,
        AttributeNamespace.Xmlns => a.LocalName == "xmlns" ? "xmlns" : "xmlns:" + a.LocalName,
        _ => a.LocalName,
    };

    /// <summary><c>Element.getAttribute(name)</c>; null when absent.</summary>
    public string? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        RequireKind(Node.Kind == NodeKind.Element, nameof(GetAttribute));
        return Node.GetAttribute(name);
    }

    /// <summary><c>Element.hasAttribute(name)</c>.</summary>
    public bool HasAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Node.HasAttribute(name);
    }

    /// <summary><c>Element.setAttribute(name, value)</c>.</summary>
    /// <exception cref="WebDomException"><c>InvalidCharacterError</c> for a name that is not valid.</exception>
    public void SetAttribute(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        Run(() => Node.SetAttribute(name, value));
    }

    /// <summary><c>Element.removeAttribute(name)</c>.</summary>
    public void RemoveAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Run(() => Node.RemoveAttribute(name));
    }

    /// <summary><c>Element.toggleAttribute(name, force)</c>.</summary>
    public bool ToggleAttribute(string name, bool? force = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Run(() => Node.ToggleAttribute(name, force));
    }

    /// <summary><c>Element.getAttributeNode(name)</c>: the element's one <see cref="AttrObject"/> for that attribute, or null.</summary>
    public AttrObject? GetAttributeNode(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string lowered = Node.Namespace == ElementNamespace.Html ? name.ToLowerInvariantAscii() : name;
        foreach (var a in Node.Attributes)
        {
            if (QualifiedName(a) == lowered)
            {
                return AttrFor(a.Namespace, a.LocalName);
            }
        }
        return null;
    }

    internal AttrObject AttrFor(AttributeNamespace ns, string localName)
    {
        AttrObjects ??= [];
        if (!AttrObjects.TryGetValue((ns, localName), out var attr))
        {
            attr = new AttrObject(this, ns, localName);
            AttrObjects[(ns, localName)] = attr;
        }
        return attr;
    }

    /// <summary><c>Element.insertAdjacentHTML(position, text)</c> (DOM Parsing §2.4).</summary>
    /// <exception cref="WebDomException"><c>SyntaxError</c> for an unknown position; <c>NoModificationAllowedError</c> beside a root.</exception>
    public void InsertAdjacentHtml(string position, string html)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(html);
        var p = PositionOf(position);
        if (Node.Parent.IsNull && p is InsertPosition.BeforeBegin or InsertPosition.AfterEnd)
        {
            throw new WebDomException("The element has no parent to insert beside.", "NoModificationAllowedError");
        }
        if (Node.Parent.Kind == NodeKind.Document && p is InsertPosition.BeforeBegin or InsertPosition.AfterEnd)
        {
            throw new WebDomException("The element's parent is the document.", "NoModificationAllowedError");
        }
        Run(() => Node.InsertAdjacentHtml(p, html));
    }

    /// <summary><c>Element.insertAdjacentElement(position, element)</c>; null when the position is beside a missing parent.</summary>
    public NodeObject? InsertAdjacentElement(string position, NodeObject element)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(element);
        return InsertAdjacent(PositionOf(position), element.Node) ? element : null;
    }

    /// <summary><c>Element.insertAdjacentText(position, text)</c>.</summary>
    public void InsertAdjacentText(string position, string text)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(text);
        InsertAdjacent(PositionOf(position), Doc.CreateTextNode(text));
    }

    private bool InsertAdjacent(InsertPosition position, MutableNode node)
    {
        var parent = Node.Parent;
        switch (position)
        {
            case InsertPosition.BeforeBegin:
                if (parent.IsNull)
                {
                    return false;
                }
                Run(() => parent.InsertBefore(node, Node));
                return true;
            case InsertPosition.AfterBegin:
                Run(() => Node.InsertBefore(node, Node.FirstChild));
                return true;
            case InsertPosition.BeforeEnd:
                Run(() => Node.AppendChild(node));
                return true;
            default:
                if (parent.IsNull)
                {
                    return false;
                }
                Run(() => parent.InsertBefore(node, Node.NextSibling));
                return true;
        }
    }

    private static InsertPosition PositionOf(string position) => position.ToLowerInvariantAscii() switch
    {
        "beforebegin" => InsertPosition.BeforeBegin,
        "afterbegin" => InsertPosition.AfterBegin,
        "beforeend" => InsertPosition.BeforeEnd,
        "afterend" => InsertPosition.AfterEnd,
        _ => throw new WebDomException("'" + position + "' is not one of beforebegin, afterbegin, beforeend, afterend.", "SyntaxError"),
    };

    // ---- HTML parsing and serialization (HTML §8.5, DOM Parsing) ----

    /// <summary><c>Element.innerHTML</c> getter: the serialization of the children (shadow roots are not written).</summary>
    public string InnerHtml
    {
        get => Doc.SerializeChildren(Node);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Run(() => Node.SetInnerHtml(value));
        }
    }

    /// <summary><c>Element.outerHTML</c>.</summary>
    public string OuterHtml
    {
        get => Doc.SerializeNode(Node);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var parent = Node.Parent;
            if (parent.IsNull)
            {
                return;
            }
            if (parent.Kind == NodeKind.Document)
            {
                throw new WebDomException("The element's parent is the document.", "NoModificationAllowedError");
            }
            Run(() =>
            {
                var context = parent.Kind == NodeKind.Element ? parent : Doc.CreateElement("body");
                var fragment = Doc.ParseFragment(value, context);
                parent.ReplaceChild(fragment, Node);
            });
        }
    }

    /// <summary><c>Element.setHTMLUnsafe(html)</c> and <c>ShadowRoot.setHTMLUnsafe</c>: parses with declarative shadow roots.</summary>
    public void SetHtmlUnsafe(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        Run(() => Node.SetHtmlUnsafe(html));
    }

    /// <summary><c>Element.getHTML(options)</c>.</summary>
    /// <param name="serializableShadowRoots">Write the roots whose serializable flag is set.</param>
    /// <param name="shadowRoots">Roots to write regardless of their flag.</param>
    public string GetHtml(bool serializableShadowRoots = false, IReadOnlyCollection<NodeObject>? shadowRoots = null)
    {
        List<MutableNode>? roots = null;
        if (shadowRoots is not null)
        {
            roots = new List<MutableNode>(shadowRoots.Count);
            foreach (var r in shadowRoots)
            {
                roots.Add(r.Node);
            }
        }
        return Node.GetHtml(serializableShadowRoots, roots);
    }

    // ---- selectors and collections ----

    /// <summary><c>ParentNode.querySelector(selectors)</c>.</summary>
    /// <exception cref="WebDomException"><c>SyntaxError</c> for an invalid selector list.</exception>
    public NodeObject? QuerySelector(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        var (snap, scope) = QueryScope();
        try
        {
            var found = scope.QuerySelector(selectors);
            return found.IsNull ? null : Host.Wrap(snap.ToMutable(found));
        }
        catch (SelectorSyntaxException e)
        {
            throw new WebDomException(e.Message, "SyntaxError", e);
        }
    }

    /// <summary><c>ParentNode.querySelectorAll(selectors)</c>: a static list.</summary>
    public StaticNodeList QuerySelectorAll(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        var (snap, scope) = QueryScope();
        try
        {
            var found = scope.QuerySelectorAll(selectors);
            var result = new List<NodeObject>(found.Count);
            foreach (var n in found)
            {
                result.Add(Host.Wrap(snap.ToMutable(n))!);
            }
            return new StaticNodeList(result);
        }
        catch (SelectorSyntaxException e)
        {
            throw new WebDomException(e.Message, "SyntaxError", e);
        }
    }

    /// <summary><c>Element.matches(selectors)</c>.</summary>
    public bool Matches(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        var (_, scope) = QueryScope();
        try
        {
            return scope.Matches(selectors);
        }
        catch (SelectorSyntaxException e)
        {
            throw new WebDomException(e.Message, "SyntaxError", e);
        }
    }

    /// <summary><c>Element.closest(selectors)</c>.</summary>
    public NodeObject? Closest(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        var (snap, scope) = QueryScope();
        try
        {
            var found = scope.Closest(selectors);
            return found.IsNull ? null : Host.Wrap(snap.ToMutable(found));
        }
        catch (SelectorSyntaxException e)
        {
            throw new WebDomException(e.Message, "SyntaxError", e);
        }
    }

    // Workaround: OneHtml live selector matching on the mutable tree. Selectors run on the committed snapshot, so pending edits are
    // committed first; a detached tree is not in any snapshot and cannot be queried until OneHtml matches on the mutable tree.
    private (WorkingSnapshot Snapshot, OneNode Scope) QueryScope()
    {
        var snap = Host.Snapshot();
        var scope = snap.ToNode(Node);
        if (scope.IsNull)
        {
            throw new WebDomException("Selectors cannot be matched in a detached tree yet.", "NotSupportedError");
        }
        return (snap, scope);
    }

    /// <summary><c>getElementsByTagName(qualifiedName)</c>: a live collection of the descendants (DOM §4.9).</summary>
    public LiveHtmlCollection GetElementsByTagName(string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return LiveHtmlCollection.ForTagName(this, qualifiedName);
    }

    /// <summary><c>getElementsByClassName(classNames)</c>.</summary>
    public LiveHtmlCollection GetElementsByClassName(string classNames)
    {
        ArgumentNullException.ThrowIfNull(classNames);
        return LiveHtmlCollection.ForClassName(this, classNames);
    }

    // ---- Shadow DOM (DOM §4.2.2, §4.8; HTML slot element) ----

    /// <summary><c>Element.attachShadow(init)</c>.</summary>
    /// <exception cref="WebDomException"><c>NotSupportedError</c> when the element cannot host a root or already has one.</exception>
    public NodeObject AttachShadow(OneShadowRootInit init)
    {
        ArgumentNullException.ThrowIfNull(init);
        return Run(() => Host.Wrap(Node.AttachShadow(init))!);
    }

    /// <summary><c>Element.shadowRoot</c>: the root of an <i>open</i> shadow tree; null for a closed root and for an element with none.</summary>
    public NodeObject? ShadowRoot
    {
        get
        {
            var root = Node.ShadowRoot;
            return root.IsNull || root.ShadowRootMode == OneShadowRootMode.Closed ? null : Host.Wrap(root);
        }
    }

    /// <summary>The element's shadow root in either mode. For code that owns the element (the C# face of a component), not for script.</summary>
    public NodeObject? ShadowRootInternal => Host.Wrap(Node.ShadowRoot);

    /// <summary><c>ShadowRoot.mode</c>.</summary>
    public OneShadowRootMode Mode => Node.ShadowRootMode;

    /// <summary><c>ShadowRoot.host</c>.</summary>
    public NodeObject? ShadowHost => Host.Wrap(Node.Host);

    /// <summary><c>ShadowRoot.delegatesFocus</c>.</summary>
    public bool DelegatesFocus => Node.DelegatesFocus;

    /// <summary><c>ShadowRoot.slotAssignment</c>.</summary>
    public OneSlotAssignmentMode SlotAssignment => Node.SlotAssignment;

    /// <summary><c>ShadowRoot.clonable</c>.</summary>
    public bool Clonable => Node.Clonable;

    /// <summary><c>ShadowRoot.serializable</c>.</summary>
    public bool Serializable => Node.Serializable;

    /// <summary>
    /// <c>Slottable.assignedSlot</c>: the slot the node is assigned to when that slot is in an <i>open</i> root (DOM §4.2.9 "find a slot"
    /// with the open flag); null for a slot in a closed root.
    /// </summary>
    public NodeObject? AssignedSlot => Host.Wrap(Node.GetAssignedSlot(openOnly: true));

    /// <summary><c>HTMLSlotElement.name</c>.</summary>
    public string SlotName
    {
        get => Node.GetAttribute("name") ?? string.Empty;
        set => SetAttribute("name", value);
    }

    /// <summary><c>HTMLSlotElement.assignedNodes({flatten})</c>.</summary>
    public IReadOnlyList<NodeObject> AssignedNodes(bool flatten = false) => WrapAll(Node.GetAssignedNodes(flatten));

    /// <summary><c>HTMLSlotElement.assignedElements({flatten})</c>.</summary>
    public IReadOnlyList<NodeObject> AssignedElements(bool flatten = false) => WrapAll(Node.GetAssignedElements(flatten));

    /// <summary><c>HTMLSlotElement.assign(...nodes)</c> (manual slot assignment).</summary>
    public void Assign(params ReadOnlySpan<NodeObject> nodes)
    {
        var list = new MutableNode[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            list[i] = nodes[i].Node;
        }
        Run(() => Node.Assign(list));
    }

    /// <summary><c>HTMLTemplateElement.content</c>.</summary>
    public NodeObject? TemplateContent => Host.Wrap(Node.TemplateContent);

    private List<NodeObject> WrapAll(IReadOnlyList<MutableNode> nodes)
    {
        var list = new List<NodeObject>(nodes.Count);
        foreach (var n in nodes)
        {
            list.Add(Host.Wrap(n)!);
        }
        return list;
    }

    // ---- GetElementById on tree scopes (Document, DocumentFragment, ShadowRoot) ----

    /// <summary><c>getElementById(id)</c> of a document, fragment or shadow root.</summary>
    public NodeObject? GetElementById(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Host.Wrap(Node.GetElementById(id));
    }
}

internal static class AsciiCase
{
    public static string ToLowerInvariantAscii(this string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'A' and <= 'Z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int j = 0; j < span.Length; j++)
                    {
                        char c = src[j];
                        span[j] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
                    }
                });
            }
        }
        return s;
    }

    public static string ToUpperInvariantAscii(this string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'a' and <= 'z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int j = 0; j < span.Length; j++)
                    {
                        char c = src[j];
                        span[j] = c is >= 'a' and <= 'z' ? (char)(c - 32) : c;
                    }
                });
            }
        }
        return s;
    }
}
