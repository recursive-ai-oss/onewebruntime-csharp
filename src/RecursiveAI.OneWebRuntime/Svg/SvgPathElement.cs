// SVGPathElement (SVG Paths: path data API), SVGClipPathElement and SVGMaskElement (CSS Masking §3, §4): the interfaces the SVG IDL file leaves to
// their own specifications.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Svg
{
    /// <summary>Hand-written part of <c>SVGPathSegment</c>: a command letter and its numbers.</summary>
    public partial class SVGPathSegment
    {
        private string _type = "M";
        private IReadOnlyList<float> _values = [];

        internal static SVGPathSegment Create(string type, float[] values) => new() { _type = type, _values = values };

        /// <summary>Implements <c>type</c>: the command letter (<c>M</c>, <c>l</c>, <c>Z</c> and so on).</summary>
        public virtual partial string Type { get => _type; set => _type = value; }

        /// <summary>Implements <c>values</c>: the command's numbers, in the order of the <c>d</c> attribute.</summary>
        public virtual partial IReadOnlyList<float> Values { get => _values; set => _values = value; }
    }

    /// <summary>Hand-written part of <c>SVGPathElement</c> (SVG Paths §5 "path data" API).</summary>
    public partial class SVGPathElement
    {
        // A path data string longer than this is cut: the API copies every segment into a list.
        private const int MaxSegments = 1 << 20;

        internal static new SVGPathElement New() => new();

        /// <summary>Implements <c>getPathData(settings)</c>: the segments of <c>d</c>. With <c>normalize</c> they are absolute <c>M</c>, <c>L</c>, <c>C</c> and <c>Z</c> only. Parsing stops at the first error, as the <c>d</c> attribute's grammar says.</summary>
        public virtual partial IReadOnlyList<SVGPathSegment> GetPathData(SVGPathDataSettings? settings)
        {
            if (settings?.Normalize == true)
            {
                return Normalized();
            }

            return Parse(GetAttribute("d") ?? string.Empty);
        }

        /// <summary>Implements <c>setPathData(pathData)</c>: writes the segments back as the <c>d</c> attribute.</summary>
        public virtual partial void SetPathData(IReadOnlyList<SVGPathSegment> pathData)
        {
            ArgumentNullException.ThrowIfNull(pathData);
            var sb = new StringBuilder();
            foreach (SVGPathSegment s in pathData)
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(s.Type);
                foreach (float v in s.Values)
                {
                    sb.Append(' ').Append(v.ToString("R", CultureInfo.InvariantCulture));
                }
            }

            SetAttribute("d", sb.ToString());
        }

        /// <summary>Implements <c>getPathSegmentAtLength(distance)</c>: the segment that contains the point that far along the outline, or null when the path is empty.</summary>
        public virtual partial SVGPathSegment? GetPathSegmentAtLength(float distance)
        {
            List<SVGPathSegment> segments = Parse(GetAttribute("d") ?? string.Empty);
            if (segments.Count == 0)
            {
                return null;
            }

            // The length of the first k segments, found by measuring the path they make; the first one that reaches the distance is the answer.
            for (int k = 1; k < segments.Count; k++)
            {
                var data = new Html.CanvasPathData();
                Html.CanvasSvgPath.Parse(Serialize(segments, k), data);
                if (data.IsEmpty)
                {
                    continue;
                }

                CanvasShape shape = data.ToShape();
                if (SvgGeometry.Length(shape, shape.Verbs.Length > 6 ? 200 : 2048) >= distance)
                {
                    return segments[k - 1];
                }
            }

            return segments[^1];
        }

        private static string Serialize(List<SVGPathSegment> segments, int count)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                sb.Append(segments[i].Type);
                foreach (float v in segments[i].Values)
                {
                    sb.Append(' ').Append(v.ToString("R", CultureInfo.InvariantCulture));
                }

                sb.Append(' ');
            }

            return sb.ToString();
        }

        private List<SVGPathSegment> Normalized()
        {
            var data = new Html.CanvasPathData();
            Html.CanvasSvgPath.Parse(GetAttribute("d") ?? string.Empty, data);
            var result = new List<SVGPathSegment>();
            if (data.IsEmpty)
            {
                return result;
            }

            CanvasShape shape = data.ToShape();
            ReadOnlySpan<double> c = shape.Coords.Span;
            int ci = 0;
            double lx = 0, ly = 0;
            foreach (CanvasPathVerb v in shape.Verbs.Span)
            {
                switch (v)
                {
                    case CanvasPathVerb.MoveTo:
                        result.Add(SVGPathSegment.Create("M", [(float)c[ci], (float)c[ci + 1]]));
                        lx = c[ci];
                        ly = c[ci + 1];
                        ci += 2;
                        break;
                    case CanvasPathVerb.LineTo:
                        result.Add(SVGPathSegment.Create("L", [(float)c[ci], (float)c[ci + 1]]));
                        lx = c[ci];
                        ly = c[ci + 1];
                        ci += 2;
                        break;
                    case CanvasPathVerb.QuadTo:
                    {
                        // A quadratic curve is the cubic whose control points sit two thirds of the way to the quadratic control point.
                        double qx = c[ci], qy = c[ci + 1], ex = c[ci + 2], ey = c[ci + 3];
                        result.Add(SVGPathSegment.Create("C",
                        [
                            (float)(lx + (2.0 / 3 * (qx - lx))), (float)(ly + (2.0 / 3 * (qy - ly))),
                            (float)(ex + (2.0 / 3 * (qx - ex))), (float)(ey + (2.0 / 3 * (qy - ey))),
                            (float)ex, (float)ey,
                        ]));
                        lx = ex;
                        ly = ey;
                        ci += 4;
                        break;
                    }

                    case CanvasPathVerb.CubicTo:
                        result.Add(SVGPathSegment.Create("C", [(float)c[ci], (float)c[ci + 1], (float)c[ci + 2], (float)c[ci + 3], (float)c[ci + 4], (float)c[ci + 5]]));
                        lx = c[ci + 4];
                        ly = c[ci + 5];
                        ci += 6;
                        break;
                    case CanvasPathVerb.Close:
                        result.Add(SVGPathSegment.Create("Z", []));
                        break;
                    default:
                        throw new InvalidOperationException("Unexpected path verb.");
                }
            }

            return result;
        }

        private static int ArgCount(char letter) => char.ToUpperInvariant(letter) switch
        {
            'M' or 'L' or 'T' => 2,
            'H' or 'V' => 1,
            'C' => 6,
            'S' or 'Q' => 4,
            'A' => 7,
            'Z' => 0,
            _ => -1,
        };

        /// <summary>The path data grammar (SVG 2 §9.3.9) as a list of segments: a command letter, then as many groups of numbers as it takes; stops at the first syntax error.</summary>
        private static List<SVGPathSegment> Parse(string d)
        {
            var result = new List<SVGPathSegment>();
            int i = 0;
            char cmd = '\0';
            bool first = true;
            while (result.Count < MaxSegments)
            {
                SkipSeparators(d, ref i);
                if (i >= d.Length)
                {
                    break;
                }

                char ch = d[i];
                if (char.IsAsciiLetter(ch))
                {
                    if (ArgCount(ch) < 0 || (first && ch is not ('M' or 'm')))
                    {
                        break;
                    }

                    cmd = ch;
                    i++;
                }
                else if (cmd == '\0' || char.ToUpperInvariant(cmd) == 'Z')
                {
                    break;
                }
                else if (cmd == 'M' || cmd == 'm')
                {
                    // Extra pairs after a moveto are implicit linetos.
                    cmd = cmd == 'M' ? 'L' : 'l';
                }

                first = false;
                int n = ArgCount(cmd);
                var values = new float[n];
                bool ok = true;
                for (int k = 0; k < n && ok; k++)
                {
                    SkipSeparators(d, ref i);
                    ok = TryNumber(d, ref i, char.ToUpperInvariant(cmd) == 'A' && (k == 3 || k == 4), out values[k]);
                }

                if (!ok)
                {
                    break;
                }

                result.Add(SVGPathSegment.Create(cmd.ToString(), values));
            }

            return result;
        }

        private static void SkipSeparators(string s, ref int i)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ','))
            {
                i++;
            }
        }

        private static bool TryNumber(string s, ref int i, bool flag, out float value)
        {
            value = 0;
            int start = i;
            if (flag)
            {
                // Arc flags are single characters, so "11" is two flags.
                if (i < s.Length && (s[i] == '0' || s[i] == '1'))
                {
                    value = s[i] - '0';
                    i++;
                    return true;
                }

                return false;
            }

            if (i < s.Length && (s[i] == '+' || s[i] == '-'))
            {
                i++;
            }

            int digits = 0;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
                digits++;
            }

            if (i < s.Length && s[i] == '.')
            {
                i++;
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                {
                    i++;
                    digits++;
                }
            }

            if (digits == 0)
            {
                i = start;
                return false;
            }

            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                int save = i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-'))
                {
                    i++;
                }

                int exp = 0;
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                {
                    i++;
                    exp++;
                }

                if (exp == 0)
                {
                    i = save;
                }
            }

            return float.TryParse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }

    /// <summary>Hand-written part of <c>SVGClipPathElement</c> (CSS Masking §3).</summary>
    public partial class SVGClipPathElement
    {
        internal static new SVGClipPathElement New() => new();

        /// <summary>Implements <c>clipPathUnits</c>: <c>userSpaceOnUse</c> (1) by default, or <c>objectBoundingBox</c> (2).</summary>
        public virtual partial SVGAnimatedEnumeration ClipPathUnits => AnimEnum("clipPathUnits", ["userSpaceOnUse", "objectBoundingBox"], SVGUnitTypes.SvgUnitTypeUserspaceonuse);

        /// <summary>Implements <c>transform</c>.</summary>
        public virtual partial SVGAnimatedTransformList Transform => AnimTransform("transform");
    }

    /// <summary>Hand-written part of <c>SVGMaskElement</c> (CSS Masking §4).</summary>
    public partial class SVGMaskElement
    {
        internal static new SVGMaskElement New() => new();

        /// <summary>Implements <c>maskUnits</c>: <c>objectBoundingBox</c> by default.</summary>
        public virtual partial SVGAnimatedEnumeration MaskUnits => AnimEnum("maskUnits", ["userSpaceOnUse", "objectBoundingBox"], SVGUnitTypes.SvgUnitTypeObjectboundingbox);

        /// <summary>Implements <c>maskContentUnits</c>: <c>userSpaceOnUse</c> by default.</summary>
        public virtual partial SVGAnimatedEnumeration MaskContentUnits => AnimEnum("maskContentUnits", ["userSpaceOnUse", "objectBoundingBox"], SVGUnitTypes.SvgUnitTypeUserspaceonuse);

        /// <summary>Implements <c>x</c> (default -10%).</summary>
        public virtual partial SVGAnimatedLength X => AnimLength("x", "-10%", 'x');

        /// <summary>Implements <c>y</c> (default -10%).</summary>
        public virtual partial SVGAnimatedLength Y => AnimLength("y", "-10%", 'y');

        /// <summary>Implements <c>width</c> (default 120%).</summary>
        public virtual partial SVGAnimatedLength Width => AnimLength("width", "120%", 'x');

        /// <summary>Implements <c>height</c> (default 120%).</summary>
        public virtual partial SVGAnimatedLength Height => AnimLength("height", "120%", 'y');
    }
}
