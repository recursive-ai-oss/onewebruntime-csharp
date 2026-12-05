using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The <c>offset*</c> members of <c>HTMLElement</c> (CSSOM View §6.1); see <see cref="Element"/> for how layout answers.</summary>
public partial class HTMLElement
{
    private ILayoutProvider? LayoutProvider => Ctx.Layout;

    /// <summary>Implements <c>offsetParent</c>: the nearest positioned ancestor, the body or a table part; null for an element with no box, the root, the body and fixed-position elements.</summary>
    public virtual partial Element? OffsetParent => LayoutProvider is { } p ? PointQueries.Retarget(Ctx, p.OffsetParent(MNode), MNode) : null; // CSSOM View §6.1: the result is retargeted against the element

    /// <summary>Implements <c>offsetTop</c>: the border box's distance below the offset parent's padding edge, rounded.</summary>
    public virtual partial int OffsetTop => LayoutProvider?.OffsetTop(MNode) ?? 0;

    /// <summary>Implements <c>offsetLeft</c>.</summary>
    public virtual partial int OffsetLeft => LayoutProvider?.OffsetLeft(MNode) ?? 0;

    /// <summary>Implements <c>offsetWidth</c>: the border box width, rounded.</summary>
    public virtual partial int OffsetWidth => LayoutProvider?.OffsetWidth(MNode) ?? 0;

    /// <summary>Implements <c>offsetHeight</c>.</summary>
    public virtual partial int OffsetHeight => LayoutProvider?.OffsetHeight(MNode) ?? 0;
}
