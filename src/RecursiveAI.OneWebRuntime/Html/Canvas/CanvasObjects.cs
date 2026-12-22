using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Conversions between the 2D context's transform and the geometry types.</summary>
internal static class CanvasMatrices
{
    /// <summary>Reads a <c>DOMMatrix2DInit</c> (Geometry Interfaces "validate and fixup (2D)"): an alias given twice must agree, missing members are the identity's.</summary>
    internal static CanvasTransform From2D(DOMMatrix2DInit? init)
    {
        if (init is null)
        {
            return CanvasTransform.Identity;
        }

        static bool Same(double? a, double? b) => a is null || b is null || a.Value.Equals(b.Value) || (a.Value == 0 && b.Value == 0);
        if (!Same(init.A, init.M11) || !Same(init.B, init.M12) || !Same(init.C, init.M21) || !Same(init.D, init.M22) || !Same(init.E, init.M41) || !Same(init.F, init.M42))
        {
            throw WebErrors.TypeError("The matrix members are inconsistent.");
        }

        return new CanvasTransform(init.A ?? init.M11 ?? 1, init.B ?? init.M12 ?? 0, init.C ?? init.M21 ?? 0, init.D ?? init.M22 ?? 1, init.E ?? init.M41 ?? 0, init.F ?? init.M42 ?? 0);
    }

    internal static DOMMatrix ToMatrix(in CanvasTransform t) =>
        DOMMatrix.Make([t.A, t.B, 0, 0, t.C, t.D, 0, 0, 0, 0, 1, 0, t.E, t.F, 0, 1], true);
}

/// <summary><c>Path2D</c> (HTML §4.12.5.1 path objects): a path that is not tied to a context.</summary>
public partial class Path2D
{
    internal CanvasPathData Data { get; private set; } = new();

    private partial void Construct(Union<Path2D, string>? path)
    {
        if (path is { } u)
        {
            if (u.Is1)
            {
                Data = u.As1().Data.Clone();
            }
            else
            {
                CanvasSvgPath.Parse(u.As2(), Data);
            }
        }
    }

    /// <summary>Implements <c>addPath</c>: copies the other path's subpaths through the matrix; a matrix with a non-finite element does nothing.</summary>
    public virtual partial void AddPath(Path2D path, DOMMatrix2DInit? transform)
    {
        ArgumentNullException.ThrowIfNull(path);
        CanvasTransform m = CanvasMatrices.From2D(transform);
        if (!m.IsFinite)
        {
            return;
        }

        Data.AddPath(path.Data, m);
    }

    /// <summary>Implements <c>closePath</c>.</summary>
    public virtual partial void ClosePath() => Data.ClosePath();

    /// <summary>Implements <c>moveTo</c>.</summary>
    public virtual partial void MoveTo(double x, double y) => Data.MoveTo(x, y, CanvasTransform.Identity);

    /// <summary>Implements <c>lineTo</c>.</summary>
    public virtual partial void LineTo(double x, double y) => Data.LineTo(x, y, CanvasTransform.Identity);

    /// <summary>Implements <c>quadraticCurveTo</c>.</summary>
    public virtual partial void QuadraticCurveTo(double cpx, double cpy, double x, double y) => Data.QuadraticCurveTo(cpx, cpy, x, y, CanvasTransform.Identity);

    /// <summary>Implements <c>bezierCurveTo</c>.</summary>
    public virtual partial void BezierCurveTo(double cp1x, double cp1y, double cp2x, double cp2y, double x, double y) => Data.BezierCurveTo(cp1x, cp1y, cp2x, cp2y, x, y, CanvasTransform.Identity);

    /// <summary>Implements <c>arcTo</c>; throws <c>IndexSizeError</c> for a negative radius.</summary>
    public virtual partial void ArcTo(double x1, double y1, double x2, double y2, double radius) => Data.ArcTo(x1, y1, x2, y2, radius, CanvasTransform.Identity);

    /// <summary>Implements <c>rect</c>.</summary>
    public virtual partial void Rect(double x, double y, double w, double h) => Data.Rect(x, y, w, h, CanvasTransform.Identity);

    /// <summary>Implements <c>roundRect</c>; throws <c>RangeError</c> for a negative or malformed radius list.</summary>
    public virtual partial void RoundRect(double x, double y, double w, double h, Union<double, DOMPointInit, IReadOnlyList<Union<double, DOMPointInit>>> radii)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h))
        {
            return;
        }

        if (CanvasRadii.TryNormalize(radii, out (double X, double Y)[]? r))
        {
            Data.RoundRect(x, y, w, h, r!, CanvasTransform.Identity);
        }
    }

    /// <summary>Implements <c>arc</c>; throws <c>IndexSizeError</c> for a negative radius.</summary>
    public virtual partial void Arc(double x, double y, double radius, double startAngle, double endAngle, bool counterclockwise) =>
        Data.Ellipse(x, y, radius, radius, 0, startAngle, endAngle, counterclockwise, CanvasTransform.Identity);

    /// <summary>Implements <c>ellipse</c>; throws <c>IndexSizeError</c> for a negative radius.</summary>
    public virtual partial void Ellipse(double x, double y, double radiusX, double radiusY, double rotation, double startAngle, double endAngle, bool counterclockwise) =>
        Data.Ellipse(x, y, radiusX, radiusY, rotation, startAngle, endAngle, counterclockwise, CanvasTransform.Identity);
}

/// <summary>Normalizes the radii argument of <c>roundRect</c> (HTML §4.12.5.1 the roundRect steps).</summary>
internal static class CanvasRadii
{
    /// <summary>False when a radius is not finite (the call then does nothing); throws a <c>RangeError</c> for a negative radius or a list of the wrong length.</summary>
    internal static bool TryNormalize(Union<double, DOMPointInit, IReadOnlyList<Union<double, DOMPointInit>>> radii, out (double X, double Y)[]? result)
    {
        result = null;
        var list = new List<(double X, double Y)>();
        if (radii.Index == 3)
        {
            IReadOnlyList<Union<double, DOMPointInit>> items = radii.As3();
            if (items.Count is < 1 or > 4)
            {
                throw WebErrors.RangeError("roundRect takes between 1 and 4 radii.");
            }

            foreach (Union<double, DOMPointInit> item in items)
            {
                list.Add(item.Is1 ? (item.As1(), item.As1()) : (item.As2().X, item.As2().Y));
            }
        }
        else if (radii.Index == 2)
        {
            list.Add((radii.As2().X, radii.As2().Y));
        }
        else
        {
            list.Add((radii.As1(), radii.As1()));
        }

        foreach ((double x, double y) in list)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                return false;
            }
        }

        foreach ((double x, double y) in list)
        {
            if (x < 0 || y < 0)
            {
                throw WebErrors.RangeError("The radius provided is negative.");
            }
        }

        result = list.Count switch
        {
            1 => [list[0], list[0], list[0], list[0]],
            2 => [list[0], list[1], list[0], list[1]],
            3 => [list[0], list[1], list[2], list[1]],
            _ => [list[0], list[1], list[2], list[3]],
        };
        return true;
    }
}

/// <summary><c>CanvasGradient</c> (HTML §4.12.5.1 gradients).</summary>
public partial class CanvasGradient
{
    private readonly List<CanvasColorStop> _stops = [];

    internal CanvasPaintKind Kind { get; private set; }

    internal double[] Coords { get; private set; } = [];

    internal static CanvasGradient Create(CanvasPaintKind kind, double[] coords) => new() { Kind = kind, Coords = coords };

    /// <summary>The stops sorted by offset; equal offsets keep the order they were added in.</summary>
    internal IReadOnlyList<CanvasColorStop> Stops => _stops;

    /// <summary>Implements <c>addColorStop</c>: <c>IndexSizeError</c> for an offset outside 0 to 1, <c>SyntaxError</c> for a color that does not parse.</summary>
    public virtual partial void AddColorStop(double offset, string color)
    {
        ArgumentNullException.ThrowIfNull(color);
        if (!(offset >= 0 && offset <= 1))
        {
            throw WebErrors.Dom("The provided value (" + offset + ") is outside the range (0.0, 1.0).", "IndexSizeError");
        }

        if (!CanvasStyleValues.TryParseColor(color, CanvasColor.Black, out CanvasColor c))
        {
            throw WebErrors.Dom("The value provided ('" + color + "') could not be parsed as a color.", "SyntaxError");
        }

        // Insert after the last stop whose offset is not greater: equal offsets stay in insertion order.
        int at = _stops.Count;
        while (at > 0 && _stops[at - 1].Offset > offset)
        {
            at--;
        }

        _stops.Insert(at, new CanvasColorStop(offset, c));
    }

    internal CanvasPaint ToPaint() => new() { Kind = Kind, Coords = Coords, Stops = [.. _stops] };
}

/// <summary><c>CanvasPattern</c> (HTML §4.12.5.1 patterns).</summary>
public partial class CanvasPattern
{
    internal ICanvasSurface? Image { get; private set; }

    internal bool RepeatX { get; private set; }

    internal bool RepeatY { get; private set; }

    internal CanvasTransform Transform { get; private set; } = CanvasTransform.Identity;

    internal bool OriginClean { get; private set; } = true;

    internal static CanvasPattern Create(ICanvasSurface image, bool repeatX, bool repeatY, bool originClean) =>
        new() { Image = image, RepeatX = repeatX, RepeatY = repeatY, OriginClean = originClean };

    /// <summary>Implements <c>setTransform</c>: a matrix with a non-finite element is ignored.</summary>
    public virtual partial void SetTransform(DOMMatrix2DInit? transform)
    {
        CanvasTransform m = CanvasMatrices.From2D(transform);
        if (m.IsFinite)
        {
            Transform = m;
        }
    }
}

/// <summary><c>TextMetrics</c> (HTML §4.12.5.1 text metrics).</summary>
public partial class TextMetrics
{
    internal double[] Values { get; } = new double[12];

    internal static TextMetrics Create(double[] v)
    {
        var m = new TextMetrics();
        Array.Copy(v, m.Values, Math.Min(v.Length, 12));
        return m;
    }

    /// <summary>Implements <c>width</c>: the advance of the text.</summary>
    public virtual partial double Width => Values[0];

    /// <summary>Implements <c>actualBoundingBoxLeft</c>: the distance from the alignment point to the left of the ink, positive to the left.</summary>
    public virtual partial double ActualBoundingBoxLeft => Values[1];

    /// <summary>Implements <c>actualBoundingBoxRight</c>.</summary>
    public virtual partial double ActualBoundingBoxRight => Values[2];

    /// <summary>Implements <c>fontBoundingBoxAscent</c>.</summary>
    public virtual partial double FontBoundingBoxAscent => Values[3];

    /// <summary>Implements <c>fontBoundingBoxDescent</c>.</summary>
    public virtual partial double FontBoundingBoxDescent => Values[4];

    /// <summary>Implements <c>actualBoundingBoxAscent</c>.</summary>
    public virtual partial double ActualBoundingBoxAscent => Values[5];

    /// <summary>Implements <c>actualBoundingBoxDescent</c>.</summary>
    public virtual partial double ActualBoundingBoxDescent => Values[6];

    /// <summary>Implements <c>emHeightAscent</c>.</summary>
    public virtual partial double EmHeightAscent => Values[7];

    /// <summary>Implements <c>emHeightDescent</c>.</summary>
    public virtual partial double EmHeightDescent => Values[8];

    /// <summary>Implements <c>hangingBaseline</c>.</summary>
    public virtual partial double HangingBaseline => Values[9];

    /// <summary>Implements <c>alphabeticBaseline</c>.</summary>
    public virtual partial double AlphabeticBaseline => Values[10];

    /// <summary>Implements <c>ideographicBaseline</c>.</summary>
    public virtual partial double IdeographicBaseline => Values[11];
}

/// <summary><c>ImageBitmap</c> (HTML §8.10 the ImageBitmap interface): an immutable bitmap.</summary>
public partial class ImageBitmap
{
    internal ICanvasSurface? Surface { get; private set; }

    internal bool OriginClean { get; private set; } = true;

    internal static ImageBitmap Create(ICanvasSurface surface, bool originClean = true) => new() { Surface = surface, OriginClean = originClean };

    /// <summary>Implements <c>width</c>: 0 once the bitmap is closed.</summary>
    public virtual partial uint Width => Surface is null ? 0 : (uint)Surface.Width;

    /// <summary>Implements <c>height</c>: 0 once the bitmap is closed.</summary>
    public virtual partial uint Height => Surface is null ? 0 : (uint)Surface.Height;

    /// <summary>Implements <c>close</c>: releases the pixels; later draws from this bitmap throw <c>InvalidStateError</c>.</summary>
    public virtual partial void Close()
    {
        Surface?.Dispose();
        Surface = null;
    }
}

/// <summary><c>ImageData</c> (HTML §4.12.5.1 pixel manipulation): width by height pixels as non-premultiplied RGBA, row by row.</summary>
public partial class ImageData
{
    private uint _width, _height;
    private Union<Memory<byte>, Memory<Half>> _data;
    private PredefinedColorSpace _colorSpace;
    private ImageDataPixelFormat _format;

    /// <summary>The most pixels an <c>ImageData</c> may have, so a script cannot ask for an allocation the host cannot make.</summary>
    internal const long MaxPixels = 1L << 28;

    private partial void Construct(uint sw, uint sh, ImageDataSettings? settings)
    {
        if (sw == 0 || sh == 0)
        {
            throw WebErrors.Dom("The source width and height must be nonzero.", "IndexSizeError");
        }

        _format = settings?.PixelFormat ?? ImageDataPixelFormat.RgbaUnorm8;
        long pixels = (long)sw * sh;
        if (pixels > MaxPixels)
        {
            throw WebErrors.Dom("The requested image data is too large.", "IndexSizeError");
        }

        _width = sw;
        _height = sh;
        _colorSpace = settings?.ColorSpace ?? PredefinedColorSpace.Srgb;
        _data = _format == ImageDataPixelFormat.RgbaFloat16 ? new Union<Memory<byte>, Memory<Half>>(new Half[pixels * 4]) : new Union<Memory<byte>, Memory<Half>>((Memory<byte>)new byte[pixels * 4]);
    }

    private partial void Construct(Union<Memory<byte>, Memory<Half>> data, uint sw, uint? sh, ImageDataSettings? settings)
    {
        int length = data.Is1 ? data.As1().Length : data.As2().Length;
        if (length == 0)
        {
            throw WebErrors.Dom("The input data has zero elements.", "InvalidStateError");
        }

        _format = data.Is2 ? ImageDataPixelFormat.RgbaFloat16 : ImageDataPixelFormat.RgbaUnorm8;
        if (settings is { PixelFormat: var pf } && pf != _format)
        {
            throw WebErrors.Dom("The pixel format does not match the data's type.", "InvalidStateError");
        }

        if (length % 4 != 0)
        {
            throw WebErrors.Dom("The input data length is not a multiple of 4.", "InvalidStateError");
        }

        if (sw == 0)
        {
            throw WebErrors.Dom("The source width is zero.", "IndexSizeError");
        }

        long pixels = length / 4;
        if (pixels % sw != 0)
        {
            throw WebErrors.Dom("The input data length is not a multiple of (4 * width).", "IndexSizeError");
        }

        uint h = (uint)(pixels / sw);
        if (sh is { } given && given != h)
        {
            throw WebErrors.Dom("The input data length is not equal to (4 * width * height).", "IndexSizeError");
        }

        if (h == 0)
        {
            throw WebErrors.Dom("The source height is zero.", "IndexSizeError");
        }

        _width = sw;
        _height = h;
        _data = data;
        _colorSpace = settings?.ColorSpace ?? PredefinedColorSpace.Srgb;
    }

    /// <summary>Creates image data over the given 8-bit RGBA bytes (internal factory for the context).</summary>
    internal static ImageData Create(uint width, uint height, byte[] rgba, PredefinedColorSpace space)
    {
        var d = new ImageData { _width = width, _height = height, _data = new Union<Memory<byte>, Memory<Half>>((Memory<byte>)rgba), _colorSpace = space, _format = ImageDataPixelFormat.RgbaUnorm8 };
        return d;
    }

    internal static ImageData CreateHalf(uint width, uint height, Half[] rgba, PredefinedColorSpace space) =>
        new() { _width = width, _height = height, _data = new Union<Memory<byte>, Memory<Half>>((Memory<Half>)rgba), _colorSpace = space, _format = ImageDataPixelFormat.RgbaFloat16 };

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial uint Width => _width;

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial uint Height => _height;

    /// <summary>Implements <c>data</c>: the same array every time.</summary>
    public virtual partial Union<Memory<byte>, Memory<Half>> Data => _data;

    /// <summary>Implements <c>pixelFormat</c>.</summary>
    public virtual partial ImageDataPixelFormat PixelFormat => _format;

    /// <summary>Implements <c>colorSpace</c>.</summary>
    public virtual partial PredefinedColorSpace ColorSpace => _colorSpace;
}
