using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using OneFont;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Layout;

// Canvas text (HTML "text preparation algorithm"): one line, split into bidi runs, each shaped like the page's own text and placed in
// visual order. Glyphs with outlines become one shape; colour glyphs become pictures the renderer draws, as it draws them on a page.
public sealed partial class OneImageCanvasHost
{
    // Colour glyphs are rendered at no more than this many device pixels per em, and kept up to this many pixels in all.
    private const double MaxPicturePixelsPerEm = 512;
    private const long MaxKeptPicturePixels = 4_000_000;

    private static readonly FontFeatureSettings NoKerning = new([], KerningMode.None);

    // CSS Text 3 §7.3: no optional ligatures between letters that are spaced apart.
    private static readonly FontFeature[] NoLigatures = [new("liga", 0), new("clig", 0), new("dlig", 0), new("hlig", 0)];
    private static readonly FontFeatureSettings Spaced = new(NoLigatures, KerningMode.Normal);
    private static readonly FontFeatureSettings SpacedNoKerning = new(NoLigatures, KerningMode.None);

    // Whether a face has colour glyphs at all, so that text in other faces pays nothing for them.
    private static readonly ConditionalWeakTable<FontFace, object> ColorFaces = new();
    private static readonly object Color = new(), Plain = new();

    // Workers share the host, each on a thread of its own.
    private readonly Lock _picturesLock = new();
    private readonly Dictionary<(FontFace Face, int Glyph), CanvasRect?> _boxes = [];
    private readonly Dictionary<(FontFace Face, int Glyph, float Size, int PixelsPerEm, CanvasColor Color), (ICanvasSurface, CanvasRect)?> _pictures = [];
    private long _keptPixels;

    /// <inheritdoc/>
    public CanvasTextLayout? LayoutText(string text, CanvasFont font, CanvasTextStyle style)
    {
        TextFontProvider provider = TextFor(font.Families);
        var families = new List<FontFamilyName>(font.Families.Length + 1);
        bool hasGeneric = false;
        foreach (string f in font.Families)
        {
            GenericFamily g = FontFamilyName.GenericFromKeyword(f);
            hasGeneric |= g != GenericFamily.None;
            families.Add(g != GenericFamily.None ? FontFamilyName.OfGeneric(g) : new FontFamilyName(f));
        }

        // As the page does (CSS Fonts 4 §5.1): a list without a generic family ends in the default font, which is a serif.
        if (!hasGeneric)
        {
            families.Add(FontFamilyName.OfGeneric(GenericFamily.Serif));
        }

        // The page shapes at the size cut down to 1/64 px.
        float size = (float)Math.Clamp(font.SizePx, 0.01, 10000);
        float grid = MathF.Floor(size * 64) / 64;
        size = grid > 0 ? grid : size;
        bool noKerning = style.Kerning == 2;
        FontFeatureSettings? features = style.LetterSpacing != 0 ? (noKerning ? SpacedNoKerning : Spaced) : noKerning ? NoKerning : null;
        var request = new FontRequest(families.ToArray(), size, (float)Math.Clamp(font.Weight, 1, 1000), font.Italic ? FontStyleKind.Italic : FontStyleKind.Normal, 14, (float)Math.Clamp(font.StretchPercent, 1, 1000),
            FontSynthesis.All, features, string.IsNullOrEmpty(style.Language) ? null : style.Language);
        FontMetricsInfo metrics = provider.Catalog.Resolve(request).GetMetrics(size);

        var line = new Line(this, size, style);
        if (text.Length > 0)
        {
            // Without right-to-left characters, a left-to-right line is one run and needs no analysis.
            if (!style.RightToLeft && !text.AsSpan().ContainsAnyInRange('\u0590', '\uFFFF'))
            {
                line.Add(provider.Shaper.Shape(text, request, false));
            }
            else
            {
                // UAX #9 with the canvas direction as the paragraph's.
                var runs = new List<BidiRun>();
                byte[]? levels = null;
                TextAnalysis.GetBidiRuns(text, style.RightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight, runs, ref levels, out _);
                var order = new int[runs.Count];
                TextAnalysis.GetVisualOrder(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(runs), order, new byte[runs.Count]);
                foreach (int i in order)
                {
                    BidiRun run = runs[i];
                    line.Add(provider.Shaper.Shape(text.AsSpan(run.Start, run.Length), request, (run.Level & 1) != 0));
                }
            }
        }

        float ascent = metrics.Ascent, descent = metrics.Descent;
        // HTML TextMetrics (canvas text metrics): the em box is one font size tall, split around the baseline in the ratio of the font's ascent to its descent.
        // The hanging baseline falls back to 0.8 of the ascent and the ideographic baseline to the descent when the font has no baseline table.
        float total = ascent + descent;
        float emAscent = total > 0 ? size * ascent / total : size;
        float emDescent = size - emAscent;
        return new CanvasTextLayout(line.Sink.ToShape(), line.Width, ascent, descent, emAscent, emDescent, -(ascent * 0.8), descent)
        {
            Pictures = line.Pictures is { } pictures ? pictures : [],
        };
    }

    // The line being built, from left to right.
    private sealed class Line(OneImageCanvasHost host, float size, CanvasTextStyle style)
    {
        public Sink Sink { get; } = new();

        public List<CanvasTextPicture>? Pictures { get; private set; }

        public double Width { get; private set; }

        public void Add(ShapedText run)
        {
            double start = Width, spacing = 0;
            ReadOnlySpan<int> ids = run.GlyphIds, clusters = run.GlyphClusters;
            ReadOnlySpan<float> xs = run.X, ys = run.Y;
            bool spaced = style.LetterSpacing != 0 || style.WordSpacing != 0;
            foreach (ShapedTextSegment seg in run.Segments)
            {
                FontFace face = seg.Face.Face;
                float scale = size / Math.Max(1, face.UnitsPerEm);
                bool colored = HasColor(face);
                for (int i = seg.GlyphStart; i < seg.GlyphStart + seg.GlyphCount; i++)
                {
                    // Letter and word spacing follow each cluster (CSS Text 3 §7, §8).
                    if (spaced && i > 0 && clusters[i] != clusters[i - 1])
                    {
                        spacing += SpacingAfter(run.Text, clusters[i - 1]);
                    }

                    if (ids[i] == 0)
                    {
                        continue;
                    }

                    double x = start + spacing + xs[i];
                    if (colored && host.BoxOf(face, ids[i], size) is { } box)
                    {
                        (Pictures ??= []).Add(host.Picture(face, ids[i], size, x, ys[i], box));
                        continue;
                    }

                    GlyphOutline outline = face.GetOutline(ids[i]);
                    if (!outline.IsEmpty)
                    {
                        outline.Write(Sink, new Matrix3x2(scale, 0, 0, -scale, (float)x, ys[i]));
                    }
                }
            }

            if (spaced && run.GlyphCount > 0)
            {
                spacing += SpacingAfter(run.Text, clusters[run.GlyphCount - 1]);
            }

            Width = start + spacing + run.Width;
        }

        private double SpacingAfter(ReadOnlySpan<char> text, int at)
        {
            char c = at >= 0 && at < text.Length ? text[at] : '\0';
            // CSS Text 3 §8.2: spacing does not pull apart the letters of a cursive script.
            return (IsCursive(c) ? 0 : style.LetterSpacing) + (c is ' ' or '\u00A0' ? style.WordSpacing : 0);
        }

        // Arabic, Syriac, N'Ko and Mongolian.
        private static bool IsCursive(char c) => c is (>= '\u0600' and <= '\u08FF') or (>= '\u1800' and <= '\u18AF') or (>= '\uFB50' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFC');
    }

    private static bool HasColor(FontFace face)
    {
        if (!ColorFaces.TryGetValue(face, out object? has))
        {
            has = !face.GetTable("COLR").IsEmpty || !face.GetTable("CBDT").IsEmpty || !face.GetTable("sbix").IsEmpty || !face.GetTable("SVG ").IsEmpty ? Color : Plain;
            ColorFaces.AddOrUpdate(face, has);
        }

        return ReferenceEquals(has, Color);
    }

    // The box of a colour glyph around its origin, in em, y down; null for a glyph without colours, which is drawn as its outline.
    private CanvasRect? BoxOf(FontFace face, int glyph, float size)
    {
        CanvasRect? em;
        lock (_picturesLock)
        {
            if (!_boxes.TryGetValue((face, glyph), out em))
            {
                if (ColorBitmapGlyphs.TryGet(face, glyph, size, out ColorBitmapGlyph g) && g.Ppem > 0)
                {
                    double ppem = g.Ppem;
                    em = new CanvasRect(g.BearingX / ppem, -g.BearingY / ppem, g.Width / ppem, g.Height / ppem);
                }
                else if (ColorGlyphBitmaps.TryRasterize(face, glyph, 64, PaintColor.Black) is { } drawn)
                {
                    // A layered glyph's picture has room around it; its own outline, where it has one, says how far it reaches.
                    GlyphBounds ink = face.GetGlyphBounds(glyph);
                    double units = Math.Max(1, face.UnitsPerEm);
                    em = !ink.IsEmpty
                        ? new CanvasRect(ink.MinX / units, -ink.MaxY / units, (ink.MaxX - ink.MinX) / units, (ink.MaxY - ink.MinY) / units)
                        : new CanvasRect(drawn.LeftEm, -drawn.TopEm, drawn.WidthEm, drawn.HeightEm);
                }

                _boxes[(face, glyph)] = em;
            }
        }

        return em is { } b ? new CanvasRect(b.X * size, b.Y * size, b.Width * size, b.Height * size) : null;
    }

    private CanvasTextPicture Picture(FontFace face, int glyph, float size, double x, double y, CanvasRect box) => new(
        new CanvasRect(x + box.X, y + box.Y, box.Width, box.Height),
        (pixelsPerUnit, color) => Render(face, glyph, size, pixelsPerUnit, color, box) is { } picture
            ? (picture.Item1, picture.Item2 with { X = picture.Item2.X + x, Y = picture.Item2.Y + y })
            : null);

    // The glyph alone: its pixels and the box around the glyph's origin they fill, as the renderer draws them on a page.
    private (ICanvasSurface, CanvasRect)? Render(FontFace face, int glyph, float size, double pixelsPerUnit, CanvasColor color, CanvasRect box)
    {
        if (!(pixelsPerUnit > 0))
        {
            return null;
        }

        int pixelsPerEm = (int)Math.Clamp(Math.Round(size * pixelsPerUnit), 1, MaxPicturePixelsPerEm);
        var key = (face, glyph, size, pixelsPerEm, color);
        lock (_picturesLock)
        {
            if (_pictures.TryGetValue(key, out (ICanvasSurface, CanvasRect)? kept))
            {
                return kept;
            }

            var paint = new PaintColor(color.R / 255f, color.G / 255f, color.B / 255f, 1);
            (ICanvasSurface, CanvasRect)? made = null;
            long pixels = 0;
            double scale = pixelsPerEm / (double)size;
            if (ColorBitmapGlyphs.TryGet(face, glyph, pixelsPerEm, out _))
            {
                // A stored bitmap goes through the renderer's rasterizer, which averages it down to the size; a pixel of room on each side.
                double left = Math.Floor(box.X * scale) - 1, top = Math.Floor(box.Y * scale) - 1;
                double wide = Math.Ceiling((box.X + box.Width) * scale) + 1 - left, high = Math.Ceiling((box.Y + box.Height) * scale) + 1 - top;
                if (wide >= 1 && high >= 1 && wide <= 4 * MaxPicturePixelsPerEm && high <= 4 * MaxPicturePixelsPerEm)
                {
                    var list = new DisplayList();
                    list.DrawGlyphRun(new ItemId(1), face, size, (float)(-left / scale), (float)(-top / scale), paint, [glyph], [0f], [0f], [0], [], false, 0f);
                    RgbaImage image = DisplayListRasterizer.Render(list, (int)wide, (int)high, new RasterOptions { DevicePixelRatio = (float)scale, Background = PaintColor.Transparent });
                    made = Keep(image, new CanvasRect(left / scale, top / scale, image.Width / scale, image.Height / scale));
                    pixels = (long)image.Width * image.Height;
                }
            }
            else if (ColorGlyphBitmaps.TryRasterize(face, glyph, pixelsPerEm, paint) is { } drawn)
            {
                made = Keep(drawn.Image, new CanvasRect(drawn.LeftEm * size, -drawn.TopEm * size, drawn.WidthEm * size, drawn.HeightEm * size));
                pixels = (long)drawn.Image.Width * drawn.Image.Height;
            }

            if (_keptPixels + pixels > MaxKeptPicturePixels)
            {
                _pictures.Clear();
                _keptPixels = 0;
            }

            _pictures[key] = made;
            _keptPixels += pixels;
            return made;
        }
    }

    private (ICanvasSurface, CanvasRect)? Keep(RgbaImage image, CanvasRect destination)
    {
        if (CreateSurface(image.Width, image.Height) is not { } surface)
        {
            return null;
        }

        surface.PutPixels(0, 0, image.Width, image.Height, image.Pixels);
        return (surface, destination);
    }
}
