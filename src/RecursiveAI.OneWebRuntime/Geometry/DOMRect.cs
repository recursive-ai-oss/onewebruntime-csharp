using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Geometry;

/// <summary>Geometry Interfaces §3 <c>DOMRectReadOnly</c>: a rectangle with an origin and a size; <c>top</c>, <c>right</c>, <c>bottom</c> and <c>left</c> are derived and handle negative sizes.</summary>
public partial class DOMRectReadOnly
{
    private double _x;
    private double _y;
    private double _width;
    private double _height;

    private partial void Construct(double x, double y, double width, double height)
    {
        _x = x;
        _y = y;
        _width = width;
        _height = height;
    }

    /// <summary>Changes the values; for the mutable <see cref="DOMRect"/> and for the platform's own fresh rectangles.</summary>
    internal void Set(double x, double y, double width, double height) => Construct(x, y, width, height);

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial double X => _x;

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial double Y => _y;

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial double Width => _width;

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial double Height => _height;

    /// <summary>Implements <c>top</c>: the smaller of <c>y</c> and <c>y + height</c> (NaN when either is NaN).</summary>
    public virtual partial double Top => Min(Y, Y + Height);

    /// <summary>Implements <c>right</c>: the larger of <c>x</c> and <c>x + width</c>.</summary>
    public virtual partial double Right => Max(X, X + Width);

    /// <summary>Implements <c>bottom</c>: the larger of <c>y</c> and <c>y + height</c>.</summary>
    public virtual partial double Bottom => Max(Y, Y + Height);

    /// <summary>Implements <c>left</c>: the smaller of <c>x</c> and <c>x + width</c>.</summary>
    public virtual partial double Left => Min(X, X + Width);

    // Geometry Interfaces: the min and max of the derived edges are NaN when either operand is NaN.
    private static double Min(double a, double b) => double.IsNaN(a) || double.IsNaN(b) ? double.NaN : Math.Min(a, b);

    private static double Max(double a, double b) => double.IsNaN(a) || double.IsNaN(b) ? double.NaN : Math.Max(a, b);

    /// <summary>Implements <c>fromRect(other)</c>: a read-only rectangle with the dictionary's values (zero for a missing one).</summary>
    public static partial DOMRectReadOnly FromRect(DOMRectInit? other) => new(other?.X ?? 0, other?.Y ?? 0, other?.Width ?? 0, other?.Height ?? 0);

    /// <summary>Implements <c>toJSON()</c>: the eight members as a dictionary, in the order the specification lists them.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, double>
    {
        ["x"] = X,
        ["y"] = Y,
        ["width"] = Width,
        ["height"] = Height,
        ["top"] = Top,
        ["right"] = Right,
        ["bottom"] = Bottom,
        ["left"] = Left,
    };
}

/// <summary>Geometry Interfaces §3 <c>DOMRect</c>: the rectangle <c>getBoundingClientRect</c> returns.</summary>
public partial class DOMRect
{
    private partial void Construct(double x, double y, double width, double height) => Set(x, y, width, height);

    private partial void SetX(double value) => Set(value, Y, Width, Height);

    private partial void SetY(double value) => Set(X, value, Width, Height);

    private partial void SetWidth(double value) => Set(X, Y, value, Height);

    private partial void SetHeight(double value) => Set(X, Y, Width, value);

    /// <summary>Implements <c>DOMRect.fromRect(other)</c>.</summary>
    /// <param name="other">The dictionary; null is the empty rectangle.</param>
    public static new DOMRect FromRect(DOMRectInit? other) => new(other?.X ?? 0, other?.Y ?? 0, other?.Width ?? 0, other?.Height ?? 0);

    /// <summary><c>DOMRect.fromRect()</c>: the empty rectangle.</summary>
    public static new DOMRect FromRect() => FromRect(null);

    internal static DOMRect From(RecursiveAI.OneWebRuntime.Host.LayoutRect r) => new(r.X, r.Y, r.Width, r.Height);
}

/// <summary>Geometry Interfaces §3 <c>DOMRectList</c>: the fixed list <c>getClientRects</c> returns.</summary>
public partial class DOMRectList
{
    private readonly List<DOMRect> _items = [];

    internal DOMRectList(List<DOMRect> items)
        : this()
    {
        _items = items;
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => (uint)_items.Count;

    /// <summary>Implements <c>item(index)</c>: null past the end.</summary>
    public virtual partial DOMRect? Item(uint index) => index < _items.Count ? _items[(int)index] : null;
}
