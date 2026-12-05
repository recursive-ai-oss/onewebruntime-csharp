using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Geometry;

/// <summary>Geometry Interfaces §5 <c>DOMQuad</c>: a quadrilateral of four points, in the order the author gave them.</summary>
public partial class DOMQuad
{
    private DOMPoint _p1 = null!;
    private DOMPoint _p2 = null!;
    private DOMPoint _p3 = null!;
    private DOMPoint _p4 = null!;

    private partial void Construct(DOMPointInit? p1, DOMPointInit? p2, DOMPointInit? p3, DOMPointInit? p4)
    {
        _p1 = DOMPoint.FromPoint(p1);
        _p2 = DOMPoint.FromPoint(p2);
        _p3 = DOMPoint.FromPoint(p3);
        _p4 = DOMPoint.FromPoint(p4);
    }

    /// <summary>Implements <c>p1</c>: the point object itself, so changes to it are changes to the quad.</summary>
    public virtual partial DOMPoint P1 => _p1;

    /// <summary>Implements <c>p2</c>.</summary>
    public virtual partial DOMPoint P2 => _p2;

    /// <summary>Implements <c>p3</c>.</summary>
    public virtual partial DOMPoint P3 => _p3;

    /// <summary>Implements <c>p4</c>.</summary>
    public virtual partial DOMPoint P4 => _p4;

    /// <summary>Implements <c>DOMQuad.fromRect(other)</c>: the corners clockwise from the top left.</summary>
    public static partial DOMQuad FromRect(DOMRectInit? other)
    {
        double x = other?.X ?? 0;
        double y = other?.Y ?? 0;
        double w = other?.Width ?? 0;
        double h = other?.Height ?? 0;
        return new DOMQuad(
            new DOMPointInit { X = x, Y = y },
            new DOMPointInit { X = x + w, Y = y },
            new DOMPointInit { X = x + w, Y = y + h },
            new DOMPointInit { X = x, Y = y + h });
    }

    /// <summary>Implements <c>DOMQuad.fromQuad(other)</c>.</summary>
    public static partial DOMQuad FromQuad(DOMQuadInit? other) => new(other?.P1, other?.P2, other?.P3, other?.P4);

    /// <summary>Implements <c>getBounds()</c>: the smallest rectangle that holds the four points; <c>NaN</c> in any coordinate makes that edge <c>NaN</c>.</summary>
    public virtual partial DOMRect GetBounds()
    {
        double minX = Min(_p1.X, _p2.X, _p3.X, _p4.X);
        double minY = Min(_p1.Y, _p2.Y, _p3.Y, _p4.Y);
        double maxX = Max(_p1.X, _p2.X, _p3.X, _p4.X);
        double maxY = Max(_p1.Y, _p2.Y, _p3.Y, _p4.Y);
        return new DOMRect(minX, minY, maxX - minX, maxY - minY);
    }

    private static double Min(double a, double b, double c, double d) => Fold(Math.Min, a, b, c, d);

    private static double Max(double a, double b, double c, double d) => Fold(Math.Max, a, b, c, d);

    // Math.Min and Math.Max already propagate NaN, as the spec's "min/max of the four values" does.
    private static double Fold(Func<double, double, double> f, double a, double b, double c, double d) => f(f(a, b), f(c, d));

    /// <summary>Implements <c>toJSON()</c>: the four points.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, object> { ["p1"] = _p1, ["p2"] = _p2, ["p3"] = _p3, ["p4"] = _p4 };
}
