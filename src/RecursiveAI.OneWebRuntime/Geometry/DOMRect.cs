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
/// <remarks>The members that make it writable (<c>inherit attribute</c> in the IDL) are not generated yet, so values are fixed at construction.</remarks>
public partial class DOMRect
{
    /// <summary>Implements <c>new DOMRect(x, y, width, height)</c>.</summary>
    /// <param name="x">The x coordinate of the origin.</param>
    /// <param name="y">The y coordinate of the origin.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    public DOMRect(double x, double y, double width, double height)
        : base(x, y, width, height)
    {
    }

    /// <summary>Implements <c>new DOMRect()</c>: an empty rectangle at the origin.</summary>
    public DOMRect()
        : this(0, 0, 0, 0)
    {
    }

    /// <summary>Implements <c>new DOMRect(x)</c>.</summary>
    /// <param name="x">The x coordinate of the origin.</param>
    public DOMRect(double x)
        : this(x, 0, 0, 0)
    {
    }

    /// <summary>Implements <c>new DOMRect(x, y)</c>.</summary>
    /// <param name="x">The x coordinate of the origin.</param>
    /// <param name="y">The y coordinate of the origin.</param>
    public DOMRect(double x, double y)
        : this(x, y, 0, 0)
    {
    }

    /// <summary>Implements <c>new DOMRect(x, y, width)</c>.</summary>
    /// <param name="x">The x coordinate of the origin.</param>
    /// <param name="y">The y coordinate of the origin.</param>
    /// <param name="width">The width.</param>
    public DOMRect(double x, double y, double width)
        : this(x, y, width, 0)
    {
    }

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
