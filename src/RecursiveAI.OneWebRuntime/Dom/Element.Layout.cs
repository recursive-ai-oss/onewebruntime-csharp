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

    /// <summary>
    /// Implements <c>currentCSSZoom</c> (CSSOM View §7.1): the effective zoom of the element, the product of the computed <c>zoom</c> of it and of its
    /// ancestors (CSS Viewport §5, a percentage is its number); 1 for an element without a box.
    /// </summary>
    public virtual partial double CurrentCSSZoom
    {
        get
        {
            if (Layout is not { } layout || !layout.HasBox(MNode))
            {
                return 1;
            }

            double zoom = 1;
            for (Element? e = this; e is not null; e = e.ParentElement ?? (e.ParentNode as ShadowRoot)?.Host)
            {
                zoom *= ZoomOf(layout, e);
            }

            return zoom;
        }
    }

    private static double ZoomOf(ILayoutProvider layout, Element e)
    {
        string? text = layout.GetResolvedValue(e.MNode, null, "zoom")?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return 1;
        }

        bool percent = text.EndsWith('%');
        if (!double.TryParse(percent ? text.AsSpan(0, text.Length - 1) : text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v) || v <= 0)
        {
            return 1;
        }

        return percent ? v / 100 : v;
    }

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
        if (Svg.SvgGeometry.TryClientRect(this, out DOMRect? svgRect))
        {
            if (svgRect is not null)
            {
                rects.Add(svgRect);
            }
        }
        else if (Layout is { } p)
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
    public virtual partial DOMRect GetBoundingClientRect() =>
        Svg.SvgGeometry.TryClientRect(this, out DOMRect? svgRect) ? svgRect ?? new DOMRect() : Layout is { } p ? DOMRect.From(p.GetBoundingClientRect(MNode)) : new DOMRect();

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

    /// <summary>Implements <c>scrollIntoView(arg)</c>: a boolean means block <c>start</c> (true) or <c>end</c> (false) with inline <c>nearest</c>. A smooth scroll has only begun when it returns, and the task is complete all the same.</summary>
    public virtual partial Task<ScrollResult> ScrollIntoView(Union<bool, ScrollIntoViewOptions>? arg)
    {
        ScrollAlignment block = ScrollAlignment.Start;
        ScrollAlignment inline = ScrollAlignment.Nearest;
        ScrollBehavior behavior = ScrollBehavior.Auto;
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
                behavior = o.Behavior;
            }
        }
        if (MNode.IsConnected)
        {
            Ctx.Services.ScrollIntoView(MNode, block, inline, behavior);
        }
        return s_scrolled;
    }

    /// <summary>Implements <c>scrollIntoViewIfNeeded(centerIfNeeded)</c>, which browsers have and no specification defines: a scrolling box that shows the element whole stays put, one that shows part of it moves the least, and one that shows none centres it (or, with false, moves the least).</summary>
    public virtual partial void ScrollIntoViewIfNeeded(bool centerIfNeeded)
    {
        if (MNode.IsConnected)
        {
            Ctx.Services.ScrollIntoViewIfNeeded(MNode, centerIfNeeded ? ScrollAlignment.Center : ScrollAlignment.Nearest);
        }
    }

    private static ScrollAlignment Align(ScrollLogicalPosition p) => p switch
    {
        ScrollLogicalPosition.Start => ScrollAlignment.Start,
        ScrollLogicalPosition.Center => ScrollAlignment.Center,
        ScrollLogicalPosition.End => ScrollAlignment.End,
        _ => ScrollAlignment.Nearest,
    };

    private Task<ScrollResult> ScrollCore(double? left, double? top, bool relative, ScrollBehavior behavior = ScrollBehavior.Auto)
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
            Ctx.Services.ScrollElement(MNode, x, y, behavior);
        }
        return s_scrolled;
    }

    /// <summary>Implements <c>scroll(options)</c>: a missing <c>left</c> or <c>top</c> keeps the current offset. A smooth scroll has only begun when it returns.</summary>
    public virtual partial Task<ScrollResult> Scroll(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: false, options?.Behavior ?? ScrollBehavior.Auto);

    /// <summary>Implements <c>scroll(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> Scroll(double x, double y) => ScrollCore(x, y, relative: false);

    /// <summary>Implements <c>scrollTo(options)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollTo(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: false, options?.Behavior ?? ScrollBehavior.Auto);

    /// <summary>Implements <c>scrollTo(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollTo(double x, double y) => ScrollCore(x, y, relative: false);

    /// <summary>Implements <c>scrollBy(options)</c>: moves from the current offset.</summary>
    public virtual partial Task<ScrollResult> ScrollBy(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: true, options?.Behavior ?? ScrollBehavior.Auto);

    /// <summary>Implements <c>scrollBy(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollBy(double x, double y) => ScrollCore(x, y, relative: true);
}

public partial class Document
{
    private ILayoutProvider? Layout => Ctx.Layout;

    /// <summary>Implements <c>scrollingElement</c> (CSSOM View §6.2): the root element, or in quirks mode the body element (whether the body is itself scrollable is not considered).</summary>
    public virtual partial Element? ScrollingElement => CompatMode == "BackCompat" ? Body : DocumentElement;

    /// <summary>Implements <c>elementFromPoint(x, y)</c>: the topmost element at a viewport point, or null outside the viewport or without layout.</summary>
    public virtual partial Element? ElementFromPoint(double x, double y) => PointQueries.ElementFromPoint(Ctx, MNode, x, y);

    /// <summary>Implements <c>elementsFromPoint(x, y)</c>: every element at the point, topmost first.</summary>
    public virtual partial IReadOnlyList<Element> ElementsFromPoint(double x, double y) => PointQueries.ElementsFromPoint(Ctx, MNode, x, y);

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

public partial class ShadowRoot
{
    /// <summary>Implements <c>elementFromPoint(x, y)</c> of DocumentOrShadowRoot (CSSOM View §6.2): the hit retargeted against this root.</summary>
    public virtual partial Element? ElementFromPoint(double x, double y) => PointQueries.ElementFromPoint(Ctx, MNode, x, y);

    /// <summary>Implements <c>elementsFromPoint(x, y)</c> of DocumentOrShadowRoot: every hit retargeted against this root, topmost first.</summary>
    public virtual partial IReadOnlyList<Element> ElementsFromPoint(double x, double y) => PointQueries.ElementsFromPoint(Ctx, MNode, x, y);
}

/// <summary>The hit-testing queries shared by documents and shadow roots.</summary>
internal static class PointQueries
{
    internal static Element? ElementFromPoint(DomHost ctx, RecursiveAI.OneHtml.Mutation.MutableNode scope, double x, double y) =>
        ctx.Layout is { } p && p.ElementFromPoint(x, y, scope.Kind == RecursiveAI.OneHtml.NodeKind.ShadowRoot ? scope : default) is { IsNull: false } hit
            ? ctx.Wrap(hit) as Element
            : null;

    internal static IReadOnlyList<Element> ElementsFromPoint(DomHost ctx, RecursiveAI.OneHtml.Mutation.MutableNode scope, double x, double y)
    {
        var result = new List<Element>();
        if (ctx.Layout is { } p)
        {
            var hits = new List<RecursiveAI.OneHtml.Mutation.MutableNode>();
            p.ElementsFromPoint(x, y, hits);
            foreach (var hit in hits)
            {
                if (Retarget(ctx, hit, scope) is { } e && (result.Count == 0 || !ReferenceEquals(result[^1], e)))
                {
                    result.Add(e);
                }
            }
        }
        return result;
    }

    // DOM §2.7 "retarget" against the context object: climb to a host while the hit's root is a shadow root that is not a shadow-including
    // inclusive ancestor of the context object (CSSOM View §6.2).
    internal static Element? Retarget(DomHost ctx, RecursiveAI.OneHtml.Mutation.MutableNode hit, RecursiveAI.OneHtml.Mutation.MutableNode scope)
    {
        if (hit.IsNull)
        {
            return null;
        }
        for (var root = hit.ContainingShadowRoot; !root.IsNull && !IsShadowIncludingInclusiveAncestor(root, scope); root = hit.ContainingShadowRoot)
        {
            hit = root.Host;
        }
        return ctx.Wrap(hit) as Element;
    }

    private static bool IsShadowIncludingInclusiveAncestor(RecursiveAI.OneHtml.Mutation.MutableNode ancestor, RecursiveAI.OneHtml.Mutation.MutableNode node)
    {
        for (var n = node; !n.IsNull;)
        {
            if (n == ancestor)
            {
                return true;
            }
            var p = n.Parent;
            if (p.IsNull)
            {
                n = n.Kind == RecursiveAI.OneHtml.NodeKind.ShadowRoot ? n.Host : default;
            }
            else
            {
                n = p;
            }
        }
        return false;
    }
}
