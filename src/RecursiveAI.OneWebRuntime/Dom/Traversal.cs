using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;


/// <summary>The constants of <c>NodeFilter</c> (DOM §6.3).</summary>
internal static class NodeFilterConstants
{
    /// <summary><c>FILTER_ACCEPT</c>.</summary>
    public const int FilterAccept = 1;

    /// <summary><c>FILTER_REJECT</c>.</summary>
    public const int FilterReject = 2;

    /// <summary><c>FILTER_SKIP</c>.</summary>
    public const int FilterSkip = 3;

    /// <summary><c>SHOW_ALL</c>.</summary>
    public const uint ShowAll = 0xFFFFFFFF;
}

/// <summary>The state NodeIterator and TreeWalker share: root, <c>whatToShow</c>, filter and the active flag (DOM §6 "filter").</summary>
internal sealed class TraversalCore
{
    private bool _active;

    internal TraversalCore(Node root, uint whatToShow, NodeFilter? filter)
    {
        ArgumentNullException.ThrowIfNull(root);
        Root = root;
        WhatToShow = whatToShow;
        Filter = filter;
    }

    public Node Root { get; }

    public uint WhatToShow { get; }

    public NodeFilter? Filter { get; }

    public DomHost Ctx => Root.Ctx;

    // DOM §6.1 "filter": nodes whose type bit is not shown are skipped; the callback runs with the active flag set so a filter
    // that re-enters the iterator gets InvalidStateError.
    public int FilterNode(MutableNode node)
    {
        if (_active)
        {
            throw new DomException("The traversal is already running its filter.", "InvalidStateError");
        }
        int n = NodeTypeOf(node) - 1;
        if ((WhatToShow & (1u << n)) == 0)
        {
            return NodeFilterConstants.FilterSkip;
        }
        if (Filter is null)
        {
            return NodeFilterConstants.FilterAccept;
        }
        _active = true;
        try
        {
            return Filter.AcceptNode(Ctx.Wrap(node)!);
        }
        finally
        {
            _active = false;
        }
    }

    private static int NodeTypeOf(MutableNode n) => n.Kind switch
    {
        NodeKind.Element => 1,
        NodeKind.Text => 3,
        NodeKind.ProcessingInstruction => 7,
        NodeKind.Comment => 8,
        NodeKind.Document => 9,
        NodeKind.DocumentType => 10,
        _ => 11,
    };
}

/// <summary>A <see cref="NodeFilter"/> over a C# function, for callers that do not implement the interface.</summary>
public sealed class DelegateNodeFilter(Func<Node, ushort> accept) : NodeFilter
{
    /// <inheritdoc/>
    public ushort AcceptNode(Node node) => accept(node);
}

/// <summary><c>TreeWalker</c> (DOM §6.2).</summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class TreeWalkerImpl : TreeWalker
{
    // The current node may be detached from the root, so its object is held, not only its handle.
    private Node _held;

    private MutableNode _current
    {
        get => _held.MNode;
        set => _held = Ctx.Wrap(value)!;
    }

    private readonly TraversalCore _t;

    internal TreeWalkerImpl(Node root, uint whatToShow, NodeFilter? filter)
    {
        _t = new TraversalCore(root, whatToShow, filter);
        _held = root;
    }

    private DomHost Ctx => _t.Ctx;

    private int FilterNode(MutableNode n) => _t.FilterNode(n);

    /// <summary>Implements <c>root</c>.</summary>
    public override Node Root => _t.Root;

    /// <summary>Implements <c>whatToShow</c>.</summary>
    public override uint WhatToShow => _t.WhatToShow;

    /// <summary>Implements <c>filter</c>.</summary>
    public override NodeFilter? Filter => _t.Filter;

    /// <summary><c>currentNode</c>: any node may be set, including one outside the root.</summary>
    public override Node CurrentNode
    {
        get => Ctx.Wrap(_current)!;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _held = value;
        }
    }

    private MutableNode RootNode => _t.Root.MNode;

    /// <summary><c>parentNode()</c>.</summary>
    public override Node? ParentNode()
    {
        var node = _current;
        while (!node.IsNull && node != RootNode)
        {
            node = node.Parent;
            if (!node.IsNull && FilterNode(node) == NodeFilterConstants.FilterAccept)
            {
                _current = node;
                return Ctx.Wrap(node);
            }
        }
        return null;
    }

    /// <summary><c>firstChild()</c>.</summary>
    public override Node? FirstChild() => TraverseChildren(first: true);

    /// <summary><c>lastChild()</c>.</summary>
    public override Node? LastChild() => TraverseChildren(first: false);

    /// <summary><c>previousSibling()</c>.</summary>
    public override Node? PreviousSibling() => TraverseSiblings(next: false);

    /// <summary><c>nextSibling()</c>.</summary>
    public override Node? NextSibling() => TraverseSiblings(next: true);

    // DOM §6.2 "traverse children".
    private Node? TraverseChildren(bool first)
    {
        var node = first ? _current.FirstChild : _current.LastChild;
        while (!node.IsNull)
        {
            int result = FilterNode(node);
            if (result == NodeFilterConstants.FilterAccept)
            {
                _current = node;
                return Ctx.Wrap(node);
            }
            if (result == NodeFilterConstants.FilterSkip)
            {
                var child = first ? node.FirstChild : node.LastChild;
                if (!child.IsNull)
                {
                    node = child;
                    continue;
                }
            }
            while (!node.IsNull)
            {
                var sibling = first ? node.NextSibling : node.PreviousSibling;
                if (!sibling.IsNull)
                {
                    node = sibling;
                    break;
                }
                var parent = node.Parent;
                if (parent.IsNull || parent == RootNode || parent == _current)
                {
                    return null;
                }
                node = parent;
            }
        }
        return null;
    }

    // DOM §6.2 "traverse siblings".
    private Node? TraverseSiblings(bool next)
    {
        var node = _current;
        if (node == RootNode)
        {
            return null;
        }
        while (true)
        {
            var sibling = next ? node.NextSibling : node.PreviousSibling;
            while (!sibling.IsNull)
            {
                node = sibling;
                int result = FilterNode(node);
                if (result == NodeFilterConstants.FilterAccept)
                {
                    _current = node;
                    return Ctx.Wrap(node);
                }
                sibling = next ? node.FirstChild : node.LastChild;
                if (result == NodeFilterConstants.FilterReject || sibling.IsNull)
                {
                    sibling = next ? node.NextSibling : node.PreviousSibling;
                }
            }
            node = node.Parent;
            if (node.IsNull || node == RootNode)
            {
                return null;
            }
            if (FilterNode(node) == NodeFilterConstants.FilterAccept)
            {
                return null;
            }
        }
    }

    /// <summary><c>previousNode()</c>.</summary>
    public override Node? PreviousNode()
    {
        var node = _current;
        while (node != RootNode)
        {
            var sibling = node.PreviousSibling;
            while (!sibling.IsNull)
            {
                node = sibling;
                int result = FilterNode(node);
                while (result != NodeFilterConstants.FilterReject && !node.LastChild.IsNull)
                {
                    node = node.LastChild;
                    result = FilterNode(node);
                }
                if (result == NodeFilterConstants.FilterAccept)
                {
                    _current = node;
                    return Ctx.Wrap(node);
                }
                sibling = node.PreviousSibling;
            }
            if (node == RootNode || node.Parent.IsNull)
            {
                return null;
            }
            node = node.Parent;
            if (FilterNode(node) == NodeFilterConstants.FilterAccept)
            {
                _current = node;
                return Ctx.Wrap(node);
            }
        }
        return null;
    }

    /// <summary><c>nextNode()</c>.</summary>
    public override Node? NextNode()
    {
        var node = _current;
        int result = NodeFilterConstants.FilterAccept;
        while (true)
        {
            while (result != NodeFilterConstants.FilterReject && !node.FirstChild.IsNull)
            {
                node = node.FirstChild;
                result = FilterNode(node);
                if (result == NodeFilterConstants.FilterAccept)
                {
                    _current = node;
                    return Ctx.Wrap(node);
                }
            }
            var temporary = node;
            MutableNode sibling = default;
            while (!temporary.IsNull)
            {
                if (temporary == RootNode)
                {
                    return null;
                }
                sibling = temporary.NextSibling;
                if (!sibling.IsNull)
                {
                    node = sibling;
                    break;
                }
                temporary = temporary.Parent;
            }
            if (sibling.IsNull)
            {
                return null;
            }
            result = FilterNode(node);
            if (result == NodeFilterConstants.FilterAccept)
            {
                _current = node;
                return Ctx.Wrap(node);
            }
        }
    }
}

/// <summary>
/// <c>NodeIterator</c> (DOM §6.1). Its reference node is a live node iterator of the mutable layer, which runs the "pre-removing
/// steps" inside every removal, so the iterator is right at any moment, also during a filter callback that edits the tree.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class NodeIteratorImpl : NodeIterator
{
    private readonly LiveNodeIterator _live;
    private Node? _referenceObject;

    private readonly TraversalCore _t;

    internal NodeIteratorImpl(Node root, uint whatToShow, NodeFilter? filter)
    {
        _t = new TraversalCore(root, whatToShow, filter);
        _live = root.Ctx.Document.LiveRanges.RegisterIterator(root.MNode, root.MNode, true);
        _referenceObject = root;
        root.Ctx.TrackIterator(this, _live);
    }

    private DomHost Ctx => _t.Ctx;

    private int FilterNode(MutableNode n) => _t.FilterNode(n);

    private MutableNode Reference => _live.IsRegistered ? _live.Reference : _t.Root.MNode;

    /// <summary>Implements <c>root</c>.</summary>
    public override Node Root => _t.Root;

    /// <summary>Implements <c>whatToShow</c>.</summary>
    public override uint WhatToShow => _t.WhatToShow;

    /// <summary>Implements <c>filter</c>.</summary>
    public override NodeFilter? Filter => _t.Filter;

    /// <summary><c>referenceNode</c>.</summary>
    public override Node ReferenceNode
    {
        get
        {
            var n = Reference;
            if (_referenceObject is null || _referenceObject.MNode != n)
            {
                _referenceObject = Ctx.Wrap(n)!;
            }
            return _referenceObject;
        }
    }

    /// <summary><c>pointerBeforeReferenceNode</c>.</summary>
    public override bool PointerBeforeReferenceNode => !_live.IsRegistered || _live.PointerBeforeReference;

    /// <summary><c>nextNode()</c>.</summary>
    public override Node? NextNode() => Traverse(next: true);

    /// <summary><c>previousNode()</c>.</summary>
    public override Node? PreviousNode() => Traverse(next: false);

    /// <summary><c>detach()</c>: does nothing, as the DOM says.</summary>
    public override void Detach()
    {
    }

    /// <summary>Keeps the reference's object (and so its tree) reachable while the iterator is.</summary>
    internal void KeepReference() => _ = ReferenceNode;

    // DOM §6.1 "traverse". While a filter runs, the node under test is the iterator's candidate, so a removal in the callback adjusts it.
    private Node? Traverse(bool next)
    {
        var root = _t.Root.MNode;
        var node = Reference;
        bool before = PointerBeforeReference;
        try
        {
            while (true)
            {
                if (next)
                {
                    if (!before)
                    {
                        node = DomAlgorithms.Following(node, root);
                        if (node.IsNull)
                        {
                            return null;
                        }
                    }
                    else
                    {
                        before = false;
                    }
                }
                else if (before)
                {
                    node = DomAlgorithms.Preceding(node, root);
                    if (node.IsNull)
                    {
                        return null;
                    }
                }
                else
                {
                    before = true;
                }
                _live.SetCandidate(node, before);
                int verdict = FilterNode(node);
                if (_live.CandidateReference is { IsNull: false } adjusted)
                {
                    node = adjusted;
                    before = _live.CandidatePointerBeforeReference;
                }
                if (verdict == NodeFilterConstants.FilterAccept)
                {
                    break;
                }
            }
        }
        finally
        {
            _live.ClearCandidate();
        }
        _live.Set(node, before);
        return Ctx.Wrap(node);
    }

    private bool PointerBeforeReference => PointerBeforeReferenceNode;
}
