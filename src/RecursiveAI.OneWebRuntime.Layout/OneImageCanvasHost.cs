using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OneImage;
using OneImage.Drawing;
using OneRender.Image;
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
public sealed partial class OneImageCanvasHost : ICanvasHost
{
    private const int MaxVectorSide = 16_384;
    private const long MaxVectorPixels = 64_000_000;

    private IFontProvider? _fonts;
    private TextFontProvider? _text;

    // For a worker's host, the one it was made by; and the fonts added here, with the provider that shapes with them, made when needed.
    private readonly OneImageCanvasHost? _page;
    private readonly List<(byte[] Data, string Family, float? Weight, FontStyleKind? Style)> _addedFonts = [];
    private TextFontProvider? _added;

    /// <summary>Creates the host.</summary>
    /// <param name="fonts">The page's font provider; when it is OneRender's text provider its faces and <c>@font-face</c> fonts are used, otherwise the packaged default faces.</param>
    public OneImageCanvasHost(IFontProvider? fonts = null)
    {
        _fonts = fonts;
    }

    private OneImageCanvasHost(OneImageCanvasHost page)
    {
        _page = page;
    }

    /// <inheritdoc/>
    public ICanvasHost CreateWorkerHost() => new OneImageCanvasHost(_page ?? this);

    /// <inheritdoc/>
    /// <remarks>Text that names an added family is shaped with the added fonts and the packaged faces; other text is shaped as before.</remarks>
    public bool AddFont(byte[] data, string family, float? weight, bool? italic)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(family);
        FontStyleKind? style = italic is null ? null : italic.Value ? FontStyleKind.Italic : FontStyleKind.Normal;
        if (!Added().Catalog.AddFont(data, family, weight, style))
        {
            return false;
        }

        _addedFonts.Add((data, family, weight, style));
        return true;
    }

    /// <inheritdoc/>
    public void RemoveFont(byte[] data)
    {
        // A catalog cannot give a font up, so the next use makes one from those that are left.
        if (_addedFonts.RemoveAll(f => ReferenceEquals(f.Data, data)) > 0)
        {
            _added = null;
        }
    }

    private TextFontProvider Added()
    {
        if (_added is null)
        {
            _added = PackagedFonts.CreateProvider();
            foreach (var (data, family, weight, style) in _addedFonts)
            {
                _added.Catalog.AddFont(data, family, weight, style);
            }
        }

        return _added;
    }

    /// <inheritdoc/>
    public bool IsUsableFont(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return FontLoader.Load(data).Face is not null;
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
    public ICanvasSurface? DecodeImage(ReadOnlySpan<byte> bytes)
    {
        try
        {
            if (Decode(bytes) is { } bitmap)
            {
                return bitmap;
            }

            // SVG, drawn at its natural size by the renderer's image store. The store holds this one file: what the file refers to is not
            // loaded.
            const string Name = "image.svg";
            byte[] file = bytes.ToArray();
            var store = new ImageStore(address => address == Name ? file : null);
            if (!store.TryGetImage(Name, out OneRender.Painting.ImageInfo info))
            {
                return null;
            }

            // The size is the file's to say: a surface too large is refused before anything is drawn.
            double width = info.Width > 0 ? info.Width : 300, height = info.Height > 0 ? info.Height : 150;
            if (width > MaxVectorSide || height > MaxVectorSide || width * height > MaxVectorPixels || store.Resolve(info.Handle) is not { } drawn)
            {
                return null;
            }

            ICanvasSurface? surface = CreateSurface(drawn.Width, drawn.Height);
            surface?.PutPixels(0, 0, drawn.Width, drawn.Height, drawn.Pixels);
            return surface;
        }
        catch (Exception e) when (e is ImageException or ImageLimitException or ArgumentException or OverflowException or InvalidOperationException or OutOfMemoryException)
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

    private TextFontProvider Text => _page?.Text ?? (_text ??= _fonts as TextFontProvider ?? OneRender.Image.FontProviders.ForCurrentThread());

    private TextFontProvider TextFor(string[] families) =>
        _addedFonts.Count > 0 && _addedFonts.Exists(f => families.Contains(f.Family, StringComparer.OrdinalIgnoreCase)) ? Added() : Text;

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
