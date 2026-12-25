using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary><c>OffscreenCanvas</c> (HTML §4.12.5.3), the window side: a bitmap and its 2D or bitmap-renderer context, not tied to an element.</summary>
public partial class OffscreenCanvas : ICanvasBitmapOwner
{
    private ulong _width, _height;
    private ICanvasHost? _host;
    private ICanvasSurface? _surface;
    private bool _surfaceFailed;
    private string? _mode;
    private Canvas2DEngine? _engine;
    private OffscreenCanvasRenderingContext2D? _context2D;
    private ImageBitmapRenderingContext? _bitmapContext;

    private partial void Construct(ulong width, ulong height)
    {
        _width = width;
        _height = height;
        _host = CanvasHosts.Of();
    }

    ICanvasHost? ICanvasBitmapOwner.CanvasHost => _host;

    bool ICanvasBitmapOwner.OriginClean { get; set; } = true;

    CanvasColor ICanvasBitmapOwner.CurrentColor => CanvasColor.Black;

    double ICanvasBitmapOwner.BaseFontSizePx => 10;

    bool ICanvasBitmapOwner.RightToLeft => false;

    ICanvasSurface? ICanvasBitmapOwner.Surface => Surface;

    void ICanvasBitmapOwner.BitmapChanged()
    {
    }

    /// <summary>The bitmap, made on first use; null when a side is zero or the host cannot make one this large.</summary>
    internal ICanvasSurface? Surface
    {
        get
        {
            if (_surface is not null || _surfaceFailed)
            {
                return _surface;
            }

            if (_width == 0 || _height == 0 || _width > int.MaxValue || _height > int.MaxValue || (decimal)_width * _height > HTMLCanvasElement.MaxBitmapPixels)
            {
                return null;
            }

            _surface = _host?.CreateSurface((int)_width, (int)_height);
            _surfaceFailed = _surface is null;
            return _surface;
        }
    }

    private void SetSize(ulong w, ulong h)
    {
        _width = w;
        _height = h;
        _surface?.Dispose();
        _surface = null;
        _surfaceFailed = false;
        _engine?.ResetState();
    }

    /// <summary>Implements <c>width</c>; setting it replaces the bitmap with a transparent one and resets the context.</summary>
    public virtual partial ulong Width
    {
        get => _width;
        set => SetSize(value, _height);
    }

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial ulong Height
    {
        get => _height;
        set => SetSize(_width, value);
    }

    /// <summary>Implements <c>getContext</c>: <c>"2d"</c> and <c>"bitmaprenderer"</c>; the GPU contexts are not available and give null.</summary>
    public virtual partial Union<OffscreenCanvasRenderingContext2D, ImageBitmapRenderingContext>? GetContext(OffscreenRenderingContextId contextId, object? options)
    {
        if (_host is null)
        {
            return null;
        }

        switch (contextId)
        {
            case OffscreenRenderingContextId._2d:
                if (_mode is not null and not "2d")
                {
                    return null;
                }

                if (_context2D is null)
                {
                    _mode = "2d";
                    _engine = new Canvas2DEngine(this, options as CanvasRenderingContext2DSettings);
                    _context2D = OffscreenCanvasRenderingContext2D.Create(this, _engine);
                }

                return new Union<OffscreenCanvasRenderingContext2D, ImageBitmapRenderingContext>(_context2D);
            case OffscreenRenderingContextId.Bitmaprenderer:
                if (_mode is not null and not "bitmaprenderer")
                {
                    return null;
                }

                _mode = "bitmaprenderer";
                return new Union<OffscreenCanvasRenderingContext2D, ImageBitmapRenderingContext>(_bitmapContext ??= ImageBitmapRenderingContext.Create(new Union<HTMLCanvasElement, OffscreenCanvas>(this)));
            default:
                return null;
        }
    }

    /// <summary>Implements <c>transferToImageBitmap</c>: the pixels move into a new bitmap and this canvas becomes transparent (HTML §4.12.5.3).</summary>
    public virtual partial ImageBitmap TransferToImageBitmap()
    {
        if (_mode != "2d" && _mode != "bitmaprenderer")
        {
            throw WebErrors.Dom("The canvas has no context.", "InvalidStateError");
        }

        if (Surface is not { } s)
        {
            throw WebErrors.Dom("The canvas has no pixels.", "InvalidStateError");
        }

        ImageBitmap bitmap = ImageBitmap.Create(s.Clone(), ((ICanvasBitmapOwner)this).OriginClean);
        s.Clear();
        _engine?.ResetState();
        return bitmap;
    }

    /// <summary>Implements <c>convertToBlob</c>: the encoded bitmap; rejects with <c>InvalidStateError</c> when the canvas has no pixels.</summary>
    public virtual partial Task<Blob> ConvertToBlob(ImageEncodeOptions? options)
    {
        if (!((ICanvasBitmapOwner)this).OriginClean)
        {
            return Task.FromException<Blob>(WebErrors.Dom("The canvas holds cross-origin data.", "SecurityError"));
        }

        if (Surface is not { } s)
        {
            return Task.FromException<Blob>(WebErrors.Dom("The canvas has no pixels.", "InvalidStateError"));
        }

        double? q = options?.Quality is { } d && d >= 0 && d <= 1 ? d : null;
        byte[] bytes = s.Encode(CanvasEncoding.Normalize(options?.Type ?? "image/png"), q, out string actual);
        return Task.FromResult(new Blob(new BlobBytes(bytes, 0, bytes.Length), actual));
    }
}

/// <summary><c>ImageBitmapRenderingContext</c> (HTML §4.12.5.2): shows an <c>ImageBitmap</c> as the canvas's pixels.</summary>
public partial class ImageBitmapRenderingContext
{
    private Union<HTMLCanvasElement, OffscreenCanvas> _canvas;

    internal static ImageBitmapRenderingContext Create(Union<HTMLCanvasElement, OffscreenCanvas> canvas) => new() { _canvas = canvas };

    /// <summary>Implements <c>canvas</c>.</summary>
    public virtual partial Union<HTMLCanvasElement, OffscreenCanvas> Canvas => _canvas;

    /// <summary>Implements <c>transferFromImageBitmap</c>: the bitmap's pixels become the canvas's and the bitmap is detached; null makes the canvas transparent.</summary>
    public virtual partial void TransferFromImageBitmap(ImageBitmap? bitmap)
    {
        ICanvasSurface? surface = null;
        if (bitmap is not null)
        {
            ICanvasBitmapOwner owner = _canvas.Is1 ? _canvas.As1() : _canvas.As2();
            // The flag follows the pixels: a detached bitmap gives none, so it must not change what may be read.
            surface = bitmap.Surface ?? throw WebErrors.Dom("The image bitmap is detached.", "InvalidStateError");
            owner.OriginClean = bitmap.OriginClean;
            bitmap.Detach();
        }

        if (_canvas.Is1)
        {
            _canvas.As1().AdoptSurface(surface);
        }
        else
        {
            _canvas.As2().AdoptSurface(surface);
        }
    }
}

public partial class OffscreenCanvas
{
    /// <summary>Replaces the bitmap (for <c>ImageBitmapRenderingContext</c>).</summary>
    internal void AdoptSurface(ICanvasSurface? surface)
    {
        _surface?.Dispose();
        _surface = surface;
        _surfaceFailed = false;
    }
}

internal static class CanvasHosts
{
    // The host's canvas rasterizer of the environment the calling script runs in.
    internal static ICanvasHost? Of() => WebContext.Current.Canvas;
}

public partial class ImageBitmap
{
    /// <summary>Gives the pixels away without disposing them: the bitmap becomes closed.</summary>
    internal void Detach() => Surface = null;

    // Whether the pixels may be sent elsewhere: there are some, and script may read them.
    internal bool Transferable => Surface is not null && OriginClean;
}

public partial class Window
{
    /// <summary>Implements <c>createImageBitmap</c> with no crop: a copy of the source's pixels, as an <c>ImageBitmap</c>.</summary>
    public virtual partial Task<ImageBitmap> CreateImageBitmap(Union<HTMLImageElement, Svg.SVGImageElement, HTMLVideoElement, HTMLCanvasElement, ImageBitmap, OffscreenCanvas, Blob, ImageData> image, ImageBitmapOptions? options) =>
        ImageBitmaps.Create(CanvasHosts.Of(), image, null, options);

    /// <summary>Implements <c>createImageBitmap</c> with a crop rectangle of the source.</summary>
    public virtual partial Task<ImageBitmap> CreateImageBitmap(Union<HTMLImageElement, Svg.SVGImageElement, HTMLVideoElement, HTMLCanvasElement, ImageBitmap, OffscreenCanvas, Blob, ImageData> image, int sx, int sy, int sw, int sh, ImageBitmapOptions? options) =>
        ImageBitmaps.Create(CanvasHosts.Of(), image, new CanvasRect(sx, sy, sw, sh), options);
}

/// <summary>The steps of <c>createImageBitmap</c> (HTML §8.10.? "create an ImageBitmap"): copy, crop, optionally resize and flip.</summary>
internal static class ImageBitmaps
{
    internal static Task<ImageBitmap> Create(ICanvasHost? host, Union<HTMLImageElement, Svg.SVGImageElement, HTMLVideoElement, HTMLCanvasElement, ImageBitmap, OffscreenCanvas, Blob, ImageData> image, CanvasRect? crop, ImageBitmapOptions? options)
    {
        try
        {
            if (host is null)
            {
                return Task.FromException<ImageBitmap>(WebErrors.Dom("The source image could not be decoded.", "InvalidStateError"));
            }

            if (crop is { } c0 && (c0.Width == 0 || c0.Height == 0))
            {
                throw WebErrors.RangeError("The crop rectangle has a zero width or height.");
            }

            if (options is { ResizeWidth: 0 } or { ResizeHeight: 0 })
            {
                throw WebErrors.Dom("The resize width or height is zero.", "InvalidStateError");
            }

            ICanvasSurface? source = null;
            bool owned = false;
            bool originClean = true;
            switch (image.Index)
            {
                case 1:
                    source = Canvas2DEngine.ImageSurface(host, image.As1(), out originClean, out _) ?? throw WebErrors.Dom("The image element is not decodable.", "InvalidStateError");
                    break;
                case 3:
                    source = image.As3().FrameSurface(host, out originClean) ?? throw WebErrors.Dom("The video has no frame.", "InvalidStateError");
                    owned = true;
                    break;
                case 4:
                    originClean = ((ICanvasBitmapOwner)image.As4()).OriginClean;
                    source = image.As4().Surface ?? throw WebErrors.Dom("The canvas has no pixels.", "InvalidStateError");
                    break;
                case 5:
                    originClean = image.As5().OriginClean;
                    source = image.As5().Surface ?? throw WebErrors.Dom("The image bitmap is detached.", "InvalidStateError");
                    break;
                case 6:
                    originClean = ((ICanvasBitmapOwner)image.As6()).OriginClean;
                    source = image.As6().Surface ?? throw WebErrors.Dom("The canvas has no pixels.", "InvalidStateError");
                    break;
                case 7:
                    {
                        // Decoding runs in the host; a blob that is not an image rejects with InvalidStateError.
                        Blob blob = image.As7();
                        source = host.Decode(blob.Bytes_.Span) ?? throw WebErrors.Dom("The source image could not be decoded.", "InvalidStateError");
                        owned = true;
                        break;
                    }

                case 8:
                    {
                        ImageData d = image.As8();
                        source = host.CreateSurface((int)d.Width, (int)d.Height) ?? throw WebErrors.RangeError("The image is too large.");
                        byte[] rgba = d.Data.Is1 ? d.Data.As1().ToArray() : HalfToBytes(d.Data.As2().Span);
                        source.PutPixels(0, 0, (int)d.Width, (int)d.Height, rgba);
                        owned = true;
                        break;
                    }

                default:
                    throw WebErrors.Dom("The source is not supported.", "InvalidStateError");
            }

            try
            {
                return Task.FromResult(ImageBitmap.Create(Crop(host, source, crop, options), originClean));
            }
            finally
            {
                if (owned)
                {
                    source.Dispose();
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Task.FromException<ImageBitmap>(e);
        }
    }

    private static byte[] HalfToBytes(ReadOnlySpan<Half> h)
    {
        byte[] b = new byte[h.Length];
        for (int i = 0; i < b.Length; i++)
        {
            b[i] = (byte)Math.Clamp((int)Math.Round((float)h[i] * 255f), 0, 255);
        }

        return b;
    }

    private static ICanvasSurface Crop(ICanvasHost host, ICanvasSurface source, CanvasRect? crop, ImageBitmapOptions? options)
    {
        double sx = 0, sy = 0, sw = source.Width, sh = source.Height;
        if (crop is { } c)
        {
            (sx, sy, sw, sh) = (c.X, c.Y, c.Width, c.Height);
        }

        double w = Math.Abs(sw), h = Math.Abs(sh);
        double ox = sw < 0 ? sx + sw : sx, oy = sh < 0 ? sy + sh : sy;
        uint outW = options?.ResizeWidth ?? (options?.ResizeHeight is { } rh ? (uint)Math.Max(1, Math.Round(w * rh / h)) : (uint)w);
        uint outH = options?.ResizeHeight ?? (options?.ResizeWidth is { } rw ? (uint)Math.Max(1, Math.Round(h * rw / w)) : (uint)h);
        if (outW == 0 || outH == 0 || (long)outW * outH > HTMLCanvasElement.MaxBitmapPixels)
        {
            throw WebErrors.RangeError("The resulting image is too large or empty.");
        }

        ICanvasSurface result = host.CreateSurface((int)outW, (int)outH) ?? throw WebErrors.RangeError("The resulting image is too large.");
        // The part of the crop that lies outside the source stays transparent.
        double cx0 = Math.Max(ox, 0), cy0 = Math.Max(oy, 0), cx1 = Math.Min(ox + w, source.Width), cy1 = Math.Min(oy + h, source.Height);
        if (cx1 > cx0 && cy1 > cy0)
        {
            double kx = outW / w, ky = outH / h;
            var state = new CanvasDrawState { SmoothImages = options?.ResizeQuality != ResizeQuality.Pixelated, SmoothingQuality = (int)(options?.ResizeQuality ?? ResizeQuality.Low) };
            double dx = (cx0 - ox) * kx, dy = (cy0 - oy) * ky;
            if (options?.ImageOrientation == ImageOrientation.FlipY)
            {
                state = new CanvasDrawState { Transform = new CanvasTransform(1, 0, 0, -1, 0, outH), SmoothImages = state.SmoothImages, SmoothingQuality = state.SmoothingQuality };
            }

            result.DrawImage(source, new CanvasRect(cx0, cy0, cx1 - cx0, cy1 - cy0), new CanvasRect(dx, dy, (cx1 - cx0) * kx, (cy1 - cy0) * ky), state);
        }

        return result;
    }
}
