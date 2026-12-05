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
            throw new WebDomException("The traversal is already running its filter.", "InvalidStateError");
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
    private MutableNode _current;

    private readonly TraversalCore _t;

    internal TreeWalkerImpl(Node root, uint whatToShow, NodeFilter? filter)
    {
        _t = new TraversalCore(root, whatToShow, filter);
        _current = root.MNode;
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
            _current = value.MNode;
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
/// <c>NodeIterator</c> (DOM §6.1). Its reference node follows removals: the mutable layer reports a removal after it happened, so
/// the "pre-removing steps" run from the mutation record of the removal (which carries the previous and next sibling the hook
/// does not), at the moment the removal is done, through the document's live tracker.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class NodeIteratorImpl : NodeIterator
{
    private MutableNode _reference;
    private bool _pointerBefore = true;

    private readonly TraversalCore _t;

    internal NodeIteratorImpl(Node root, uint whatToShow, NodeFilter? filter)
    {
        _t = new TraversalCore(root, whatToShow, filter);
        _reference = root.MNode;
        Ctx.Tracker.Track(root.MNode);
        Ctx.Tracker.Add(this);
    }

    private DomHost Ctx => _t.Ctx;

    private int FilterNode(MutableNode n) => _t.FilterNode(n);

    /// <summary>Implements <c>root</c>.</summary>
    public override Node Root => _t.Root;

    /// <summary>Implements <c>whatToShow</c>.</summary>
    public override uint WhatToShow => _t.WhatToShow;

    /// <summary>Implements <c>filter</c>.</summary>
    public override NodeFilter? Filter => _t.Filter;

    /// <summary><c>referenceNode</c>.</summary>
    public override Node ReferenceNode => Ctx.Wrap(_reference)!;

    /// <summary><c>pointerBeforeReferenceNode</c>.</summary>
    public override bool PointerBeforeReferenceNode => _pointerBefore;

    /// <summary><c>nextNode()</c>.</summary>
    public override Node? NextNode() => Traverse(next: true);

    /// <summary><c>previousNode()</c>.</summary>
    public override Node? PreviousNode() => Traverse(next: false);

    /// <summary><c>detach()</c>: does nothing, as the DOM says.</summary>
    public override void Detach()
    {
    }

    // DOM §6.1 "traverse".
    private Node? Traverse(bool next)
    {
        var root = _t.Root.MNode;
        var node = _reference;
        bool before = _pointerBefore;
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
            if (FilterNode(node) == NodeFilterConstants.FilterAccept)
            {
                break;
            }
        }
        _reference = node;
        _pointerBefore = before;
        return Ctx.Wrap(node);
    }

    /// <summary>DOM §6.1 "NodeIterator pre-removing steps" for one removed node.</summary>
    /// <param name="removed">The node that was removed.</param>
    /// <param name="parent">The parent it was removed from.</param>
    /// <param name="next">The sibling that followed it when it was removed.</param>
    /// <param name="previous">The sibling that preceded it.</param>
    internal void PreRemove(MutableNode removed, MutableNode parent, MutableNode next, MutableNode previous)
    {
        var root = _t.Root.MNode;
        if (removed == root || !DomAlgorithms.IsInclusiveAncestor(removed, _reference))
        {
            return;
        }
        if (_pointerBefore)
        {
            var following = next;
            if (following.IsNull)
            {
                for (var p = parent; !p.IsNull && p != root; p = p.Parent)
                {
                    if (!p.NextSibling.IsNull)
                    {
                        following = p.NextSibling;
                        break;
                    }
                }
            }
            if (!following.IsNull)
            {
                _reference = following;
                return;
            }
            _pointerBefore = false;
        }
        _reference = previous.IsNull ? parent : DomAlgorithms.LastInclusiveDescendant(previous);
    }
}
