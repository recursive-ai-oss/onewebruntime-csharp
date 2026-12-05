using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Geometry;

/// <summary>Geometry Interfaces §4 <c>DOMPointReadOnly</c>: a point in two or three dimensions with a perspective value. <c>matrixTransform</c> waits for <c>DOMMatrix</c>.</summary>
public partial class DOMPointReadOnly
{
    private double _x;
    private double _y;
    private double _z;
    private double _w = 1;

    private partial void Construct(double x, double y, double z, double w) => Set(x, y, z, w);

    /// <summary>Changes the values; for the mutable <see cref="DOMPoint"/>.</summary>
    internal void Set(double x, double y, double z, double w)
    {
        _x = x;
        _y = y;
        _z = z;
        _w = w;
    }

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial double X => _x;

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial double Y => _y;

    /// <summary>Implements <c>z</c>.</summary>
    public virtual partial double Z => _z;

    /// <summary>Implements <c>w</c>.</summary>
    public virtual partial double W => _w;

    /// <summary>Implements <c>DOMPointReadOnly.fromPoint(other)</c>: a read-only point with the dictionary's values (<c>w</c> defaults to 1).</summary>
    public static partial DOMPointReadOnly FromPoint(DOMPointInit? other) => new(other?.X ?? 0, other?.Y ?? 0, other?.Z ?? 0, other?.W ?? 1);

    /// <summary>Implements <c>toJSON()</c>: the four members in the order the specification lists them.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, double> { ["x"] = X, ["y"] = Y, ["z"] = Z, ["w"] = W };
}

/// <summary>Geometry Interfaces §4 <c>DOMPoint</c>: the mutable point.</summary>
public partial class DOMPoint
{
    private partial void Construct(double x, double y, double z, double w) => Set(x, y, z, w);

    private partial void SetX(double value) => Set(value, Y, Z, W);

    private partial void SetY(double value) => Set(X, value, Z, W);

    private partial void SetZ(double value) => Set(X, Y, value, W);

    private partial void SetW(double value) => Set(X, Y, Z, value);

    /// <summary>Implements <c>DOMPoint.fromPoint(other)</c>.</summary>
    /// <param name="other">The dictionary; null is the origin with <c>w</c> 1.</param>
    public static new DOMPoint FromPoint(DOMPointInit? other) => new(other?.X ?? 0, other?.Y ?? 0, other?.Z ?? 0, other?.W ?? 1);

    /// <summary><c>DOMPoint.fromPoint()</c>: the origin.</summary>
    public static new DOMPoint FromPoint() => FromPoint(null);
}
