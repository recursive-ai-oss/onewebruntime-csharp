using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// CSSOM View §4.2 <c>Screen</c>. The host has no screen of its own to report, so the screen is the layout viewport; a document with no layout
/// provider reports zero sizes. Color and pixel depth are 24.
/// </summary>
public partial class Screen
{
    private readonly DomHost? _host;

    internal Screen(DomHost? host)
        : this()
    {
        _host = host;
    }

    private Html.ScreenOrientation? _orientation;

    internal PageSettings? HostSettings => Settings;

    internal Html.ScreenOrientation? ShownOrientation => _orientation;

    /// <summary><c>orientation</c> (Screen Orientation §4).</summary>
    public virtual partial Html.ScreenOrientation Orientation => _orientation ??= Html.ScreenOrientation.Make(this);

    private PageSettings? Settings => _host?.Scripting?.Host.Settings;

    private int Round(bool width) => (width ? Settings?.ScreenWidth : Settings?.ScreenHeight) is { } set ? set : _host?.Layout is { } p ? (int)Math.Round(width ? p.ViewportWidth : p.ViewportHeight, MidpointRounding.AwayFromZero) : 0;

    /// <summary>Implements <c>availWidth</c>.</summary>
    public virtual partial int AvailWidth => Round(true);

    /// <summary>Implements <c>availHeight</c>.</summary>
    public virtual partial int AvailHeight => Round(false);

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial int Width => Round(true);

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial int Height => Round(false);

    /// <summary>Implements <c>colorDepth</c>: 24.</summary>
    public virtual partial uint ColorDepth => 24;

    /// <summary>Implements <c>pixelDepth</c>: 24.</summary>
    public virtual partial uint PixelDepth => 24;
}

/// <summary>
/// CSSOM View §4.3 <c>VisualViewport</c>. There is no pinch zoom, so the visual viewport is the layout viewport: scale 1, no offset, the
/// page position is the scroll position.
/// </summary>
public partial class VisualViewport
{
    private readonly DomHost? _host;

    internal VisualViewport(DomHost? host)
        : this()
    {
        _host = host;
    }

    /// <summary>Implements <c>offsetLeft</c>: 0.</summary>
    public virtual partial double OffsetLeft => 0;

    /// <summary>Implements <c>offsetTop</c>: 0.</summary>
    public virtual partial double OffsetTop => 0;

    /// <summary>Implements <c>pageLeft</c>: the horizontal scroll position.</summary>
    public virtual partial double PageLeft => _host?.Layout?.ViewportScrollX ?? 0;

    /// <summary>Implements <c>pageTop</c>: the vertical scroll position.</summary>
    public virtual partial double PageTop => _host?.Layout?.ViewportScrollY ?? 0;

    /// <summary>Implements <c>width</c>: the layout viewport width.</summary>
    public virtual partial double Width => _host?.Layout?.ViewportWidth ?? 0;

    /// <summary>Implements <c>height</c>: the layout viewport height.</summary>
    public virtual partial double Height => _host?.Layout?.ViewportHeight ?? 0;

    /// <summary>Implements <c>scale</c>: 1.</summary>
    public virtual partial double Scale => 1;
}

/// <summary>CSSOM View §6.2 <c>CaretPosition</c>: a text position found by <c>caretPositionFromPoint</c>.</summary>
public partial class CaretPosition
{
    private readonly Node _node = null!;
    private readonly uint _offset;

    internal CaretPosition(Node node, uint offset)
        : this()
    {
        _node = node;
        _offset = offset;
    }

    /// <summary>Implements <c>offsetNode</c>.</summary>
    public virtual partial Node OffsetNode => _node;

    /// <summary>Implements <c>offset</c>: the UTF-16 offset in <see cref="OffsetNode"/>.</summary>
    public virtual partial uint Offset => _offset;

    /// <summary>Implements <c>getClientRect()</c>: the rectangle of the caret. The layout provider reports no caret geometry, so this is always null (the specification allows null when there is no such rectangle).</summary>
    public virtual partial DOMRect? GetClientRect() => null;
}
