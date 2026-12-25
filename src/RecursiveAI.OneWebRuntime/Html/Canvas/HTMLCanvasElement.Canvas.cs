using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The <c>canvas</c> element's drawing side (HTML §4.12.5): <c>getContext</c>, the output bitmap, <c>toDataURL</c> and <c>toBlob</c>. The bitmap
/// and its rasterizer come from the host's <see cref="ICanvasHost"/>; a page whose host has none answers <c>getContext</c> with null, as a browser
/// without canvas support does.
/// </summary>
public partial class HTMLCanvasElement : ICanvasBitmapOwner
{
    /// <summary>The most pixels a canvas bitmap may have (about 268 million, an 16384 by 16384 canvas), so a script cannot make the host allocate without bound.</summary>
    internal const long MaxBitmapPixels = 1L << 28;

    private ICanvasSurface? _surface;
    private bool _surfaceFailed;
    private string? _mode;

    // A canvas nobody asked for a context has nothing on it.
    internal bool HasContext => _mode is not null;

    private Canvas2DEngine? _engine;
    private CanvasRenderingContext2D? _context2D;
    private ImageBitmapRenderingContext? _bitmapContext;

    ICanvasHost? ICanvasBitmapOwner.CanvasHost => Ctx.Seams.Canvas;

    bool ICanvasBitmapOwner.OriginClean { get; set; } = true;

    // HTML 2D context: currentcolor, relative font sizes and text direction come from the canvas element's computed style when it has one.
    private string? ComputedValue(string property) =>
        Ctx.Styles.GetComputedStyle(this, null) is { } style ? Ctx.Styles.ResolvedValue(this, null, property, style, computedOnly: true) : null;

    CanvasColor ICanvasBitmapOwner.CurrentColor =>
        ComputedValue("color") is { } c && CanvasStyleValues.TryParseColor(c, CanvasColor.Black, out CanvasColor color) ? color : CanvasColor.Black;

    double ICanvasBitmapOwner.BaseFontSizePx =>
        ComputedValue("font-size") is { } f && CanvasStyleValues.TryParseLength(f, 16, out double px) && px > 0 ? px : 16;

    bool ICanvasBitmapOwner.RightToLeft => ComputedValue("direction") == "rtl";

    // HTML: the nearest lang attribute from the element up, through shadow hosts.
    string ICanvasBitmapOwner.Language
    {
        get
        {
            for (RecursiveAI.OneHtml.Mutation.MutableNode n = MNode; !n.IsNull; n = n.Parent.IsNull ? n.Host : n.Parent)
            {
                if (n.Kind == RecursiveAI.OneHtml.NodeKind.Element && n.GetAttribute("lang") is { } lang)
                {
                    return lang;
                }
            }

            return string.Empty;
        }
    }

    ICanvasSurface? ICanvasBitmapOwner.Surface => Surface;

    void ICanvasBitmapOwner.BitmapChanged()
    {
        if (_surface is { } s)
        {
            Ctx.Seams.Canvas?.Changed(this, s);
        }
    }

    /// <summary>The output bitmap, made on first use at the current <c>width</c> and <c>height</c>; null when either is zero or the host cannot make one.</summary>
    internal ICanvasSurface? Surface
    {
        get
        {
            if (_surface is not null || _surfaceFailed)
            {
                return _surface;
            }

            uint w = Width, h = Height;
            if (w == 0 || h == 0 || (long)w * h > MaxBitmapPixels || w > int.MaxValue || h > int.MaxValue)
            {
                return null;
            }

            _surface = Ctx.Seams.Canvas?.CreateSurface((int)w, (int)h);
            _surfaceFailed = _surface is null;
            return _surface;
        }
    }

    /// <summary>Called when the <c>width</c> or <c>height</c> content attribute is set, with any value: the bitmap is replaced by a transparent one and the context returns to its defaults (HTML §4.12.5 "set bitmap dimensions").</summary>
    internal void SizeAttributeChanged()
    {
        if (_surface is null && !_surfaceFailed && _engine is null)
        {
            return;
        }

        _surface?.Dispose();
        _surface = null;
        _surfaceFailed = false;
        _engine?.ResetState();
        Ctx.Seams.Canvas?.Cleared(this);
    }

    /// <summary>Replaces the output bitmap (for <c>ImageBitmapRenderingContext</c>); the bitmap is then the canvas's pixels.</summary>
    internal void AdoptSurface(ICanvasSurface? surface)
    {
        _surface?.Dispose();
        _surface = surface;
        _surfaceFailed = false;
        if (surface is not null)
        {
            Ctx.Seams.Canvas?.Changed(this, surface);
        }
    }

    /// <summary>Implements <c>getContext</c>: <c>"2d"</c> and <c>"bitmaprenderer"</c> make a context once; asking for the other kind after one exists, or for a kind this build does not have, gives null.</summary>
    public virtual partial Union<CanvasRenderingContext2D, ImageBitmapRenderingContext>? GetContext(string contextId, object? options)
    {
        ArgumentNullException.ThrowIfNull(contextId);
        if (Ctx.Seams.Canvas is null)
        {
            return null;
        }

        switch (contextId)
        {
            case "2d":
                if (_mode is not null and not "2d")
                {
                    return null;
                }

                if (_context2D is null)
                {
                    _mode = "2d";
                    _engine = new Canvas2DEngine(this, options as CanvasRenderingContext2DSettings);
                    _context2D = CanvasRenderingContext2D.Create(this, _engine);
                }

                return new Union<CanvasRenderingContext2D, ImageBitmapRenderingContext>(_context2D);
            case "bitmaprenderer":
                if (_mode is not null and not "bitmaprenderer")
                {
                    return null;
                }

                _mode = "bitmaprenderer";
                return new Union<CanvasRenderingContext2D, ImageBitmapRenderingContext>(_bitmapContext ??= ImageBitmapRenderingContext.Create(new Union<HTMLCanvasElement, OffscreenCanvas>(this)));
            default:
                return null;
        }
    }

    /// <summary>Implements <c>toDataURL</c>: <c>data:,</c> for an empty bitmap, else the bitmap encoded as the requested type (PNG when it is not one the host supports).</summary>
    public virtual partial string ToDataURL(string type, object? quality)
    {
        Canvas2DEngine.CheckOriginClean(this);
        if (Surface is not { } surface)
        {
            return "data:,";
        }

        double? q = quality is double d && d >= 0 && d <= 1 ? d : null;
        byte[] bytes = surface.Encode(CanvasEncoding.Normalize(type), q, out string actual);
        return "data:" + actual + ";base64," + Convert.ToBase64String(bytes);
    }

    /// <summary>Implements <c>toBlob</c>: the callback runs in a later task with a blob of the encoded bitmap, or null when it is empty.</summary>
    public virtual partial void ToBlob(BlobCallback callback, string type, object? quality)
    {
        Canvas2DEngine.CheckOriginClean(this);
        ArgumentNullException.ThrowIfNull(callback);
        Blob? blob = null;
        if (Surface is { } surface)
        {
            double? q = quality is double d && d >= 0 && d <= 1 ? d : null;
            byte[] bytes = surface.Encode(CanvasEncoding.Normalize(type), q, out string actual);
            blob = new Blob(new BlobBytes(bytes, 0, bytes.Length), actual);
        }

        NodeDocument.QueueElementTask(() => callback(blob));
    }

    /// <summary>Implements <c>transferControlToOffscreen</c>: not supported in this build.</summary>
    public virtual partial OffscreenCanvas TransferControlToOffscreen() =>
        throw WebErrors.Dom("transferControlToOffscreen is not supported.", "NotSupportedError");
}

/// <summary>Image type handling shared by the encoders of canvas and offscreen canvas.</summary>
internal static class CanvasEncoding
{
    /// <summary>The requested MIME type in lowercase without parameters; unknown types are left for the host to turn into PNG.</summary>
    internal static string Normalize(string type)
    {
        int semi = type.IndexOf(';', StringComparison.Ordinal);
        return (semi >= 0 ? type[..semi] : type).Trim().ToLowerInvariant();
    }
}
