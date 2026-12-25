using System;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The viewport, screen and scrolling members of <c>Window</c> (CSSOM View §4 and §5). Sizes come from the document's layout provider
/// (zero without one). The window is not movable or resizable by script: <c>moveTo</c>, <c>moveBy</c>, <c>resizeTo</c> and <c>resizeBy</c> do
/// nothing, as for any window that is not a script-opened auxiliary window.
/// </summary>
public partial class Window
{
    private Screen? _screen;
    private VisualViewport? _visualViewport;
    private static readonly Task<ScrollResult> s_scrolled = Task.FromResult(new ScrollResult { Interrupted = false });

    internal DomHost? DocHost => _scripting?.Dom;

    private ILayoutProvider? LayoutProvider => DocHost?.Layout;

    private static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    /// <summary>Implements <c>screen</c>.</summary>
    public virtual partial Screen Screen => _screen ??= new Screen(DocHost);

    /// <summary>Implements <c>visualViewport</c>: there is no pinch zoom, so it mirrors the layout viewport.</summary>
    public virtual partial VisualViewport? VisualViewport => _visualViewport ??= new VisualViewport(DocHost);

    /// <summary>Implements <c>innerWidth</c>: the layout viewport width in CSS pixels, rounded, including any scroll bar.</summary>
    public virtual partial int InnerWidth => LayoutProvider is { } p ? Round(p.ViewportWidth) : 0;

    /// <summary>Implements <c>innerHeight</c>.</summary>
    public virtual partial int InnerHeight => LayoutProvider is { } p ? Round(p.ViewportHeight) : 0;

    /// <summary>Implements <c>outerWidth</c>: the window has no frame of its own, so it equals <see cref="InnerWidth"/>.</summary>
    public virtual partial int OuterWidth => InnerWidth;

    /// <summary>Implements <c>outerHeight</c>: equals <see cref="InnerHeight"/>.</summary>
    public virtual partial int OuterHeight => InnerHeight;

    /// <summary>Implements <c>scrollX</c>: the viewport's horizontal scroll offset, fractional.</summary>
    public virtual partial double ScrollX => LayoutProvider?.ViewportScrollX ?? 0;

    /// <summary>Implements <c>pageXOffset</c>, an alias of <see cref="ScrollX"/>.</summary>
    public virtual partial double PageXOffset => ScrollX;

    /// <summary>Implements <c>scrollY</c>.</summary>
    public virtual partial double ScrollY => LayoutProvider?.ViewportScrollY ?? 0;

    /// <summary>Implements <c>pageYOffset</c>, an alias of <see cref="ScrollY"/>.</summary>
    public virtual partial double PageYOffset => ScrollY;

    /// <summary>Implements <c>screenX</c>: the window's place on the screen from the host (0 when it gives none).</summary>
    public virtual partial int ScreenX => Round((LayoutProvider as IInputLayout)?.ScreenOffsetX ?? 0);

    /// <summary>Implements <c>screenLeft</c>, an alias of <see cref="ScreenX"/>.</summary>
    public virtual partial int ScreenLeft => ScreenX;

    /// <summary>Implements <c>screenY</c>: the window's place on the screen from the host (0 when it gives none).</summary>
    public virtual partial int ScreenY => Round((LayoutProvider as IInputLayout)?.ScreenOffsetY ?? 0);

    /// <summary>Implements <c>screenTop</c>, an alias of <see cref="ScreenY"/>.</summary>
    public virtual partial int ScreenTop => ScreenY;

    /// <summary>Implements <c>devicePixelRatio</c>: device pixels per CSS pixel; 1 when there is no layout.</summary>
    public virtual partial double DevicePixelRatio => DocHost?.Scripting?.Host.Settings.DevicePixelRatio ?? LayoutProvider?.DevicePixelRatio ?? 1;

    /// <summary>Implements <c>moveTo(x, y)</c>: does nothing.</summary>
    public virtual partial void MoveTo(int x, int y)
    {
    }

    /// <summary>Implements <c>moveBy(x, y)</c>: does nothing.</summary>
    public virtual partial void MoveBy(int x, int y)
    {
    }

    /// <summary>Implements <c>resizeTo(width, height)</c>: does nothing.</summary>
    public virtual partial void ResizeTo(int width, int height)
    {
    }

    /// <summary>Implements <c>resizeBy(x, y)</c>: does nothing.</summary>
    public virtual partial void ResizeBy(int x, int y)
    {
    }

    private Task<ScrollResult> ScrollCore(double? left, double? top, bool relative, ScrollBehavior behavior = ScrollBehavior.Auto)
    {
        if (DocHost is { } dom && dom.Layout is { } p)
        {
            double? x = left is { } l ? Element.Finite(l) : null;
            double? y = top is { } t ? Element.Finite(t) : null;
            if (relative)
            {
                x = p.ViewportScrollX + (x ?? 0);
                y = p.ViewportScrollY + (y ?? 0);
            }
            dom.Services.ScrollViewport(x, y, behavior);
        }
        return s_scrolled;
    }

    /// <summary>Implements <c>scroll(options)</c>: scrolls the viewport; a missing <c>left</c> or <c>top</c> keeps the current offset. A smooth scroll has only begun when it returns.</summary>
    public virtual partial Task<ScrollResult> Scroll(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: false, options?.Behavior ?? ScrollBehavior.Auto);

    /// <summary>Implements <c>scroll(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> Scroll(double x, double y) => ScrollCore(x, y, relative: false);

    /// <summary>Implements <c>scrollTo(options)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollTo(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: false, options?.Behavior ?? ScrollBehavior.Auto);

    /// <summary>Implements <c>scrollTo(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollTo(double x, double y) => ScrollCore(x, y, relative: false);

    /// <summary>Implements <c>scrollBy(options)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollBy(ScrollToOptions? options) => ScrollCore(options?.Left, options?.Top, relative: true, options?.Behavior ?? ScrollBehavior.Auto);

    /// <summary>Implements <c>scrollBy(x, y)</c>.</summary>
    public virtual partial Task<ScrollResult> ScrollBy(double x, double y) => ScrollCore(x, y, relative: true);
}
