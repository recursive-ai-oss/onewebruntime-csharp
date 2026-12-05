using System;
using System.Collections.Generic;
using System.Linq;
using System.Buffers;
using System.Drawing;
using System.Numerics;
using OneImage;
using OneImage.Drawing;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using Path = OneImage.Drawing.Path;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>A canvas bitmap on OneImage: 8-bit RGBA with straight alpha, drawn with OneImage's anti-aliased fills and strokes.</summary>
internal sealed class OneImageSurface : ICanvasSurface
{
    private Canvas _canvas;
    private Path? _clipCache;
    private IReadOnlyList<CanvasClip>? _clipKey;

    internal OneImageSurface(int width, int height)
    {
        Width = width;
        Height = height;
        _canvas = new Canvas(width, height, PixelFormat.Rgba8);
    }

    public int Width { get; }

    public int Height { get; }

    internal static OneImageSurface FromImage(Image image)
    {
        var s = new OneImageSurface(image.Width, image.Height);
        Rgba32[] px = image.ToArray<Rgba32>();
        s._canvas.CopyFrom<Rgba32>(px, new ImageRect(0, 0, s.Width, s.Height));
        return s;
    }

    public void Dispose() => _canvas.Dispose();

    public void Clear() => _canvas.Clear(new Rgba32(0, 0, 0, 0));

    // ---- conversions ----

    private static Matrix3x2 M(in CanvasTransform t) => new((float)t.A, (float)t.B, (float)t.C, (float)t.D, (float)t.E, (float)t.F);

    private static Rgba32 Rgba(in CanvasColor c) => new(c.R, c.G, c.B, (byte)Math.Clamp((int)Math.Round(c.A * 255), 0, 255));

    internal static Path BuildPath(CanvasShape shape)
    {
        var b = new PathBuilder();
        ReadOnlySpan<CanvasPathVerb> verbs = shape.Verbs.Span;
        ReadOnlySpan<double> c = shape.Coords.Span;
        int i = 0;
        bool open = false;
        foreach (CanvasPathVerb v in verbs)
        {
            switch (v)
            {
                case CanvasPathVerb.MoveTo:
                    b.MoveTo((float)c[i], (float)c[i + 1]);
                    i += 2;
                    open = true;
                    break;
                case CanvasPathVerb.LineTo:
                    if (open)
                    {
                        b.LineTo((float)c[i], (float)c[i + 1]);
                    }

                    i += 2;
                    break;
                case CanvasPathVerb.QuadTo:
                    if (open)
                    {
                        b.QuadraticBezierTo((float)c[i], (float)c[i + 1], (float)c[i + 2], (float)c[i + 3]);
                    }

                    i += 4;
                    break;
                case CanvasPathVerb.CubicTo:
                    if (open)
                    {
                        b.CubicBezierTo((float)c[i], (float)c[i + 1], (float)c[i + 2], (float)c[i + 3], (float)c[i + 4], (float)c[i + 5]);
                    }

                    i += 6;
                    break;
                default:
                    if (open)
                    {
                        b.Close();
                    }

                    break;
            }
        }

        return b.Build();
    }

    private static IntersectionRule Rule(CanvasFillRule r) => r == CanvasFillRule.Evenodd ? IntersectionRule.EvenOdd : IntersectionRule.NonZero;

    // The clipping region as one path in device pixels (nonzero rule); null for no clip.
    private Path? ClipOf(CanvasDrawState st)
    {
        if (st.Clip.Count == 0)
        {
            return null;
        }

        if (ReferenceEquals(_clipKey, st.Clip))
        {
            return _clipCache;
        }

        Path result = BuildPath(st.Clip[0].Shape);
        IntersectionRule rule = Rule(st.Clip[0].Rule);
        for (int i = 1; i < st.Clip.Count; i++)
        {
            result = result.Intersect(BuildPath(st.Clip[i].Shape), rule, Rule(st.Clip[i].Rule));
            rule = IntersectionRule.NonZero;
        }

        if (st.Clip.Count == 1 && rule == IntersectionRule.EvenOdd)
        {
            result = result.Resolve(IntersectionRule.EvenOdd);
        }

        _clipKey = st.Clip;
        _clipCache = result;
        return result;
    }

    private static Brush? BrushOf(CanvasPaint paint, CanvasDrawState st)
    {
        switch (paint.Kind)
        {
            case CanvasPaintKind.Solid:
                return Brush.Solid(Rgba(paint.Color));
            case CanvasPaintKind.Pattern:
                return paint.Image is OneImageSurface img ? new RasterBrush(img.Bytes(), img.Width, img.Height, M(paint.PatternTransform) * M(st.Transform), new RectangleF(0, 0, img.Width, img.Height), paint.RepeatX, paint.RepeatY, paint.Smooth) : null;
            default:
                break;
        }

        if (paint.Stops.Count == 0)
        {
            return null;
        }

        ColorStop[] stops = paint.Stops.Select(s => new ColorStop((float)s.Offset, Rgba(s.Color))).ToArray();
        double[] k = paint.Coords;
        Matrix3x2 t = M(st.Transform);
        if (stops.Length == 1)
        {
            return Brush.Solid(stops[0].Color);
        }

        switch (paint.Kind)
        {
            case CanvasPaintKind.LinearGradient:
                if (k[0] == k[2] && k[1] == k[3])
                {
                    return null;
                }

                return Brush.LinearGradient(new Vector2((float)k[0], (float)k[1]), new Vector2((float)k[2], (float)k[3]), stops, t, GradientRepetition.None, premultiplied: false);
            case CanvasPaintKind.RadialGradient:
                if (k[0] == k[3] && k[1] == k[4] && k[2] == k[5])
                {
                    return null;
                }

                return Brush.RadialGradient(new Vector2((float)k[3], (float)k[4]), (float)k[5], new Vector2((float)k[0], (float)k[1]), (float)k[2], stops, t, GradientRepetition.None, premultiplied: false);
            default:
                return Matrix3x2.Invert(t, out Matrix3x2 inv) ? new ConicBrush(inv, (float)k[0], (float)k[1], (float)k[2], stops) : null;
        }
    }

    private static bool ClearsOutsideShape(CanvasCompositeOperation op) =>
        op is CanvasCompositeOperation.SourceIn or CanvasCompositeOperation.SourceOut or CanvasCompositeOperation.DestinationIn or CanvasCompositeOperation.DestinationAtop or CanvasCompositeOperation.Copy;

    private static (BlendMode Blend, AlphaComposition Composition) Operator(CanvasCompositeOperation op) => op switch
    {
        CanvasCompositeOperation.SourceIn => (BlendMode.Normal, AlphaComposition.SrcIn),
        CanvasCompositeOperation.SourceOut => (BlendMode.Normal, AlphaComposition.SrcOut),
        CanvasCompositeOperation.SourceAtop => (BlendMode.Normal, AlphaComposition.SrcAtop),
        CanvasCompositeOperation.DestinationOver => (BlendMode.Normal, AlphaComposition.DestOver),
        CanvasCompositeOperation.DestinationIn => (BlendMode.Normal, AlphaComposition.DestIn),
        CanvasCompositeOperation.DestinationOut => (BlendMode.Normal, AlphaComposition.DestOut),
        CanvasCompositeOperation.DestinationAtop => (BlendMode.Normal, AlphaComposition.DestAtop),
        CanvasCompositeOperation.Lighter => (BlendMode.Normal, AlphaComposition.Plus),
        CanvasCompositeOperation.Copy => (BlendMode.Normal, AlphaComposition.Src),
        CanvasCompositeOperation.Xor => (BlendMode.Normal, AlphaComposition.Xor),
        CanvasCompositeOperation.Clear => (BlendMode.Normal, AlphaComposition.Clear),
        CanvasCompositeOperation.Multiply => (BlendMode.Multiply, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Screen => (BlendMode.Screen, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Overlay => (BlendMode.Overlay, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Darken => (BlendMode.Darken, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Lighten => (BlendMode.Lighten, AlphaComposition.SrcOver),
        CanvasCompositeOperation.ColorDodge => (BlendMode.ColorDodge, AlphaComposition.SrcOver),
        CanvasCompositeOperation.ColorBurn => (BlendMode.ColorBurn, AlphaComposition.SrcOver),
        CanvasCompositeOperation.HardLight => (BlendMode.HardLight, AlphaComposition.SrcOver),
        CanvasCompositeOperation.SoftLight => (BlendMode.SoftLight, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Difference => (BlendMode.Difference, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Exclusion => (BlendMode.Exclusion, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Hue => (BlendMode.Hue, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Saturation => (BlendMode.Saturation, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Color => (BlendMode.Color, AlphaComposition.SrcOver),
        CanvasCompositeOperation.Luminosity => (BlendMode.Luminosity, AlphaComposition.SrcOver),
        _ => (BlendMode.Normal, AlphaComposition.SrcOver),
    };

    // Draws one shape (filled when pen is null, else stroked) with everything the drawing state says.
    private void Draw(Path path, IntersectionRule rule, Pen? pen, Brush? brush, CanvasDrawState st, Brush? shadowBrush = null)
    {
        if (brush is null || path.IsEmpty)
        {
            return;
        }

        float alpha = (float)Math.Clamp(st.GlobalAlpha, 0, 1);
        Matrix3x2 t = M(st.Transform);
        Path? clip = ClipOf(st);
        if (st.Clip.Count > 0 && clip is { IsEmpty: true })
        {
            return;
        }

        (BlendMode blend, AlphaComposition comp) = Operator(st.Composite);
        if (st.HasShadow)
        {
            // The shadow is the shape's alpha, moved by the offset (so a shape just outside the bitmap still casts one), blurred and tinted; it is
            // composited first, with the same operator and clip as the shape.
            using var shadowLayer = new Canvas(Width, Height, PixelFormat.Rgba8);
            DrawOn(shadowLayer, path, rule, pen, shadowBrush ?? brush, alpha, BlendMode.Normal, AlphaComposition.SrcOver, t * Matrix3x2.CreateTranslation((float)st.ShadowOffsetX, (float)st.ShadowOffsetY), null);
            byte[] shadow = MakeShadow(ReadAll(shadowLayer), st);
            _canvas.Fill(new RasterBrush(shadow, Width, Height, Matrix3x2.Identity, new RectangleF(0, 0, Width, Height), false, false, false), Path.Rectangle(0, 0, Width, Height), true, IntersectionRule.NonZero, 1f, blend, comp, false, null, clip, IntersectionRule.NonZero);
        }

        if (ClearsOutsideShape(st.Composite))
        {
            // The shape is drawn alone on a transparent layer first; the layer is then composited over the whole canvas, so operators that clear what
            // the shape does not cover reach the whole clip.
            using var layer = new Canvas(Width, Height, PixelFormat.Rgba8);
            DrawOn(layer, path, rule, pen, brush, alpha, BlendMode.Normal, AlphaComposition.SrcOver, t, null);
            _canvas.Fill(new RasterBrush(ReadAll(layer), Width, Height, Matrix3x2.Identity, new RectangleF(0, 0, Width, Height), false, false, false), Path.Rectangle(0, 0, Width, Height), true, IntersectionRule.NonZero, 1f, blend, comp, false, null, clip, IntersectionRule.NonZero);
            return;
        }

        DrawOn(_canvas, path, rule, pen, brush, alpha, blend, comp, t, clip);
    }

    private static void DrawOn(Canvas target, Path path, IntersectionRule rule, Pen? pen, Brush brush, float alpha, BlendMode blend, AlphaComposition comp, Matrix3x2 t, Path? clip)
    {
        if (pen is null)
        {
            target.Fill(brush, path, true, rule, alpha, blend, comp, false, t, clip, IntersectionRule.NonZero);
        }
        else
        {
            target.Draw(pen.WithBrush(brush), path, true, alpha, blend, comp, false, t, clip);
        }
    }

    private static byte[] ReadAll(Canvas canvas)
    {
        var px = new Rgba32[canvas.Width * canvas.Height];
        canvas.CopyTo<Rgba32>(px, new ImageRect(0, 0, canvas.Width, canvas.Height));
        byte[] bytes = new byte[px.Length * 4];
        for (int i = 0; i < px.Length; i++)
        {
            bytes[i * 4] = px[i].R;
            bytes[(i * 4) + 1] = px[i].G;
            bytes[(i * 4) + 2] = px[i].B;
            bytes[(i * 4) + 3] = px[i].A;
        }

        return bytes;
    }

    internal byte[] Bytes() => ReadAll(_canvas);

    // The shadow of the layer: its alpha blurred with sigma = blur / 2 (HTML §4.12.5.1.? shadows), moved by the offset and painted in the shadow color.
    private byte[] MakeShadow(byte[] layer, CanvasDrawState st)
    {
        int w = Width, h = Height;
        float[] a = new float[w * h];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = layer[(i * 4) + 3] / 255f;
        }

        double sigma = st.ShadowBlur / 2;
        if (sigma > 0)
        {
            Blur(a, w, h, (float)Math.Min(sigma, 250));
        }

        byte[] result = new byte[w * h * 4];
        CanvasColor col = st.ShadowColor;
        for (int y = 0; y < h; y++)
        {
            int sy = y;
            for (int x = 0; x < w; x++)
            {
                int sx = x;
                float v = a[(sy * w) + sx] * (float)col.A;
                int o = ((y * w) + x) * 4;
                result[o] = col.R;
                result[o + 1] = col.G;
                result[o + 2] = col.B;
                result[o + 3] = (byte)Math.Clamp((int)Math.Round(v * 255f), 0, 255);
            }
        }

        return result;
    }

    private static void Blur(float[] data, int w, int h, float sigma)
    {
        int radius = Math.Max(1, (int)Math.Ceiling(sigma * 3));
        float[] kernel = new float[(radius * 2) + 1];
        float sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            kernel[i + radius] = MathF.Exp(-(i * i) / (2 * sigma * sigma));
            sum += kernel[i + radius];
        }

        for (int i = 0; i < kernel.Length; i++)
        {
            kernel[i] /= sum;
        }

        float[] tmp = new float[data.Length];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = x + k;
                    if ((uint)sx < (uint)w)
                    {
                        acc += data[(y * w) + sx] * kernel[k + radius];
                    }
                }

                tmp[(y * w) + x] = acc;
            }
        }

        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = y + k;
                    if ((uint)sy < (uint)h)
                    {
                        acc += tmp[(sy * w) + x] * kernel[k + radius];
                    }
                }

                data[(y * w) + x] = acc;
            }
        }
    }

    // ---- ICanvasSurface ----

    public void Fill(CanvasShape shape, CanvasFillRule rule, CanvasPaint paint, CanvasDrawState state) =>
        Draw(BuildPath(shape), Rule(rule), null, BrushOf(paint, state), state);

    private static Pen? PenOf(CanvasStrokeStyle s)
    {
        float width = (float)Math.Min(s.Width, Pen.MaxWidth);
        StrokeJoin join = s.Join switch { CanvasLineJoin.Round => StrokeJoin.Round, CanvasLineJoin.Bevel => StrokeJoin.Bevel, _ => StrokeJoin.Miter };
        StrokeCap cap = s.Cap switch { CanvasLineCap.Round => StrokeCap.Round, CanvasLineCap.Square => StrokeCap.Square, _ => StrokeCap.Butt };
        double dashSum = 0;
        foreach (double d in s.Dash)
        {
            dashSum += d;
        }

        float[] dash = dashSum > 0 && s.Dash.Length <= Pen.MaxDashEntries ? s.Dash.Select(d => (float)d).ToArray() : [];
        return new Pen(Brush.Solid(new Rgba32(0, 0, 0, 255)), width, join, cap, (float)Math.Max(1, s.MiterLimit), dash, (float)s.DashOffset);
    }

    public void Stroke(CanvasShape shape, CanvasStrokeStyle stroke, CanvasPaint paint, CanvasDrawState state) =>
        Draw(BuildPath(PruneDegenerate(shape)), IntersectionRule.NonZero, PenOf(stroke), BrushOf(paint, state), state);

    // A closed subpath whose points are all the same has no length and strokes to nothing, whatever the caps are (a rect of zero size).
    private static CanvasShape PruneDegenerate(CanvasShape shape)
    {
        ReadOnlySpan<CanvasPathVerb> verbs = shape.Verbs.Span;
        ReadOnlySpan<double> c = shape.Coords.Span;
        bool any = false;
        var outVerbs = new List<CanvasPathVerb>(verbs.Length);
        var outCoords = new List<double>(c.Length);
        int i = 0, start = 0, startCoord = 0;
        for (int v = 0; v < verbs.Length; v++)
        {
            int n = verbs[v] switch { CanvasPathVerb.MoveTo or CanvasPathVerb.LineTo => 2, CanvasPathVerb.QuadTo => 4, CanvasPathVerb.CubicTo => 6, _ => 0 };
            if (verbs[v] == CanvasPathVerb.MoveTo)
            {
                start = v;
                startCoord = i;
            }

            if (verbs[v] == CanvasPathVerb.Close)
            {
                bool same = true;
                for (int k = startCoord + 2; k < i && same; k += 2)
                {
                    same = c[k] == c[startCoord] && c[k + 1] == c[startCoord + 1];
                }

                if (same && i > startCoord + 2)
                {
                    // Drop the whole subpath: verbs start..v and its coordinates.
                    outVerbs.RemoveRange(outVerbs.Count - (v - start), v - start);
                    outCoords.RemoveRange(outCoords.Count - (i - startCoord), i - startCoord);
                    any = true;
                    continue;
                }
            }

            outVerbs.Add(verbs[v]);
            for (int k = 0; k < n; k++)
            {
                outCoords.Add(c[i + k]);
            }

            i += n;
        }

        return any ? new CanvasShape([.. outVerbs], [.. outCoords]) : shape;
    }

    public void Erase(CanvasShape shape, CanvasDrawState state)
    {
        Path? clip = ClipOf(state);
        if (state.Clip.Count > 0 && clip is { IsEmpty: true })
        {
            return;
        }

        _canvas.Fill(Brush.Solid(new Rgba32(0, 0, 0, 255)), BuildPath(shape), true, IntersectionRule.NonZero, 1f, BlendMode.Normal, AlphaComposition.Clear, false, M(state.Transform), clip, IntersectionRule.NonZero);
    }

    public void DrawImage(ICanvasSurface image, CanvasRect source, CanvasRect destination, CanvasDrawState state)
    {
        if (image is not OneImageSurface src)
        {
            return;
        }

        // Source pixels map to the destination rectangle, then through the context's transform.
        Matrix3x2 map = Matrix3x2.CreateTranslation((float)-source.X, (float)-source.Y)
            * Matrix3x2.CreateScale((float)(destination.Width / source.Width), (float)(destination.Height / source.Height))
            * Matrix3x2.CreateTranslation((float)destination.X, (float)destination.Y)
            * M(state.Transform);
        byte[] bytes = src.Bytes();
        var srcRect = new RectangleF((float)source.X, (float)source.Y, (float)source.Width, (float)source.Height);
        var brush = new RasterBrush(bytes, src.Width, src.Height, map, srcRect, false, false, state.SmoothImages);
        // The shadow layer moves the shape by the shadow offset, so the image has to move with it (HTML shadows: the shadow is the drawn image's alpha, offset).
        RasterBrush? shadowBrush = state.HasShadow
            ? new RasterBrush(bytes, src.Width, src.Height, map * Matrix3x2.CreateTranslation((float)state.ShadowOffsetX, (float)state.ShadowOffsetY), srcRect, false, false, state.SmoothImages)
            : null;
        Path rect = Path.Rectangle((float)destination.X, (float)destination.Y, (float)destination.Width, (float)destination.Height);
        Draw(rect, IntersectionRule.NonZero, null, brush, state, shadowBrush);
    }

    public bool IsPointInStroke(CanvasShape shape, CanvasStrokeStyle stroke, CanvasTransform transform, double x, double y)
    {
        if (PenOf(stroke) is not { } pen)
        {
            return false;
        }

        Path outline = BuildPath(shape).GenerateOutline(pen);
        int winding = 0;
        foreach (Contour c in outline.Flatten())
        {
            Vector2[] p = c.Points;
            for (int i = 0; i < p.Length; i++)
            {
                Vector2 a = p[i], b = p[(i + 1) % p.Length];
                if ((a.Y <= y) != (b.Y <= y))
                {
                    double xAt = a.X + ((y - a.Y) / (b.Y - a.Y) * (b.X - a.X));
                    if (xAt > x)
                    {
                        winding += b.Y > a.Y ? 1 : -1;
                    }
                }
            }
        }

        return winding != 0;
    }

    public void GetPixels(int x, int y, int width, int height, Span<byte> rgba)
    {
        rgba.Slice(0, checked(width * height * 4)).Clear();
        int x0 = Math.Max(x, 0), y0 = Math.Max(y, 0), x1 = (int)Math.Min((long)x + width, Width), y1 = (int)Math.Min((long)y + height, Height);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        int cw = x1 - x0, ch = y1 - y0;
        var px = new Rgba32[cw * ch];
        _canvas.CopyTo<Rgba32>(px, new ImageRect(x0, y0, cw, ch));
        for (int row = 0; row < ch; row++)
        {
            for (int col = 0; col < cw; col++)
            {
                Rgba32 p = px[(row * cw) + col];
                int o = ((((y0 - y) + row) * width) + (x0 - x) + col) * 4;
                // A fully transparent pixel reads as transparent black, as with a premultiplied backing store.
                bool clear = p.A == 0;
                rgba[o] = clear ? (byte)0 : p.R;
                rgba[o + 1] = clear ? (byte)0 : p.G;
                rgba[o + 2] = clear ? (byte)0 : p.B;
                rgba[o + 3] = p.A;
            }
        }
    }

    public void PutPixels(int x, int y, int width, int height, ReadOnlySpan<byte> rgba)
    {
        int x0 = Math.Max(x, 0), y0 = Math.Max(y, 0), x1 = (int)Math.Min((long)x + width, Width), y1 = (int)Math.Min((long)y + height, Height);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        int cw = x1 - x0, ch = y1 - y0;
        var px = new Rgba32[cw * ch];
        for (int row = 0; row < ch; row++)
        {
            for (int col = 0; col < cw; col++)
            {
                int o = ((((y0 - y) + row) * width) + (x0 - x) + col) * 4;
                px[(row * cw) + col] = new Rgba32(rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]);
            }
        }

        _canvas.CopyFrom<Rgba32>(px, new ImageRect(x0, y0, cw, ch));
    }

    public ICanvasSurface Clone()
    {
        var copy = new OneImageSurface(Width, Height);
        var px = new Rgba32[Width * Height];
        _canvas.CopyTo<Rgba32>(px, new ImageRect(0, 0, Width, Height));
        copy._canvas.CopyFrom<Rgba32>(px, new ImageRect(0, 0, Width, Height));
        return copy;
    }

    public byte[] Encode(string mimeType, double? quality, out string actualType)
    {
        Image image = _canvas.Snapshot();
        var writer = new ArrayBufferWriter<byte>();
        if (mimeType is "image/jpeg")
        {
            // JPEG has no alpha: transparent pixels become black (HTML §4.12.5.1.? serializing a bitmap).
            using Canvas flat = new(Width, Height, PixelFormat.Rgba8);
            flat.Clear(new Rgba32(0, 0, 0, 255));
            flat.Fill(Brush.FromImage(image, tile: false), Path.Rectangle(0, 0, Width, Height));
            Image flatImage = flat.Snapshot();
            flatImage.Save(writer, JpegFormat.Instance, new SaveOptions { EncoderOptions = new JpegEncoderOptions { Quality = quality is { } q ? (int)Math.Round(q * 100) : 92 } });
            actualType = "image/jpeg";
        }
        else
        {
            image.Save(writer, PngFormat.Instance);
            actualType = "image/png";
        }

        return writer.WrittenSpan.ToArray();
    }
}

/// <summary>Paints from a bitmap: an image drawn into a rectangle, or a repeating pattern. Samples at the pixel centre, bilinearly unless smoothing is off.</summary>
internal sealed class RasterBrush : Brush
{
    private readonly byte[] _px;
    private readonly int _w, _h;
    private readonly Matrix3x2 _inverse;
    private readonly bool _valid;
    private readonly float _rx0, _ry0, _rx1, _ry1;
    private readonly bool _repeatX, _repeatY, _smooth;

    internal RasterBrush(byte[] pixels, int width, int height, Matrix3x2 sourceToDevice, RectangleF region, bool repeatX, bool repeatY, bool smooth)
    {
        _px = pixels;
        _w = width;
        _h = height;
        _valid = Matrix3x2.Invert(sourceToDevice, out _inverse);
        _rx0 = Math.Clamp(region.X, 0, width);
        _ry0 = Math.Clamp(region.Y, 0, height);
        _rx1 = Math.Clamp(region.Right, 0, width);
        _ry1 = Math.Clamp(region.Bottom, 0, height);
        _repeatX = repeatX;
        _repeatY = repeatY;
        _smooth = smooth;
    }

    public override void FillRow(int x, int y, Span<float> rgba)
    {
        int n = rgba.Length / 4;
        for (int i = 0; i < n; i++)
        {
            float r = 0, g = 0, b = 0, a = 0;
            if (_valid)
            {
                Vector2 p = Vector2.Transform(new Vector2(x + i + 0.5f, y + 0.5f), _inverse);
                Sample(p.X, p.Y, out r, out g, out b, out a);
            }

            rgba[i * 4] = r;
            rgba[(i * 4) + 1] = g;
            rgba[(i * 4) + 2] = b;
            rgba[(i * 4) + 3] = a;
        }
    }

    private void Sample(float u, float v, out float r, out float g, out float b, out float a)
    {
        r = g = b = a = 0;
        float rw = _rx1 - _rx0, rh = _ry1 - _ry0;
        if (!(rw > 0) || !(rh > 0) || !float.IsFinite(u) || !float.IsFinite(v))
        {
            return;
        }

        if (_repeatX)
        {
            u = _rx0 + Mod(u - _rx0, rw);
        }
        else if (u < _rx0 || u >= _rx1)
        {
            return;
        }

        if (_repeatY)
        {
            v = _ry0 + Mod(v - _ry0, rh);
        }
        else if (v < _ry0 || v >= _ry1)
        {
            return;
        }

        if (!_smooth)
        {
            Tap((int)MathF.Floor(u), (int)MathF.Floor(v), 1f, ref r, ref g, ref b, ref a);
        }
        else
        {
            float fx = u - 0.5f, fy = v - 0.5f;
            int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
            float tx = fx - x0, ty = fy - y0;
            Tap(x0, y0, (1 - tx) * (1 - ty), ref r, ref g, ref b, ref a);
            Tap(x0 + 1, y0, tx * (1 - ty), ref r, ref g, ref b, ref a);
            Tap(x0, y0 + 1, (1 - tx) * ty, ref r, ref g, ref b, ref a);
            Tap(x0 + 1, y0 + 1, tx * ty, ref r, ref g, ref b, ref a);
        }

        if (a > 0)
        {
            r /= a;
            g /= a;
            b /= a;
        }
    }

    private static float Mod(float a, float m)
    {
        float r = a % m;
        return r < 0 ? r + m : r;
    }

    // Adds a premultiplied pixel with a weight; taps outside the region wrap on a repeating axis and clamp on the others.
    private void Tap(int px, int py, float weight, ref float r, ref float g, ref float b, ref float a)
    {
        if (weight <= 0)
        {
            return;
        }

        int ix0 = (int)MathF.Floor(_rx0), ix1 = (int)MathF.Ceiling(_rx1) - 1, iy0 = (int)MathF.Floor(_ry0), iy1 = (int)MathF.Ceiling(_ry1) - 1;
        px = _repeatX ? ix0 + ((((px - ix0) % (ix1 - ix0 + 1)) + (ix1 - ix0 + 1)) % (ix1 - ix0 + 1)) : Math.Clamp(px, ix0, ix1);
        py = _repeatY ? iy0 + ((((py - iy0) % (iy1 - iy0 + 1)) + (iy1 - iy0 + 1)) % (iy1 - iy0 + 1)) : Math.Clamp(py, iy0, iy1);
        int o = ((py * _w) + px) * 4;
        float pa = _px[o + 3] / 255f;
        a += pa * weight;
        r += _px[o] / 255f * pa * weight;
        g += _px[o + 1] / 255f * pa * weight;
        b += _px[o + 2] / 255f * pa * weight;
    }
}

/// <summary>A conic gradient (HTML §4.12.5.1.? <c>createConicGradient</c>): the color follows the angle around a centre, from a start angle.</summary>
internal sealed class ConicBrush : Brush
{
    private readonly Matrix3x2 _deviceToUser;
    private readonly float _cx, _cy, _start;
    private readonly ColorStop[] _stops;

    internal ConicBrush(Matrix3x2 deviceToUser, float cx, float cy, float start, ColorStop[] stops)
    {
        _deviceToUser = deviceToUser;
        _cx = cx;
        _cy = cy;
        _start = start;
        _stops = stops;
    }

    public override void FillRow(int x, int y, Span<float> rgba)
    {
        int n = rgba.Length / 4;
        for (int i = 0; i < n; i++)
        {
            Vector2 p = Vector2.Transform(new Vector2(x + i + 0.5f, y + 0.5f), _deviceToUser);
            float angle = MathF.Atan2(p.Y - _cy, p.X - _cx) - _start;
            float t = angle / (2 * MathF.PI);
            t -= MathF.Floor(t);
            Rgba32 c = Lookup(t);
            rgba[i * 4] = c.R / 255f;
            rgba[(i * 4) + 1] = c.G / 255f;
            rgba[(i * 4) + 2] = c.B / 255f;
            rgba[(i * 4) + 3] = c.A / 255f;
        }
    }

    private Rgba32 Lookup(float t)
    {
        if (t <= _stops[0].Position)
        {
            return _stops[0].Color;
        }

        for (int i = 1; i < _stops.Length; i++)
        {
            if (t <= _stops[i].Position)
            {
                ColorStop a = _stops[i - 1], b = _stops[i];
                float span = b.Position - a.Position;
                float k = span <= 0 ? 1 : (t - a.Position) / span;
                return new Rgba32(Mix(a.Color.R, b.Color.R, k), Mix(a.Color.G, b.Color.G, k), Mix(a.Color.B, b.Color.B, k), Mix(a.Color.A, b.Color.A, k));
            }
        }

        return _stops[^1].Color;
    }

    private static byte Mix(byte a, byte b, float k) => (byte)Math.Clamp((int)MathF.Round(a + ((b - a) * k)), 0, 255);
}
