using System;
using System.Globalization;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Parses SVG path data (SVG 2 §9.3 and the grammar of §9.5 path data error handling) into a <see cref="CanvasPathData"/> for <c>new Path2D(d)</c>.
/// On an error the path keeps everything before the bad command, as the specification asks. Input longer than <see cref="MaxLength"/> is cut there.
/// </summary>
internal static class CanvasSvgPath
{
    /// <summary>The longest path string read, in UTF-16 units.</summary>
    internal const int MaxLength = 1 << 22;

    internal static void Parse(string d, CanvasPathData path)
    {
        if (d.Length > MaxLength)
        {
            d = d[..MaxLength];
        }

        var id = CanvasTransform.Identity;
        int i = 0;
        double cx = 0, cy = 0, sx = 0, sy = 0, lastCtrlX = 0, lastCtrlY = 0;
        char prev = ' ';
        char cmd = ' ';
        bool first = true;
        Skip(d, ref i);
        while (i < d.Length)
        {
            char c = d[i];
            if (char.IsAsciiLetter(c))
            {
                if ("MmZzLlHhVvCcSsQqTtAa".IndexOf(c, StringComparison.Ordinal) < 0)
                {
                    return;
                }

                cmd = c;
                i++;
                if (first && cmd is not ('M' or 'm'))
                {
                    return;
                }
            }
            else if (first || cmd is 'Z' or 'z' || !(char.IsAsciiDigit(c) || c is '+' or '-' or '.'))
            {
                return;
            }
            else if (cmd == 'M')
            {
                cmd = 'L';
            }
            else if (cmd == 'm')
            {
                cmd = 'l';
            }

            first = false;
            bool rel = char.IsAsciiLetterLower(cmd);
            char up = char.ToUpperInvariant(cmd);
            double ox = rel ? cx : 0, oy = rel ? cy : 0;
            switch (up)
            {
                case 'Z':
                    path.ClosePath();
                    cx = sx;
                    cy = sy;
                    break;
                case 'M':
                    if (!Num(d, ref i, out double mx) || !Num(d, ref i, out double my))
                    {
                        return;
                    }

                    cx = ox + mx;
                    cy = oy + my;
                    sx = cx;
                    sy = cy;
                    path.MoveTo(cx, cy, id);
                    break;
                case 'L':
                    if (!Num(d, ref i, out double lx) || !Num(d, ref i, out double ly))
                    {
                        return;
                    }

                    cx = ox + lx;
                    cy = oy + ly;
                    path.LineTo(cx, cy, id);
                    break;
                case 'H':
                    if (!Num(d, ref i, out double hx))
                    {
                        return;
                    }

                    cx = ox + hx;
                    path.LineTo(cx, cy, id);
                    break;
                case 'V':
                    if (!Num(d, ref i, out double vy))
                    {
                        return;
                    }

                    cy = oy + vy;
                    path.LineTo(cx, cy, id);
                    break;
                case 'C':
                    if (!Num(d, ref i, out double x1) || !Num(d, ref i, out double y1) || !Num(d, ref i, out double x2) || !Num(d, ref i, out double y2) || !Num(d, ref i, out double x) || !Num(d, ref i, out double y))
                    {
                        return;
                    }

                    path.BezierCurveTo(ox + x1, oy + y1, ox + x2, oy + y2, ox + x, oy + y, id);
                    lastCtrlX = ox + x2;
                    lastCtrlY = oy + y2;
                    cx = ox + x;
                    cy = oy + y;
                    break;
                case 'S':
                    if (!Num(d, ref i, out double sx2) || !Num(d, ref i, out double sy2) || !Num(d, ref i, out double sxe) || !Num(d, ref i, out double sye))
                    {
                        return;
                    }

                    double rx1 = prev is 'C' or 'S' ? (2 * cx) - lastCtrlX : cx, ry1 = prev is 'C' or 'S' ? (2 * cy) - lastCtrlY : cy;
                    path.BezierCurveTo(rx1, ry1, ox + sx2, oy + sy2, ox + sxe, oy + sye, id);
                    lastCtrlX = ox + sx2;
                    lastCtrlY = oy + sy2;
                    cx = ox + sxe;
                    cy = oy + sye;
                    break;
                case 'Q':
                    if (!Num(d, ref i, out double qx1) || !Num(d, ref i, out double qy1) || !Num(d, ref i, out double qx) || !Num(d, ref i, out double qy))
                    {
                        return;
                    }

                    path.QuadraticCurveTo(ox + qx1, oy + qy1, ox + qx, oy + qy, id);
                    lastCtrlX = ox + qx1;
                    lastCtrlY = oy + qy1;
                    cx = ox + qx;
                    cy = oy + qy;
                    break;
                case 'T':
                    if (!Num(d, ref i, out double tx) || !Num(d, ref i, out double ty))
                    {
                        return;
                    }

                    double cqx = prev is 'Q' or 'T' ? (2 * cx) - lastCtrlX : cx, cqy = prev is 'Q' or 'T' ? (2 * cy) - lastCtrlY : cy;
                    path.QuadraticCurveTo(cqx, cqy, ox + tx, oy + ty, id);
                    lastCtrlX = cqx;
                    lastCtrlY = cqy;
                    cx = ox + tx;
                    cy = oy + ty;
                    break;
                case 'A':
                    if (!Num(d, ref i, out double arx) || !Num(d, ref i, out double ary) || !Num(d, ref i, out double rot) || !Flag(d, ref i, out bool large) || !Flag(d, ref i, out bool sweep) || !Num(d, ref i, out double ax) || !Num(d, ref i, out double ay))
                    {
                        return;
                    }

                    Arc(path, cx, cy, arx, ary, rot, large, sweep, ox + ax, oy + ay);
                    cx = ox + ax;
                    cy = oy + ay;
                    break;
            }

            prev = up;
            Skip(d, ref i);
        }
    }

    // SVG 2 Appendix B.2.4 (implementation notes: conversion from endpoint to center parameterization), then cubic segments.
    private static void Arc(CanvasPathData path, double x1, double y1, double rx, double ry, double rotDeg, bool large, bool sweep, double x2, double y2)
    {
        var id = CanvasTransform.Identity;
        if (x1 == x2 && y1 == y2)
        {
            return;
        }

        rx = Math.Abs(rx);
        ry = Math.Abs(ry);
        if (rx == 0 || ry == 0)
        {
            path.LineTo(x2, y2, id);
            return;
        }

        double phi = rotDeg * Math.PI / 180, cp = Math.Cos(phi), sp = Math.Sin(phi);
        double dx = (x1 - x2) / 2, dy = (y1 - y2) / 2;
        double x1p = (cp * dx) + (sp * dy), y1p = (-sp * dx) + (cp * dy);
        double lambda = (x1p * x1p / (rx * rx)) + (y1p * y1p / (ry * ry));
        if (lambda > 1)
        {
            double s = Math.Sqrt(lambda);
            rx *= s;
            ry *= s;
        }

        double num = (rx * rx * ry * ry) - (rx * rx * y1p * y1p) - (ry * ry * x1p * x1p);
        double den = (rx * rx * y1p * y1p) + (ry * ry * x1p * x1p);
        double coef = den == 0 ? 0 : Math.Sqrt(Math.Max(0, num / den));
        if (large == sweep)
        {
            coef = -coef;
        }

        double cxp = coef * rx * y1p / ry, cyp = -coef * ry * x1p / rx;
        double cx = (cp * cxp) - (sp * cyp) + ((x1 + x2) / 2), cy = (sp * cxp) + (cp * cyp) + ((y1 + y2) / 2);
        double theta = Math.Atan2((y1p - cyp) / ry, (x1p - cxp) / rx);
        double theta2 = Math.Atan2((-y1p - cyp) / ry, (-x1p - cxp) / rx);
        double delta = theta2 - theta;
        if (!sweep && delta > 0)
        {
            delta -= 2 * Math.PI;
        }
        else if (sweep && delta < 0)
        {
            delta += 2 * Math.PI;
        }

        path.AddArcSegments(cx, cy, rx, ry, phi, theta, delta, id);
    }

    private static void Skip(string d, ref int i)
    {
        while (i < d.Length && (d[i] is ' ' or '\t' or '\n' or '\r' or '\f'))
        {
            i++;
        }
    }

    private static void SkipSep(string d, ref int i)
    {
        Skip(d, ref i);
        if (i < d.Length && d[i] == ',')
        {
            i++;
            Skip(d, ref i);
        }
    }

    private static bool Flag(string d, ref int i, out bool v)
    {
        Skip(d, ref i);
        v = false;
        if (i >= d.Length || (d[i] != '0' && d[i] != '1'))
        {
            return false;
        }

        v = d[i] == '1';
        i++;
        SkipSep(d, ref i);
        return true;
    }

    private static bool Num(string d, ref int i, out double v)
    {
        Skip(d, ref i);
        v = 0;
        int s = i;
        if (i < d.Length && d[i] is '+' or '-')
        {
            i++;
        }

        int digits = 0;
        while (i < d.Length && char.IsAsciiDigit(d[i]))
        {
            i++;
            digits++;
        }

        if (i < d.Length && d[i] == '.')
        {
            i++;
            while (i < d.Length && char.IsAsciiDigit(d[i]))
            {
                i++;
                digits++;
            }
        }

        if (digits == 0)
        {
            i = s;
            return false;
        }

        if (i < d.Length && d[i] is 'e' or 'E')
        {
            int save = i;
            i++;
            if (i < d.Length && d[i] is '+' or '-')
            {
                i++;
            }

            int ed = 0;
            while (i < d.Length && char.IsAsciiDigit(d[i]))
            {
                i++;
                ed++;
            }

            if (ed == 0)
            {
                i = save;
            }
        }

        if (!double.TryParse(d.AsSpan(s, i - s), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || !double.IsFinite(v))
        {
            return false;
        }

        SkipSep(d, ref i);
        return true;
    }
}
