using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using OneHtmlDomException = RecursiveAI.OneHtml.Mutation.DomException;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>An argument that is a node or a string, as in the DOM's <c>(Node or DOMString)</c> variadics (<c>append</c>, <c>before</c>, …).</summary>
internal readonly struct NodeOrString
{
    private readonly NodeObject? _node;
    private readonly string? _text;

    public NodeOrString(NodeObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        _node = node;
        _text = null;
    }

    public NodeOrString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _node = null;
        _text = text;
    }

    public NodeObject? Node => _node;

    public string? Text => _text;

    public static implicit operator NodeOrString(NodeObject node) => new(node);

    public static implicit operator NodeOrString(string text) => new(text);
}

/// <summary>
/// The platform object of one DOM node: the one C# object for a <see cref="MutableNode"/>. It carries the behaviour of every node
/// interface (Node, ParentNode, ChildNode, Element, Document, ShadowRoot, CharacterData, Text, Slottable, the slot and template
/// bits of HTML) because the mutable layer's node kinds share one representation; the generated typed classes forward to these members.
/// </summary>
/// <remarks>
/// <para>Members that do not apply to the node's kind (<c>GetAttribute</c> on a text node) follow the interface split: they are
/// never reachable from the generated surface, and calling them here throws <see cref="InvalidOperationException"/>.</para>
/// <para>Failures the DOM Standard names throw <see cref="WebDomException"/> with the DOM name and legacy code; the mutable layer's own
/// exceptions are translated at this boundary.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
internal sealed partial class NodeObject : PlatformObject
{
    internal NodeObject(DomHost host, MutableNode node)
    {
        Host = host;
        Node = node;
    }

    /// <summary>The document behaviour this object belongs to.</summary>
    public DomHost Host { get; }

    /// <summary>The node it stands for. Stale after the node's tree was released, which only happens when nothing references the object.</summary>
    public MutableNode Node { get; }

    // The detached-tree links (see DomHost).
    internal NodeObject? KeptParent;
    internal List<NodeObject>? KeptChildren;

    private MutableDocument Doc => Host.Document;

    /// <summary>Which node interface the object has.</summary>
    public NodeKind Kind => Node.Kind;

    // ---- Node (DOM §4.4) ----

    /// <summary><c>Node.nodeType</c>.</summary>
    public int NodeType => Node.Kind switch
    {
        NodeKind.Element => 1,
        NodeKind.Text => 3,
        NodeKind.ProcessingInstruction => 7,
        NodeKind.Comment => 8,
        NodeKind.Document => 9,
        NodeKind.DocumentType => 10,
        _ => 11,
    };

    /// <summary><c>Node.nodeName</c>: the upper-cased tag name of an HTML element, the local name of other elements, or the fixed names of the other kinds.</summary>
    public string NodeName => Node.Kind switch
    {
        NodeKind.Element => TagName,
        NodeKind.Text => "#text",
        NodeKind.Comment => "#comment",
        NodeKind.Document => "#document",
        NodeKind.DocumentType or NodeKind.ProcessingInstruction => Node.LocalName,
        _ => "#document-fragment",
    };

    /// <summary><c>Node.isConnected</c> (shadow-including).</summary>
    public bool IsConnected => Node.IsConnected;

    /// <summary><c>Node.ownerDocument</c>: null for a document.</summary>
    public NodeObject? OwnerDocument => Node.Kind == NodeKind.Document ? null : Host.Wrap(Doc.Root);

    /// <summary><c>Node.parentNode</c>. A shadow root has none.</summary>
    public NodeObject? ParentNode => Host.Wrap(Node.Parent);

    /// <summary><c>Node.parentElement</c>.</summary>
    public NodeObject? ParentElement
    {
        get
        {
            var p = Node.Parent;
            return !p.IsNull && p.Kind == NodeKind.Element ? Host.Wrap(p) : null;
        }
    }

    /// <summary><c>Node.firstChild</c>.</summary>
    public NodeObject? FirstChild => Host.Wrap(Node.FirstChild);

    /// <summary><c>Node.lastChild</c>.</summary>
    public NodeObject? LastChild => Host.Wrap(Node.LastChild);

    /// <summary><c>Node.previousSibling</c>.</summary>
    public NodeObject? PreviousSibling => Host.Wrap(Node.PreviousSibling);

    /// <summary><c>Node.nextSibling</c>.</summary>
    public NodeObject? NextSibling => Host.Wrap(Node.NextSibling);

    /// <summary><c>Node.hasChildNodes()</c>.</summary>
    public bool HasChildNodes() => !Node.FirstChild.IsNull;

    /// <summary><c>Node.childNodes</c>: one live list per node, so <c>n.childNodes === n.childNodes</c>.</summary>
    public LiveNodeList ChildNodes => _childNodes ??= new LiveNodeList(this);

    private LiveNodeList? _childNodes;

    /// <summary><c>Node.getRootNode()</c>.</summary>
    public NodeObject GetRootNode(bool composed = false) => Host.Wrap(Node.GetRootNode(composed))!;

    /// <summary><c>Node.nodeValue</c>: the data of character data and attribute-like nodes, null otherwise.</summary>
    public string? NodeValue
    {
        get => IsCharacterData ? Node.Data : null;
        set
        {
            if (IsCharacterData)
            {
                Data = value ?? string.Empty;
            }
        }
    }

    /// <summary><c>Node.textContent</c>: null for documents and doctypes (DOM §4.4).</summary>
    public string? TextContent
    {
        get => Node.Kind is NodeKind.Document or NodeKind.DocumentType ? null : Node.TextContent;
        set
        {
            var text = value ?? string.Empty;
            if (IsCharacterData)
            {
                Data = text;
            }
            else if (Node.Kind is NodeKind.Element or NodeKind.DocumentFragment or NodeKind.ShadowRoot)
            {
                Run(() => Node.SetTextContent(text));
            }
        }
    }

    /// <summary><c>Node.normalize()</c>.</summary>
    public void Normalize() => Run(Node.Normalize);

    /// <summary><c>Node.cloneNode(deep)</c>. Cloning a document is not supported yet.</summary>
    /// <exception cref="WebDomException"><c>NotSupportedError</c> for a document.</exception>
    public NodeObject CloneNode(bool deep = false)
    {
        if (Node.Kind == NodeKind.Document)
        {
            throw new WebDomException("Cloning a document is not supported.", "NotSupportedError");
        }
        return Run(() => Host.Wrap(Doc.CloneNode(Node, deep))!);
    }

    /// <summary><c>Node.isSameNode(other)</c>.</summary>
    public bool IsSameNode(NodeObject? other) => ReferenceEquals(this, other);

    /// <summary><c>Node.contains(other)</c>: true for the node itself and its descendants (not across a shadow boundary).</summary>
    public bool Contains(NodeObject? other)
    {
        if (other is null || !ReferenceEquals(other.Host, Host))
        {
            return false;
        }
        for (var n = other.Node; !n.IsNull; n = n.Parent)
        {
            if (n == Node)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary><c>Node.isEqualNode(other)</c> (DOM §4.4 "equals").</summary>
    public bool IsEqualNode(NodeObject? other) => other is not null && Equal(Node, other.Node);

    private static bool Equal(MutableNode a, MutableNode b)
    {
        if (a.Kind != b.Kind)
        {
            return false;
        }
        switch (a.Kind)
        {
            case NodeKind.Element:
                if (a.Namespace != b.Namespace || a.LocalName != b.LocalName || a.Attributes.Count != b.Attributes.Count)
                {
                    return false;
                }
                foreach (var attr in a.Attributes)
                {
                    bool found = false;
                    foreach (var other in b.Attributes)
                    {
                        if (other.Namespace == attr.Namespace && other.LocalName == attr.LocalName)
                        {
                            found = other.Value == attr.Value;
                            break;
                        }
                    }
                    if (!found)
                    {
                        return false;
                    }
                }
                break;
            case NodeKind.Text or NodeKind.Comment or NodeKind.ProcessingInstruction:
                if (a.Data != b.Data || a.LocalName != b.LocalName)
                {
                    return false;
                }
                break;
            case NodeKind.DocumentType:
                if (a.LocalName != b.LocalName)
                {
                    return false;
                }
                break;
        }
        var ca = a.FirstChild;
        var cb = b.FirstChild;
        while (!ca.IsNull && !cb.IsNull)
        {
            if (!Equal(ca, cb))
            {
                return false;
            }
            ca = ca.NextSibling;
            cb = cb.NextSibling;
        }
        return ca.IsNull && cb.IsNull;
    }

    /// <summary>Bits of <c>compareDocumentPosition</c> (DOM §4.4).</summary>
    public const int DocumentPositionDisconnected = 1, DocumentPositionPreceding = 2, DocumentPositionFollowing = 4,
        DocumentPositionContains = 8, DocumentPositionContainedBy = 16, DocumentPositionImplementationSpecific = 32;

    /// <summary>
    /// <c>Node.compareDocumentPosition(other)</c>. Nodes of different trees are ordered consistently by node key, as the DOM asks
    /// (implementation-specific and stable for the nodes' lifetimes).
    /// </summary>
    public int CompareDocumentPosition(NodeObject other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(this, other))
        {
            return 0;
        }
        var a = other.Node; // node1 in the spec is `other`, node2 is this.
        var b = Node;
        if (!ReferenceEquals(other.Host, Host) || RootOf(a) != RootOf(b))
        {
            bool aFirst = !ReferenceEquals(other.Host, Host) ? false : a.Key < b.Key;
            return DocumentPositionDisconnected | DocumentPositionImplementationSpecific | (aFirst ? DocumentPositionPreceding : DocumentPositionFollowing);
        }
        if (IsAncestor(a, b))
        {
            return DocumentPositionContains | DocumentPositionPreceding;
        }
        if (IsAncestor(b, a))
        {
            return DocumentPositionContainedBy | DocumentPositionFollowing;
        }
        return Precedes(a, b) ? DocumentPositionPreceding : DocumentPositionFollowing;
    }

    private static MutableNode RootOf(MutableNode n)
    {
        while (!n.Parent.IsNull)
        {
            n = n.Parent;
        }
        return n;
    }

    private static bool IsAncestor(MutableNode ancestor, MutableNode node)
    {
        for (var p = node.Parent; !p.IsNull; p = p.Parent)
        {
            if (p == ancestor)
            {
                return true;
            }
        }
        return false;
    }

    // True when `a` comes before `b` in tree order; both are in one tree and neither contains the other.
    private static bool Precedes(MutableNode a, MutableNode b)
    {
        var pa = new List<MutableNode>();
        var pb = new List<MutableNode>();
        for (var n = a; !n.IsNull; n = n.Parent)
        {
            pa.Add(n);
        }
        for (var n = b; !n.IsNull; n = n.Parent)
        {
            pb.Add(n);
        }
        int i = pa.Count - 1, j = pb.Count - 1;
        while (i > 0 && j > 0 && pa[i - 1] == pb[j - 1])
        {
            i--;
            j--;
        }
        // pa[i] and pb[j] are siblings under the nearest common ancestor.
        for (var s = pa[i].NextSibling; !s.IsNull; s = s.NextSibling)
        {
            if (s == pb[j])
            {
                return true;
            }
        }
        return false;
    }

    // ---- mutation (DOM §4.2.3) ----

    /// <summary><c>Node.insertBefore(node, child)</c> (pre-insert). A null <paramref name="child"/> appends.</summary>
    public NodeObject InsertBefore(NodeObject node, NodeObject? child)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Run(() => Host.Wrap(Node.InsertBefore(node.Node, child is null ? default : child.Node))!);
    }

    /// <summary><c>Node.appendChild(node)</c>.</summary>
    public NodeObject AppendChild(NodeObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Run(() => Host.Wrap(Node.AppendChild(node.Node))!);
    }

    /// <summary><c>Node.replaceChild(node, child)</c>.</summary>
    public NodeObject ReplaceChild(NodeObject node, NodeObject child)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(child);
        return Run(() => Host.Wrap(Node.ReplaceChild(node.Node, child.Node))!);
    }

    /// <summary><c>Node.removeChild(child)</c>.</summary>
    public NodeObject RemoveChild(NodeObject child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return Run(() => Host.Wrap(Node.RemoveChild(child.Node))!);
    }

    // ---- ParentNode (DOM §4.2.6) ----

    /// <summary><c>ParentNode.children</c>: the live collection of element children.</summary>
    public LiveHtmlCollection Children => _children ??= LiveHtmlCollection.ForChildren(this);

    private LiveHtmlCollection? _children;

    /// <summary><c>ParentNode.firstElementChild</c>.</summary>
    public NodeObject? FirstElementChild
    {
        get
        {
            for (var c = Node.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    return Host.Wrap(c);
                }
            }
            return null;
        }
    }

    /// <summary><c>ParentNode.lastElementChild</c>.</summary>
    public NodeObject? LastElementChild
    {
        get
        {
            for (var c = Node.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    return Host.Wrap(c);
                }
            }
            return null;
        }
    }

    /// <summary><c>ParentNode.childElementCount</c>.</summary>
    public int ChildElementCount
    {
        get
        {
            int n = 0;
            for (var c = Node.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == NodeKind.Element)
                {
                    n++;
                }
            }
            return n;
        }
    }

    /// <summary>"Convert nodes into a node" (DOM §4.2.6): one node as itself, several or strings as a fragment holding them in order.</summary>
    private MutableNode ConvertNodesIntoNode(ReadOnlySpan<NodeOrString> nodes)
    {
        if (nodes.Length == 1)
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

    private MutableNode ToMutable(NodeOrString item) =>
        item.Node is { } n ? n.Node : Doc.CreateTextNode(item.Text ?? string.Empty);

    /// <summary><c>ParentNode.prepend(...nodes)</c>.</summary>
    public void Prepend(params ReadOnlySpan<NodeOrString> nodes)
    {
        var args = nodes.ToArray();
        Run(() => Node.InsertBefore(ConvertNodesIntoNode(args), Node.FirstChild));
    }

    /// <summary><c>ParentNode.append(...nodes)</c>.</summary>
    public void Append(params ReadOnlySpan<NodeOrString> nodes)
    {
        var args = nodes.ToArray();
        Run(() => Node.AppendChild(ConvertNodesIntoNode(args)));
    }

    /// <summary><c>ParentNode.replaceChildren(...nodes)</c>.</summary>
    public void ReplaceChildren(params ReadOnlySpan<NodeOrString> nodes)
    {
        var args = nodes.ToArray();
        Run(() =>
        {
            var list = new MutableNode[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                list[i] = ToMutable(args[i]);
            }
            Node.ReplaceChildren(list);
        });
    }

    // ---- ChildNode (DOM §4.2.8) ----

    /// <summary><c>ChildNode.before(...nodes)</c>.</summary>
    public void Before(params ReadOnlySpan<NodeOrString> nodes)
    {
        var parent = Node.Parent;
        if (parent.IsNull)
        {
            return;
        }
        var args = nodes.ToArray();
        Run(() =>
        {
            var viablePrevious = Node.PreviousSibling;
            while (!viablePrevious.IsNull && Contains(args, viablePrevious))
            {
                viablePrevious = viablePrevious.PreviousSibling;
            }
            var node = ConvertNodesIntoNode(args);
            var reference = viablePrevious.IsNull ? parent.FirstChild : viablePrevious.NextSibling;
            parent.InsertBefore(node, reference);
        });
    }

    /// <summary><c>ChildNode.after(...nodes)</c>.</summary>
    public void After(params ReadOnlySpan<NodeOrString> nodes)
    {
        var parent = Node.Parent;
        if (parent.IsNull)
        {
            return;
        }
        var args = nodes.ToArray();
        Run(() =>
        {
            var viableNext = Node.NextSibling;
            while (!viableNext.IsNull && Contains(args, viableNext))
            {
                viableNext = viableNext.NextSibling;
            }
            var node = ConvertNodesIntoNode(args);
            parent.InsertBefore(node, viableNext);
        });
    }

    /// <summary><c>ChildNode.replaceWith(...nodes)</c>.</summary>
    public void ReplaceWith(params ReadOnlySpan<NodeOrString> nodes)
    {
        var parent = Node.Parent;
        if (parent.IsNull)
        {
            return;
        }
        var args = nodes.ToArray();
        Run(() =>
        {
            var viableNext = Node.NextSibling;
            while (!viableNext.IsNull && Contains(args, viableNext))
            {
                viableNext = viableNext.NextSibling;
            }
            var node = ConvertNodesIntoNode(args);
            if (Node.Parent == parent)
            {
                parent.ReplaceChild(node, Node);
            }
            else
            {
                parent.InsertBefore(node, viableNext);
            }
        });
    }

    /// <summary><c>ChildNode.remove()</c>.</summary>
    public void Remove() => Run(Node.Remove);

    private static bool Contains(NodeOrString[] list, MutableNode node)
    {
        foreach (var item in list)
        {
            if (item.Node is { } n && n.Node == node)
            {
                return true;
            }
        }
        return false;
    }

    // ---- NonDocumentTypeChildNode (DOM §4.2.7) ----

    /// <summary><c>previousElementSibling</c>.</summary>
    public NodeObject? PreviousElementSibling
    {
        get
        {
            for (var s = Node.PreviousSibling; !s.IsNull; s = s.PreviousSibling)
            {
                if (s.Kind == NodeKind.Element)
                {
                    return Host.Wrap(s);
                }
            }
            return null;
        }
    }

    /// <summary><c>nextElementSibling</c>.</summary>
    public NodeObject? NextElementSibling
    {
        get
        {
            for (var s = Node.NextSibling; !s.IsNull; s = s.NextSibling)
            {
                if (s.Kind == NodeKind.Element)
                {
                    return Host.Wrap(s);
                }
            }
            return null;
        }
    }

    // ---- CharacterData and Text (DOM §4.10, §4.11) ----

    private bool IsCharacterData => Node.Kind is NodeKind.Text or NodeKind.Comment or NodeKind.ProcessingInstruction;

    /// <summary><c>CharacterData.data</c>.</summary>
    public string Data
    {
        get => Node.Data;
        set => Run(() => Node.SetData(value ?? string.Empty));
    }

    /// <summary><c>CharacterData.length</c>, in UTF-16 code units.</summary>
    public int Length => Node.Data.Length;

    /// <summary><c>CharacterData.substringData(offset, count)</c>.</summary>
    /// <exception cref="WebDomException"><c>IndexSizeError</c> when <paramref name="offset"/> is past the end.</exception>
    public string SubstringData(int offset, int count)
    {
        var data = Node.Data;
        if (offset < 0 || offset > data.Length)
        {
            throw new WebDomException("The offset is past the end of the data.", "IndexSizeError");
        }
        return data.Substring(offset, Math.Min(Math.Max(count, 0), data.Length - offset));
    }

    /// <summary><c>CharacterData.appendData(data)</c>.</summary>
    public void AppendData(string data) => Run(() => Node.AppendData(data));

    /// <summary><c>CharacterData.insertData(offset, data)</c>.</summary>
    public void InsertData(int offset, string data) => Run(() => Node.InsertData(offset, data));

    /// <summary><c>CharacterData.deleteData(offset, count)</c>.</summary>
    public void DeleteData(int offset, int count) => Run(() => Node.DeleteData(offset, count));

    /// <summary><c>CharacterData.replaceData(offset, count, data)</c>.</summary>
    public void ReplaceData(int offset, int count, string data) => Run(() => Node.ReplaceData(offset, count, data));

    /// <summary><c>Text.wholeText</c>: the data of the contiguous text nodes around this one.</summary>
    public string WholeText
    {
        get
        {
            var first = Node;
            while (first.PreviousSibling is { IsNull: false } p && p.Kind == NodeKind.Text)
            {
                first = p;
            }
            var sb = new System.Text.StringBuilder();
            for (var n = first; !n.IsNull && n.Kind == NodeKind.Text; n = n.NextSibling)
            {
                sb.Append(n.Data);
            }
            return sb.ToString();
        }
    }

    /// <summary><c>Text.splitText(offset)</c> (DOM §4.11 "split a Text node"). Live ranges are not adjusted: the mutable layer has none yet.</summary>
    /// <exception cref="WebDomException"><c>IndexSizeError</c> when <paramref name="offset"/> is past the end.</exception>
    public NodeObject SplitText(int offset)
    {
        var data = Node.Data;
        if (offset < 0 || offset > data.Length)
        {
            throw new WebDomException("The offset is past the end of the data.", "IndexSizeError");
        }
        return Run(() =>
        {
            var tail = Doc.CreateTextNode(data.Substring(offset));
            var parent = Node.Parent;
            if (!parent.IsNull)
            {
                parent.InsertBefore(tail, Node.NextSibling);
            }
            Node.ReplaceData(offset, data.Length - offset, string.Empty);
            return Host.Wrap(tail)!;
        });
    }

    // ---- shared plumbing ----

    internal static void Run(Action action)
    {
        try
        {
            action();
        }
        catch (OneHtmlDomException e)
        {
            throw WebDomException.Translate(e);
        }
    }

    internal static T Run<T>(Func<T> func)
    {
        try
        {
            return func();
        }
        catch (OneHtmlDomException e)
        {
            throw WebDomException.Translate(e);
        }
    }

    private void RequireKind(bool ok, string member)
    {
        if (!ok)
        {
            throw new InvalidOperationException(member + " does not apply to a " + Node.Kind + " node.");
        }
    }
}
