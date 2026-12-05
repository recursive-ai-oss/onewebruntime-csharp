using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary><c>AbstractRange</c> data of a <c>StaticRange</c> (DOM §5.3): four values that never change after construction.</summary>
internal sealed class StaticRangeObject : PlatformObject
{
    /// <summary><c>new StaticRange(init)</c>.</summary>
    /// <exception cref="WebDomException"><c>InvalidNodeTypeError</c> when a container is a document type.</exception>
    public StaticRangeObject(NodeObject startContainer, int startOffset, NodeObject endContainer, int endOffset)
    {
        ArgumentNullException.ThrowIfNull(startContainer);
        ArgumentNullException.ThrowIfNull(endContainer);
        if (startContainer.Kind == NodeKind.DocumentType || endContainer.Kind == NodeKind.DocumentType)
        {
            throw new WebDomException("A static range cannot start or end in a document type.", "InvalidNodeTypeError");
        }
        StartContainer = startContainer;
        StartOffset = startOffset;
        EndContainer = endContainer;
        EndOffset = endOffset;
    }

    /// <summary><c>startContainer</c>.</summary>
    public NodeObject StartContainer { get; }

    /// <summary><c>startOffset</c>.</summary>
    public int StartOffset { get; }

    /// <summary><c>endContainer</c>.</summary>
    public NodeObject EndContainer { get; }

    /// <summary><c>endOffset</c>.</summary>
    public int EndOffset { get; }

    /// <summary><c>collapsed</c>.</summary>
    public bool Collapsed => ReferenceEquals(StartContainer, EndContainer) && StartOffset == EndOffset;
}

/// <summary>
/// A <c>Range</c> (DOM §5.2): a live range whose boundary points follow insertions and removals through the document's live tracker.
/// A boundary point keeps its container's object alive, so a range in a detached tree keeps the tree.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class RangeObject : PlatformObject
{
    private NodeObject _startNode;
    private int _startOffset;
    private NodeObject _endNode;
    private int _endOffset;

    /// <summary><c>new Range()</c> / <c>document.createRange()</c>: collapsed at (document, 0).</summary>
    internal RangeObject(NodeObject document)
    {
        _startNode = _endNode = document.Host.Wrap(document.Host.Document.Root)!;
        Host.Tracker.Track(_startNode.Node);
        Host.Tracker.Add(this);
    }

    // A temporary range of an algorithm (DOM §5.2 "extract"): not followed by the tracker.
    private RangeObject(NodeObject sn, int so, NodeObject en, int eo)
    {
        _startNode = sn;
        _startOffset = so;
        _endNode = en;
        _endOffset = eo;
    }

    private DomHost Host => _startNode.Host;

    /// <summary><c>startContainer</c>.</summary>
    public NodeObject StartContainer => _startNode;

    /// <summary><c>startOffset</c>.</summary>
    public int StartOffset => _startOffset;

    /// <summary><c>endContainer</c>.</summary>
    public NodeObject EndContainer => _endNode;

    /// <summary><c>endOffset</c>.</summary>
    public int EndOffset => _endOffset;

    /// <summary><c>collapsed</c>.</summary>
    public bool Collapsed => ReferenceEquals(_startNode, _endNode) && _startOffset == _endOffset;

    /// <summary><c>commonAncestorContainer</c>.</summary>
    public NodeObject CommonAncestorContainer
    {
        get
        {
            var c = _startNode.Node;
            while (!DomAlgorithms.IsInclusiveAncestor(c, _endNode.Node))
            {
                c = c.Parent;
            }
            return Host.Wrap(c)!;
        }
    }

    /// <summary><c>Range.START_TO_START</c> and its siblings.</summary>
    public const int StartToStart = 0, StartToEnd = 1, EndToEnd = 2, EndToStart = 3;

    private MutableNode RangeRoot => DomAlgorithms.Root(_startNode.Node);

    // ---- boundary points (DOM §5.2) ----

    // Position of a boundary point relative to another: -1 before, 0 equal, 1 after.
    private static int Position(MutableNode nodeA, int offsetA, MutableNode nodeB, int offsetB)
    {
        if (nodeA == nodeB)
        {
            return offsetA.CompareTo(offsetB);
        }
        if (DomAlgorithms.CompareTreeOrder(nodeB, nodeA) < 0)
        {
            return Position(nodeB, offsetB, nodeA, offsetA) < 0 ? 1 : -1;
        }
        if (DomAlgorithms.IsInclusiveAncestor(nodeA, nodeB))
        {
            var child = nodeB;
            while (child.Parent != nodeA)
            {
                child = child.Parent;
            }
            if (DomAlgorithms.Index(child) < offsetA)
            {
                return 1;
            }
        }
        return -1;
    }

    private static void ValidateBoundary(NodeObject node, int offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind == NodeKind.DocumentType)
        {
            throw new WebDomException("A range boundary cannot be in a document type.", "InvalidNodeTypeError");
        }
        if (offset < 0 || offset > DomAlgorithms.Length(node.Node))
        {
            throw new WebDomException("The offset " + offset + " is past the end of the node.", "IndexSizeError");
        }
    }

    private void Place(bool isStart, NodeObject node, int offset)
    {
        Host.Tracker.Track(node.Node);
        if (isStart)
        {
            if (DomAlgorithms.Root(node.Node) != RangeRoot || Position(node.Node, offset, _endNode.Node, _endOffset) > 0)
            {
                _endNode = node;
                _endOffset = offset;
            }
            _startNode = node;
            _startOffset = offset;
        }
        else
        {
            if (DomAlgorithms.Root(node.Node) != RangeRoot || Position(node.Node, offset, _startNode.Node, _startOffset) < 0)
            {
                _startNode = node;
                _startOffset = offset;
            }
            _endNode = node;
            _endOffset = offset;
        }
    }

    /// <summary><c>setStart(node, offset)</c>.</summary>
    public void SetStart(NodeObject node, int offset)
    {
        ValidateBoundary(node, offset);
        Place(true, node, offset);
    }

    /// <summary><c>setEnd(node, offset)</c>.</summary>
    public void SetEnd(NodeObject node, int offset)
    {
        ValidateBoundary(node, offset);
        Place(false, node, offset);
    }

    private (NodeObject Parent, int Index) Beside(NodeObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var parent = node.Node.Parent;
        if (parent.IsNull)
        {
            throw new WebDomException("The node has no parent.", "InvalidNodeTypeError");
        }
        return (Host.Wrap(parent)!, DomAlgorithms.Index(node.Node));
    }

    /// <summary><c>setStartBefore(node)</c>.</summary>
    public void SetStartBefore(NodeObject node)
    {
        var (p, i) = Beside(node);
        Place(true, p, i);
    }

    /// <summary><c>setStartAfter(node)</c>.</summary>
    public void SetStartAfter(NodeObject node)
    {
        var (p, i) = Beside(node);
        Place(true, p, i + 1);
    }

    /// <summary><c>setEndBefore(node)</c>.</summary>
    public void SetEndBefore(NodeObject node)
    {
        var (p, i) = Beside(node);
        Place(false, p, i);
    }

    /// <summary><c>setEndAfter(node)</c>.</summary>
    public void SetEndAfter(NodeObject node)
    {
        var (p, i) = Beside(node);
        Place(false, p, i + 1);
    }

    /// <summary><c>collapse(toStart)</c>.</summary>
    public void Collapse(bool toStart = false)
    {
        if (toStart)
        {
            _endNode = _startNode;
            _endOffset = _startOffset;
        }
        else
        {
            _startNode = _endNode;
            _startOffset = _endOffset;
        }
    }

    /// <summary><c>selectNode(node)</c>.</summary>
    public void SelectNode(NodeObject node)
    {
        var (p, i) = Beside(node);
        Host.Tracker.Track(p.Node);
        _startNode = _endNode = p;
        _startOffset = i;
        _endOffset = i + 1;
    }

    /// <summary><c>selectNodeContents(node)</c>.</summary>
    public void SelectNodeContents(NodeObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind == NodeKind.DocumentType)
        {
            throw new WebDomException("A range cannot select the contents of a document type.", "InvalidNodeTypeError");
        }
        Host.Tracker.Track(node.Node);
        _startNode = _endNode = node;
        _startOffset = 0;
        _endOffset = DomAlgorithms.Length(node.Node);
    }

    /// <summary><c>compareBoundaryPoints(how, sourceRange)</c>.</summary>
    /// <exception cref="WebDomException"><c>NotSupportedError</c> for an unknown <paramref name="how"/>, <c>WrongDocumentError</c> for ranges in different trees.</exception>
    public int CompareBoundaryPoints(int how, RangeObject sourceRange)
    {
        ArgumentNullException.ThrowIfNull(sourceRange);
        if (how is < 0 or > 3)
        {
            throw new WebDomException("'how' must be 0, 1, 2 or 3.", "NotSupportedError");
        }
        if (RangeRoot != sourceRange.RangeRoot)
        {
            throw new WebDomException("The ranges are in different trees.", "WrongDocumentError");
        }
        (MutableNode n, int o) = how switch
        {
            StartToStart => (_startNode.Node, _startOffset),
            StartToEnd => (_endNode.Node, _endOffset),
            EndToEnd => (_endNode.Node, _endOffset),
            _ => (_startNode.Node, _startOffset),
        };
        (MutableNode sn, int so) = how switch
        {
            StartToStart or StartToEnd => (sourceRange._startNode.Node, sourceRange._startOffset),
            _ => (sourceRange._endNode.Node, sourceRange._endOffset),
        };
        return Position(n, o, sn, so);
    }

    /// <summary><c>isPointInRange(node, offset)</c>.</summary>
    public bool IsPointInRange(NodeObject node, int offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (DomAlgorithms.Root(node.Node) != RangeRoot)
        {
            return false;
        }
        ValidateBoundary(node, offset);
        return Position(node.Node, offset, _startNode.Node, _startOffset) >= 0 && Position(node.Node, offset, _endNode.Node, _endOffset) <= 0;
    }

    /// <summary><c>comparePoint(node, offset)</c>: -1 before the range, 0 inside, 1 after.</summary>
    public int ComparePoint(NodeObject node, int offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (DomAlgorithms.Root(node.Node) != RangeRoot)
        {
            throw new WebDomException("The node is in a different tree.", "WrongDocumentError");
        }
        ValidateBoundary(node, offset);
        if (Position(node.Node, offset, _startNode.Node, _startOffset) < 0)
        {
            return -1;
        }
        return Position(node.Node, offset, _endNode.Node, _endOffset) > 0 ? 1 : 0;
    }

    /// <summary><c>intersectsNode(node)</c>.</summary>
    public bool IntersectsNode(NodeObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (DomAlgorithms.Root(node.Node) != RangeRoot)
        {
            return false;
        }
        var parent = node.Node.Parent;
        if (parent.IsNull)
        {
            return true;
        }
        int offset = DomAlgorithms.Index(node.Node);
        return Position(parent, offset, _endNode.Node, _endOffset) < 0 && Position(parent, offset + 1, _startNode.Node, _startOffset) > 0;
    }

    /// <summary><c>cloneRange()</c>.</summary>
    public RangeObject CloneRange()
    {
        var r = new RangeObject(_startNode, _startOffset, _endNode, _endOffset);
        Host.Tracker.Add(r);
        return r;
    }

    /// <summary><c>detach()</c>: does nothing, as the DOM says.</summary>
    public static void Detach()
    {
    }

    // ---- contents (DOM §5.2) ----

    private bool Contained(MutableNode node) =>
        DomAlgorithms.Root(node) == RangeRoot
        && Position(node, 0, _startNode.Node, _startOffset) > 0
        && Position(node, DomAlgorithms.Length(node), _endNode.Node, _endOffset) < 0;

    private bool PartiallyContained(MutableNode node) =>
        DomAlgorithms.IsInclusiveAncestor(node, _startNode.Node) != DomAlgorithms.IsInclusiveAncestor(node, _endNode.Node);

    private NodeObject Wrap(MutableNode n) => Host.Wrap(n)!;

    private NodeObject NewFragment() => _startNode.CreateDocumentFragment();

    /// <summary><c>cloneContents()</c>.</summary>
    /// <exception cref="WebDomException"><c>HierarchyRequestError</c> when a document type is contained.</exception>
    public NodeObject CloneContents()
    {
        var fragment = NewFragment();
        if (Collapsed)
        {
            return fragment;
        }
        var sn = _startNode;
        var en = _endNode;
        int so = _startOffset, eo = _endOffset;
        if (sn == en && DomAlgorithms.IsCharacterData(sn.Node))
        {
            var clone = sn.CloneNode();
            clone.Data = sn.SubstringData(so, eo - so);
            fragment.AppendChild(clone);
            return fragment;
        }
        var (firstPartial, lastPartial, contained, _, _) = Analyze(sn.Node, en.Node);
        if (!firstPartial.IsNull)
        {
            if (DomAlgorithms.IsCharacterData(firstPartial))
            {
                var clone = sn.CloneNode();
                clone.Data = sn.SubstringData(so, DomAlgorithms.Length(sn.Node) - so);
                fragment.AppendChild(clone);
            }
            else
            {
                var clone = Wrap(firstPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new RangeObject(sn, so, Wrap(firstPartial), DomAlgorithms.Length(firstPartial));
                clone.AppendChild(sub.CloneContents());
            }
        }
        foreach (var child in contained)
        {
            fragment.AppendChild(Wrap(child).CloneNode(deep: true));
        }
        if (!lastPartial.IsNull)
        {
            if (DomAlgorithms.IsCharacterData(lastPartial))
            {
                var clone = en.CloneNode();
                clone.Data = en.SubstringData(0, eo);
                fragment.AppendChild(clone);
            }
            else
            {
                var clone = Wrap(lastPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new RangeObject(Wrap(lastPartial), 0, en, eo);
                clone.AppendChild(sub.CloneContents());
            }
        }
        return fragment;
    }

    // Steps 5-9 shared by extract and clone: the first and last partially contained children of the common ancestor and the
    // contained children, and (for extract) the new boundary point.
    private (MutableNode FirstPartial, MutableNode LastPartial, List<MutableNode> Contained, MutableNode NewNode, int NewOffset) Analyze(MutableNode sn, MutableNode en)
    {
        var common = sn;
        while (!DomAlgorithms.IsInclusiveAncestor(common, en))
        {
            common = common.Parent;
        }
        MutableNode first = default, last = default;
        if (!DomAlgorithms.IsInclusiveAncestor(sn, en))
        {
            for (var c = common.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (PartiallyContained(c))
                {
                    first = c;
                    break;
                }
            }
        }
        if (!DomAlgorithms.IsInclusiveAncestor(en, sn))
        {
            for (var c = common.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                if (PartiallyContained(c))
                {
                    last = c;
                    break;
                }
            }
        }
        var contained = new List<MutableNode>();
        for (var c = common.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (Contained(c))
            {
                if (c.Kind == NodeKind.DocumentType)
                {
                    throw new WebDomException("The range contains a document type.", "HierarchyRequestError");
                }
                contained.Add(c);
            }
        }
        MutableNode newNode;
        int newOffset;
        if (DomAlgorithms.IsInclusiveAncestor(sn, en))
        {
            newNode = sn;
            newOffset = _startOffset;
        }
        else
        {
            var reference = sn;
            while (!reference.Parent.IsNull && !DomAlgorithms.IsInclusiveAncestor(reference.Parent, en))
            {
                reference = reference.Parent;
            }
            newNode = reference.Parent;
            newOffset = DomAlgorithms.Index(reference) + 1;
        }
        return (first, last, contained, newNode, newOffset);
    }

    /// <summary><c>extractContents()</c>.</summary>
    public NodeObject ExtractContents()
    {
        var fragment = NewFragment();
        if (Collapsed)
        {
            return fragment;
        }
        var sn = _startNode;
        var en = _endNode;
        int so = _startOffset, eo = _endOffset;
        if (sn == en && DomAlgorithms.IsCharacterData(sn.Node))
        {
            var clone = sn.CloneNode();
            clone.Data = sn.SubstringData(so, eo - so);
            fragment.AppendChild(clone);
            sn.ReplaceData(so, eo - so, string.Empty);
            return fragment;
        }
        var (firstPartial, lastPartial, contained, newNode, newOffset) = Analyze(sn.Node, en.Node);
        if (!firstPartial.IsNull)
        {
            if (DomAlgorithms.IsCharacterData(firstPartial))
            {
                int len = DomAlgorithms.Length(sn.Node);
                var clone = sn.CloneNode();
                clone.Data = sn.SubstringData(so, len - so);
                fragment.AppendChild(clone);
                sn.ReplaceData(so, len - so, string.Empty);
            }
            else
            {
                var clone = Wrap(firstPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new RangeObject(sn, so, Wrap(firstPartial), DomAlgorithms.Length(firstPartial));
                clone.AppendChild(sub.ExtractContents());
            }
        }
        foreach (var child in contained)
        {
            fragment.AppendChild(Wrap(child));
        }
        if (!lastPartial.IsNull)
        {
            if (DomAlgorithms.IsCharacterData(lastPartial))
            {
                var clone = en.CloneNode();
                clone.Data = en.SubstringData(0, eo);
                fragment.AppendChild(clone);
                en.ReplaceData(0, eo, string.Empty);
            }
            else
            {
                var clone = Wrap(lastPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new RangeObject(Wrap(lastPartial), 0, en, eo);
                clone.AppendChild(sub.ExtractContents());
            }
        }
        var nn = Wrap(newNode);
        Host.Tracker.Track(newNode);
        _startNode = _endNode = nn;
        _startOffset = _endOffset = newOffset;
        return fragment;
    }

    /// <summary><c>deleteContents()</c>.</summary>
    public void DeleteContents()
    {
        if (Collapsed)
        {
            return;
        }
        var sn = _startNode;
        var en = _endNode;
        int so = _startOffset, eo = _endOffset;
        if (sn == en && DomAlgorithms.IsCharacterData(sn.Node))
        {
            sn.ReplaceData(so, eo - so, string.Empty);
            return;
        }
        // Nodes to remove: the contained nodes whose parent is not contained, in tree order (a contained node's contained
        // ancestors are removed with it).
        var toRemove = new List<MutableNode>();
        var rootNode = RangeRoot;
        for (var n = rootNode; !n.IsNull; n = DomAlgorithms.Following(n, rootNode))
        {
            if (n != rootNode && Contained(n) && (n.Parent.IsNull || !Contained(n.Parent)))
            {
                toRemove.Add(n);
            }
        }
        MutableNode newNode;
        int newOffset;
        if (DomAlgorithms.IsInclusiveAncestor(sn.Node, en.Node))
        {
            newNode = sn.Node;
            newOffset = so;
        }
        else
        {
            var reference = sn.Node;
            while (!reference.Parent.IsNull && !DomAlgorithms.IsInclusiveAncestor(reference.Parent, en.Node))
            {
                reference = reference.Parent;
            }
            newNode = reference.Parent;
            newOffset = DomAlgorithms.Index(reference) + 1;
        }
        if (DomAlgorithms.IsCharacterData(sn.Node))
        {
            sn.ReplaceData(so, DomAlgorithms.Length(sn.Node) - so, string.Empty);
        }
        foreach (var n in toRemove)
        {
            Wrap(n).Remove();
        }
        if (DomAlgorithms.IsCharacterData(en.Node))
        {
            en.ReplaceData(0, eo, string.Empty);
        }
        var nn = Wrap(newNode);
        Host.Tracker.Track(newNode);
        _startNode = _endNode = nn;
        _startOffset = _endOffset = newOffset;
    }

    /// <summary><c>insertNode(node)</c>.</summary>
    /// <exception cref="WebDomException"><c>HierarchyRequestError</c> when the start container cannot take children.</exception>
    public void InsertNode(NodeObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var sn = _startNode;
        if (sn.Kind is NodeKind.ProcessingInstruction or NodeKind.Comment
            || (sn.Kind == NodeKind.Text && sn.Node.Parent.IsNull)
            || ReferenceEquals(node, sn))
        {
            throw new WebDomException("Nodes cannot be inserted at this boundary point.", "HierarchyRequestError");
        }
        MutableNode reference;
        if (sn.Kind == NodeKind.Text)
        {
            reference = sn.Node;
        }
        else
        {
            reference = sn.Node.FirstChild;
            for (int i = 0; i < _startOffset && !reference.IsNull; i++)
            {
                reference = reference.NextSibling;
            }
        }
        var parent = reference.IsNull ? sn.Node : reference.Parent;
        if (sn.Kind == NodeKind.Text)
        {
            reference = sn.SplitText(_startOffset).Node;
        }
        if (reference == node.Node)
        {
            reference = node.Node.NextSibling;
        }
        if (!node.Node.Parent.IsNull)
        {
            node.Remove();
        }
        int newOffset = reference.IsNull ? DomAlgorithms.Length(parent) : DomAlgorithms.Index(reference);
        newOffset += node.Kind == NodeKind.DocumentFragment ? DomAlgorithms.Length(node.Node) : 1;
        Wrap(parent).InsertBefore(node, reference.IsNull ? null : Wrap(reference));
        if (Collapsed)
        {
            _endNode = Wrap(parent);
            _endOffset = newOffset;
        }
    }

    /// <summary><c>surroundContents(newParent)</c>.</summary>
    /// <exception cref="WebDomException"><c>InvalidStateError</c> when a non-text node is partially contained; <c>InvalidNodeTypeError</c> for a document, fragment or document type.</exception>
    public void SurroundContents(NodeObject newParent)
    {
        ArgumentNullException.ThrowIfNull(newParent);
        for (var n = _startNode.Node; !n.IsNull && !DomAlgorithms.IsInclusiveAncestor(n, _endNode.Node); n = n.Parent)
        {
            if (n.Kind != NodeKind.Text)
            {
                throw new WebDomException("The range partially selects a non-text node.", "InvalidStateError");
            }
        }
        for (var n = _endNode.Node; !n.IsNull && !DomAlgorithms.IsInclusiveAncestor(n, _startNode.Node); n = n.Parent)
        {
            if (n.Kind != NodeKind.Text)
            {
                throw new WebDomException("The range partially selects a non-text node.", "InvalidStateError");
            }
        }
        if (newParent.Kind is NodeKind.Document or NodeKind.DocumentType or NodeKind.DocumentFragment)
        {
            throw new WebDomException("The new parent cannot be a " + newParent.Kind + ".", "InvalidNodeTypeError");
        }
        var fragment = ExtractContents();
        newParent.ReplaceChildren();
        InsertNode(newParent);
        newParent.AppendChild(fragment);
        SelectNode(newParent);
    }

    /// <summary><c>toString()</c>: the text of the range (DOM §5.2 stringifier).</summary>
    public override string ToString()
    {
        if (_startNode == _endNode && _startNode.Kind == NodeKind.Text)
        {
            return _startNode.SubstringData(_startOffset, _endOffset - _startOffset);
        }
        var sb = new StringBuilder();
        if (_startNode.Kind == NodeKind.Text)
        {
            sb.Append(_startNode.SubstringData(_startOffset, _startNode.Length - _startOffset));
        }
        var rootNode = RangeRoot;
        for (var n = rootNode; !n.IsNull; n = DomAlgorithms.Following(n, rootNode))
        {
            if (n.Kind == NodeKind.Text && Contained(n))
            {
                sb.Append(n.Data);
            }
        }
        if (_endNode.Kind == NodeKind.Text)
        {
            sb.Append(_endNode.SubstringData(0, _endOffset));
        }
        return sb.ToString();
    }

    /// <summary><c>createContextualFragment(markup)</c> (DOM Parsing): parses in the context of the start container's element.</summary>
    public NodeObject CreateContextualFragment(string markup)
    {
        ArgumentNullException.ThrowIfNull(markup);
        var node = _startNode.Node;
        var element = node.Kind == NodeKind.Element ? node : node.Parent;
        if (element.IsNull || element.Kind != NodeKind.Element)
        {
            element = Host.Document.CreateElement("body");
        }
        return NodeObject.Run(() => Wrap(Host.Document.ParseFragment(markup, element)));
    }

    // ---- live updates (DOM §4.2.3 insert and remove, §5.5) ----

    internal void OnInsert(MutableNode parent, int index, int count)
    {
        if (_startNode.Node == parent && _startOffset > index)
        {
            _startOffset += count;
        }
        if (_endNode.Node == parent && _endOffset > index)
        {
            _endOffset += count;
        }
    }

    internal void OnRemove(MutableNode removed, MutableNode parent, int index)
    {
        if (DomAlgorithms.IsInclusiveAncestor(removed, _startNode.Node))
        {
            _startNode = Wrap(parent);
            _startOffset = index;
        }
        else if (_startNode.Node == parent && _startOffset > index)
        {
            _startOffset--;
        }
        if (DomAlgorithms.IsInclusiveAncestor(removed, _endNode.Node))
        {
            _endNode = Wrap(parent);
            _endOffset = index;
        }
        else if (_endNode.Node == parent && _endOffset > index)
        {
            _endOffset--;
        }
    }
}
