using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneHtml;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The layout members of <c>Element</c> (CSSOM View §6 and §7: rectangles, client and scroll metrics, scrolling). Each query first brings
/// style and layout up to date for the document's pending edits, through the host's layout provider; a document with no provider answers as
/// a document that is not rendered (zeros, no rectangles), and scrolling does nothing. Event-loop thread only.
/// </summary>
public partial class Element
{
    private ILayoutProvider? Layout => Ctx.Layout;

    private static readonly Task<ScrollResult> s_scrolled = Task.FromResult(new ScrollResult { Interrupted = false });

    // CSSOM View §6: non-finite scroll coordinates are treated as zero.
    internal static double Finite(double v) => double.IsFinite(v) ? v : 0;

    /// <summary>Implements <c>scrollTop</c>: the vertical scroll offset in CSS pixels, fractional; the viewport's for the root element. Setting scrolls the element, clamped to its range, and queues a <c>scroll</c> event when it moved.</summary>
    public virtual partial double ScrollTop
    {
        get => Layout?.ScrollTop(MNode) ?? 0;
        set => Ctx.Services.ScrollElement(MNode, null, Finite(value));
    }

    /// <summary>Implements <c>scrollLeft</c>; see <see cref="ScrollTop"/>.</summary>
    public virtual partial double ScrollLeft
    {
        get => Layout?.ScrollLeft(MNode) ?? 0;
        set => Ctx.Services.ScrollElement(MNode, Finite(value), null);
    }

    /// <summary>Implements <c>scrollWidth</c>: the width of the scrollable overflow area, rounded; 0 without a box.</summary>
    public virtual partial int ScrollWidth => Layout?.ScrollWidth(MNode) ?? 0;

    /// <summary>Implements <c>scrollHeight</c>.</summary>
    public virtual partial int ScrollHeight => Layout?.ScrollHeight(MNode) ?? 0;

    /// <summary>Implements <c>clientTop</c>: the top border width, rounded.</summary>
    public virtual partial int ClientTop => Layout?.ClientTop(MNode) ?? 0;

    /// <summary>Implements <c>clientLeft</c>.</summary>
    public virtual partial int ClientLeft => Layout?.ClientLeft(MNode) ?? 0;

    /// <summary>Implements <c>clientWidth</c>: the padding box width without scroll bars, rounded; the viewport's for the root element.</summary>
    public virtual partial int ClientWidth => Layout?.ClientWidth(MNode) ?? 0;

    /// <summary>Implements <c>clientHeight</c>.</summary>
    public virtual partial int ClientHeight => Layout?.ClientHeight(MNode) ?? 0;

    /// <summary>Implements <c>getClientRects()</c>: one rectangle per box fragment, in the viewport; empty without a box.</summary>
    public virtual partial DOMRectList GetClientRects()
    {
        var rects = new List<DOMRect>();
        if (Layout is { } p)
        {
            var raw = new List<LayoutRect>();
            p.GetClientRects(MNode, raw);
            foreach (LayoutRect r in raw)
            {
                rects.Add(DOMRect.From(r));
            }
        }
        return new DOMRectList(rects);
    }

    /// <summary>Implements <c>getBoundingClientRect()</c>: the union of the client rects in the viewport; all zero without a box.</summary>
    public virtual partial DOMRect GetBoundingClientRect() => Layout is { } p ? DOMRect.From(p.GetBoundingClientRect(MNode)) : new DOMRect();

    /// <summary>
    /// Implements <c>checkVisibility(options)</c> (CSSOM View §6.1): false when the element has no box or sits inside <c>content-visibility: hidden</c>;
    /// with the options, also false for <c>opacity: 0</c> (<c>checkOpacity</c>, <c>opacityProperty</c>), a <c>visibility</c> other than
    /// <c>visible</c> (<c>checkVisibilityCSS</c>, <c>visibilityProperty</c>) and skipped <c>content-visibility: auto</c> content. Without a layout provider: false.
    /// </summary>
    public virtual partial bool CheckVisibility(CheckVisibilityOptions? options)
    {
        if (Layout is not { } p || !MNode.IsConnected)
        {
            return false;
        }
        var o = new LayoutVisibilityOptions(
            options is { } a && (a.CheckOpacity || a.OpacityProperty),
            options is { } b && (b.CheckVisibilityCSS || b.VisibilityProperty),
            options is { ContentVisibilityAuto: true });
        return p.CheckVisibility(MNode, in o);
    }

    /// <summary>Implements <c>scrollIntoView(arg)</c>: a boolean means block <c>start</c> (true) or <c>end</c> (false) with inline <c>nearest</c>. Scrolling is instant whatever <c>behavior</c> says, so the task is complete when it returns.</summary>
    public virtual partial Task<ScrollResult> ScrollIntoView(Union<bool, ScrollIntoViewOptions>? arg)
    {
        ScrollAlignment block = ScrollAlignment.Start;
        ScrollAlignment inline = ScrollAlignment.Nearest;
        if (arg is { } a)
        {
            if (a.Is1)
            {
                block = a.As1() ? ScrollAlignment.Start : ScrollAlignment.End;
            }
            else
            {
                ScrollIntoViewOptions o = a.As2();
                block = Align(o.Block);
                inline = Align(o.Inline);
            }
        }
        if (MNode.IsConnected)
        {
            Ctx.Services.ScrollIntoView(MNode, block, inline);
        }
        return s_scrolled;
    }

    private static ScrollAlignment Align(ScrollLogicalPosition p) => p switch
    {
        ScrollLogicalPosition.Start => ScrollAlignment.Start,
        ScrollLogicalPosition.Center => ScrollAlignment.Center,
        ScrollLogicalPosition.End => ScrollAlignment.End,
        _ => ScrollAlignment.Nearest,
    };

    private Task<ScrollResult> ScrollCore(double? left, double? top, bool relative)
    {
        if (Layout is { } p)
        {
            double? x = left is { } l ? Finite(l) : null;
            double? y = top is { } t ? Finite(t) : null;
            if (relative)
            {
                x = p.ScrollLeft(MNode) + (x ?? 0);
                y = p.ScrollTop(MNode) + (y ?? 0);
            }
            Ctx.Services.ScrollElement(MNode, x, y);
        }
        return s_scrolled;
    }

    /// <summary>Implements <c>scroll(options)</c>: a missing <c>left</c> or <c>top</c> keeps the current offset. Instant; the task is complete when it returns.</summary>
    public virtual partial Task<ScrollResult> Scroll(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: false);

    /// <summary>Implements <c>scroll(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> Scroll(double x, double y) => ScrollCore(x, y, relative: false);

    /// <summary>Implements <c>scrollTo(options)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollTo(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: false);

    /// <summary>Implements <c>scrollTo(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollTo(double x, double y) => ScrollCore(x, y, relative: false);

    /// <summary>Implements <c>scrollBy(options)</c>: moves from the current offset.</summary>
    public virtual partial Task<ScrollResult> ScrollBy(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: true);

    /// <summary>Implements <c>scrollBy(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollBy(double x, double y) => ScrollCore(x, y, relative: true);
}

public partial class Document
{
    private ILayoutProvider? Layout => Ctx.Layout;

    /// <summary>Implements <c>scrollingElement</c> (CSSOM View §6.2): the root element. Quirks-mode documents, which name the body, are not told apart.</summary>
    public virtual partial Element? ScrollingElement => DocumentElement;

    // CSSOM View §6.2: a result inside a shadow tree is retargeted against the document, so it is the host that is seen from here.
    private Element? Retarget(RecursiveAI.OneHtml.Mutation.MutableNode hit)
    {
        if (hit.IsNull)
        {
            return null;
        }
        for (var root = hit.ContainingShadowRoot; !root.IsNull; root = hit.ContainingShadowRoot)
        {
            hit = root.Host;
        }
        return Ctx.Wrap(hit) as Element;
    }

    /// <summary>Implements <c>elementFromPoint(x, y)</c>: the topmost element at a viewport point, or null outside the viewport or without layout.</summary>
    public virtual partial Element? ElementFromPoint(double x, double y) => Layout is { } p ? Retarget(p.ElementFromPoint(x, y)) : null;

    /// <summary>Implements <c>elementsFromPoint(x, y)</c>: every element at the point, topmost first.</summary>
    public virtual partial IReadOnlyList<Element> ElementsFromPoint(double x, double y)
    {
        var result = new List<Element>();
        if (Layout is { } p)
        {
            var hits = new List<RecursiveAI.OneHtml.Mutation.MutableNode>();
            p.ElementsFromPoint(x, y, hits);
            foreach (var hit in hits)
            {
                if (Retarget(hit) is { } e && (result.Count == 0 || !ReferenceEquals(result[^1], e)))
                {
                    result.Add(e);
                }
            }
        }
        return result;
    }

    /// <summary>Implements <c>caretPositionFromPoint(x, y, options)</c>: the text position under the point; null outside the viewport, over no text, or without layout.</summary>
    public virtual partial CaretPosition? CaretPositionFromPoint(double x, double y, CaretPositionFromPointOptions? options)
    {
        if (Layout is { } p && p.CaretPositionFromPoint(x, y, out var node, out int offset) && Ctx.Wrap(node) is { } n)
        {
            return new CaretPosition(n, (uint)Math.Max(0, offset));
        }
        return null;
    }
}
