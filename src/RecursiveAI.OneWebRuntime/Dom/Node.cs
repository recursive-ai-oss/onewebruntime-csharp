using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;
using OneHtmlDomException = RecursiveAI.OneHtml.Mutation.DomException;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The behaviour of <c>Node</c> (DOM §4.4) over a <see cref="MutableNode"/>. One C# object exists per node for as long as the node's
/// tree is reachable (see <see cref="DomHost"/>); the class of the object is the generated class for the node's kind and name, so
/// <c>is HTMLDivElement</c> and <c>instanceof HTMLDivElement</c> agree.
/// </summary>
/// <remarks>
/// Failures the DOM Standard names throw <see cref="DomException"/> (the mutable layer's exceptions are translated at this
/// boundary). Threading: event-loop thread only.
/// </remarks>
public partial class Node
{
    internal DomHost Ctx = null!;
    internal MutableNode MNode;

    // The detached-tree links (see DomHost): objects of one detached tree keep each other alive.
    internal Node? KeptParent;
    internal List<Node>? KeptChildren;

    internal void Attach(DomHost host, MutableNode node)
    {
        Ctx = host;
        MNode = node;
    }

    internal MutableDocument Doc => Ctx.Document;

    internal override Html.CustomElementsHost? ReactionHost => Ctx?.CustomElementsIfCreated;

    internal NodeKind MKind => MNode.Kind;

    // ---- Node (DOM §4.4) ----

    /// <summary>Implements <c>nodeType</c>.</summary>
    public virtual partial ushort NodeType => (ushort)MNode.NodeType;

    /// <summary>Implements <c>nodeName</c> (DOM §4.4): the qualified name of an element (upper-cased for HTML), <c>#text</c> and the like, the target of a processing instruction.</summary>
    public virtual partial string NodeName => MNode.NodeName;

    /// <summary>Implements <c>baseURI</c>: <c>about:blank</c> until the document has a URL.</summary>
    public virtual partial string BaseURI => ((Document)Ctx.Wrap(Doc.Root)!).BaseUrl;

    /// <summary>Implements <c>isConnected</c> (shadow-including).</summary>
    public virtual partial bool IsConnected => MNode.IsConnected;

    /// <summary>Implements <c>ownerDocument</c>: null for a document.</summary>
    public virtual partial Document? OwnerDocument
    {
        get
        {
            if (MNode.Kind == NodeKind.Document)
            {
                return null;
            }
            // Template contents live in the template's arena but belong to its inert document (HTML §4.12.3).
            var owner = Doc.NodeDocumentOf(MNode);
            return ReferenceEquals(owner, Doc) ? (Document)Ctx.Wrap(Doc.Root)! : (DomHost.For(owner) ?? Ctx.CreateSibling(owner)).DocumentObject;
        }
    }

    /// <summary>Implements <c>parentNode</c>. A shadow root has none.</summary>
    public virtual partial Node? ParentNode => Ctx.Wrap(MNode.Parent);

    /// <summary>Implements <c>parentElement</c>.</summary>
    public virtual partial Element? ParentElement
    {
        get
        {
            var p = MNode.Parent;
            return !p.IsNull && p.Kind == NodeKind.Element ? (Element)Ctx.Wrap(p)! : null;
        }
    }

    private LiveNodeList? _childNodes;

    /// <summary>Implements <c>childNodes</c>: one live list per node, so <c>n.ChildNodes == n.ChildNodes</c>.</summary>
    public virtual partial NodeList ChildNodes => _childNodes ??= new LiveNodeList(this);

    /// <summary>Implements <c>firstChild</c>.</summary>
    public virtual partial Node? FirstChild => Ctx.Wrap(MNode.FirstChild);

    /// <summary>Implements <c>lastChild</c>.</summary>
    public virtual partial Node? LastChild => Ctx.Wrap(MNode.LastChild);

    /// <summary>Implements <c>previousSibling</c>.</summary>
    public virtual partial Node? PreviousSibling => Ctx.Wrap(MNode.PreviousSibling);

    /// <summary>Implements <c>nextSibling</c>.</summary>
    public virtual partial Node? NextSibling => Ctx.Wrap(MNode.NextSibling);

    /// <summary>Implements <c>hasChildNodes()</c>.</summary>
    public virtual partial bool HasChildNodes() => !MNode.FirstChild.IsNull;

    /// <summary>Implements <c>getRootNode(options)</c>.</summary>
    public virtual partial Node GetRootNode(GetRootNodeOptions? options) => Ctx.Wrap(MNode.GetRootNode(options?.Composed ?? false))!;

    /// <summary>Implements <c>nodeValue</c>: the data of character data, null otherwise.</summary>
    protected virtual partial string? NodeValueCore
    {
        get => IsCharacterData ? MNode.Data : null;
        set
        {
            if (IsCharacterData)
            {
                Run(() => MNode.SetData(value ?? string.Empty));
            }
        }
    }

    /// <summary>Implements <c>textContent</c>: null for documents and doctypes.</summary>
    protected virtual partial string? TextContentCore
    {
        get => MNode.Kind is NodeKind.Document or NodeKind.DocumentType ? null : MNode.TextContent;
        set
        {
            var text = value ?? string.Empty;
            if (IsCharacterData)
            {
                Run(() => MNode.SetData(text));
            }
            else if (MNode.Kind is NodeKind.Element or NodeKind.DocumentFragment or NodeKind.ShadowRoot)
            {
                Run((MNode, text), static s => s.MNode.SetTextContent(s.text));
            }
        }
    }

    internal bool IsCharacterData => MNode.Kind is NodeKind.Text or NodeKind.Comment or NodeKind.ProcessingInstruction;

    /// <summary>Implements <c>normalize()</c>.</summary>
    protected virtual partial void NormalizeCore() => Run(MNode.Normalize);

    /// <summary>Implements <c>cloneNode(subtree)</c> (DOM §4.4): a document is cloned into a new document with the same type and mode.</summary>
    protected virtual partial Node CloneNodeCore(bool subtree)
    {
        if (MNode.Kind == NodeKind.Document)
        {
            return Run(() =>
            {
                DomHost copy = Ctx.CreateSibling(Doc.CloneDocument(subtree), Doc.IsXmlDocument ? XMLDocument.NewXMLDocument() : null);
                copy.CopyStartedScripts(Ctx, Doc.Root, copy.Document.Root);
                return copy.DocumentObject;
            });
        }
        return Run(() => Ctx.Wrap(Ctx.CloneNode(MNode, subtree))!);
    }

    /// <summary>Implements <c>isSameNode(otherNode)</c>.</summary>
    public virtual partial bool IsSameNode(Node? otherNode) => ReferenceEquals(this, otherNode);

    /// <summary>Implements <c>contains(other)</c>: true for the node itself and its descendants (not across a shadow boundary).</summary>
    public virtual partial bool Contains(Node? other)
    {
        if (other is null || !ReferenceEquals(other.Ctx, Ctx))
        {
            return false;
        }
        return DomAlgorithms.IsInclusiveAncestor(MNode, other.MNode);
    }

    /// <summary>Implements <c>isEqualNode(otherNode)</c> (DOM §4.4 "equals"): the nodes may belong to different documents.</summary>
    public virtual partial bool IsEqualNode(Node? otherNode) => otherNode is not null and not AttrImpl && MNode.IsEqualNode(otherNode.MNode);

    /// <summary>
    /// Implements <c>compareDocumentPosition(other)</c> (DOM §4.4). Nodes of different trees or documents are ordered consistently, as
    /// the DOM asks (implementation-specific and stable for the nodes' lifetimes).
    /// </summary>
    public virtual partial ushort CompareDocumentPosition(Node other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other is AttrImpl attr ? (ushort)MNode.CompareDocumentPosition(attr.Handle) : (ushort)MNode.CompareDocumentPosition(other.MNode);
    }

    /// <summary>Implements <c>lookupPrefix(namespace)</c> (DOM §4.4 "locate a namespace prefix").</summary>
    public virtual partial string? LookupPrefix(string? @namespace) => MNode.LookupPrefix(@namespace);

    /// <summary>Implements <c>lookupNamespaceURI(prefix)</c> (DOM §4.4 "locate a namespace").</summary>
    public virtual partial string? LookupNamespaceURI(string? prefix) => MNode.LookupNamespaceUri(prefix);

    /// <summary>Implements <c>isDefaultNamespace(namespace)</c>.</summary>
    public virtual partial bool IsDefaultNamespace(string? @namespace) => MNode.IsDefaultNamespace(@namespace);

    // ---- mutation (DOM §4.2.3) ----

    /// <summary>Implements <c>insertBefore(node, child)</c> (pre-insert). A null <paramref name="child"/> appends.</summary>
    protected virtual partial Node InsertBeforeCore(Node node, Node? child)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Run((self: this, node, child), static s => s.self.Ctx.Wrap(s.self.MNode.InsertBefore(s.node.MNode, s.child is null ? default : s.child.MNode))!);
    }

    /// <summary>Implements <c>appendChild(node)</c>.</summary>
    protected virtual partial Node AppendChildCore(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Run((self: this, node), static s => s.self.Ctx.Wrap(s.self.MNode.AppendChild(s.node.MNode))!);
    }

    /// <summary>Implements <c>replaceChild(node, child)</c>.</summary>
    protected virtual partial Node ReplaceChildCore(Node node, Node child)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(child);
        return Run(() => Ctx.Wrap(MNode.ReplaceChild(node.MNode, child.MNode))!);
    }

    /// <summary>Implements <c>removeChild(child)</c>.</summary>
    protected virtual partial Node RemoveChildCore(Node child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return Run((self: this, child), static s => s.self.Ctx.Wrap(s.self.MNode.RemoveChild(s.child.MNode))!);
    }

    // ---- ParentNode / ChildNode / NonDocumentTypeChildNode helpers shared by Document, DocumentFragment, Element, CharacterData ----

    internal Element? FirstElementChildCore
    {
        get
        {
            for (var c = MNode.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    return (Element)Ctx.Wrap(c)!;
                }
            }
            return null;
        }
    }

    internal Element? LastElementChildCore
    {
        get
        {
            for (var c = MNode.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    return (Element)Ctx.Wrap(c)!;
                }
            }
            return null;
        }
    }

    internal uint ChildElementCountCore
    {
        get
        {
            uint n = 0;
            for (var c = MNode.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    n++;
                }
            }
            return n;
        }
    }

    private LiveHtmlCollection? _children;

    internal HTMLCollection ChildrenCore => _children ??= LiveHtmlCollection.ForChildren(this);

    internal Element? PreviousElementSiblingCore
    {
        get
        {
            for (var s = MNode.PreviousSibling; !s.IsNull; s = s.PreviousSibling)
            {
                if (s.Kind == NodeKind.Element)
                {
                    return (Element)Ctx.Wrap(s)!;
                }
            }
            return null;
        }
    }

    internal Element? NextElementSiblingCore
    {
        get
        {
            for (var s = MNode.NextSibling; !s.IsNull; s = s.NextSibling)
            {
                if (s.Kind == NodeKind.Element)
                {
                    return (Element)Ctx.Wrap(s)!;
                }
            }
            return null;
        }
    }

    private MutableNode ToMutable(Union<Node, string> item) =>
        item.Is1 ? item.As1().MNode : Doc.CreateTextNode(item.As2());

    // "Convert nodes into a node" (DOM §4.2.6): one node as itself, several or strings as a fragment holding them in order.
    private MutableNode ConvertNodesIntoNode(IReadOnlyList<Union<Node, string>> nodes)
    {
        if (nodes.Count == 1)
        {
            return ToMutable(nodes[0]);
        }
        var fragment = Doc.CreateDocumentFragment();
        foreach (var item in nodes)
        {
            fragment.AppendChild(ToMutable(item));
        }
        return fragment;
    }

    internal void PrependImpl(IReadOnlyList<Union<Node, string>> nodes) =>
        Run(() => MNode.InsertBefore(ConvertNodesIntoNode(nodes), MNode.FirstChild));

    internal void AppendImpl(IReadOnlyList<Union<Node, string>> nodes) =>
        Run(() => MNode.AppendChild(ConvertNodesIntoNode(nodes)));

    internal void ReplaceChildrenImpl(IReadOnlyList<Union<Node, string>> nodes) =>
        Run(() =>
        {
            var list = new MutableNode[nodes.Count];
            for (int i = 0; i < list.Length; i++)
            {
                list[i] = ToMutable(nodes[i]);
            }
            MNode.ReplaceChildren(list);
        });

    private static bool IsIn(IReadOnlyList<Union<Node, string>> list, MutableNode node)
    {
        foreach (var item in list)
        {
            if (item.Is1 && item.As1().MNode == node)
            {
                return true;
            }
        }
        return false;
    }

    // ChildNode.before (DOM §4.2.8): insert before the nearest preceding sibling that is not itself being inserted.
    internal void BeforeImpl(IReadOnlyList<Union<Node, string>> nodes)
    {
        var parent = MNode.Parent;
        if (parent.IsNull)
        {
            return;
        }
        Run(() =>
        {
            var viablePrevious = MNode.PreviousSibling;
            while (!viablePrevious.IsNull && IsIn(nodes, viablePrevious))
            {
                viablePrevious = viablePrevious.PreviousSibling;
            }
            var node = ConvertNodesIntoNode(nodes);
            var reference = viablePrevious.IsNull ? parent.FirstChild : viablePrevious.NextSibling;
            parent.InsertBefore(node, reference);
        });
    }

    internal void AfterImpl(IReadOnlyList<Union<Node, string>> nodes)
    {
        var parent = MNode.Parent;
        if (parent.IsNull)
        {
            return;
        }
        Run(() =>
        {
            var viableNext = MNode.NextSibling;
            while (!viableNext.IsNull && IsIn(nodes, viableNext))
            {
                viableNext = viableNext.NextSibling;
            }
            var node = ConvertNodesIntoNode(nodes);
            parent.InsertBefore(node, viableNext);
        });
    }

    internal void ReplaceWithImpl(IReadOnlyList<Union<Node, string>> nodes)
    {
        var parent = MNode.Parent;
        if (parent.IsNull)
        {
            return;
        }
        Run(() =>
        {
            var viableNext = MNode.NextSibling;
            while (!viableNext.IsNull && IsIn(nodes, viableNext))
            {
                viableNext = viableNext.NextSibling;
            }
            var node = ConvertNodesIntoNode(nodes);
            if (MNode.Parent == parent)
            {
                parent.ReplaceChild(node, MNode);
            }
            else
            {
                parent.InsertBefore(node, viableNext);
            }
        });
    }

    internal void RemoveImpl() => Run(MNode.Remove);

    // ---- selectors (DOM §4.2.6 and Selectors 4), matched on the live tree ----

    internal Element? QuerySelectorCore(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Run(() => (Element?)Ctx.Wrap(MNode.QuerySelector(selectors)));
    }

    internal NodeList QuerySelectorAllCore(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Run(() =>
        {
            var found = MNode.QuerySelectorAll(selectors);
            var result = new List<Node>(found.Count);
            foreach (var n in found)
            {
                result.Add(Ctx.Wrap(n)!);
            }
            return (NodeList)new StaticNodeList(result);
        });
    }

    internal bool MatchesCore(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Run((MNode, selectors), static s => s.MNode.Matches(s.selectors));
    }

    internal Element? ClosestCore(string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Run((self: this, selectors), static s => (Element?)s.self.Ctx.Wrap(s.self.MNode.Closest(s.selectors)));
    }

    internal Element? GetElementByIdCore(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return (Element?)Ctx.Wrap(MNode.GetElementById(id));
    }

    // ---- character data, for Range and the other algorithms that work on any node ----

    internal string DataImpl
    {
        get => MNode.Data;
        set => Run(() => MNode.SetData(value));
    }

    internal string SubstringDataCore(int offset, int count)
    {
        var data = MNode.Data;
        if (offset < 0 || offset > data.Length)
        {
            throw new DomException("The offset is past the end of the data.", "IndexSizeError");
        }
        return data.Substring(offset, Math.Min(Math.Max(count, 0), data.Length - offset));
    }

    internal void ReplaceDataCore(int offset, int count, string data) => Run(() => MNode.ReplaceData(offset, count, data));

    internal Node SplitTextCore(int offset) => ((Text)this).SplitText((uint)offset);

    // ---- shared plumbing ----

    /// <summary>
    /// As <see cref="Run(Action)"/>, for the algorithms that insert nodes made by the HTML or XML fragment parser: a script element they put in a document
    /// is "already started" and does not run (HTML §13.4, parsing HTML fragments).
    /// </summary>
    internal static void RunInert(Action action) => Run(() => MarkupFragments.Inert(action));

    internal static void Run(Action action)
    {
        HtmlHooks.ScriptWriteDepth++;
        try
        {
            action();
        }
        catch (OneHtmlDomException e)
        {
            throw DomException.Translate(e);
        }
        finally
        {
            HtmlHooks.ScriptWriteDepth--;
        }
    }

    /// <summary>The same as <see cref="Run{T}(Func{T})"/> with the inputs passed in <paramref name="state"/>, so a hot member makes no closure.</summary>
    internal static void Run<TState>(TState state, Action<TState> action)
    {
        HtmlHooks.ScriptWriteDepth++;
        try
        {
            action(state);
        }
        catch (OneHtmlDomException e)
        {
            throw DomException.Translate(e);
        }
        finally
        {
            HtmlHooks.ScriptWriteDepth--;
        }
    }

    internal static T Run<TState, T>(TState state, Func<TState, T> func)
    {
        HtmlHooks.ScriptWriteDepth++;
        try
        {
            return func(state);
        }
        catch (OneHtmlDomException e)
        {
            throw DomException.Translate(e);
        }
        finally
        {
            HtmlHooks.ScriptWriteDepth--;
        }
    }

    internal static T Run<T>(Func<T> func)
    {
        HtmlHooks.ScriptWriteDepth++;
        try
        {
            return func();
        }
        catch (OneHtmlDomException e)
        {
            throw DomException.Translate(e);
        }
        finally
        {
            HtmlHooks.ScriptWriteDepth--;
        }
    }
}
