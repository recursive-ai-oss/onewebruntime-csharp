using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>An affine transform in the order the 2D context uses: <c>x' = A x + C y + E</c>, <c>y' = B x + D y + F</c> (HTML §4.12.5.1 current transformation matrix).</summary>
public readonly record struct CanvasTransform(double A, double B, double C, double D, double E, double F)
{
    /// <summary>The identity transform.</summary>
    public static CanvasTransform Identity { get; } = new(1, 0, 0, 1, 0, 0);

    /// <summary>True when every element is finite.</summary>
    public bool IsFinite => double.IsFinite(A) && double.IsFinite(B) && double.IsFinite(C) && double.IsFinite(D) && double.IsFinite(E) && double.IsFinite(F);

    /// <summary>The determinant of the linear part.</summary>
    public double Determinant => (A * D) - (B * C);

    /// <summary>The transform that applies <paramref name="first"/> and then this one (matrix product <c>this × first</c>).</summary>
    public CanvasTransform After(in CanvasTransform first) => new(
        (A * first.A) + (C * first.B),
        (B * first.A) + (D * first.B),
        (A * first.C) + (C * first.D),
        (B * first.C) + (D * first.D),
        (A * first.E) + (C * first.F) + E,
        (B * first.E) + (D * first.F) + F);

    /// <summary>Maps a point.</summary>
    public (double X, double Y) Apply(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

    /// <summary>The inverse, or false when the transform is singular or not finite.</summary>
    public bool TryInvert(out CanvasTransform inverse)
    {
        double det = Determinant;
        if (!double.IsFinite(det) || det == 0)
        {
            inverse = default;
            return false;
        }

        double id = 1 / det;
        inverse = new CanvasTransform(D * id, -B * id, -C * id, A * id, ((C * F) - (D * E)) * id, ((B * E) - (A * F)) * id);
        return inverse.IsFinite;
    }
}

/// <summary>A rectangle in surface or user coordinates.</summary>
public readonly record struct CanvasRect(double X, double Y, double Width, double Height);

/// <summary>A color of the 2D context: sRGB with 8-bit channels and a straight alpha between 0 and 1.</summary>
public readonly record struct CanvasColor(byte R, byte G, byte B, double A)
{
    /// <summary>Transparent black, the initial shadow color and the color of an erased pixel.</summary>
    public static CanvasColor Transparent { get; } = new(0, 0, 0, 0);

    /// <summary>Opaque black, the initial fill and stroke color.</summary>
    public static CanvasColor Black { get; } = new(0, 0, 0, 1);
}

/// <summary>The verbs of a <see cref="CanvasShape"/>.</summary>
public enum CanvasPathVerb : byte
{
    /// <summary>Starts a subpath; two coordinates.</summary>
    MoveTo,

    /// <summary>A line to a point; two coordinates.</summary>
    LineTo,

    /// <summary>A quadratic curve; four coordinates (control point, end point).</summary>
    QuadTo,

    /// <summary>A cubic curve; six coordinates (two control points, end point).</summary>
    CubicTo,

    /// <summary>Closes the subpath; no coordinates.</summary>
    Close,
}

/// <summary>A path as the 2D context hands it to a surface: verbs and the coordinates they consume, in user space unless the member says otherwise.</summary>
public sealed class CanvasShape
{
    /// <summary>The empty shape.</summary>
    public static CanvasShape Empty { get; } = new([], []);

    /// <summary>Creates a shape; the arrays are not copied.</summary>
    /// <param name="verbs">The verbs.</param>
    /// <param name="coords">Two numbers per point, in the order the verbs consume them.</param>
    public CanvasShape(CanvasPathVerb[] verbs, double[] coords)
    {
        ArgumentNullException.ThrowIfNull(verbs);
        ArgumentNullException.ThrowIfNull(coords);
        Verbs = verbs;
        Coords = coords;
    }

    /// <summary>The verbs.</summary>
    public ReadOnlyMemory<CanvasPathVerb> Verbs { get; }

    /// <summary>The coordinates.</summary>
    public ReadOnlyMemory<double> Coords { get; }

    /// <summary>True when there is nothing to draw.</summary>
    public bool IsEmpty => Verbs.IsEmpty;

    /// <summary>A copy with every point mapped through <paramref name="t"/>.</summary>
    public CanvasShape Transformed(in CanvasTransform t)
    {
        double[] src = Coords.ToArray(), dst = new double[src.Length];
        for (int i = 0; i + 1 < src.Length; i += 2)
        {
            (dst[i], dst[i + 1]) = t.Apply(src[i], src[i + 1]);
        }

        return new CanvasShape(Verbs.ToArray(), dst);
    }
}

/// <summary>What a fill or stroke paints with.</summary>
public enum CanvasPaintKind
{
    /// <summary>One color.</summary>
    Solid,

    /// <summary>A linear gradient; coordinates x0, y0, x1, y1.</summary>
    LinearGradient,

    /// <summary>A two-circle radial gradient; coordinates x0, y0, r0, x1, y1, r1.</summary>
    RadialGradient,

    /// <summary>A conic gradient; coordinates x, y, start angle in radians.</summary>
    ConicGradient,

    /// <summary>A repeating image.</summary>
    Pattern,
}

/// <summary>A color stop of a gradient (HTML §4.12.5.1 <c>addColorStop</c>).</summary>
public readonly record struct CanvasColorStop(double Offset, CanvasColor Color);

/// <summary>The paint of a fill or stroke operation, in user space (the surface applies the operation's transform to it).</summary>
public sealed class CanvasPaint
{
    /// <summary>A solid paint.</summary>
    public static CanvasPaint FromColor(CanvasColor color) => new() { Kind = CanvasPaintKind.Solid, Color = color };

    /// <summary>What kind of paint this is.</summary>
    public CanvasPaintKind Kind { get; init; }

    /// <summary>The color of a solid paint.</summary>
    public CanvasColor Color { get; init; }

    /// <summary>The gradient geometry (see <see cref="CanvasPaintKind"/>).</summary>
    public double[] Coords { get; init; } = [];

    /// <summary>The gradient stops, sorted by offset, in insertion order for equal offsets.</summary>
    public IReadOnlyList<CanvasColorStop> Stops { get; init; } = [];

    /// <summary>The image of a pattern.</summary>
    public ICanvasSurface? Image { get; init; }

    /// <summary>Whether a pattern repeats horizontally.</summary>
    public bool RepeatX { get; init; }

    /// <summary>Whether a pattern repeats vertically.</summary>
    public bool RepeatY { get; init; }

    /// <summary>The pattern's own transform (<c>CanvasPattern.setTransform</c>).</summary>
    public CanvasTransform PatternTransform { get; init; } = CanvasTransform.Identity;

    /// <summary>Whether a pattern smooths when scaled (the context's <c>imageSmoothingEnabled</c>).</summary>
    public bool Smooth { get; init; } = true;
}

/// <summary>The line style of a stroke (HTML §4.12.5.1 line styles).</summary>
/// <param name="Width">The line width in user units.</param>
/// <param name="Cap">The end cap.</param>
/// <param name="Join">The join.</param>
/// <param name="MiterLimit">The miter limit.</param>
/// <param name="Dash">The dash list in user units (an even count; empty for a solid line).</param>
/// <param name="DashOffset">The dash offset.</param>
public sealed record CanvasStrokeStyle(double Width, CanvasLineCap Cap, CanvasLineJoin Join, double MiterLimit, double[] Dash, double DashOffset);

/// <summary>The compositing operators of <c>globalCompositeOperation</c> (Compositing and Blending 1).</summary>
public enum CanvasCompositeOperation
{
    /// <summary><c>source-over</c>.</summary>
    SourceOver,
    /// <summary><c>source-in</c>.</summary>
    SourceIn,
    /// <summary><c>source-out</c>.</summary>
    SourceOut,
    /// <summary><c>source-atop</c>.</summary>
    SourceAtop,
    /// <summary><c>destination-over</c>.</summary>
    DestinationOver,
    /// <summary><c>destination-in</c>.</summary>
    DestinationIn,
    /// <summary><c>destination-out</c>.</summary>
    DestinationOut,
    /// <summary><c>destination-atop</c>.</summary>
    DestinationAtop,
    /// <summary><c>lighter</c> (plus).</summary>
    Lighter,
    /// <summary><c>copy</c>.</summary>
    Copy,
    /// <summary><c>xor</c>.</summary>
    Xor,
    /// <summary><c>clear</c>: the destination under the shape becomes transparent.</summary>
    Clear,
    /// <summary><c>multiply</c>.</summary>
    Multiply,
    /// <summary><c>screen</c>.</summary>
    Screen,
    /// <summary><c>overlay</c>.</summary>
    Overlay,
    /// <summary><c>darken</c>.</summary>
    Darken,
    /// <summary><c>lighten</c>.</summary>
    Lighten,
    /// <summary><c>color-dodge</c>.</summary>
    ColorDodge,
    /// <summary><c>color-burn</c>.</summary>
    ColorBurn,
    /// <summary><c>hard-light</c>.</summary>
    HardLight,
    /// <summary><c>soft-light</c>.</summary>
    SoftLight,
    /// <summary><c>difference</c>.</summary>
    Difference,
    /// <summary><c>exclusion</c>.</summary>
    Exclusion,
    /// <summary><c>hue</c>.</summary>
    Hue,
    /// <summary><c>saturation</c>.</summary>
    Saturation,
    /// <summary><c>color</c>.</summary>
    Color,
    /// <summary><c>luminosity</c>.</summary>
    Luminosity,
}

/// <summary>One entry of the clipping region: a shape in surface (device) pixels.</summary>
/// <param name="Shape">The clip path already mapped through the transform that was current when <c>clip()</c> ran.</param>
/// <param name="Rule">The fill rule it was made with.</param>
public sealed record CanvasClip(CanvasShape Shape, CanvasFillRule Rule);

/// <summary>The state a drawing operation reads (HTML §4.12.5.1 the drawing state).</summary>
public sealed class CanvasDrawState
{
    /// <summary>The current transformation matrix.</summary>
    public CanvasTransform Transform { get; init; } = CanvasTransform.Identity;

    /// <summary>The clipping region: the intersection of these shapes; empty means unclipped.</summary>
    public IReadOnlyList<CanvasClip> Clip { get; init; } = [];

    /// <summary><c>globalAlpha</c>.</summary>
    public double GlobalAlpha { get; init; } = 1;

    /// <summary><c>globalCompositeOperation</c>.</summary>
    public CanvasCompositeOperation Composite { get; init; }

    /// <summary><c>shadowColor</c>.</summary>
    public CanvasColor ShadowColor { get; init; } = CanvasColor.Transparent;

    /// <summary><c>shadowOffsetX</c>.</summary>
    public double ShadowOffsetX { get; init; }

    /// <summary><c>shadowOffsetY</c>.</summary>
    public double ShadowOffsetY { get; init; }

    /// <summary><c>shadowBlur</c>.</summary>
    public double ShadowBlur { get; init; }

    /// <summary><c>imageSmoothingEnabled</c>.</summary>
    public bool SmoothImages { get; init; } = true;

    /// <summary>The image smoothing quality: 0 low, 1 medium, 2 high.</summary>
    public int SmoothingQuality { get; init; }

    /// <summary>Whether a shadow is drawn (HTML "shadows are drawn": a non-transparent color and a non-zero offset or blur).</summary>
    public bool HasShadow => ShadowColor.A > 0 && (ShadowOffsetX != 0 || ShadowOffsetY != 0 || ShadowBlur != 0);
}

/// <summary>A resolved font for the text operations.</summary>
/// <param name="Families">The family names, generic keywords (<c>sans-serif</c>) lowercased, in order.</param>
/// <param name="SizePx">The size in CSS pixels.</param>
/// <param name="Weight">The weight, 1 to 1000.</param>
/// <param name="Italic">Whether italic or oblique.</param>
/// <param name="StretchPercent">The width as a percentage of normal.</param>
/// <param name="SmallCaps">Whether <c>font-variant: small-caps</c> is set.</param>
public sealed record CanvasFont(string[] Families, double SizePx, double Weight, bool Italic, double StretchPercent, bool SmallCaps);

/// <summary>The text attributes that shape a run (HTML §4.12.5.1 text styles).</summary>
/// <param name="RightToLeft">The resolved direction is right to left.</param>
/// <param name="LetterSpacing">Extra space after each character, CSS pixels.</param>
/// <param name="WordSpacing">Extra space after each word separator, CSS pixels.</param>
/// <param name="Kerning">The <c>fontKerning</c> value: 0 auto, 1 normal, 2 none.</param>
/// <param name="Rendering">The <c>textRendering</c> value: 0 auto, 1 optimizeSpeed, 2 optimizeLegibility, 3 geometricPrecision.</param>
/// <param name="Language">The <c>lang</c> of the context, empty for the document's.</param>
public sealed record CanvasTextStyle(bool RightToLeft, double LetterSpacing, double WordSpacing, int Kerning, int Rendering, string Language);

/// <summary>A laid-out run of text with its origin at the start of the baseline.</summary>
/// <param name="Shape">The glyph outlines, y down, in CSS pixels.</param>
/// <param name="Width">The advance width.</param>
/// <param name="FontAscent">Ascent of the font in use above the alphabetic baseline.</param>
/// <param name="FontDescent">Descent of the font in use below the alphabetic baseline.</param>
/// <param name="EmAscent">The em box above the alphabetic baseline.</param>
/// <param name="EmDescent">The em box below the alphabetic baseline.</param>
/// <param name="HangingBaseline">Distance of the hanging baseline above the alphabetic one.</param>
/// <param name="IdeographicBaseline">Distance of the ideographic baseline below the alphabetic one (negative).</param>
public sealed record CanvasTextLayout(CanvasShape Shape, double Width, double FontAscent, double FontDescent, double EmAscent, double EmDescent, double HangingBaseline, double IdeographicBaseline)
{
    /// <summary>The glyphs of the line that are pictures and not part of <see cref="Shape"/>, colour emoji among them, left to right. Default none.</summary>
    public IReadOnlyList<CanvasTextPicture> Pictures { get; init; } = [];
}

/// <summary>A glyph of a line of text that draws itself in its own colours.</summary>
/// <param name="Bounds">The box it covers, in CSS pixels from the start of the line on the alphabetic baseline, y down.</param>
/// <param name="Render">
/// Makes its pixels for a given number of device pixels per CSS pixel and a text colour (some colour fonts paint parts with it): the image
/// and the box, placed like <paramref name="Bounds"/>, that it fills. Null when there is nothing to draw. The image belongs to the host.
/// </param>
public sealed record CanvasTextPicture(CanvasRect Bounds, Func<double, CanvasColor, (ICanvasSurface Image, CanvasRect Destination)?> Render);

/// <summary>A bitmap a 2D context draws on, and an image it draws from. A surface is used on the thread of its document only.</summary>
public interface ICanvasSurface : IDisposable
{
    /// <summary>The width in pixels.</summary>
    int Width { get; }

    /// <summary>The height in pixels.</summary>
    int Height { get; }

    /// <summary>Sets every pixel to transparent black.</summary>
    void Clear();

    /// <summary>Fills <paramref name="shape"/> (user space) with <paramref name="paint"/> as <paramref name="state"/> says: transform, clip, alpha, operator and shadow.</summary>
    void Fill(CanvasShape shape, CanvasFillRule rule, CanvasPaint paint, CanvasDrawState state);

    /// <summary>Strokes <paramref name="shape"/> (user space; the outline is made in user space and then transformed, as the specification asks).</summary>
    void Stroke(CanvasShape shape, CanvasStrokeStyle stroke, CanvasPaint paint, CanvasDrawState state);

    /// <summary>Makes the pixels inside <paramref name="shape"/> (user space) transparent black, inside the clip, whatever the operator is (<c>clearRect</c>).</summary>
    void Erase(CanvasShape shape, CanvasDrawState state);

    /// <summary>Draws the rectangle <paramref name="source"/> of <paramref name="image"/> into the rectangle <paramref name="destination"/> (user space).</summary>
    void DrawImage(ICanvasSurface image, CanvasRect source, CanvasRect destination, CanvasDrawState state);

    /// <summary>True when the point (user space) lies on the outline <see cref="Stroke"/> would paint.</summary>
    bool IsPointInStroke(CanvasShape shape, CanvasStrokeStyle stroke, CanvasTransform transform, double x, double y);

    /// <summary>Reads a rectangle of pixels as non-premultiplied RGBA bytes, row by row; pixels outside the surface are transparent black.</summary>
    void GetPixels(int x, int y, int width, int height, Span<byte> rgba);

    /// <summary>Writes pixels without compositing, clipping or shadows (<c>putImageData</c>); parts outside the surface are ignored.</summary>
    void PutPixels(int x, int y, int width, int height, ReadOnlySpan<byte> rgba);

    /// <summary>
    /// A copy with its own pixels (the bitmap of an <c>ImageBitmap</c>). A bitmap sent to a worker or from one takes its surface to that
    /// thread, and several threads may copy one surface at once.
    /// </summary>
    ICanvasSurface Clone();

    /// <summary>Encodes the bitmap.</summary>
    /// <param name="mimeType">The requested type, lowercase.</param>
    /// <param name="quality">The quality between 0 and 1, or null.</param>
    /// <param name="actualType">The type produced; <c>image/png</c> when the requested type is not supported.</param>
    byte[] Encode(string mimeType, double? quality, out string actualType);
}

/// <summary>
/// The rasterizer behind the 2D context, supplied by the host (see <see cref="WebHost.Canvas"/>). The core package draws nothing itself: a page with no
/// canvas host answers <c>getContext("2d")</c> with null, as a browser without canvas support does.
/// </summary>
public interface ICanvasHost
{
    /// <summary>Makes a transparent surface; null when the size is too large for the host.</summary>
    ICanvasSurface? CreateSurface(int width, int height);

    /// <summary>Lays out one line of text (HTML §4.12.5.1 text preparation: whitespace already replaced); null when no font can be found at all.</summary>
    CanvasTextLayout? LayoutText(string text, CanvasFont font, CanvasTextStyle style);

    /// <summary>Decodes an encoded image (PNG, JPEG, GIF, WebP, BMP, SVG as the host supports them); null when the bytes are not an image.</summary>
    ICanvasSurface? Decode(ReadOnlySpan<byte> bytes);

    /// <summary>
    /// Decodes the file an <c>img</c> element shows, which the engine loaded itself. Unlike <see cref="Decode"/>, which decodes what a
    /// script hands to <c>createImageBitmap</c>, this takes every format an <c>img</c> shows, SVG among them if the host can draw it.
    /// Null when the bytes cannot be decoded. The engine only reads the surface and may draw from it again.
    /// </summary>
    ICanvasSurface? DecodeImage(ReadOnlySpan<byte> bytes) => Decode(bytes);

    /// <summary>
    /// The pixels of an <c>img</c> element that is completely available, or null when it is not. Asked only when the engine does not load
    /// images itself (the host gave no image decoder); otherwise the pixels are those of the response the engine loaded, through
    /// <see cref="DecodeImage"/>.
    /// </summary>
    ICanvasSurface? GetImage(HTMLImageElement image) => null;

    /// <summary>Called when a canvas element's bitmap changed, so the page can show it (the element and its surface).</summary>
    void Changed(HTMLCanvasElement canvas, ICanvasSurface surface) { }

    /// <summary>Called when a canvas element's bitmap was dropped because its <c>width</c> or <c>height</c> attribute was set (HTML §4.12.5 "set bitmap dimensions"): until the next draw it is a transparent bitmap of the new size.</summary>
    void Cleared(HTMLCanvasElement canvas) { }

    /// <summary>
    /// The host for the canvases of one worker, asked on the worker's thread. It draws surfaces this host made and the other way round,
    /// and the fonts added to it are its own. A host of its own is used on that worker's thread only, and <see cref="Changed"/> and
    /// <see cref="Cleared"/> are not called on it: a worker has no canvas element. Default: this host.
    /// </summary>
    ICanvasHost CreateWorkerHost() => this;

    /// <summary>
    /// Makes a font a worker's script loaded available to <see cref="LayoutText"/> under <paramref name="family"/>; false when the host
    /// cannot (the default). <paramref name="weight"/> (1 to 1000) and <paramref name="italic"/> are null when the file is to say.
    /// </summary>
    bool AddFont(byte[] data, string family, float? weight, bool? italic) => false;

    /// <summary>Takes back a font, known by the array <see cref="AddFont"/> was given: text laid out afterwards does not use it. Default: nothing.</summary>
    void RemoveFont(byte[] data) { }

    /// <summary>Whether <paramref name="data"/> is a font file this host can read, for a script that loads one where nothing lays text out. Default: true.</summary>
    bool IsUsableFont(byte[] data) => true;
}
