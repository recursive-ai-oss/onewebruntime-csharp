using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OneImage;
using OneImage.Drawing;
using OneRender.Layout;
using OneFont;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using Path = OneImage.Drawing.Path;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>
/// The 2D context's rasterizer over OneImage and OneRender's fonts (<see cref="ICanvasHost"/>): set it as <see cref="WebHost.Canvas"/> and
/// <c>getContext("2d")</c>, <c>OffscreenCanvas</c> and <c>createImageBitmap</c> work. Text is shaped by the same engine that lays out the page,
/// so <c>measureText</c> agrees with layout. Event-loop thread only.
/// </summary>
public sealed class OneImageCanvasHost : ICanvasHost
{
    private IFontProvider? _fonts;
    private TextFontProvider? _text;

    /// <summary>Creates the host.</summary>
    /// <param name="fonts">The page's font provider; when it is OneRender's text provider its faces and <c>@font-face</c> fonts are used, otherwise the packaged default faces.</param>
    public OneImageCanvasHost(IFontProvider? fonts = null)
    {
        _fonts = fonts;
    }

    /// <summary>Makes canvas text use a document's fonts, <c>@font-face</c> faces included, so it is shaped and measured like the page's own text.</summary>
    /// <param name="layout">The layout provider of the document the canvases belong to.</param>
    public void UseFontsOf(OneRenderLayoutProvider layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _fonts = layout.Fonts;
        _text = null;
    }

    /// <summary>Raised after a canvas element's bitmap changed, so the page can repaint it.</summary>
    public event Action<HTMLCanvasElement, ICanvasSurface>? CanvasChanged;

    /// <summary>Raised when a canvas element's bitmap was dropped because its size attribute was set, so the page shows nothing for it until the next draw.</summary>
    public event Action<HTMLCanvasElement>? CanvasCleared;

    /// <inheritdoc/>
    public ICanvasSurface? CreateSurface(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        try
        {
            return new OneImageSurface(width, height);
        }
        catch (ImageLimitException)
        {
            return null;
        }
        catch (OutOfMemoryException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public ICanvasSurface? Decode(ReadOnlySpan<byte> bytes)
    {
        if (!Image.TryLoad(bytes.ToArray(), out Image? image))
        {
            return null;
        }

        return OneImageSurface.FromImage(image);
    }

    /// <inheritdoc/>
    public void Changed(HTMLCanvasElement canvas, ICanvasSurface surface) => CanvasChanged?.Invoke(canvas, surface);

    /// <inheritdoc/>
    public void Cleared(HTMLCanvasElement canvas) => CanvasCleared?.Invoke(canvas);

    private TextFontProvider Text => _text ??= _fonts as TextFontProvider ?? OneRender.Image.FontProviders.ForCurrentThread();

    /// <inheritdoc/>
    public CanvasTextLayout? LayoutText(string text, CanvasFont font, CanvasTextStyle style)
    {
        TextFontProvider provider = Text;
        var families = new List<FontFamilyName>(font.Families.Length);
        foreach (string f in font.Families)
        {
            GenericFamily g = FontFamilyName.GenericFromKeyword(f);
            families.Add(g != GenericFamily.None ? FontFamilyName.OfGeneric(g) : new FontFamilyName(f));
        }

        float size = (float)Math.Clamp(font.SizePx, 0.01, 10000);
        var request = new FontRequest(families.ToArray(), size, (float)Math.Clamp(font.Weight, 1, 1000), font.Italic ? FontStyleKind.Italic : FontStyleKind.Normal, 14, (float)Math.Clamp(font.StretchPercent, 1, 1000),
            FontSynthesis.All, null, string.IsNullOrEmpty(style.Language) ? null : style.Language);
        FontMetricsInfo metrics = provider.Catalog.Resolve(request).GetMetrics(size);
        var sink = new Sink();
        double width = 0;
        if (text.Length > 0)
        {
            ShapedText run = provider.Shaper.Shape(text, request, style.RightToLeft);
            width = run.Width;
            ReadOnlySpan<int> ids = run.GlyphIds;
            ReadOnlySpan<float> xs = run.X, ys = run.Y;
            foreach (ShapedTextSegment seg in run.Segments)
            {
                FontFace face = seg.Face.Face;
                float scale = size / Math.Max(1, face.UnitsPerEm);
                for (int i = seg.GlyphStart; i < seg.GlyphStart + seg.GlyphCount; i++)
                {
                    if (ids[i] == 0)
                    {
                        continue;
                    }

                    GlyphOutline outline = face.GetOutline(ids[i]);
                    if (!outline.IsEmpty)
                    {
                        outline.Write(sink, new Matrix3x2(scale, 0, 0, -scale, xs[i], ys[i]));
                    }
                }
            }
        }

        width += (style.LetterSpacing * text.Length) + (style.WordSpacing * text.Count(c => c == ' '));
        float ascent = metrics.Ascent, descent = metrics.Descent;
        // HTML TextMetrics (canvas text metrics): the em box is one font size tall, split around the baseline in the ratio of the font's ascent to its descent.
        // The hanging baseline falls back to 0.8 of the ascent and the ideographic baseline to the descent when the font has no baseline table.
        float total = ascent + descent;
        float emAscent = total > 0 ? size * ascent / total : size;
        float emDescent = size - emAscent;
        return new CanvasTextLayout(sink.ToShape(), width, ascent, descent, emAscent, emDescent, -(ascent * 0.8), descent);
    }

    private sealed class Sink : IOutlineSink
    {
        private readonly List<CanvasPathVerb> _verbs = [];
        private readonly List<double> _coords = [];

        public void MoveTo(float x, float y)
        {
            _verbs.Add(CanvasPathVerb.MoveTo);
            _coords.AddRange([x, y]);
        }

        public void LineTo(float x, float y)
        {
            _verbs.Add(CanvasPathVerb.LineTo);
            _coords.AddRange([x, y]);
        }

        public void QuadTo(float cx, float cy, float x, float y)
        {
            _verbs.Add(CanvasPathVerb.QuadTo);
            _coords.AddRange([cx, cy, x, y]);
        }

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            _verbs.Add(CanvasPathVerb.CubicTo);
            _coords.AddRange([c1x, c1y, c2x, c2y, x, y]);
        }

        public void Close() => _verbs.Add(CanvasPathVerb.Close);

        public CanvasShape ToShape() => new([.. _verbs], [.. _coords]);
    }
}
