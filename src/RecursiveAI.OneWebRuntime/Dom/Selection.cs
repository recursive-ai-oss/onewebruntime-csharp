using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// Implements <c>Selection</c> (Selection API §3): the one range of a document's selection and the direction it was made in. The range is an
/// ordinary live <see cref="Range"/>, so edits to the tree move the selection exactly as they move any range (DOM §5.5), and a range
/// the page keeps after <c>addRange</c> stays the selection's range, as in browsers that allow one range.
/// </summary>
/// <remarks>
/// <para>Not implemented: <c>modify</c> (it moves by character, word and line, which needs layout and text segmentation) and
/// <c>getComposedRanges</c>; both throw <see cref="PlatformMemberNotImplementedException"/>.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
public partial class Selection
{
    private readonly DomHost? _host;
    private Range? _range;
    private bool _backward;

    internal Selection(DomHost host)
        : this()
    {
        _host = host;
    }

    private DomHost Host => _host ?? throw new InvalidOperationException("This selection has no document.");

    internal override Html.CustomElementsHost? ReactionHost => _host?.CustomElementsIfCreated;

    private Document DocumentNode => Host.DocumentObject;

    // Selection API §3 "anchor" and "focus": the start or the end of the range, by the direction.
    private Node? Anchor => _range is null ? null : _backward ? _range.EndContainer : _range.StartContainer;

    /// <summary>Implements <c>anchorNode</c>.</summary>
    public virtual partial Node? AnchorNode => Anchor;

    /// <summary>Implements <c>anchorOffset</c>.</summary>
    public virtual partial uint AnchorOffset => _range is null ? 0 : _backward ? _range.EndOffset : _range.StartOffset;

    /// <summary>Implements <c>focusNode</c>.</summary>
    public virtual partial Node? FocusNode => _range is null ? null : _backward ? _range.StartContainer : _range.EndContainer;

    /// <summary>Implements <c>focusOffset</c>.</summary>
    public virtual partial uint FocusOffset => _range is null ? 0 : _backward ? _range.StartOffset : _range.EndOffset;

    /// <summary>Implements <c>isCollapsed</c>: true when there is no range or it is collapsed.</summary>
    public virtual partial bool IsCollapsed => _range is null || _range.Collapsed;

    /// <summary>Implements <c>rangeCount</c>: 0 or 1.</summary>
    public virtual partial uint RangeCount => _range is null ? 0u : 1u;

    /// <summary>Implements <c>type</c>: <c>None</c>, <c>Caret</c> or <c>Range</c>.</summary>
    public virtual partial string Type => _range is null ? "None" : _range.Collapsed ? "Caret" : "Range";

    /// <summary>Implements <c>direction</c>: <c>none</c> for no range or a collapsed one, else <c>forward</c> or <c>backward</c>.</summary>
    public virtual partial string Direction => _range is null || _range.Collapsed ? "none" : _backward ? "backward" : "forward";

    /// <summary>Implements <c>getRangeAt(index)</c>: the selection's range itself.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> when <paramref name="index"/> is not 0 or there is no range.</exception>
    public virtual partial Range GetRangeAt(uint index)
    {
        if (index != 0 || _range is null)
        {
            throw new DomException("The index is out of range.", "IndexSizeError");
        }

        return _range;
    }

    private bool InDocument(Node node) => ReferenceEquals(node.GetRootNode(), DocumentNode);

    private Range NewRange(Node node, uint offset)
    {
        var range = new Range(DocumentNode);
        range.SetStart(node, offset);
        range.SetEnd(node, offset);
        return range;
    }

    /// <summary>Implements <c>addRange(range)</c>: adopts the range when it is in this document and the selection is empty.</summary>
    public virtual partial void AddRange(Range range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (!InDocument(range.StartContainer) || _range is not null)
        {
            return;
        }

        _range = range;
        _backward = false;
    }

    /// <summary>Implements <c>removeRange(range)</c>.</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> when the range is not the selection's.</exception>
    public virtual partial void RemoveRange(Range range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (!ReferenceEquals(range, _range))
        {
            throw new DomException("The range is not in the selection.", "NotFoundError");
        }

        _range = null;
    }

    /// <summary>Implements <c>removeAllRanges()</c>.</summary>
    public virtual partial void RemoveAllRanges() => _range = null;

    /// <summary>Implements <c>empty()</c>, an alias of <c>removeAllRanges</c>.</summary>
    public virtual partial void Empty() => _range = null;

    /// <summary>Implements <c>collapse(node, offset)</c>: a null node removes the range.</summary>
    /// <exception cref="DomException"><c>InvalidNodeTypeError</c> for a doctype; <c>IndexSizeError</c> for an offset beyond the node's length.</exception>
    public virtual partial void Collapse(Node? node, uint offset)
    {
        if (node is null)
        {
            _range = null;
            return;
        }

        if (node is DocumentType)
        {
            throw new DomException("A doctype cannot hold a selection.", "InvalidNodeTypeError");
        }

        if (!InDocument(node))
        {
            NewRange(node, offset); // the offset is checked first, as in the specification's order
            return;
        }

        _range = NewRange(node, offset);
        _backward = false;
    }

    /// <summary>Implements <c>setPosition(node, offset)</c>, an alias of <c>collapse</c>.</summary>
    public virtual partial void SetPosition(Node? node, uint offset) => Collapse(node, offset);

    /// <summary>Implements <c>collapseToStart()</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when there is no range.</exception>
    public virtual partial void CollapseToStart()
    {
        var range = _range ?? throw new DomException("The selection has no range.", "InvalidStateError");
        _range = NewRange(range.StartContainer, range.StartOffset);
        _backward = false;
    }

    /// <summary>Implements <c>collapseToEnd()</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when there is no range.</exception>
    public virtual partial void CollapseToEnd()
    {
        var range = _range ?? throw new DomException("The selection has no range.", "InvalidStateError");
        _range = NewRange(range.EndContainer, range.EndOffset);
        _backward = false;
    }

    // Whether (b) is before (a): -1 before, 0 equal, 1 after, comparing in the tree of a.
    private int Compare(Node a, uint ao, Node b, uint bo)
    {
        var probe = new Range(DocumentNode);
        probe.SetStart(a, ao);
        probe.SetEnd(a, ao);
        return probe.ComparePoint(b, bo);
    }

    /// <summary>Implements <c>extend(node, offset)</c>: moves the focus, keeping the anchor.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when there is no range.</exception>
    public virtual partial void Extend(Node node, uint offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!InDocument(node))
        {
            return;
        }

        var anchor = Anchor ?? throw new DomException("The selection has no range.", "InvalidStateError");
        uint anchorOffset = AnchorOffset;
        var range = new Range(DocumentNode);
        if (!ReferenceEquals(anchor.GetRootNode(), node.GetRootNode()))
        {
            range.SetStart(node, offset);
            range.SetEnd(node, offset);
            _range = range;
            _backward = false;
            return;
        }

        bool focusBefore = Compare(anchor, anchorOffset, node, offset) < 0;
        if (focusBefore)
        {
            range.SetStart(node, offset);
            range.SetEnd(anchor, anchorOffset);
        }
        else
        {
            range.SetStart(anchor, anchorOffset);
            range.SetEnd(node, offset);
        }

        _range = range;
        _backward = focusBefore;
    }

    /// <summary>Implements <c>setBaseAndExtent(anchorNode, anchorOffset, focusNode, focusOffset)</c>.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> or <c>InvalidNodeTypeError</c> from the boundary points.</exception>
    public virtual partial void SetBaseAndExtent(Node anchorNode, uint anchorOffset, Node focusNode, uint focusOffset)
    {
        ArgumentNullException.ThrowIfNull(anchorNode);
        ArgumentNullException.ThrowIfNull(focusNode);
        // Both points are validated first (a throwaway range raises the same errors as setStart), then the document check.
        NewRange(anchorNode, anchorOffset);
        NewRange(focusNode, focusOffset);
        if (!InDocument(anchorNode) || !InDocument(focusNode))
        {
            return;
        }

        var range = new Range(DocumentNode);
        bool backward = Compare(anchorNode, anchorOffset, focusNode, focusOffset) < 0;
        if (backward)
        {
            range.SetStart(focusNode, focusOffset);
            range.SetEnd(anchorNode, anchorOffset);
        }
        else
        {
            range.SetStart(anchorNode, anchorOffset);
            range.SetEnd(focusNode, focusOffset);
        }

        _range = range;
        _backward = backward;
    }

    /// <summary>Implements <c>selectAllChildren(node)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidNodeTypeError</c> for a doctype.</exception>
    public virtual partial void SelectAllChildren(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is DocumentType)
        {
            throw new DomException("A doctype cannot hold a selection.", "InvalidNodeTypeError");
        }

        if (!InDocument(node))
        {
            return;
        }

        var range = new Range(DocumentNode);
        range.SelectNodeContents(node);
        _range = range;
        _backward = false;
    }

    /// <summary>Implements <c>modify</c>. Not implemented: it needs layout and text segmentation.</summary>
    public virtual partial void Modify(string? alter, string? direction, string? granularity) =>
        throw PlatformMemberNotImplementedException.For("Selection.Modify");

    /// <summary>Implements <c>getComposedRanges</c>. Not implemented: it needs the shadow-including boundary points of a selection.</summary>
    public virtual partial IReadOnlyList<StaticRange> GetComposedRanges(GetComposedRangesOptions? options) =>
        throw PlatformMemberNotImplementedException.For("Selection.GetComposedRanges");

    /// <summary>Implements <c>deleteFromDocument()</c>: deletes the contents of the range, if any.</summary>
    protected virtual partial void DeleteFromDocumentCore() => _range?.DeleteContents();

    /// <summary>Implements <c>containsNode(node, allowPartialContainment)</c>.</summary>
    public virtual partial bool ContainsNode(Node node, bool allowPartialContainment)
    {
        ArgumentNullException.ThrowIfNull(node);
        var range = _range;
        if (range is null || !ReferenceEquals(node.GetRootNode(), range.StartContainer.GetRootNode()))
        {
            return false;
        }

        if (node is DocumentType)
        {
            return false;
        }

        uint length = node switch
        {
            CharacterData c => (uint)c.Data.Length,
            _ => (uint)node.ChildNodes.Length,
        };
        short first = range.ComparePoint(node, 0);
        short last = range.ComparePoint(node, length);
        return allowPartialContainment ? first <= 0 && last >= 0 : first == 0 && last == 0;
    }

    /// <summary>Implements the stringifier: the text of the range, or the empty string.</summary>
    public override partial string ToString() => _range?.ToString() ?? string.Empty;
}
