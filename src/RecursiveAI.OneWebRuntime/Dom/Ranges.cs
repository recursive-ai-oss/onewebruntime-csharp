using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>The behaviour of <c>StaticRange</c> (DOM §5.3): four values that never change after construction.</summary>
public partial class StaticRange
{
    private Node _startContainer = null!;
    private Node _endContainer = null!;
    private uint _startOffset;
    private uint _endOffset;

    private partial void Construct(StaticRangeInit init)
    {
        ArgumentNullException.ThrowIfNull(init);
        if (init.StartContainer.NodeType == Node.DocumentTypeNode || init.StartContainer.NodeType == Node.AttributeNode
            || init.EndContainer.NodeType == Node.DocumentTypeNode || init.EndContainer.NodeType == Node.AttributeNode)
        {
            throw new DomException("A static range cannot start or end in a document type or an attribute.", "InvalidNodeTypeError");
        }
        _startContainer = init.StartContainer;
        _startOffset = init.StartOffset;
        _endContainer = init.EndContainer;
        _endOffset = init.EndOffset;
    }

    /// <summary>Implements <c>startContainer</c>.</summary>
    public override Node StartContainer => _startContainer;

    /// <summary>Implements <c>startOffset</c>.</summary>
    public override uint StartOffset => _startOffset;

    /// <summary>Implements <c>endContainer</c>.</summary>
    public override Node EndContainer => _endContainer;

    /// <summary>Implements <c>endOffset</c>.</summary>
    public override uint EndOffset => _endOffset;

    /// <summary>Implements <c>collapsed</c>.</summary>
    public override bool Collapsed => ReferenceEquals(_startContainer, _endContainer) && _startOffset == _endOffset;
}

/// <summary>
/// A <c>Range</c> (DOM §5.2): a live range whose boundary points follow insertions and removals through the document's live tracker.
/// A boundary point keeps its container's object alive, so a range in a detached tree keeps the tree.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
public partial class Range
{
    // new Range() (DOM §5.5): collapsed at the start of the current document, followed by the live range registry from then on.
    private partial void Construct()
    {
        var host = DomHost.ForConstructor();
        var root = host.Wrap(host.Document.Root)!;
        Register(host, root, 0, root, 0);
    }

    internal override Html.CustomElementsHost? ReactionHost => _startNode.ReactionHost;

    // A registered range reads its boundary points from the mutable layer's live range, which the tree edits adjust (DOM §5.5);
    // the objects are cached so a range in a detached tree keeps that tree's objects alive. A temporary range (an algorithm's
    // working copy) keeps plain values.
    private LiveRange? _live;
    private DomHost? _ctx;
    private Node? _sn;
    private Node? _en;
    private int _so;
    private int _eo;

    private Node _startNode
    {
        get
        {
            if (_live is { } l)
            {
                var n = l.StartNode;
                if (_sn is null || _sn.MNode != n)
                {
                    _sn = _ctx!.Wrap(n)!;
                }
            }
            return _sn!;
        }
    }

    private Node _endNode
    {
        get
        {
            if (_live is { } l)
            {
                var n = l.EndNode;
                if (_en is null || _en.MNode != n)
                {
                    _en = _ctx!.Wrap(n)!;
                }
            }
            return _en!;
        }
    }

    private int _startOffset => _live?.StartOffset ?? _so;

    private int _endOffset => _live?.EndOffset ?? _eo;

    /// <summary>Stores both boundary points at once; the live range checks that each offset fits its node.</summary>
    private void Store(Node sn, int so, Node en, int eo)
    {
        SelectionOwner?.RangeChanged();
        if (_live is { } l)
        {
            if (!ReferenceEquals(sn.Ctx, _ctx) || !ReferenceEquals(en.Ctx, _ctx))
            {
                // The range moved to a node of another document (DOM §5.5 "set the start or end" collapses it there).
                l.Unregister();
                _ctx!.ForgetRange(this);
                Register(sn.Ctx, sn, so, en, eo);
                return;
            }
            _sn = sn;
            _en = en;
            l.Set(new BoundaryPoint(sn.MNode, so), new BoundaryPoint(en.MNode, eo));
            return;
        }
        _sn = sn;
        _so = so;
        _en = en;
        _eo = eo;
    }

    private void Register(DomHost ctx, Node sn, int so, Node en, int eo)
    {
        _ctx = ctx;
        _sn = sn;
        _en = en;
        _live = ctx.Document.LiveRanges.Register(new BoundaryPoint(sn.MNode, so), new BoundaryPoint(en.MNode, eo));
        ctx.TrackRange(this, _live);
    }

    /// <summary>Re-reads the container objects so the tree they are in stays reachable while the range is (called before a release sweep).</summary>
    internal void KeepContainers()
    {
        _ = _startNode;
        _ = _endNode;
    }

    /// <summary><c>new Range()</c> / <c>document.createRange()</c>: collapsed at (document, 0).</summary>
    internal Range(Node document)
        : this(default(InheritanceToken))
    {
        var root = document.Ctx.Wrap(document.Ctx.Document.Root)!;
        Register(document.Ctx, root, 0, root, 0);
    }

    // A temporary range of an algorithm (DOM §5.2 "extract"): not followed by the live range set.
    private Range(Node sn, int so, Node en, int eo)
        : this(default(InheritanceToken))
    {
        _sn = sn;
        _so = so;
        _en = en;
        _eo = eo;
    }

    private DomHost Ctx => _startNode.Ctx;

    /// <summary><c>startContainer</c>.</summary>
    public override Node StartContainer => _startNode;

    /// <summary><c>startOffset</c>.</summary>
    public override uint StartOffset => (uint)_startOffset;

    /// <summary><c>endContainer</c>.</summary>
    public override Node EndContainer => _endNode;

    /// <summary><c>endOffset</c>.</summary>
    public override uint EndOffset => (uint)_endOffset;

    /// <summary><c>collapsed</c>.</summary>
    public override bool Collapsed => ReferenceEquals(_startNode, _endNode) && _startOffset == _endOffset;

    /// <summary><c>commonAncestorContainer</c>.</summary>
    public virtual partial Node CommonAncestorContainer
    {
        get
        {
            var c = _startNode.MNode;
            while (!DomAlgorithms.IsInclusiveAncestor(c, _endNode.MNode))
            {
                c = c.Parent;
            }
            return Ctx.Wrap(c)!;
        }
    }

    private MutableNode RangeRoot => DomAlgorithms.Root(_startNode.MNode);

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

    /// <summary>The position of boundary point (a, ao) relative to (b, bo): -1 before, 0 equal, 1 after (DOM §5.2).</summary>
    internal static int ComparePoints(Node a, uint ao, Node b, uint bo) => Position(a.MNode, Off(ao), b.MNode, Off(bo));

    /// <summary>The selection that holds this range, or null; it hears of every change to the boundary points made through the range.</summary>
    internal Selection? SelectionOwner { get; set; }

    private static int Off(uint offset) => offset > int.MaxValue ? int.MaxValue : (int)offset;

    private static void ValidateBoundary(Node node, int offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.MKind == NodeKind.DocumentType)
        {
            throw new DomException("A range boundary cannot be in a document type.", "InvalidNodeTypeError");
        }
        if (offset < 0 || offset > DomAlgorithms.Length(node.MNode))
        {
            throw new DomException("The offset " + offset + " is past the end of the node.", "IndexSizeError");
        }
    }

    // DOM §5.5 "set the start or end": a node in another tree, or a point past the other end, collapses the range to the new point.
    private void Place(bool isStart, Node node, int offset)
    {
        var sn = _startNode;
        var en = _endNode;
        int so = _startOffset;
        int eo = _endOffset;
        if (isStart)
        {
            if (!ReferenceEquals(node.Ctx, en.Ctx) || DomAlgorithms.Root(node.MNode) != RangeRoot || Position(node.MNode, offset, en.MNode, eo) > 0)
            {
                Store(node, offset, node, offset);
                return;
            }
            Store(node, offset, en, eo);
        }
        else
        {
            if (!ReferenceEquals(node.Ctx, sn.Ctx) || DomAlgorithms.Root(node.MNode) != RangeRoot || Position(node.MNode, offset, sn.MNode, so) < 0)
            {
                Store(node, offset, node, offset);
                return;
            }
            Store(sn, so, node, offset);
        }
    }

    /// <summary><c>setStart(node, offset)</c>.</summary>
    public virtual partial void SetStart(Node node, uint offset)
    {
        ValidateBoundary(node, Off(offset));
        Place(true, node, Off(offset));
    }

    /// <summary><c>setEnd(node, offset)</c>.</summary>
    public virtual partial void SetEnd(Node node, uint offset)
    {
        ValidateBoundary(node, Off(offset));
        Place(false, node, Off(offset));
    }

    private (Node Parent, int Index) Beside(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var parent = node.MNode.Parent;
        if (parent.IsNull)
        {
            throw new DomException("The node has no parent.", "InvalidNodeTypeError");
        }
        return (Ctx.Wrap(parent)!, DomAlgorithms.Index(node.MNode));
    }

    /// <summary><c>setStartBefore(node)</c>.</summary>
    public virtual partial void SetStartBefore(Node node)
    {
        var (p, i) = Beside(node);
        Place(true, p, i);
    }

    /// <summary><c>setStartAfter(node)</c>.</summary>
    public virtual partial void SetStartAfter(Node node)
    {
        var (p, i) = Beside(node);
        Place(true, p, i + 1);
    }

    /// <summary><c>setEndBefore(node)</c>.</summary>
    public virtual partial void SetEndBefore(Node node)
    {
        var (p, i) = Beside(node);
        Place(false, p, i);
    }

    /// <summary><c>setEndAfter(node)</c>.</summary>
    public virtual partial void SetEndAfter(Node node)
    {
        var (p, i) = Beside(node);
        Place(false, p, i + 1);
    }

    /// <summary><c>collapse(toStart)</c>.</summary>
    public virtual partial void Collapse(bool toStart)
    {
        if (toStart)
        {
            Store(_startNode, _startOffset, _startNode, _startOffset);
        }
        else
        {
            Store(_endNode, _endOffset, _endNode, _endOffset);
        }
    }

    /// <summary><c>selectNode(node)</c>.</summary>
    public virtual partial void SelectNode(Node node)
    {
        var (p, i) = Beside(node);
        Store(p, i, p, i + 1);
    }

    /// <summary><c>selectNodeContents(node)</c>.</summary>
    public virtual partial void SelectNodeContents(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.MKind == NodeKind.DocumentType)
        {
            throw new DomException("A range cannot select the contents of a document type.", "InvalidNodeTypeError");
        }
        Store(node, 0, node, DomAlgorithms.Length(node.MNode));
    }

    /// <summary><c>compareBoundaryPoints(how, sourceRange)</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for an unknown <paramref name="how"/>, <c>WrongDocumentError</c> for ranges in different trees.</exception>
    public virtual partial short CompareBoundaryPoints(ushort how, Range sourceRange)
    {
        ArgumentNullException.ThrowIfNull(sourceRange);
        var source = (Range)sourceRange;
        if (how > 3)
        {
            throw new DomException("'how' must be 0, 1, 2 or 3.", "NotSupportedError");
        }
        if (RangeRoot != source.RangeRoot)
        {
            throw new DomException("The ranges are in different trees.", "WrongDocumentError");
        }
        (MutableNode n, int o) = how switch
        {
            StartToStart => (_startNode.MNode, _startOffset),
            StartToEnd => (_endNode.MNode, _endOffset),
            EndToEnd => (_endNode.MNode, _endOffset),
            _ => (_startNode.MNode, _startOffset),
        };
        (MutableNode sn, int so) = how switch
        {
            StartToStart or StartToEnd => (source._startNode.MNode, source._startOffset),
            _ => (source._endNode.MNode, source._endOffset),
        };
        return (short)Position(n, o, sn, so);
    }

    /// <summary><c>isPointInRange(node, offset)</c>.</summary>
    public virtual partial bool IsPointInRange(Node node, uint offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        int offsetValue = Off(offset);
        if (DomAlgorithms.Root(node.MNode) != RangeRoot)
        {
            return false;
        }
        ValidateBoundary(node, offsetValue);
        return Position(node.MNode, offsetValue, _startNode.MNode, _startOffset) >= 0 && Position(node.MNode, offsetValue, _endNode.MNode, _endOffset) <= 0;
    }

    /// <summary><c>comparePoint(node, offset)</c>: -1 before the range, 0 inside, 1 after.</summary>
    public virtual partial short ComparePoint(Node node, uint offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        int offsetValue = Off(offset);
        if (DomAlgorithms.Root(node.MNode) != RangeRoot)
        {
            throw new DomException("The node is in a different tree.", "WrongDocumentError");
        }
        ValidateBoundary(node, offsetValue);
        if (Position(node.MNode, offsetValue, _startNode.MNode, _startOffset) < 0)
        {
            return -1;
        }
        return Position(node.MNode, offsetValue, _endNode.MNode, _endOffset) > 0 ? (short)1 : (short)0;
    }

    /// <summary><c>intersectsNode(node)</c>.</summary>
    public virtual partial bool IntersectsNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (DomAlgorithms.Root(node.MNode) != RangeRoot)
        {
            return false;
        }
        var parent = node.MNode.Parent;
        if (parent.IsNull)
        {
            return true;
        }
        int offset = DomAlgorithms.Index(node.MNode);
        return Position(parent, offset, _endNode.MNode, _endOffset) < 0 && Position(parent, offset + 1, _startNode.MNode, _startOffset) > 0;
    }

    /// <summary><c>cloneRange()</c>.</summary>
    public virtual partial Range CloneRange()
    {
        var r = new Range(_startNode, _startOffset, _endNode, _endOffset);
        r.Register(_ctx!, _startNode, _startOffset, _endNode, _endOffset);
        return r;
    }

    /// <summary><c>detach()</c>: does nothing, as the DOM says.</summary>
    public virtual partial void Detach()
    {
    }

    // ---- contents (DOM §5.2) ----

    private bool Contained(MutableNode node) =>
        DomAlgorithms.Root(node) == RangeRoot
        && Position(node, 0, _startNode.MNode, _startOffset) > 0
        && Position(node, DomAlgorithms.Length(node), _endNode.MNode, _endOffset) < 0;

    private bool PartiallyContained(MutableNode node) =>
        DomAlgorithms.IsInclusiveAncestor(node, _startNode.MNode) != DomAlgorithms.IsInclusiveAncestor(node, _endNode.MNode);

    private Node Wrap(MutableNode n) => Ctx.Wrap(n)!;

    private DocumentFragment NewFragment() => _startNode.Ctx.Wrap(Ctx.Document.CreateDocumentFragment()) as DocumentFragment ?? throw new InvalidOperationException();

    /// <summary><c>cloneContents()</c>.</summary>
    /// <exception cref="DomException"><c>HierarchyRequestError</c> when a document type is contained.</exception>
    protected virtual partial DocumentFragment CloneContentsCore() => Contents(extract: false);

    private IEnumerable<(Range Part, DocumentFragment Into)> CloneSteps(DocumentFragment fragment)
    {
        if (Collapsed)
        {
            yield break;
        }
        var sn = _startNode;
        var en = _endNode;
        int so = _startOffset, eo = _endOffset;
        if (sn == en && DomAlgorithms.IsCharacterData(sn.MNode))
        {
            var clone = sn.CloneNode();
            clone.DataImpl = sn.SubstringDataCore(so, eo - so);
            fragment.AppendChild(clone);
            yield break;
        }
        var (firstPartial, lastPartial, contained, _, _) = Analyze(sn.MNode, en.MNode);
        if (!firstPartial.IsNull)
        {
            if (DomAlgorithms.IsCharacterData(firstPartial))
            {
                var clone = sn.CloneNode();
                clone.DataImpl = sn.SubstringDataCore(so, DomAlgorithms.Length(sn.MNode) - so);
                fragment.AppendChild(clone);
            }
            else
            {
                var clone = Wrap(firstPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new Range(sn, so, Wrap(firstPartial), DomAlgorithms.Length(firstPartial));
                var part = NewFragment();
                yield return (sub, part);
                clone.AppendChild(part);
            }
        }
        foreach (var child in contained)
        {
            fragment.AppendChild(Wrap(child).CloneNode(true));
        }
        if (!lastPartial.IsNull)
        {
            if (DomAlgorithms.IsCharacterData(lastPartial))
            {
                var clone = en.CloneNode();
                clone.DataImpl = en.SubstringDataCore(0, eo);
                fragment.AppendChild(clone);
            }
            else
            {
                var clone = Wrap(lastPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new Range(Wrap(lastPartial), 0, en, eo);
                var part = NewFragment();
                yield return (sub, part);
                clone.AppendChild(part);
            }
        }
    }

    // The partially contained ends of a range are cloned or extracted by the same steps on a smaller range (DOM §5.5). A page chooses
    // how deeply that goes, so the steps wait on a stack of our own, and run in the same order as if they called each other.
    private DocumentFragment Contents(bool extract)
    {
        var fragment = NewFragment();
        _startNode.Ctx.StayWith(_startNode.MNode, fragment.MNode);
        // Each smaller range also has the custom element reactions bracket its own call would have had, left before its result is used.
        var open = new Stack<(IEnumerator<(Range Part, DocumentFragment Into)> Steps, IDisposable? Reactions)>();
        open.Push(((extract ? ExtractSteps(fragment) : CloneSteps(fragment)).GetEnumerator(), null));
        try
        {
            while (open.TryPeek(out var top))
            {
                if (!top.Steps.MoveNext())
                {
                    open.Pop();
                    top.Steps.Dispose();
                    top.Reactions?.Dispose();
                }
                else
                {
                    var (part, into) = top.Steps.Current;
                    var reactions = part.ReactionHost?.EnterReactions();
                    open.Push(((extract ? part.ExtractSteps(into) : part.CloneSteps(into)).GetEnumerator(), reactions));
                }
            }
        }
        finally
        {
            while (open.TryPop(out var left))
            {
                left.Reactions?.Dispose();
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
                    throw new DomException("The range contains a document type.", "HierarchyRequestError");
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
    protected virtual partial DocumentFragment ExtractContentsCore() => Contents(extract: true);

    private IEnumerable<(Range Part, DocumentFragment Into)> ExtractSteps(DocumentFragment fragment)
    {
        if (Collapsed)
        {
            yield break;
        }
        var sn = _startNode;
        var en = _endNode;
        int so = _startOffset, eo = _endOffset;
        if (sn == en && DomAlgorithms.IsCharacterData(sn.MNode))
        {
            var clone = sn.CloneNode();
            clone.DataImpl = sn.SubstringDataCore(so, eo - so);
            fragment.AppendChild(clone);
            sn.ReplaceDataCore(so, eo - so, string.Empty);
            yield break;
        }
        var (firstPartial, lastPartial, contained, newNode, newOffset) = Analyze(sn.MNode, en.MNode);
        if (!firstPartial.IsNull)
        {
            if (DomAlgorithms.IsCharacterData(firstPartial))
            {
                int len = DomAlgorithms.Length(sn.MNode);
                var clone = sn.CloneNode();
                clone.DataImpl = sn.SubstringDataCore(so, len - so);
                fragment.AppendChild(clone);
                sn.ReplaceDataCore(so, len - so, string.Empty);
            }
            else
            {
                var clone = Wrap(firstPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new Range(sn, so, Wrap(firstPartial), DomAlgorithms.Length(firstPartial));
                var part = NewFragment();
                yield return (sub, part);
                clone.AppendChild(part);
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
                clone.DataImpl = en.SubstringDataCore(0, eo);
                fragment.AppendChild(clone);
                en.ReplaceDataCore(0, eo, string.Empty);
            }
            else
            {
                var clone = Wrap(lastPartial).CloneNode();
                fragment.AppendChild(clone);
                var sub = new Range(Wrap(lastPartial), 0, en, eo);
                var part = NewFragment();
                yield return (sub, part);
                clone.AppendChild(part);
            }
        }
        var nn = Wrap(newNode);
        Store(nn, newOffset, nn, newOffset);
    }

    /// <summary><c>deleteContents()</c>.</summary>
    protected virtual partial void DeleteContentsCore()
    {
        if (Collapsed)
        {
            return;
        }
        var sn = _startNode;
        var en = _endNode;
        int so = _startOffset, eo = _endOffset;
        if (sn == en && DomAlgorithms.IsCharacterData(sn.MNode))
        {
            sn.ReplaceDataCore(so, eo - so, string.Empty);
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
        if (DomAlgorithms.IsInclusiveAncestor(sn.MNode, en.MNode))
        {
            newNode = sn.MNode;
            newOffset = so;
        }
        else
        {
            var reference = sn.MNode;
            while (!reference.Parent.IsNull && !DomAlgorithms.IsInclusiveAncestor(reference.Parent, en.MNode))
            {
                reference = reference.Parent;
            }
            newNode = reference.Parent;
            newOffset = DomAlgorithms.Index(reference) + 1;
        }
        if (DomAlgorithms.IsCharacterData(sn.MNode))
        {
            sn.ReplaceDataCore(so, DomAlgorithms.Length(sn.MNode) - so, string.Empty);
        }
        foreach (var n in toRemove)
        {
            Wrap(n).RemoveImpl();
        }
        if (DomAlgorithms.IsCharacterData(en.MNode))
        {
            en.ReplaceDataCore(0, eo, string.Empty);
        }
        var nn = Wrap(newNode);
        Store(nn, newOffset, nn, newOffset);
    }

    /// <summary><c>insertNode(node)</c>.</summary>
    /// <exception cref="DomException"><c>HierarchyRequestError</c> when the start container cannot take children.</exception>
    private static void EnsureInsertable(MutableNode parent, Node node)
    {
        var parentKind = parent.Kind;
        if (parentKind is not (NodeKind.Document or NodeKind.DocumentFragment or NodeKind.ShadowRoot or NodeKind.Element))
        {
            throw new DomException("The insertion point cannot have children.", "HierarchyRequestError");
        }
        for (var p = parent; !p.IsNull; p = p.Parent)
        {
            if (p == node.MNode)
            {
                throw new DomException("The node contains the insertion point.", "HierarchyRequestError");
            }
        }
        var kind = node.MKind;
        // A ShadowRoot is a DocumentFragment (DOM §4.8), so pre-insert accepts it and moves its children, as for any fragment.
        if (kind is NodeKind.Document
            || (kind == NodeKind.Text && parentKind == NodeKind.Document))
        {
            throw new DomException("The node cannot be inserted here.", "HierarchyRequestError");
        }
    }

    protected virtual partial void InsertNodeCore(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var sn = _startNode;
        if (sn.MKind is NodeKind.ProcessingInstruction or NodeKind.Comment
            || (sn.MKind == NodeKind.Text && sn.MNode.Parent.IsNull)
            || ReferenceEquals(node, sn))
        {
            throw new DomException("Nodes cannot be inserted at this boundary point.", "HierarchyRequestError");
        }
        MutableNode reference;
        if (sn.MKind == NodeKind.Text)
        {
            reference = sn.MNode;
        }
        else
        {
            reference = sn.MNode.FirstChild;
            for (int i = 0; i < _startOffset && !reference.IsNull; i++)
            {
                reference = reference.NextSibling;
            }
        }
        var parent = reference.IsNull ? sn.MNode : reference.Parent;
        // DOM §5.5 insertNode step 4: the insertion is validated before the start text node is split, so a failure leaves the tree alone.
        // The checks here are the ones a split could make observable; the full pre-insert rules still run when the node goes in.
        EnsureInsertable(parent, node);
        if (sn.MKind == NodeKind.Text)
        {
            reference = sn.SplitTextCore(_startOffset).MNode;
        }
        if (reference == node.MNode)
        {
            reference = node.MNode.NextSibling;
        }
        if (!node.MNode.Parent.IsNull)
        {
            node.RemoveImpl();
        }
        int newOffset = reference.IsNull ? DomAlgorithms.Length(parent) : DomAlgorithms.Index(reference);
        newOffset += node.MKind == NodeKind.DocumentFragment ? DomAlgorithms.Length(node.MNode) : 1;
        Wrap(parent).InsertBefore(node, reference.IsNull ? null : Wrap(reference));
        if (Collapsed)
        {
            Store(_startNode, _startOffset, Wrap(parent), newOffset);
        }
    }

    /// <summary><c>surroundContents(newParent)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when a non-text node is partially contained; <c>InvalidNodeTypeError</c> for a document, fragment or document type.</exception>
    protected virtual partial void SurroundContentsCore(Node newParent)
    {
        ArgumentNullException.ThrowIfNull(newParent);
        for (var n = _startNode.MNode; !n.IsNull && !DomAlgorithms.IsInclusiveAncestor(n, _endNode.MNode); n = n.Parent)
        {
            if (n.Kind != NodeKind.Text)
            {
                throw new DomException("The range partially selects a non-text node.", "InvalidStateError");
            }
        }
        for (var n = _endNode.MNode; !n.IsNull && !DomAlgorithms.IsInclusiveAncestor(n, _startNode.MNode); n = n.Parent)
        {
            if (n.Kind != NodeKind.Text)
            {
                throw new DomException("The range partially selects a non-text node.", "InvalidStateError");
            }
        }
        if (newParent.MKind is NodeKind.Document or NodeKind.DocumentType or NodeKind.DocumentFragment)
        {
            throw new DomException("The new parent cannot be a " + newParent.MKind + ".", "InvalidNodeTypeError");
        }
        var fragment = ExtractContents();
        newParent.ReplaceChildrenImpl([]);
        InsertNode(newParent);
        newParent.AppendChild(fragment);
        SelectNode(newParent);
    }

    /// <summary><c>toString()</c>: the text of the range (DOM §5.2 stringifier).</summary>
    public override partial string ToString()
    {
        if (_startNode == _endNode && _startNode.MKind == NodeKind.Text)
        {
            return _startNode.SubstringDataCore(_startOffset, _endOffset - _startOffset);
        }
        var sb = new StringBuilder();
        if (_startNode.MKind == NodeKind.Text)
        {
            sb.Append(_startNode.SubstringDataCore(_startOffset, DomAlgorithms.Length(_startNode.MNode) - _startOffset));
        }
        var rootNode = RangeRoot;
        for (var n = rootNode; !n.IsNull; n = DomAlgorithms.Following(n, rootNode))
        {
            if (n.Kind == NodeKind.Text && Contained(n))
            {
                sb.Append(n.Data);
            }
        }
        if (_endNode.MKind == NodeKind.Text)
        {
            sb.Append(_endNode.SubstringDataCore(0, _endOffset));
        }
        return sb.ToString();
    }

    /// <summary><c>createContextualFragment(markup)</c> (DOM Parsing): parses in the context of the start container's element.</summary>
    protected virtual partial DocumentFragment CreateContextualFragmentCore(string @string)
    {
        ArgumentNullException.ThrowIfNull(@string);
        // HTML §13.4 createContextualFragment: the context is the start node's element (a new body when there is none or it is an HTML
        // document's html element); an XML document parses with the XML fragment algorithm.
        return Node.Run(() =>
        {
            MutableNode fragment = Ctx.Document.CreateContextualFragment(_startNode.MNode, @string);
            _startNode.Ctx.StayWith(_startNode.MNode, fragment);
            return (DocumentFragment)Wrap(fragment);
        });
    }
}

