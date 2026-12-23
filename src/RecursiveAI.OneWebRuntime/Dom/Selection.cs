using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;
using OneFocus = RecursiveAI.OneHtml.Events.Focus;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The selection of a document (Selection API §3): at most one <see cref="Range"/>, an anchor and a focus derived from it and its direction.
/// <see cref="Document.GetSelection"/> returns the one selection of a document that has a window.
/// </summary>
/// <remarks>
/// The range is held by reference, so changes a script makes to it afterwards are the selection's changes. Every change of the associated
/// range (replaced, removed, or a boundary point set through the range) schedules one <c>selectionchange</c> event at the document
/// (§6.2.1). The platform never changes a selection by itself: there is no pointer or keyboard selection in this host.
/// Threading: event-loop thread only.
/// </remarks>
public partial class Selection
{
    private enum SelectionDirection
    {
        Directionless,
        Forwards,
        Backwards,
    }

    private readonly Document _document = null!;
    private Range? _range;
    private SelectionDirection _direction;
    private bool _scheduled;

    // True from a change the platform made (a script, or a live range following an edit) until the renderer that edits the document has been told: it
    // keeps the caret of an editing host, so it must hold the same selection before it types at it.
    private bool _toRenderer;

    /// <summary>True while the platform's selection is being handed to the renderer, whose echo of it is not a change.</summary>
    internal bool IsPushing { get; private set; }

    internal Selection(Document document)
        : this()
    {
        _document = document;
    }

    // "Empty", or an end of the range is outside the document tree (§3 rangeCount).
    private bool IsEmptyOrDetached => _range is null || !InDocumentTree(_range.StartContainer) || !InDocumentTree(_range.EndContainer);

    private bool InDocumentTree(Node node) => ReferenceEquals(node.GetRootNode(null), _document);

    private (Node Node, uint Offset)? Anchor => _range is null ? null : _direction == SelectionDirection.Forwards ? (_range.StartContainer, _range.StartOffset) : (_range.EndContainer, _range.EndOffset);

    private (Node Node, uint Offset)? Focus => _range is null ? null : _direction == SelectionDirection.Forwards ? (_range.EndContainer, _range.EndOffset) : (_range.StartContainer, _range.StartOffset);

    /// <summary>Implements <c>anchorNode</c>: null when the selection is empty or the anchor is not in the document tree.</summary>
    public virtual partial Node? AnchorNode => Anchor is { } a && InDocumentTree(a.Node) ? a.Node : null;

    /// <summary>Implements <c>anchorOffset</c>.</summary>
    public virtual partial uint AnchorOffset => Anchor is { } a && InDocumentTree(a.Node) ? a.Offset : 0;

    /// <summary>Implements <c>focusNode</c>.</summary>
    public virtual partial Node? FocusNode => Focus is { } f && InDocumentTree(f.Node) ? f.Node : null;

    /// <summary>Implements <c>focusOffset</c>.</summary>
    public virtual partial uint FocusOffset => Focus is { } f && InDocumentTree(f.Node) ? f.Offset : 0;

    /// <summary>Implements <c>isCollapsed</c>: true when the anchor and focus are the same point, and for an empty selection.</summary>
    public virtual partial bool IsCollapsed => _range is null || _range.Collapsed;

    /// <summary>Implements <c>rangeCount</c>.</summary>
    public virtual partial uint RangeCount => IsEmptyOrDetached ? 0u : 1u;

    /// <summary>Implements <c>type</c>: <c>None</c>, <c>Caret</c> or <c>Range</c>.</summary>
    public virtual partial string Type => IsEmptyOrDetached ? "None" : _range!.Collapsed ? "Caret" : "Range";

    /// <summary>Implements <c>direction</c>: <c>none</c>, <c>forward</c> or <c>backward</c>.</summary>
    public virtual partial string Direction => IsEmptyOrDetached ? "none" : _direction switch
    {
        SelectionDirection.Forwards => "forward",
        SelectionDirection.Backwards => "backward",
        _ => "none",
    };

    /// <summary>Implements <c>getRangeAt(index)</c>: the range itself, not a copy.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> when <paramref name="index"/> is not 0 or the selection is empty.</exception>
    public virtual partial Range GetRangeAt(uint index)
    {
        if (index != 0 || IsEmptyOrDetached)
        {
            throw new DomException("The selection has no range at index " + index + ".", "IndexSizeError");
        }
        return _range!;
    }

    /// <summary>Implements <c>addRange(range)</c>: ignored when the range is in another tree or the selection already has a range.</summary>
    public virtual partial void AddRange(Range range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (!ReferenceEquals(range.StartContainer.GetRootNode(null), _document) || !ReferenceEquals(range.EndContainer.GetRootNode(null), _document) || RangeCount != 0)
        {
            return;
        }
        SetRange(range, SelectionDirection.Directionless);
    }

    /// <summary>Implements <c>removeRange(range)</c>.</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> when <paramref name="range"/> is not the selection's range.</exception>
    public virtual partial void RemoveRange(Range range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (!ReferenceEquals(_range, range))
        {
            throw new DomException("The range is not in the selection.", "NotFoundError");
        }
        SetRange(null, SelectionDirection.Directionless);
    }

    /// <summary>Implements <c>removeAllRanges()</c>.</summary>
    public virtual partial void RemoveAllRanges()
    {
        if (_range is not null)
        {
            SetRange(null, SelectionDirection.Directionless);
        }
    }

    /// <summary>Implements <c>empty()</c>, an alias of <c>removeAllRanges()</c>.</summary>
    public virtual partial void Empty() => RemoveAllRanges();

    /// <summary>Implements <c>getComposedRanges(options)</c>: the range with boundary points moved out of shadow trees that are not listed.</summary>
    public virtual partial IReadOnlyList<StaticRange> GetComposedRanges(GetComposedRangesOptions? options)
    {
        if (_range is null)
        {
            return [];
        }
        IReadOnlyList<ShadowRoot> roots = options?.ShadowRoots ?? [];
        Node startNode = _range.StartContainer;
        uint startOffset = _range.StartOffset;
        while (startNode.GetRootNode(null) is ShadowRoot sr && !Covered(sr, roots))
        {
            startOffset = (uint)IndexOf(sr.Host);
            startNode = sr.Host.ParentNode ?? sr.Host;
        }
        Node endNode = _range.EndContainer;
        uint endOffset = _range.EndOffset;
        while (endNode.GetRootNode(null) is ShadowRoot er && !Covered(er, roots))
        {
            endOffset = (uint)IndexOf(er.Host) + 1;
            endNode = er.Host.ParentNode ?? er.Host;
        }
        return [new StaticRange(new StaticRangeInit { StartContainer = startNode, StartOffset = startOffset, EndContainer = endNode, EndOffset = endOffset })];
    }

    // Whether the shadow root is a shadow-including inclusive ancestor of one of the listed roots.
    private static bool Covered(ShadowRoot root, IReadOnlyList<ShadowRoot> listed)
    {
        foreach (ShadowRoot candidate in listed)
        {
            Node n = candidate;
            while (true)
            {
                if (ReferenceEquals(n, root) || ReferenceEquals(n.GetRootNode(null), root))
                {
                    return true;
                }
                if (n.GetRootNode(null) is ShadowRoot outer)
                {
                    n = outer.Host;
                    continue;
                }
                break;
            }
        }
        return false;
    }

    private static int IndexOf(Node node)
    {
        int i = 0;
        for (Node? s = node.PreviousSibling; s is not null; s = s.PreviousSibling)
        {
            i++;
        }
        return i;
    }

    /// <summary>Implements <c>collapse(node, offset)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidNodeTypeError</c> for a document type, <c>IndexSizeError</c> for an offset past the node's length.</exception>
    public virtual partial void Collapse(Node? node, uint offset)
    {
        if (node is null)
        {
            RemoveAllRanges();
            return;
        }
        CheckBoundary(node, offset);
        if (!ReferenceEquals(node.GetRootNode(new GetRootNodeOptions { Composed = true }), _document))
        {
            return;
        }
        var range = new Range(_document);
        range.SetStart(node, offset);
        range.SetEnd(node, offset);
        SetRange(range, SelectionDirection.Directionless);
    }

    /// <summary>Implements <c>setPosition(node, offset)</c>, an alias of <c>collapse()</c>.</summary>
    public virtual partial void SetPosition(Node? node, uint offset) => Collapse(node, offset);

    /// <summary>Implements <c>collapseToStart()</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the selection is empty.</exception>
    public virtual partial void CollapseToStart()
    {
        if (_range is null)
        {
            throw new DomException("The selection is empty.", "InvalidStateError");
        }
        Node n = _range.StartContainer;
        uint o = _range.StartOffset;
        var range = new Range(_document);
        range.SetStart(n, o);
        range.SetEnd(n, o);
        SetRange(range, SelectionDirection.Directionless);
    }

    /// <summary>Implements <c>collapseToEnd()</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the selection is empty.</exception>
    public virtual partial void CollapseToEnd()
    {
        if (_range is null)
        {
            throw new DomException("The selection is empty.", "InvalidStateError");
        }
        Node n = _range.EndContainer;
        uint o = _range.EndOffset;
        var range = new Range(_document);
        range.SetStart(n, o);
        range.SetEnd(n, o);
        SetRange(range, SelectionDirection.Directionless);
    }

    /// <summary>Implements <c>extend(node, offset)</c>: moves the focus, keeping the anchor.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the selection is empty.</exception>
    public virtual partial void Extend(Node node, uint offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.GetRootNode(new GetRootNodeOptions { Composed = true }), _document))
        {
            return;
        }
        if (_range is null)
        {
            throw new DomException("The selection is empty.", "InvalidStateError");
        }
        CheckBoundary(node, offset);
        var (anchorNode, anchorOffset) = Anchor!.Value;
        var range = new Range(_document);
        bool newFocusBeforeAnchor;
        if (!ReferenceEquals(node.GetRootNode(null), _range.StartContainer.GetRootNode(null)))
        {
            range.SetStart(node, offset);
            range.SetEnd(node, offset);
            newFocusBeforeAnchor = false;
        }
        else if (Range.ComparePoints(anchorNode, anchorOffset, node, offset) <= 0)
        {
            range.SetStart(anchorNode, anchorOffset);
            range.SetEnd(node, offset);
            newFocusBeforeAnchor = false;
        }
        else
        {
            range.SetStart(node, offset);
            range.SetEnd(anchorNode, anchorOffset);
            newFocusBeforeAnchor = true;
        }
        SetRange(range, newFocusBeforeAnchor ? SelectionDirection.Backwards : SelectionDirection.Forwards);
    }

    /// <summary>Implements <c>setBaseAndExtent(anchorNode, anchorOffset, focusNode, focusOffset)</c>.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> for an offset past its node's length, <c>InvalidNodeTypeError</c> for a document type.</exception>
    public virtual partial void SetBaseAndExtent(Node anchorNode, uint anchorOffset, Node focusNode, uint focusOffset)
    {
        ArgumentNullException.ThrowIfNull(anchorNode);
        ArgumentNullException.ThrowIfNull(focusNode);
        CheckBoundary(anchorNode, anchorOffset);
        CheckBoundary(focusNode, focusOffset);
        if (!ReferenceEquals(anchorNode.GetRootNode(new GetRootNodeOptions { Composed = true }), _document)
            || !ReferenceEquals(focusNode.GetRootNode(new GetRootNodeOptions { Composed = true }), _document))
        {
            return;
        }
        var range = new Range(_document);
        bool anchorBefore = Range.ComparePoints(anchorNode, anchorOffset, focusNode, focusOffset) < 0;
        if (anchorBefore)
        {
            range.SetStart(anchorNode, anchorOffset);
            range.SetEnd(focusNode, focusOffset);
        }
        else
        {
            range.SetStart(focusNode, focusOffset);
            range.SetEnd(anchorNode, anchorOffset);
        }
        bool focusBefore = Range.ComparePoints(focusNode, focusOffset, anchorNode, anchorOffset) < 0;
        SetRange(range, focusBefore ? SelectionDirection.Backwards : SelectionDirection.Forwards);
    }

    /// <summary>Implements <c>selectAllChildren(node)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidNodeTypeError</c> for a document type.</exception>
    public virtual partial void SelectAllChildren(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.NodeType == Node.DocumentTypeNode)
        {
            throw new DomException("A selection cannot select the children of a document type.", "InvalidNodeTypeError");
        }
        if (!ReferenceEquals(node.GetRootNode(null), _document))
        {
            return;
        }
        var range = new Range(_document);
        range.SelectNodeContents(node);
        SetRange(range, SelectionDirection.Forwards);
    }

    /// <summary>
    /// Implements <c>modify(alter, direction, granularity)</c> for arguments the spec accepts: the direction is set, but there is no text
    /// layout behind the selection, so the focus does not move.
    /// </summary>
    public virtual partial void Modify(string? alter, string? direction, string? granularity)
    {
        if (alter is null || direction is null || granularity is null
            || !(alter.Equals("extend", StringComparison.OrdinalIgnoreCase) || alter.Equals("move", StringComparison.OrdinalIgnoreCase))
            || !IsOneOf(direction, "forward", "backward", "left", "right")
            || !IsOneOf(granularity, "character", "word", "sentence", "line", "paragraph", "lineboundary", "sentenceboundary", "paragraphboundary", "documentboundary")
            || _range is null)
        {
            return;
        }
        bool forwards = direction.Equals("forward", StringComparison.OrdinalIgnoreCase) || direction.Equals("right", StringComparison.OrdinalIgnoreCase);
        _direction = forwards ? SelectionDirection.Forwards : SelectionDirection.Backwards;
    }

    private static bool IsOneOf(string value, params string[] options)
    {
        foreach (string o in options)
        {
            if (value.Equals(o, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Implements <c>deleteFromDocument()</c>: deletes the range's contents when the selection is not empty.</summary>
    protected virtual partial void DeleteFromDocumentCore()
    {
        if (!IsEmptyOrDetached)
        {
            _range!.DeleteContents();
        }
    }

    /// <summary>Implements <c>containsNode(node, allowPartialContainment)</c>.</summary>
    public virtual partial bool ContainsNode(Node node, bool allowPartialContainment)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (IsEmptyOrDetached || !ReferenceEquals(node.GetRootNode(null), _document))
        {
            return false;
        }
        // The node is contained when the range covers the node entirely; partially when the range intersects it.
        if (allowPartialContainment)
        {
            return _range!.IntersectsNode(node);
        }
        Node? parent = node.ParentNode;
        if (parent is null)
        {
            return true;
        }
        int index = IndexOf(node);
        return _range!.ComparePoint(parent, (uint)index) == 0 && _range.ComparePoint(parent, (uint)index + 1) == 0;
    }

    /// <summary>Implements the stringifier: the text of the range, or the empty string.</summary>
    public override partial string ToString() => IsEmptyOrDetached ? string.Empty : _range!.ToString();

    private static void CheckBoundary(Node node, uint offset)
    {
        if (node.NodeType == Node.DocumentTypeNode)
        {
            throw new DomException("A selection cannot be in a document type.", "InvalidNodeTypeError");
        }
        if (offset > NodeLength(node))
        {
            throw new DomException("The offset " + offset + " is past the end of the node.", "IndexSizeError");
        }
    }

    private static uint NodeLength(Node node) => (uint)DomAlgorithms.Length(node.MNode);

    private void SetRange(Range? range, SelectionDirection direction, bool notify = true)
    {
        if (!ReferenceEquals(_range, range))
        {
            if (_range is not null)
            {
                _range.SelectionOwner = null;
            }
            _range = range;
            if (range is not null)
            {
                range.SelectionOwner = this;
            }
        }
        _direction = direction;
        if (notify)
        {
            RangeChanged();
        }
        else
        {
            _toRenderer = false;
        }
    }

    private bool _rendererEcho;

    /// <summary>Whether this is the platform's own <c>selectionchange</c> being dispatched.</summary>
    internal bool IsFiring { get; private set; }

    /// <summary>Whether the renderer's next <c>selectionchange</c> repeats one already scheduled here; asking uses it up.</summary>
    internal bool TakeRendererEcho()
    {
        bool echo = _rendererEcho;
        _rendererEcho = false;
        return echo;
    }

    /// <summary>Selection API §6.2.1: schedules one <c>selectionchange</c> event at the document, however many changes come before it runs.</summary>
    internal void RangeChanged()
    {
        _toRenderer = true;
        if (_scheduled)
        {
            return;
        }
        _scheduled = true;
        void FireSelectionChange()
        {
            _scheduled = false;
            // §6.2.2: at a document the event does not bubble and cannot be canceled.
            IsFiring = true;
            try
            {
                Fire.Simple(_document, "selectionchange");
            }
            finally
            {
                IsFiring = false;
            }
        }
        // The user interaction task source; without an event loop the event is fired at once.
        if (_document.Ctx.Loop is { } loop)
        {
            loop.QueueTask(Hosting.TaskSource.UserInteraction, FireSelectionChange);
        }
        else
        {
            FireSelectionChange();
        }
    }

    /// <summary>
    /// Tells the renderer that edits editing hosts about a selection the platform changed since it last agreed with it (HTML §6.8 editing host: typing
    /// goes to the selection). Called before trusted keyboard, composition and text input is interpreted. Does nothing when nothing changed or no
    /// renderer edits the document.
    /// </summary>
    internal void PushToRenderer()
    {
        if (_document.Ctx.CreatedInputLayout is not { } layout || !(_toRenderer || RendererSelectionIsStale(layout)))
        {
            return;
        }
        _toRenderer = false;
        // The renderer fires selectionchange for what it is given; script has been told of this change already.
        bool had = layout.TryGetDocumentSelection(out var an0, out int ao0, out var fn0, out int fo0);
        IsPushing = true;
        try
        {
            if (IsEmptyOrDetached)
            {
                layout.SetDocumentSelection(default, 0, default, 0);
            }
            else if (Anchor is { } a && Focus is { } f)
            {
                layout.SetDocumentSelection(a.Node.MNode, (int)a.Offset, f.Node.MNode, (int)f.Offset);
            }
        }
        finally
        {
            IsPushing = false;
        }
        bool has = layout.TryGetDocumentSelection(out var an1, out int ao1, out var fn1, out int fo1);
        _rendererEcho |= had != has || (has && (an0 != an1 || ao0 != ao1 || fn0 != fn1 || fo0 != fo1));
    }

    // A script can replace the nodes the caret is in (an editor re-rendering its line after an edit) and leave the platform's selection where the
    // removal moved it (DOM §5.5 live range removal steps), which is no change the platform notices. The renderer's selection then names nodes that
    // are gone and typing would find no place, so a selection that is missing or not in the tree counts as out of date.
    private bool RendererSelectionIsStale(Host.IInputLayout layout)
    {
        if (IsEmptyOrDetached)
        {
            return false;
        }
        if (!layout.TryGetDocumentSelection(out var an, out _, out var fn, out _))
        {
            return true;
        }
        try
        {
            return an.IsNull || fn.IsNull || !an.IsConnected || !fn.IsConnected;
        }
        catch (RecursiveAI.OneHtml.Mutation.DomException)
        {
            return true;
        }
    }

    // The renderer's selection can be in a shadow tree (a focused text control there). This selection only holds points of the document tree, so
    // such a point becomes the outermost shadow host's place in its parent, as browsers report it. Holding the shadow point instead would never
    // compare equal to what the renderer holds, and each read back would schedule another selectionchange.
    private bool TryRetarget(Node node, ref int offset, out Node retargeted)
    {
        retargeted = node;
        while (retargeted.GetRootNode(null) is ShadowRoot root)
        {
            Element host = root.Host;
            if (host.ParentNode is not { } parent)
            {
                return false;
            }
            offset = 0;
            for (Node? sibling = host.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
            {
                offset++;
            }
            retargeted = parent;
        }
        return InDocumentTree(retargeted);
    }

    /// <summary>
    /// Takes the selection the renderer holds after a user edit or movement (a caret placed by a press, moved by a key, or left after typing) into this
    /// selection without scheduling <c>selectionchange</c>: the renderer fires that event itself. Does nothing when the renderer holds no selection.
    /// </summary>
    internal void PullFromRenderer()
    {
        if (_toRenderer || _document.Ctx.CreatedInputLayout is not { } layout
            || !layout.TryGetDocumentSelection(out var an, out int ao, out var fn, out int fo)
            || _document.Ctx.Wrap(an) is not { } anchorNode || _document.Ctx.Wrap(fn) is not { } focusNode
            || !TryRetarget(anchorNode, ref ao, out Node anchor) || !TryRetarget(focusNode, ref fo, out Node focus))
        {
            return;
        }
        if (!IsEmptyOrDetached && Anchor is { } a && Focus is { } f
            && ReferenceEquals(a.Node, anchor) && a.Offset == (uint)ao && ReferenceEquals(f.Node, focus) && f.Offset == (uint)fo)
        {
            _toRenderer = false;
            return;
        }
        var range = new Range(_document);
        int order = Range.ComparePoints(anchor, (uint)ao, focus, (uint)fo);
        if (order <= 0)
        {
            range.SetStart(anchor, (uint)ao);
            range.SetEnd(focus, (uint)fo);
        }
        else
        {
            range.SetStart(focus, (uint)fo);
            range.SetEnd(anchor, (uint)ao);
        }
        // A focused text control's selection is reported at the control's place in the document. Its selectionchange is the one at the control, so
        // the document gets none of its own (observed in Chrome).
        MutableNode focused = OneFocus.FocusedElement(_document.Ctx.Document);
        if (!focused.IsNull && layout.TryGetTextSelection(focused, out _, out _))
        {
            SetRange(range, SelectionDirection.Forwards, notify: false);
            return;
        }
        // The user moved the selection: the event is scheduled here, so that it does not wait for the renderer's next frame.
        SetRange(range, order > 0 ? SelectionDirection.Backwards : SelectionDirection.Forwards, notify: true);
        _toRenderer = false;
        _rendererEcho = true;
    }
}

public partial class Document
{
    private Selection? _selection;

    /// <summary>Implements <c>getSelection()</c> (Selection API §4.1): the document's selection, or null for a document without a browsing context.</summary>
    public virtual partial Selection? GetSelection() => Ctx.DefaultView is null ? null : _selection ??= new Selection(this);
}
