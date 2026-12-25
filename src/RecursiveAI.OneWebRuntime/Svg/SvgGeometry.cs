// The geometry behind the SVG DOM (SVG 2 §8 coordinate systems, §9 shapes and paths, §11 text): shapes as paths, bounding boxes, the
// current transformation matrix, path length and points along a path, and text measurement. Everything is computed from the elements'
// attributes and computed style; the only thing taken from the layout engine is where the outermost <svg> sits and how big it is.
using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Svg;

/// <summary>A bounding box in user units; <see cref="Valid"/> is false for something that has no geometry.</summary>
internal readonly record struct SvgBox(double X, double Y, double W, double H, bool Valid)
{
    public static SvgBox None => new(0, 0, 0, 0, false);

    public double Right => X + W;

    public double Bottom => Y + H;

    public SvgBox Union(SvgBox o) => !Valid ? o : !o.Valid ? this : FromEdges(Math.Min(X, o.X), Math.Min(Y, o.Y), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));

    public static SvgBox FromEdges(double l, double t, double r, double b) => new(l, t, r - l, b - t, true);

    /// <summary>The box of the four corners mapped through a matrix.</summary>
    public SvgBox Transform(SvgMatrix m)
    {
        if (!Valid)
        {
            return this;
        }

        var (x1, y1) = m.Apply(X, Y);
        var (x2, y2) = m.Apply(Right, Y);
        var (x3, y3) = m.Apply(X, Bottom);
        var (x4, y4) = m.Apply(Right, Bottom);
        return FromEdges(Math.Min(Math.Min(x1, x2), Math.Min(x3, x4)), Math.Min(Math.Min(y1, y2), Math.Min(y3, y4)), Math.Max(Math.Max(x1, x2), Math.Max(x3, x4)), Math.Max(Math.Max(y1, y2), Math.Max(y3, y4)));
    }
}

/// <summary>One drawn piece of a path: its points and whether it closes on its first point.</summary>
internal sealed record SvgPolyline(List<(double X, double Y)> Points, bool Closed);

internal static class SvgGeometry
{
    private const double DefaultFontSize = 16;
    private const int CurveSteps = 200;
    private const int EllipseSteps = 2048;

    // ---- computed style and units ----

    private static string? RawComputed(Element element, string property) =>
        element.Ctx.Styles.GetComputedStyle(element, null) is { } style
            ? element.Ctx.Styles.ResolvedValue(element, null, property, style, computedOnly: true)
            : null;

    /// <summary>The computed value of a property for an element (presentation attributes are part of the cascade, SVG 2 §6.6); null when the element has no computed style.</summary>
    internal static string? Computed(Element element, string property) => RawComputed(element, property);

    /// <summary>The element's computed font size in CSS pixels; 16 when it has no computed style (not connected).</summary>
    internal static double FontSize(Element? element)
    {
        if (element is not null && Computed(element, "font-size") is { } text && SVGLength.TryParse(text, out double v, out ushort unit) && unit is SVGLength.SvgLengthtypePx or SVGLength.SvgLengthtypeNumber && v > 0)
        {
            return v;
        }

        return DefaultFontSize;
    }

    /// <summary>What 100% means for a length on <paramref name="axis"/> (<c>x</c>, <c>y</c> or <c>d</c> for the normalized diagonal): the nearest viewport (SVG 2 §8.? "percentage values").</summary>
    internal static double PercentBasis(Element? element, char axis)
    {
        (double w, double h) = ViewportSize(element);
        return axis switch { 'x' => w, 'y' => h, _ => Math.Sqrt(((w * w) + (h * h)) / 2) };
    }

    /// <summary>The size of the viewport the element's percentages resolve against: the view box of the nearest <c>svg</c> ancestor, else its size.</summary>
    internal static (double W, double H) ViewportSize(Element? element)
    {
        SVGSVGElement? svg = null;
        for (Node? n = element?.ParentNode; n is not null; n = n.ParentNode)
        {
            if (n is SVGSVGElement s)
            {
                svg = s;
                break;
            }
        }

        if (svg is not null)
        {
            if (SVGAnimatedRect.TryParseBox(svg.MNode.GetAttribute("viewBox"), out _, out _, out double bw, out double bh) && bw > 0 && bh > 0)
            {
                return (bw, bh);
            }

            return UsedSize(svg);
        }

        // Outside any svg (a detached element, or an outermost svg's own percentages): the containing block, which is the parent's box.
        if (element?.ParentNode is Element p)
        {
            return (p.ClientWidth, p.ClientHeight);
        }

        return (0, 0);
    }

    /// <summary>The width and height of an <c>svg</c> element's viewport, in the units of its parent's user space.</summary>
    internal static (double W, double H) UsedSize(SVGSVGElement svg)
    {
        bool outermost = svg.OwnerSVGElement is null;
        if (outermost && svg.IsConnected && svg.Ctx.Layout is not null)
        {
            DOMRect r = svg.GetBoundingClientRect();
            if (r.Width > 0 || r.Height > 0)
            {
                return (r.Width, r.Height);
            }
        }

        double w = LengthOr(svg, "width", 'x', outermost ? 300 : 0, "100%");
        double h = LengthOr(svg, "height", 'y', outermost ? 150 : 0, "100%");
        return (w, h);
    }

    /// <summary>A length attribute in user units; <paramref name="missing"/> when absent, invalid or <c>auto</c>.</summary>
    private static double LengthOr(Element e, string attribute, char axis, double missing, string? percentDefault = null)
    {
        string? text = e.MNode.GetAttribute(attribute) ?? percentDefault;
        if (!SVGLength.TryParse(text, out double v, out ushort unit))
        {
            return missing;
        }

        if (unit == SVGLength.SvgLengthtypePercentage && e is SVGSVGElement { OwnerSVGElement: null } && !e.IsConnected)
        {
            return missing;
        }

        return v * SVGLength.UnitScale(unit, e, axis);
    }

    /// <summary>A length attribute in user units, 0 when missing or invalid.</summary>
    internal static double Len(Element e, string attribute, char axis) => LengthOr(e, attribute, axis, 0);

    // ---- coordinate systems ----

    private static bool IsSvg(Node? n) => n is SVGElement;

    /// <summary>The matrix from a viewBox to its viewport (SVG 2 §8.? "preserveAspectRatio" algorithm); identity without a valid viewBox.</summary>
    internal static SvgMatrix ViewBoxMatrix(SVGSVGElement svg, double viewportW, double viewportH) =>
        ViewBoxMatrix(svg.MNode.GetAttribute("viewBox"), svg.MNode.GetAttribute("preserveAspectRatio"), viewportW, viewportH);

    internal static SvgMatrix ViewBoxMatrix(string? viewBox, string? preserveAspectRatio, double viewportW, double viewportH)
    {
        if (!SVGAnimatedRect.TryParseBox(viewBox, out double vx, out double vy, out double vw, out double vh) || vw <= 0 || vh <= 0)
        {
            return SvgMatrix.Identity;
        }

        SVGPreserveAspectRatio.Parse(preserveAspectRatio, out ushort align, out ushort meetOrSlice);
        double sx = viewportW / vw, sy = viewportH / vh;
        if (align == SVGPreserveAspectRatio.SvgPreserveaspectratioNone)
        {
            return SvgMatrix.Scale(sx, sy).Multiply(SvgMatrix.Translate(-vx, -vy));
        }

        double s = meetOrSlice == SVGPreserveAspectRatio.SvgMeetorsliceSlice ? Math.Max(sx, sy) : Math.Min(sx, sy);
        // align 2..10 is xMinYMin, xMidYMin, xMaxYMin, xMinYMid, ... in row-major order of (y, x).
        int a = align - 2;
        int xa = a % 3, ya = a / 3;
        double tx = xa == 0 ? 0 : (viewportW - (vw * s)) / (xa == 1 ? 2 : 1);
        double ty = ya == 0 ? 0 : (viewportH - (vh * s)) / (ya == 1 ? 2 : 1);
        return SvgMatrix.Translate(tx, ty).Multiply(SvgMatrix.Scale(s, s)).Multiply(SvgMatrix.Translate(-vx, -vy));
    }

    /// <summary>The matrix from an element's own user space to its parent's: its <c>transform</c>, and for nested <c>svg</c>, <c>symbol</c>-like viewports and <c>use</c> the viewport placement.</summary>
    internal static SvgMatrix Local(Element e)
    {
        if (e is SVGSVGElement svg)
        {
            if (svg.OwnerSVGElement is null)
            {
                (double w, double h) = UsedSize(svg);
                return ViewBoxMatrix(svg, w, h);
            }

            double x = Len(svg, "x", 'x'), y = Len(svg, "y", 'y');
            (double nw, double nh) = UsedSize(svg);
            return SvgMatrix.Translate(x, y).Multiply(ViewBoxMatrix(svg, nw, nh));
        }

        SvgMatrix m = SVGTransform.Combine(e.MNode.GetAttribute("transform"));
        if (e is SVGUseElement)
        {
            m = m.Multiply(SvgMatrix.Translate(Len(e, "x", 'x'), Len(e, "y", 'y')));
        }

        return m;
    }

    /// <summary>The outermost <c>svg</c> element at or above <paramref name="e"/>, or null.</summary>
    internal static SVGSVGElement? OutermostSvg(Element e)
    {
        SVGSVGElement? found = null;
        for (Node? n = e; n is SVGElement; n = n.ParentNode)
        {
            if (n is SVGSVGElement s)
            {
                found = s;
            }
        }

        return found;
    }

    /// <summary>The matrix from the element's user space to the outermost viewport (SVG 2 §8.? "current transformation matrix"); null when the element is not in an <c>svg</c> tree.</summary>
    internal static SvgMatrix? Ctm(Element e)
    {
        if (!e.IsConnected && OutermostSvg(e) is null)
        {
            return null;
        }

        var chain = new List<Element>();
        for (Node? n = e; n is SVGElement el; n = n.ParentNode)
        {
            chain.Add(el);
        }

        if (chain.Count == 0 || chain[^1] is not SVGSVGElement)
        {
            return null;
        }

        SvgMatrix m = SvgMatrix.Identity;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            m = m.Multiply(Local(chain[i]));
        }

        return m;
    }

    /// <summary>The matrix from the element's user space to the viewport of the page (client coordinates); null when the element is not rendered.</summary>
    internal static SvgMatrix? ScreenCtm(Element e)
    {
        if (!e.IsConnected || Ctm(e) is not { } ctm || OutermostSvg(e) is not { } root)
        {
            return null;
        }

        double ox = 0, oy = 0;
        if (root.Ctx.Layout is not null)
        {
            DOMRect r = root.GetBoundingClientRect();
            ox = r.X + root.ClientLeft;
            oy = r.Y + root.ClientTop;
        }

        return SvgMatrix.Translate(ox, oy).Multiply(ctm);
    }

    // ---- shapes ----

    /// <summary>True for the elements that draw a basic shape or path (the <c>SVGGeometryElement</c> interface).</summary>
    internal static bool IsShape(Element e) => e is SVGGeometryElement;

    private sealed class Builder
    {
        public readonly List<CanvasPathVerb> Verbs = [];
        public readonly List<double> Coords = [];

        public void Move(double x, double y) { Verbs.Add(CanvasPathVerb.MoveTo); Coords.Add(x); Coords.Add(y); }

        public void Line(double x, double y) { Verbs.Add(CanvasPathVerb.LineTo); Coords.Add(x); Coords.Add(y); }

        public void Cubic(double a, double b, double c, double d, double x, double y)
        {
            Verbs.Add(CanvasPathVerb.CubicTo);
            Coords.AddRange([a, b, c, d, x, y]);
        }

        public void Close() => Verbs.Add(CanvasPathVerb.Close);

        public CanvasShape Build() => new([.. Verbs], [.. Coords]);

        // A quarter of an ellipse from angle a0 as one cubic (the standard 4/3 tan(θ/4) control distance).
        public void Quarter(double cx, double cy, double rx, double ry, double a0)
        {
            const double K = 0.5522847498307936;
            double c0 = Math.Cos(a0), s0 = Math.Sin(a0), c1 = Math.Cos(a0 + (Math.PI / 2)), s1 = Math.Sin(a0 + (Math.PI / 2));
            Cubic(cx + (rx * (c0 - (K * s0))), cy + (ry * (s0 + (K * c0))), cx + (rx * (c1 + (K * s1))), cy + (ry * (s1 - (K * c1))), cx + (rx * c1), cy + (ry * s1));
        }

        public void Ellipse(double cx, double cy, double rx, double ry)
        {
            Move(cx + rx, cy);
            for (int i = 0; i < 4; i++)
            {
                Quarter(cx, cy, rx, ry, i * Math.PI / 2);
            }

            Close();
        }
    }

    /// <summary>The outline of a shape element in its own user space; null when the element draws nothing (a zero or negative size, bad data).</summary>
    internal static CanvasShape? ShapeOf(Element e)
    {
        var b = new Builder();
        switch (e)
        {
            case SVGRectElement:
            {
                double x = Len(e, "x", 'x'), y = Len(e, "y", 'y'), w = Len(e, "width", 'x'), h = Len(e, "height", 'y');
                if (w <= 0 || h <= 0)
                {
                    return null;
                }

                // SVG 2 §9.? rect: rx and ry "auto" take each other's value; both are limited to half the size.
                double? rx = AutoLen(e, "rx", 'x'), ry = AutoLen(e, "ry", 'y');
                double erx = Math.Min(rx ?? ry ?? 0, w / 2), ery = Math.Min(ry ?? rx ?? 0, h / 2);
                if (erx <= 0 || ery <= 0)
                {
                    b.Move(x, y);
                    b.Line(x + w, y);
                    b.Line(x + w, y + h);
                    b.Line(x, y + h);
                    b.Close();
                    break;
                }

                b.Move(x + erx, y);
                b.Line(x + w - erx, y);
                b.Quarter(x + w - erx, y + ery, erx, ery, -Math.PI / 2);
                b.Line(x + w, y + h - ery);
                b.Quarter(x + w - erx, y + h - ery, erx, ery, 0);
                b.Line(x + erx, y + h);
                b.Quarter(x + erx, y + h - ery, erx, ery, Math.PI / 2);
                b.Line(x, y + ery);
                b.Quarter(x + erx, y + ery, erx, ery, Math.PI);
                b.Close();
                break;
            }

            case SVGCircleElement:
            {
                double r = Len(e, "r", 'd');
                if (r <= 0)
                {
                    return null;
                }

                b.Ellipse(Len(e, "cx", 'x'), Len(e, "cy", 'y'), r, r);
                break;
            }

            case SVGEllipseElement:
            {
                double? rx = AutoLen(e, "rx", 'x'), ry = AutoLen(e, "ry", 'y');
                double erx = rx ?? ry ?? 0, ery = ry ?? rx ?? 0;
                if (erx <= 0 || ery <= 0)
                {
                    return null;
                }

                b.Ellipse(Len(e, "cx", 'x'), Len(e, "cy", 'y'), erx, ery);
                break;
            }

            case SVGLineElement:
                b.Move(Len(e, "x1", 'x'), Len(e, "y1", 'y'));
                b.Line(Len(e, "x2", 'x'), Len(e, "y2", 'y'));
                break;

            case SVGPolylineElement or SVGPolygonElement:
            {
                List<(double X, double Y)> pts = ((SVGPointList)(e is SVGPolylineElement pl ? pl.Points : ((SVGPolygonElement)e).Points)).Pairs();
                if (pts.Count == 0)
                {
                    return null;
                }

                b.Move(pts[0].X, pts[0].Y);
                for (int i = 1; i < pts.Count; i++)
                {
                    b.Line(pts[i].X, pts[i].Y);
                }

                if (e is SVGPolygonElement)
                {
                    b.Close();
                }

                break;
            }

            default:
            {
                if (e.LocalName != "path")
                {
                    return null;
                }

                var data = new Html.CanvasPathData();
                Html.CanvasSvgPath.Parse(e.MNode.GetAttribute("d") ?? string.Empty, data);
                return data.IsEmpty ? null : data.ToShape();
            }
        }

        return b.Build();
    }

    private static double? AutoLen(Element e, string attribute, char axis)
    {
        string? text = e.MNode.GetAttribute(attribute);
        if (text is null || !SVGLength.TryParse(text, out double v, out ushort unit) || v < 0)
        {
            return null;
        }

        return v * SVGLength.UnitScale(unit, e, axis);
    }

    /// <summary>Flattens a shape into polylines, with <paramref name="steps"/> segments per curve.</summary>
    internal static List<SvgPolyline> Flatten(CanvasShape shape, int steps = CurveSteps)
    {
        var result = new List<SvgPolyline>();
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
                    result.Add(new SvgPolyline(cur, false));
                    last = start = (c[ci], c[ci + 1]);
                    ci += 2;
                    break;
                case CanvasPathVerb.LineTo:
                    cur?.Add((c[ci], c[ci + 1]));
                    last = (c[ci], c[ci + 1]);
                    ci += 2;
                    break;
                case CanvasPathVerb.QuadTo:
                    for (int s = 1; s <= steps; s++)
                    {
                        double u = (double)s / steps, o = 1 - u;
                        cur?.Add(((o * o * last.X) + (2 * o * u * c[ci]) + (u * u * c[ci + 2]), (o * o * last.Y) + (2 * o * u * c[ci + 1]) + (u * u * c[ci + 3])));
                    }

                    last = (c[ci + 2], c[ci + 3]);
                    ci += 4;
                    break;
                case CanvasPathVerb.CubicTo:
                    for (int s = 1; s <= steps; s++)
                    {
                        double u = (double)s / steps, o = 1 - u;
                        double b0 = o * o * o, b1 = 3 * o * o * u, b2 = 3 * o * u * u, b3 = u * u * u;
                        cur?.Add(((b0 * last.X) + (b1 * c[ci]) + (b2 * c[ci + 2]) + (b3 * c[ci + 4]), (b0 * last.Y) + (b1 * c[ci + 1]) + (b2 * c[ci + 3]) + (b3 * c[ci + 5])));
                    }

                    last = (c[ci + 4], c[ci + 5]);
                    ci += 6;
                    break;
                case CanvasPathVerb.Close:
                    if (cur is not null && result.Count > 0)
                    {
                        result[^1] = new SvgPolyline(cur, true);
                        cur.Add(start);
                    }

                    last = start;
                    // A command after a close starts a new subpath at the start point (SVG 2 §9.3.4).
                    cur = [start];
                    result.Add(new SvgPolyline(cur, false));
                    break;
            }
        }

        result.RemoveAll(p => p.Points.Count < 2 && !p.Closed);
        return result;
    }

    /// <summary>The exact bounds of a shape: segment end points plus the extrema of each curve.</summary>
    internal static SvgBox Bounds(CanvasShape shape)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        void Add(double x, double y)
        {
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        ReadOnlySpan<CanvasPathVerb> verbs = shape.Verbs.Span;
        ReadOnlySpan<double> c = shape.Coords.Span;
        int ci = 0;
        (double X, double Y) last = default, start = default;
        foreach (CanvasPathVerb v in verbs)
        {
            switch (v)
            {
                case CanvasPathVerb.MoveTo:
                    last = start = (c[ci], c[ci + 1]);
                    Add(last.X, last.Y);
                    ci += 2;
                    break;
                case CanvasPathVerb.LineTo:
                    last = (c[ci], c[ci + 1]);
                    Add(last.X, last.Y);
                    ci += 2;
                    break;
                case CanvasPathVerb.QuadTo:
                {
                    // Promote to a cubic so one extremum routine serves both.
                    double qx = c[ci], qy = c[ci + 1], ex = c[ci + 2], ey = c[ci + 3];
                    CubicExtrema(last.X, last.Y, last.X + (2.0 / 3 * (qx - last.X)), last.Y + (2.0 / 3 * (qy - last.Y)), ex + (2.0 / 3 * (qx - ex)), ey + (2.0 / 3 * (qy - ey)), ex, ey, Add);
                    last = (ex, ey);
                    ci += 4;
                    break;
                }

                case CanvasPathVerb.CubicTo:
                    CubicExtrema(last.X, last.Y, c[ci], c[ci + 1], c[ci + 2], c[ci + 3], c[ci + 4], c[ci + 5], Add);
                    last = (c[ci + 4], c[ci + 5]);
                    ci += 6;
                    break;
                case CanvasPathVerb.Close:
                    last = start;
                    break;
            }
        }

        return minX <= maxX ? SvgBox.FromEdges(minX, minY, maxX, maxY) : SvgBox.None;
    }

    private static void CubicExtrema(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3, Action<double, double> add)
    {
        add(x3, y3);
        foreach (double t in Roots(x0, x1, x2, x3).Concat(Roots(y0, y1, y2, y3)))
        {
            if (t is > 0 and < 1)
            {
                double o = 1 - t;
                double b0 = o * o * o, b1 = 3 * o * o * t, b2 = 3 * o * t * t, b3 = t * t * t;
                add((b0 * x0) + (b1 * x1) + (b2 * x2) + (b3 * x3), (b0 * y0) + (b1 * y1) + (b2 * y2) + (b3 * y3));
            }
        }
    }

    // The roots of the derivative of one coordinate of a cubic Bézier.
    private static IEnumerable<double> Roots(double p0, double p1, double p2, double p3)
    {
        double a = (-p0) + (3 * p1) - (3 * p2) + p3, b = (2 * p0) - (4 * p1) + (2 * p2), c = p1 - p0;
        if (Math.Abs(a) < 1e-12)
        {
            if (Math.Abs(b) > 1e-12)
            {
                yield return -c / b;
            }

            yield break;
        }

        double disc = (b * b) - (4 * a * c);
        if (disc < 0)
        {
            yield break;
        }

        double sq = Math.Sqrt(disc);
        yield return (-b + sq) / (2 * a);
        yield return (-b - sq) / (2 * a);
    }

    /// <summary>The length of a shape's outline.</summary>
    internal static double Length(CanvasShape shape, int steps = CurveSteps)
    {
        double total = 0;
        foreach (SvgPolyline p in Flatten(shape, steps))
        {
            for (int i = 1; i < p.Points.Count; i++)
            {
                total += Dist(p.Points[i - 1], p.Points[i]);
            }
        }

        return total;
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    /// <summary>The point at a distance along the outline, clamped to the ends.</summary>
    internal static (double X, double Y) PointAt(CanvasShape shape, double distance)
    {
        List<SvgPolyline> lines = Flatten(shape);
        if (lines.Count == 0)
        {
            return (0, 0);
        }

        distance = Math.Max(0, distance);
        (double X, double Y) last = lines[0].Points[0];
        foreach (SvgPolyline p in lines)
        {
            for (int i = 1; i < p.Points.Count; i++)
            {
                double seg = Dist(p.Points[i - 1], p.Points[i]);
                if (distance <= seg && seg > 0)
                {
                    double t = distance / seg;
                    return (p.Points[i - 1].X + (t * (p.Points[i].X - p.Points[i - 1].X)), p.Points[i - 1].Y + (t * (p.Points[i].Y - p.Points[i - 1].Y)));
                }

                distance -= seg;
                last = p.Points[i];
            }
        }

        return last;
    }

    /// <summary>The distance from a point to the nearest part of the outline.</summary>
    internal static double DistanceToOutline(CanvasShape shape, double px, double py)
    {
        double best = double.PositiveInfinity;
        foreach (SvgPolyline p in Flatten(shape))
        {
            for (int i = 1; i < p.Points.Count; i++)
            {
                var (ax, ay) = p.Points[i - 1];
                var (bx, by) = p.Points[i];
                double dx = bx - ax, dy = by - ay, len2 = (dx * dx) + (dy * dy);
                double u = len2 == 0 ? 0 : Math.Clamp((((px - ax) * dx) + ((py - ay) * dy)) / len2, 0, 1);
                double qx = ax + (u * dx) - px, qy = ay + (u * dy) - py;
                best = Math.Min(best, Math.Sqrt((qx * qx) + (qy * qy)));
            }
        }

        return best;
    }

    // ---- text ----

    /// <summary>The text an element draws on one line: descendant text with white space handled as <c>xml:space="default"</c> (SVG 2 §11.? white space).</summary>
    internal static string TextOf(Element e)
    {
        string raw = e.TextContent ?? string.Empty;
        var sb = new System.Text.StringBuilder(raw.Length);
        bool space = false;
        foreach (char ch in raw)
        {
            if (ch is ' ' or '\t' or '\n' or '\r')
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static CanvasFont FontOf(Element e)
    {
        string family = Computed(e, "font-family") ?? "sans-serif";
        var families = new List<string>();
        foreach (string part in family.Split(','))
        {
            string name = part.Trim().Trim('"', '\'');
            if (name.Length > 0)
            {
                families.Add(name);
            }
        }

        double weight = double.TryParse(Computed(e, "font-weight"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double w) ? w : 400;
        string style = Computed(e, "font-style") ?? "normal";
        return new CanvasFont([.. families], FontSize(e), weight, style.StartsWith("italic", StringComparison.Ordinal) || style.StartsWith("oblique", StringComparison.Ordinal), 100, false);
    }

    /// <summary>Measures a run of text in the element's font: the advance and the font's ascent and descent. Without a rasterizer host the advance is an estimate of half an em per character.</summary>
    internal static (double Width, double Ascent, double Descent) Measure(Element e, string text)
    {
        double size = FontSize(e);
        if (e.Ctx.Seams.Canvas?.LayoutText(text, FontOf(e), new CanvasTextStyle(false, 0, 0, 0, 0, string.Empty)) is { } layout)
        {
            return (layout.Width, layout.FontAscent, layout.FontDescent);
        }

        return (text.Length * size * 0.5, size * 0.8, size * 0.2);
    }

    /// <summary>The box of a text element's text, in its own user space: from the baseline start (<c>x</c>, <c>y</c>, <c>dx</c>, <c>dy</c> first values) shifted by <c>text-anchor</c>.</summary>
    internal static SvgBox TextBox(Element e)
    {
        string text = TextOf(e);
        if (text.Length == 0)
        {
            return SvgBox.None;
        }

        (double w, double asc, double desc) = Measure(e, text);
        (double x, double y) = TextOrigin(e, w);
        return new SvgBox(x, y - asc, w, asc + desc, true);
    }

    internal static (double X, double Y) TextOrigin(Element e, double width)
    {
        double x = FirstOf(e, "x", 'x') + FirstOf(e, "dx", 'x'), y = FirstOf(e, "y", 'y') + FirstOf(e, "dy", 'y');
        x -= Computed(e, "text-anchor") switch { "middle" => width / 2, "end" => width, _ => 0 };
        return (x, y);
    }

    private static double FirstOf(Element e, string attribute, char axis)
    {
        // SVG 2 §11.? the position attributes of the text element: lists of lengths; the first applies to the first character.
        if (e.MNode.GetAttribute(attribute) is not { } text)
        {
            return 0;
        }

        int i = 0;
        SvgNumbers.SkipWs(text, ref i);
        int s = i;
        while (i < text.Length && text[i] is not (' ' or '\t' or '\n' or '\r' or '\f' or ','))
        {
            i++;
        }

        return SVGLength.TryParse(text[s..i], out double v, out ushort unit) ? v * SVGLength.UnitScale(unit, e, axis) : 0;
    }

    // ---- bounding boxes ----

    /// <summary>True when the element or an ancestor up to the svg is <c>display: none</c>, so it has no box.</summary>
    private static bool IsNotRendered(Element e) => e.IsConnected && Computed(e, "display") == "none";

    private static bool IsContainer(Element e) => e is SVGGElement or SVGSVGElement or SVGAElement or SVGSwitchElement or SVGUseElement;

    private static bool Contributes(Element e) =>
        e is SVGGraphicsElement && e is not SVGDefsElement && !(e is SVGSymbolElement) && e is not SVGMarkerElement;

    /// <summary>The object bounding box of an element in its own user space (SVG 2 §8.? "bounding boxes", the <c>fill</c> box).</summary>
    internal static SvgBox ObjectBox(Element e) => ObjectBox(e, 0);

    // A use element draws another element, which may itself be a use element: a chain that is longer than any real drawing is a cycle.
    private const int MaxUseDepth = 8;

    // A box that is the union of others: of the children of a container, or of what a use element draws.
    private sealed class Group(int uses)
    {
        public int Uses { get; } = uses;

        // The member being looked at, and the one after it.
        public Element? Member { get; private set; }

        public Element? Next { get; set; }

        // A use element that draws one graphics element has that one member; a container has the children that contribute.
        public Element? Only { get; init; }

        // The use element and the symbol or svg it draws, whose viewport the union is then placed in.
        public (Element Use, Element Target)? Viewport { get; init; }

        public SvgBox Union { get; set; } = SvgBox.None;

        public bool MoveNext()
        {
            if (Only is not null)
            {
                Member = Member is null ? Only : null;
                return Member is not null;
            }

            while (Next is { } next && !Contributes(next))
            {
                Next = next.NextElementSibling;
            }

            Member = Next;
            Next = Member?.NextElementSibling;
            return Member is not null;
        }
    }

    // A page chooses how deeply it nests, so groups are walked with a stack of our own.
    private static SvgBox ObjectBox(Element e, int uses)
    {
        SvgBox box = LeafBox(e, uses, out Group? group);
        if (group is null)
        {
            return box;
        }

        var open = new Stack<Group>();
        open.Push(group);
        while (true)
        {
            Group top = open.Peek();
            if (top.MoveNext())
            {
                box = LeafBox(top.Member!, top.Uses, out group);
                if (group is not null)
                {
                    open.Push(group);
                    continue;
                }
            }
            else
            {
                box = Placed(top);
                open.Pop();
                if (open.Count == 0)
                {
                    return box;
                }

                top = open.Peek();
            }

            if (box.Valid)
            {
                top.Union = top.Union.Union(box.Transform(Local(top.Member!)));
            }
        }
    }

    // The box of an element that has its own, or else the group whose union it is.
    private static SvgBox LeafBox(Element e, int uses, out Group? group)
    {
        group = null;
        if (IsNotRendered(e))
        {
            return SvgBox.None;
        }

        if (e is SVGGeometryElement)
        {
            return ShapeOf(e) is { } shape ? Bounds(shape) : SvgBox.None;
        }

        switch (e)
        {
            case SVGTextContentElement:
                return TextBox(e);
            case SVGUseElement:
                group = uses < MaxUseDepth ? UsedGroup(e, uses + 1) : null;
                return SvgBox.None;
            case SVGImageElement or SVGForeignObjectElement:
            {
                double w = Len(e, "width", 'x'), h = Len(e, "height", 'y');
                return w > 0 && h > 0 ? new SvgBox(Len(e, "x", 'x'), Len(e, "y", 'y'), w, h, true) : SvgBox.None;
            }
        }

        if (IsContainer(e))
        {
            group = new Group(uses) { Next = e.FirstElementChild };
        }

        return SvgBox.None;
    }

    // What a use element draws, in the user space after its x and y (SVG 2 section 5.6): a referenced symbol or svg is a viewport of the
    // use element's width and height, a referenced graphics element keeps its own transform.
    private static Group? UsedGroup(Element use, int uses)
    {
        if (UseTarget(use) is not { } target)
        {
            return null;
        }

        return target is SVGSymbolElement or SVGSVGElement
            ? new Group(uses) { Next = target.FirstElementChild, Viewport = (use, target) }
            : new Group(uses) { Only = target };
    }

    private static SvgBox Placed(Group group)
    {
        SvgBox union = group.Union;
        if (!union.Valid || group.Viewport is not var (use, target))
        {
            return union;
        }

        double Side(string name, char axis) => LengthOr(use, name, axis, LengthOr(target, name, axis, PercentBasis(use, axis)));
        return union.Transform(ViewBoxMatrix(target.MNode.GetAttribute("viewBox"), target.MNode.GetAttribute("preserveAspectRatio"), Side("width", 'x'), Side("height", 'y')));
    }

    private static Element? UseTarget(Element use)
    {
        string? href = use.MNode.GetAttribute("href") ?? use.GetAttributeNS("http://www.w3.org/1999/xlink", "href");
        if (href is not [ '#', .. ])
        {
            return null;
        }

        return use.GetRootNode() switch
        {
            Document d => d.GetElementById(href[1..]),
            DocumentFragment f => f.GetElementById(href[1..]),
            _ => null,
        };
    }

    /// <summary>
    /// The client rectangle of an SVG element inside an <c>svg</c> (CSSOM View §10 for SVG boxes): the element's object bounding box (the fill
    /// geometry, without stroke or markers, as browsers report it), mapped to client coordinates through its screen matrix. Handled is false for the outermost <c>svg</c> and for elements outside one, whose
    /// boxes the layout engine owns; the rectangle is null for an element that is not rendered.
    /// </summary>
    internal static bool TryClientRect(Element e, out DOMRect? rect)
    {
        rect = null;
        if (e is not SVGElement || OutermostSvg(e) is not { } root || ReferenceEquals(root, e) || !e.IsConnected)
        {
            return false;
        }

        if (e is not SVGGraphicsElement || e is SVGDefsElement || !IsDrawnWhereItStands(e) || root.GetClientRects().Length == 0 || ScreenCtm(e) is not { } m)
        {
            return true;
        }

        // An element that is drawn and holds no geometry still has a place: an empty rectangle where its coordinates start, as browsers report it.
        SvgBox box = ObjectBox(e);
        if (!box.Valid)
        {
            box = EmptyBox(e);
        }

        SvgBox b = box.Transform(m);
        rect = new DOMRect(b.X, b.Y, b.W, b.H);
        return true;
    }

    // SVG 2 §5: what defs, symbol, clipPath and the like hold is drawn only where something refers to it, and display: none takes a
    // whole subtree out.
    private static bool IsDrawnWhereItStands(Element e)
    {
        for (Element? a = e; a is not null && a.IsConnected; a = a.ParentElement)
        {
            if (IsNotRendered(a) || (!ReferenceEquals(a, e) && !IsContainer(a) && a is not SVGTextContentElement))
            {
                return false;
            }

            if (a is SVGSVGElement && ReferenceEquals(a, OutermostSvg(e)))
            {
                break;
            }
        }

        return true;
    }

    private static SvgBox EmptyBox(Element e) => e switch
    {
        SVGRectElement or SVGImageElement or SVGForeignObjectElement => new SvgBox(Len(e, "x", 'x'), Len(e, "y", 'y'), 0, 0, true),
        SVGCircleElement or SVGEllipseElement => new SvgBox(Len(e, "cx", 'x'), Len(e, "cy", 'y'), 0, 0, true),
        _ => new SvgBox(0, 0, 0, 0, true),
    };

    /// <summary>The stroke width of an element (computed <c>stroke-width</c>), 0 when it has no stroke.</summary>
    internal static double StrokeWidth(Element e)
    {
        if (Computed(e, "stroke") is not { } stroke || stroke is "none" or "")
        {
            return 0;
        }

        return Computed(e, "stroke-width") is { } w && SVGLength.TryParse(w, out double v, out ushort unit) ? v * SVGLength.UnitScale(unit, e, 'd') : 1;
    }
}
