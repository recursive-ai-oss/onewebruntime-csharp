using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The list of subpaths behind <c>Path2D</c> and the current default path of a 2D context (HTML §4.12.5.1 path objects), kept as verbs and
/// coordinates. The methods follow the specification's steps: a non-finite argument ends the call quietly, a negative radius throws
/// <c>IndexSizeError</c>, and a call that needs a subpath makes one. Coordinates are stored after the transform given to each call; the
/// 2D context passes its current transformation matrix, a <c>Path2D</c> passes the identity.
/// </summary>
internal sealed class CanvasPathData
{
    private readonly List<CanvasPathVerb> _verbs = [];
    private readonly List<double> _coords = [];
    private double _startX, _startY, _lastX, _lastY;
    private bool _hasSubpath;

    /// <summary>The most points one path may hold; a script cannot make the engine allocate without bound.</summary>
    internal const int MaxVerbs = 1 << 22;

    internal bool IsEmpty => _verbs.Count == 0;

    internal bool HasSubpath => _hasSubpath;

    internal double LastX => _lastX;

    internal double LastY => _lastY;

    internal CanvasPathData Clone()
    {
        var c = new CanvasPathData { _startX = _startX, _startY = _startY, _lastX = _lastX, _lastY = _lastY, _hasSubpath = _hasSubpath };
        c._verbs.AddRange(_verbs);
        c._coords.AddRange(_coords);
        return c;
    }

    internal void Clear()
    {
        _verbs.Clear();
        _coords.Clear();
        _hasSubpath = false;
    }

    internal CanvasShape ToShape() => new([.. _verbs], [.. _coords]);

    private static bool Finite(double a) => double.IsFinite(a);

    private static bool Finite(double a, double b) => double.IsFinite(a) && double.IsFinite(b);

    private static bool Finite(double a, double b, double c, double d) => double.IsFinite(a) && double.IsFinite(b) && double.IsFinite(c) && double.IsFinite(d);

    private void Add(CanvasPathVerb verb, params ReadOnlySpan<double> c)
    {
        if (_verbs.Count >= MaxVerbs)
        {
            return;
        }

        _verbs.Add(verb);
        for (int i = 0; i < c.Length; i++)
        {
            _coords.Add(c[i]);
        }
    }

    // A new subpath whose only point is (x, y), already in stored coordinates. A lone point before it is replaced, as nothing can be drawn from it.
    private void NewSubpath(double x, double y)
    {
        if (_verbs.Count > 0 && _verbs[^1] == CanvasPathVerb.MoveTo)
        {
            _verbs.RemoveAt(_verbs.Count - 1);
            _coords.RemoveRange(_coords.Count - 2, 2);
        }

        Add(CanvasPathVerb.MoveTo, x, y);
        _startX = _lastX = x;
        _startY = _lastY = y;
        _hasSubpath = true;
    }

    /// <summary>"Ensure there is a subpath for (x, y)": when the path has none, starts one there (user coordinates mapped by <paramref name="t"/>).</summary>
    private void Ensure(double x, double y, in CanvasTransform t)
    {
        if (!_hasSubpath)
        {
            (double dx, double dy) = t.Apply(x, y);
            NewSubpath(dx, dy);
        }
    }

    internal void MoveTo(double x, double y, in CanvasTransform t)
    {
        if (!Finite(x, y))
        {
            return;
        }

        (double dx, double dy) = t.Apply(x, y);
        NewSubpath(dx, dy);
    }

    internal void ClosePath()
    {
        if (!_hasSubpath)
        {
            return;
        }

        Add(CanvasPathVerb.Close);
        // The next subpath starts where the closed one started.
        double sx = _startX, sy = _startY;
        NewSubpath(sx, sy);
    }

    internal void LineTo(double x, double y, in CanvasTransform t)
    {
        if (!Finite(x, y))
        {
            return;
        }

        (double dx, double dy) = t.Apply(x, y);
        if (!_hasSubpath)
        {
            NewSubpath(dx, dy);
            return;
        }

        Add(CanvasPathVerb.LineTo, dx, dy);
        _lastX = dx;
        _lastY = dy;
    }

    internal void QuadraticCurveTo(double cpx, double cpy, double x, double y, in CanvasTransform t)
    {
        if (!Finite(cpx, cpy, x, y))
        {
            return;
        }

        Ensure(cpx, cpy, t);
        (double cx, double cy) = t.Apply(cpx, cpy);
        (double dx, double dy) = t.Apply(x, y);
        Add(CanvasPathVerb.QuadTo, cx, cy, dx, dy);
        _lastX = dx;
        _lastY = dy;
    }

    internal void BezierCurveTo(double cp1x, double cp1y, double cp2x, double cp2y, double x, double y, in CanvasTransform t)
    {
        if (!Finite(cp1x, cp1y, cp2x, cp2y) || !Finite(x, y))
        {
            return;
        }

        Ensure(cp1x, cp1y, t);
        (double ax, double ay) = t.Apply(cp1x, cp1y);
        (double bx, double by) = t.Apply(cp2x, cp2y);
        (double dx, double dy) = t.Apply(x, y);
        Add(CanvasPathVerb.CubicTo, ax, ay, bx, by, dx, dy);
        _lastX = dx;
        _lastY = dy;
    }

    /// <summary><c>arcTo</c> (HTML §4.12.5.1 the arcTo steps): the arc of the given radius tangent to both lines, joined to the last point by a straight line.</summary>
    internal void ArcTo(double x1, double y1, double x2, double y2, double radius, in CanvasTransform t)
    {
        if (!Finite(x1, y1, x2, y2) || !Finite(radius))
        {
            return;
        }

        if (radius < 0)
        {
            throw WebErrors.Dom("The radius provided (" + radius + ") is negative.", "IndexSizeError");
        }

        Ensure(x1, y1, t);
        // The last point, in the coordinate space the arguments are in.
        double x0 = _lastX, y0 = _lastY;
        if (t.TryInvert(out CanvasTransform inv))
        {
            (x0, y0) = inv.Apply(_lastX, _lastY);
        }
        else
        {
            LineTo(x1, y1, t);
            return;
        }

        double ax = x0 - x1, ay = y0 - y1, bx = x2 - x1, by = y2 - y1;
        double la = Math.Sqrt((ax * ax) + (ay * ay)), lb = Math.Sqrt((bx * bx) + (by * by));
        double cross = (ax * by) - (ay * bx);
        if ((x0 == x1 && y0 == y1) || (x1 == x2 && y1 == y2) || radius == 0 || Math.Abs(cross) < 1e-12 * la * lb)
        {
            LineTo(x1, y1, t);
            return;
        }

        ax /= la;
        ay /= la;
        bx /= lb;
        by /= lb;
        double cos = Math.Clamp((ax * bx) + (ay * by), -1, 1);
        double half = Math.Acos(cos) / 2;
        double tangent = radius / Math.Tan(half);
        double t1x = x1 + (ax * tangent), t1y = y1 + (ay * tangent);
        double t2x = x1 + (bx * tangent), t2y = y1 + (by * tangent);
        double mx = ax + bx, my = ay + by, ml = Math.Sqrt((mx * mx) + (my * my));
        double dist = radius / Math.Sin(half);
        double cx = x1 + (mx / ml * dist), cy = y1 + (my / ml * dist);
        double a0 = Math.Atan2(t1y - cy, t1x - cx), a1 = Math.Atan2(t2y - cy, t2x - cx);
        double sweep = a1 - a0;
        while (sweep > Math.PI)
        {
            sweep -= 2 * Math.PI;
        }

        while (sweep < -Math.PI)
        {
            sweep += 2 * Math.PI;
        }

        LineTo(t1x, t1y, t);
        AddArcSegments(cx, cy, radius, radius, 0, a0, sweep, t);
    }

    /// <summary><c>rect</c>: a closed rectangle subpath, then a new subpath at its corner.</summary>
    internal void Rect(double x, double y, double w, double h, in CanvasTransform t)
    {
        if (!Finite(x, y, w, h))
        {
            return;
        }

        MoveTo(x, y, t);
        LineTo(x + w, y, t);
        LineTo(x + w, y + h, t);
        LineTo(x, y + h, t);
        ClosePath();
        // ClosePath started a subpath at the corner; that is the new subpath the specification asks for.
    }

    /// <summary><c>arc</c> and <c>ellipse</c> (HTML §4.12.5.1 the ellipse steps).</summary>
    internal void Ellipse(double x, double y, double radiusX, double radiusY, double rotation, double startAngle, double endAngle, bool counterclockwise, in CanvasTransform t)
    {
        if (!Finite(x, y, radiusX, radiusY) || !Finite(rotation, startAngle) || !Finite(endAngle))
        {
            return;
        }

        if (radiusX < 0 || radiusY < 0)
        {
            throw WebErrors.Dom("The radius provided (" + (radiusX < 0 ? radiusX : radiusY) + ") is negative.", "IndexSizeError");
        }

        double delta = endAngle - startAngle;
        double full = 2 * Math.PI;
        if (!counterclockwise)
        {
            delta = delta >= full ? full : Mod(delta, full);
        }
        else
        {
            delta = -delta >= full ? -full : -Mod(-delta, full);
        }

        double cr = Math.Cos(rotation), sr = Math.Sin(rotation);
        (double ex, double ey) = EllipsePoint(x, y, radiusX, radiusY, cr, sr, startAngle);
        LineTo(ex, ey, t);
        if (radiusX == 0 || radiusY == 0)
        {
            (double fx, double fy) = EllipsePoint(x, y, radiusX, radiusY, cr, sr, startAngle + delta);
            LineTo(fx, fy, t);
            return;
        }

        AddArcSegments(x, y, radiusX, radiusY, rotation, startAngle, delta, t);
    }

    private static double Mod(double a, double m)
    {
        double r = a % m;
        return r < 0 ? r + m : r;
    }

    private static (double X, double Y) EllipsePoint(double cx, double cy, double rx, double ry, double cosRot, double sinRot, double angle)
    {
        double px = rx * Math.Cos(angle), py = ry * Math.Sin(angle);
        return (cx + (px * cosRot) - (py * sinRot), cy + (px * sinRot) + (py * cosRot));
    }

    // Appends the arc as cubic segments of at most a quarter turn each; the path is already at its start.
    internal void AddArcSegments(double cx, double cy, double rx, double ry, double rotation, double start, double sweep, in CanvasTransform t)
    {
        if (sweep == 0)
        {
            return;
        }

        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
        double step = sweep / n;
        double k = 4.0 / 3.0 * Math.Tan(step / 4);
        double cr = Math.Cos(rotation), sr = Math.Sin(rotation);
        for (int i = 0; i < n; i++)
        {
            double a = start + (i * step), b = a + step;
            double ca = Math.Cos(a), sa = Math.Sin(a), cb = Math.Cos(b), sb = Math.Sin(b);
            (double p1x, double p1y) = Rot(rx * (ca - (k * sa)), ry * (sa + (k * ca)), cx, cy, cr, sr);
            (double p2x, double p2y) = Rot(rx * (cb + (k * sb)), ry * (sb - (k * cb)), cx, cy, cr, sr);
            (double p3x, double p3y) = Rot(rx * cb, ry * sb, cx, cy, cr, sr);
            BezierCurveTo(p1x, p1y, p2x, p2y, p3x, p3y, t);
        }
    }

    private static (double X, double Y) Rot(double px, double py, double cx, double cy, double cr, double sr) => (cx + (px * cr) - (py * sr), cy + (px * sr) + (py * cr));

    /// <summary><c>roundRect</c> (HTML §4.12.5.1): the radii are four corners, upper left first, each as (x, y) radii.</summary>
    internal void RoundRect(double x, double y, double w, double h, (double X, double Y)[] radii, in CanvasTransform t)
    {
        (double X, double Y) ul = radii[0], ur = radii[1], br = radii[2], bl = radii[3];
        if (w < 0)
        {
            (ul, ur) = (ur, ul);
            (bl, br) = (br, bl);
        }

        if (h < 0)
        {
            (ul, bl) = (bl, ul);
            (ur, br) = (br, ur);
        }

        double aw = Math.Abs(w), ah = Math.Abs(h);
        double scale = 1;
        void Fit(double extent, double sum)
        {
            if (sum > 0)
            {
                scale = Math.Min(scale, extent / sum);
            }
        }

        Fit(aw, ul.X + ur.X);
        Fit(ah, ur.Y + br.Y);
        Fit(aw, br.X + bl.X);
        Fit(ah, ul.Y + bl.Y);
        if (scale < 1)
        {
            ul = (ul.X * scale, ul.Y * scale);
            ur = (ur.X * scale, ur.Y * scale);
            br = (br.X * scale, br.Y * scale);
            bl = (bl.X * scale, bl.Y * scale);
        }

        double pi = Math.PI;
        MoveTo(x + ul.X, y, t);
        LineTo(x + w - ur.X, y, t);
        Ellipse(x + w - ur.X, y + ur.Y, ur.X, ur.Y, 0, 1.5 * pi, 2 * pi, false, t);
        LineTo(x + w, y + h - br.Y, t);
        Ellipse(x + w - br.X, y + h - br.Y, br.X, br.Y, 0, 0, 0.5 * pi, false, t);
        LineTo(x + bl.X, y + h, t);
        Ellipse(x + bl.X, y + h - bl.Y, bl.X, bl.Y, 0, 0.5 * pi, pi, false, t);
        LineTo(x, y + ul.Y, t);
        Ellipse(x + ul.X, y + ul.Y, ul.X, ul.Y, 0, pi, 1.5 * pi, false, t);
        ClosePath();
        MoveTo(x, y, t);
    }

    /// <summary><c>Path2D.addPath</c>: the other path's subpaths, mapped through <paramref name="m"/>, then a new subpath at their last point.</summary>
    internal void AddPath(CanvasPathData other, in CanvasTransform m)
    {
        if (other._verbs.Count == 0)
        {
            return;
        }

        int ci = 0;
        for (int i = 0; i < other._verbs.Count && _verbs.Count < MaxVerbs; i++)
        {
            CanvasPathVerb v = other._verbs[i];
            int n = v switch { CanvasPathVerb.MoveTo or CanvasPathVerb.LineTo => 2, CanvasPathVerb.QuadTo => 4, CanvasPathVerb.CubicTo => 6, _ => 0 };
            _verbs.Add(v);
            for (int k = 0; k < n; k += 2)
            {
                (double px, double py) = m.Apply(other._coords[ci + k], other._coords[ci + k + 1]);
                _coords.Add(px);
                _coords.Add(py);
            }

            ci += n;
        }

        (double lx, double ly) = m.Apply(other._lastX, other._lastY);
        (double sx, double sy) = m.Apply(other._startX, other._startY);
        _hasSubpath = true;
        _startX = sx;
        _startY = sy;
        NewSubpath(lx, ly);
    }

    /// <summary>Maps every stored point through <paramref name="m"/> (used when the 2D context changes space for a drawing call).</summary>
    internal CanvasShape ToShape(in CanvasTransform m)
    {
        double[] c = [.. _coords];
        for (int i = 0; i + 1 < c.Length; i += 2)
        {
            (c[i], c[i + 1]) = m.Apply(c[i], c[i + 1]);
        }

        return new CanvasShape([.. _verbs], c);
    }

    // ---- hit testing and bounds, over the flattened path ----

    /// <summary>Flattens a shape into closed polygons (each subpath is implicitly closed for filling).</summary>
    internal static List<List<(double X, double Y)>> Flatten(CanvasShape shape)
    {
        var polys = new List<List<(double X, double Y)>>();
        List<(double X, double Y)>? cur = null;
        ReadOnlySpan<CanvasPathVerb> verbs = shape.Verbs.Span;
        ReadOnlySpan<double> c = shape.Coords.Span;
        int ci = 0;
        (double X, double Y) last = default, start = default;
        foreach (CanvasPathVerb v in verbs)
        {
            switch (v)
            {
                case CanvasPathVerb.MoveTo:
                    cur = [(c[ci], c[ci + 1])];
                    polys.Add(cur);
                    last = start = (c[ci], c[ci + 1]);
                    ci += 2;
                    break;
                case CanvasPathVerb.LineTo:
                    cur?.Add((c[ci], c[ci + 1]));
                    last = (c[ci], c[ci + 1]);
                    ci += 2;
                    break;
                case CanvasPathVerb.QuadTo:
                    for (int s = 1; s <= 24; s++)
                    {
                        double u = s / 24.0, o = 1 - u;
                        cur?.Add(((o * o * last.X) + (2 * o * u * c[ci]) + (u * u * c[ci + 2]), (o * o * last.Y) + (2 * o * u * c[ci + 1]) + (u * u * c[ci + 3])));
                    }

                    last = (c[ci + 2], c[ci + 3]);
                    ci += 4;
                    break;
                case CanvasPathVerb.CubicTo:
                    for (int s = 1; s <= 32; s++)
                    {
                        double u = s / 32.0, o = 1 - u;
                        double b0 = o * o * o, b1 = 3 * o * o * u, b2 = 3 * o * u * u, b3 = u * u * u;
                        cur?.Add(((b0 * last.X) + (b1 * c[ci]) + (b2 * c[ci + 2]) + (b3 * c[ci + 4]), (b0 * last.Y) + (b1 * c[ci + 1]) + (b2 * c[ci + 3]) + (b3 * c[ci + 5])));
                    }

                    last = (c[ci + 4], c[ci + 5]);
                    ci += 6;
                    break;
                case CanvasPathVerb.Close:
                    last = start;
                    break;
            }
        }

        return polys;
    }

    /// <summary>Whether the point is inside the shape by the fill rule, or on its edge (HTML §4.12.5.1 <c>isPointInPath</c>).</summary>
    internal static bool Contains(CanvasShape shape, double px, double py, CanvasFillRule rule)
    {
        int winding = 0;
        bool odd = false;
        foreach (var poly in Flatten(shape))
        {
            int n = poly.Count;
            if (n < 2)
            {
                continue;
            }

            for (int i = 0; i < n; i++)
            {
                (double ax, double ay) = poly[i];
                (double bx, double by) = poly[(i + 1) % n];
                if (OnSegment(ax, ay, bx, by, px, py))
                {
                    return true;
                }

                if ((ay <= py) != (by <= py))
                {
                    double xAt = ax + ((py - ay) / (by - ay) * (bx - ax));
                    if (xAt > px)
                    {
                        winding += by > ay ? 1 : -1;
                        odd = !odd;
                    }
                }
            }
        }

        return rule == CanvasFillRule.Evenodd ? odd : winding != 0;
    }

    private static bool OnSegment(double ax, double ay, double bx, double by, double px, double py)
    {
        double dx = bx - ax, dy = by - ay;
        double len2 = (dx * dx) + (dy * dy);
        if (len2 == 0)
        {
            return false;
        }

        double u = Math.Clamp((((px - ax) * dx) + ((py - ay) * dy)) / len2, 0, 1);
        double qx = ax + (u * dx) - px, qy = ay + (u * dy) - py;
        return (qx * qx) + (qy * qy) < 1e-18;
    }

    /// <summary>The bounds of the flattened shape, or false when it has no points.</summary>
    internal static bool Bounds(CanvasShape shape, out double minX, out double minY, out double maxX, out double maxY)
    {
        minX = minY = double.PositiveInfinity;
        maxX = maxY = double.NegativeInfinity;
        foreach (var poly in Flatten(shape))
        {
            foreach ((double x, double y) in poly)
            {
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        return minX <= maxX;
    }
}
