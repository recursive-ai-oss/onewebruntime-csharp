using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Svg;
using CanvasImageSource = RecursiveAI.OneWebRuntime.Union<RecursiveAI.OneWebRuntime.Html.HTMLImageElement, RecursiveAI.OneWebRuntime.Svg.SVGImageElement, RecursiveAI.OneWebRuntime.Html.HTMLVideoElement, RecursiveAI.OneWebRuntime.Html.HTMLCanvasElement, RecursiveAI.OneWebRuntime.Html.ImageBitmap, RecursiveAI.OneWebRuntime.Html.OffscreenCanvas>;
using FillOrStrokeStyle = RecursiveAI.OneWebRuntime.Union<string, RecursiveAI.OneWebRuntime.Html.CanvasGradient, RecursiveAI.OneWebRuntime.Html.CanvasPattern>;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>What a 2D context draws on: a canvas element or an offscreen canvas (HTML §4.12.5.1 "the output bitmap").</summary>
internal interface ICanvasBitmapOwner
{
    /// <summary>The host's rasterizer, or null when the page has none.</summary>
    ICanvasHost? CanvasHost { get; }

    /// <summary>The output bitmap; null when the canvas has no pixels (zero width or height) or the host cannot make one this large.</summary>
    ICanvasSurface? Surface { get; }

    // HTML §4.12.5.6 the origin-clean flag: once cross-origin pixels are drawn, script may not read the bitmap.
    bool OriginClean { get; set; }

    /// <summary>The language of the element the canvas belongs to, empty when unknown: what <c>lang = "inherit"</c> means.</summary>
    string Language => string.Empty;

    /// <summary>The color <c>currentcolor</c> means.</summary>
    CanvasColor CurrentColor { get; }

    /// <summary>The size relative font sizes resolve against, in CSS pixels.</summary>
    double BaseFontSizePx { get; }

    /// <summary>Whether the canvas's own direction is right to left (for <c>direction = "inherit"</c>).</summary>
    bool RightToLeft { get; }

    /// <summary>Called after drawing changed the bitmap.</summary>
    void BitmapChanged();
}

/// <summary>The drawing state that <c>save()</c> and <c>restore()</c> keep (HTML §4.12.5.1 the drawing state list).</summary>
internal sealed class CanvasContextState
{
    internal CanvasTransform Transform = CanvasTransform.Identity;
    internal IReadOnlyList<CanvasClip> Clip = [];
    internal object FillObject = CanvasColor.Black;
    internal object StrokeObject = CanvasColor.Black;
    internal double GlobalAlpha = 1;
    internal CanvasCompositeOperation Composite;
    internal string CompositeName = "source-over";
    internal bool SmoothingEnabled = true;
    internal ImageSmoothingQuality SmoothingQuality = ImageSmoothingQuality.Low;
    internal CanvasColor ShadowColor = CanvasColor.Transparent;
    internal double ShadowOffsetX, ShadowOffsetY, ShadowBlur;
    internal string Filter = "none";
    internal double LineWidth = 1;
    internal CanvasLineCap LineCap = CanvasLineCap.Butt;
    internal CanvasLineJoin LineJoin = CanvasLineJoin.Miter;
    internal double MiterLimit = 10;
    internal double[] Dash = [];
    internal double DashOffset;
    internal string Lang = "inherit";
    internal string FontText = "10px sans-serif";
    internal CanvasFont Font = new(["sans-serif"], 10, 400, false, 100, false);
    internal CanvasTextAlign TextAlign = CanvasTextAlign.Start;
    internal CanvasTextBaseline TextBaseline = CanvasTextBaseline.Alphabetic;
    internal CanvasDirection Direction = CanvasDirection.Inherit;
    internal string LetterSpacing = "0px";
    internal string WordSpacing = "0px";
    internal CanvasFontKerning FontKerning = CanvasFontKerning.Auto;
    internal CanvasFontStretch FontStretch = CanvasFontStretch.Normal;
    internal CanvasFontVariantCaps FontVariantCaps = CanvasFontVariantCaps.Normal;
    internal CanvasTextRendering TextRendering = CanvasTextRendering.Auto;

    // Colors are structs and arrays and lists are replaced, never edited in place, so a memberwise copy is a faithful snapshot.
    internal CanvasContextState Clone() => (CanvasContextState)MemberwiseClone();
}

/// <summary>
/// The 2D rendering context's behaviour (HTML §4.12.5.1), written once and shared by <c>CanvasRenderingContext2D</c> and
/// <c>OffscreenCanvasRenderingContext2D</c>. Members carry the generated signatures. It owns the state stack, the current default path and the
/// transform; drawing goes through the surface the owner provides. Event-loop thread only.
/// </summary>
internal sealed class Canvas2DEngine
{
    /// <summary>The deepest <c>save()</c> stack kept; further saves are ignored rather than growing without bound.</summary>
    internal const int MaxSaved = 1 << 16;

    private readonly ICanvasBitmapOwner _owner;
    private readonly CanvasRenderingContext2DSettings _settings;
    private readonly List<CanvasContextState> _saved = [];
    private CanvasContextState _s = new();
    private CanvasPathData _path = new();

    internal Canvas2DEngine(ICanvasBitmapOwner owner, CanvasRenderingContext2DSettings? settings)
    {
        _owner = owner;
        _settings = settings ?? new CanvasRenderingContext2DSettings();
    }

    private ICanvasSurface? Surface => _owner.Surface;

    /// <summary>Resets the state, the path and the transform after the bitmap was replaced (HTML "reset the rendering context to its default state").</summary>
    internal void ResetState()
    {
        _saved.Clear();
        _s = new CanvasContextState();
        _path = new CanvasPathData();
    }

    // ---- state ----

    internal CanvasRenderingContext2DSettings GetContextAttributes() => new() { Alpha = _settings.Alpha, Desynchronized = _settings.Desynchronized, ColorSpace = _settings.ColorSpace, ColorType = _settings.ColorType, WillReadFrequently = _settings.WillReadFrequently, ToneMapping = _settings.ToneMapping };

    internal void Save()
    {
        if (_saved.Count < MaxSaved)
        {
            _saved.Add(_s.Clone());
        }
    }

    internal void Restore()
    {
        if (_saved.Count > 0)
        {
            _s = _saved[^1];
            _saved.RemoveAt(_saved.Count - 1);
        }
    }

    internal void Reset()
    {
        Surface?.Clear();
        ResetState();
        _owner.BitmapChanged();
    }

    internal static bool IsContextLost() => false;

    // ---- transforms ----

    private void Multiply(CanvasTransform m)
    {
        if (m.IsFinite)
        {
            _s.Transform = _s.Transform.After(m);
        }
    }

    internal void Scale(double x, double y) => Multiply(new CanvasTransform(x, 0, 0, y, 0, 0));

    internal void Rotate(double angle) => Multiply(new CanvasTransform(Math.Cos(angle), Math.Sin(angle), -Math.Sin(angle), Math.Cos(angle), 0, 0));

    internal void Translate(double x, double y) => Multiply(new CanvasTransform(1, 0, 0, 1, x, y));

    internal void Transform(double a, double b, double c, double d, double e, double f) => Multiply(new CanvasTransform(a, b, c, d, e, f));

    internal DOMMatrix GetTransform() => CanvasMatrices.ToMatrix(_s.Transform);

    internal void SetTransform(double a, double b, double c, double d, double e, double f)
    {
        var m = new CanvasTransform(a, b, c, d, e, f);
        if (m.IsFinite)
        {
            _s.Transform = m;
        }
    }

    internal void SetTransform(DOMMatrix2DInit? transform)
    {
        CanvasTransform m = CanvasMatrices.From2D(transform);
        if (m.IsFinite)
        {
            _s.Transform = m;
        }
    }

    internal void ResetTransform() => _s.Transform = CanvasTransform.Identity;

    // ---- compositing and styles ----

    internal double GlobalAlpha
    {
        get => _s.GlobalAlpha;
        set
        {
            if (value >= 0 && value <= 1)
            {
                _s.GlobalAlpha = value;
            }
        }
    }

    private static readonly (string Name, CanvasCompositeOperation Op)[] s_composites =
    [
        ("source-over", CanvasCompositeOperation.SourceOver), ("source-in", CanvasCompositeOperation.SourceIn), ("source-out", CanvasCompositeOperation.SourceOut),
        ("source-atop", CanvasCompositeOperation.SourceAtop), ("destination-over", CanvasCompositeOperation.DestinationOver), ("destination-in", CanvasCompositeOperation.DestinationIn),
        ("destination-out", CanvasCompositeOperation.DestinationOut), ("destination-atop", CanvasCompositeOperation.DestinationAtop), ("lighter", CanvasCompositeOperation.Lighter),
        ("copy", CanvasCompositeOperation.Copy), ("xor", CanvasCompositeOperation.Xor), ("clear", CanvasCompositeOperation.Clear), ("multiply", CanvasCompositeOperation.Multiply), ("screen", CanvasCompositeOperation.Screen),
        ("overlay", CanvasCompositeOperation.Overlay), ("darken", CanvasCompositeOperation.Darken), ("lighten", CanvasCompositeOperation.Lighten),
        ("color-dodge", CanvasCompositeOperation.ColorDodge), ("color-burn", CanvasCompositeOperation.ColorBurn), ("hard-light", CanvasCompositeOperation.HardLight),
        ("soft-light", CanvasCompositeOperation.SoftLight), ("difference", CanvasCompositeOperation.Difference), ("exclusion", CanvasCompositeOperation.Exclusion),
        ("hue", CanvasCompositeOperation.Hue), ("saturation", CanvasCompositeOperation.Saturation), ("color", CanvasCompositeOperation.Color), ("luminosity", CanvasCompositeOperation.Luminosity),
    ];

    internal string GlobalCompositeOperation
    {
        get => _s.CompositeName;
        set
        {
            foreach ((string name, CanvasCompositeOperation op) in s_composites)
            {
                if (name == value)
                {
                    _s.Composite = op;
                    _s.CompositeName = name;
                    return;
                }
            }
        }
    }

    internal bool ImageSmoothingEnabled
    {
        get => _s.SmoothingEnabled;
        set => _s.SmoothingEnabled = value;
    }

    internal ImageSmoothingQuality ImageSmoothingQuality
    {
        get => _s.SmoothingQuality;
        set => _s.SmoothingQuality = value;
    }

    private static FillOrStrokeStyle StyleOut(object o) => o switch
    {
        CanvasGradient g => new FillOrStrokeStyle(g),
        CanvasPattern p => new FillOrStrokeStyle(p),
        CanvasColor c => new FillOrStrokeStyle(CanvasStyleValues.Serialize(c)),
        _ => new FillOrStrokeStyle("#000000"),
    };

    private object? StyleIn(FillOrStrokeStyle v)
    {
        if (v.Index == 3 && !v.As3().OriginClean)
        {
            _owner.OriginClean = false;
        }

        switch (v.Index)
        {
            case 2:
                return v.As2();
            case 3:
                return v.As3();
            case 1:
                return CanvasStyleValues.TryParseColor(v.As1(), _owner.CurrentColor, out CanvasColor c) ? c : null;
            default:
                return null;
        }
    }

    internal FillOrStrokeStyle StrokeStyle
    {
        get => StyleOut(_s.StrokeObject);
        set
        {
            if (StyleIn(value) is { } o)
            {
                _s.StrokeObject = o;
            }
        }
    }

    internal FillOrStrokeStyle FillStyle
    {
        get => StyleOut(_s.FillObject);
        set
        {
            if (StyleIn(value) is { } o)
            {
                _s.FillObject = o;
            }
        }
    }

    internal double ShadowOffsetX
    {
        get => _s.ShadowOffsetX;
        set
        {
            if (double.IsFinite(value))
            {
                _s.ShadowOffsetX = value;
            }
        }
    }

    internal double ShadowOffsetY
    {
        get => _s.ShadowOffsetY;
        set
        {
            if (double.IsFinite(value))
            {
                _s.ShadowOffsetY = value;
            }
        }
    }

    internal double ShadowBlur
    {
        get => _s.ShadowBlur;
        set
        {
            if (double.IsFinite(value) && value >= 0)
            {
                _s.ShadowBlur = value;
            }
        }
    }

    internal string ShadowColor
    {
        get => CanvasStyleValues.Serialize(_s.ShadowColor);
        set
        {
            if (CanvasStyleValues.TryParseColor(value, _owner.CurrentColor, out CanvasColor c))
            {
                _s.ShadowColor = c;
            }
        }
    }

    private static readonly string[] s_filterFunctions = ["blur", "brightness", "contrast", "drop-shadow", "grayscale", "hue-rotate", "invert", "opacity", "saturate", "sepia", "url"];

    /// <summary>The <c>filter</c> string. It is validated against the filter function names and kept, but not applied to pixels.</summary>
    internal string Filter
    {
        get => _s.Filter;
        set
        {
            string t = value.Trim();
            if (t == "none")
            {
                _s.Filter = "none";
                return;
            }

            // A list of known filter functions, each with a parenthesised argument.
            int i = 0;
            bool any = false;
            while (i < t.Length)
            {
                while (i < t.Length && char.IsWhiteSpace(t[i]))
                {
                    i++;
                }

                int s = i;
                while (i < t.Length && (char.IsAsciiLetter(t[i]) || t[i] == '-'))
                {
                    i++;
                }

                if (i == s || i >= t.Length || t[i] != '(' || Array.IndexOf(s_filterFunctions, t[s..i].ToLowerInvariant()) < 0)
                {
                    return;
                }

                int depth = 0;
                for (; i < t.Length; i++)
                {
                    if (t[i] == '(')
                    {
                        depth++;
                    }
                    else if (t[i] == ')' && --depth == 0)
                    {
                        i++;
                        break;
                    }
                }

                if (depth != 0)
                {
                    return;
                }

                any = true;
            }

            if (any)
            {
                _s.Filter = t;
            }
        }
    }

    // ---- line styles ----

    internal double LineWidth
    {
        get => _s.LineWidth;
        set
        {
            if (double.IsFinite(value) && value > 0)
            {
                _s.LineWidth = value;
            }
        }
    }

    internal CanvasLineCap LineCap
    {
        get => _s.LineCap;
        set => _s.LineCap = value;
    }

    internal CanvasLineJoin LineJoin
    {
        get => _s.LineJoin;
        set => _s.LineJoin = value;
    }

    internal double MiterLimit
    {
        get => _s.MiterLimit;
        set
        {
            if (double.IsFinite(value) && value > 0)
            {
                _s.MiterLimit = value;
            }
        }
    }

    internal double LineDashOffset
    {
        get => _s.DashOffset;
        set
        {
            if (double.IsFinite(value))
            {
                _s.DashOffset = value;
            }
        }
    }

    internal void SetLineDash(IReadOnlyList<double> segments)
    {
        foreach (double d in segments)
        {
            if (!double.IsFinite(d) || d < 0)
            {
                return;
            }
        }

        double[] list = [.. segments];
        _s.Dash = list.Length % 2 == 1 ? [.. list, .. list] : list;
    }

    internal IReadOnlyList<double> GetLineDash() => (double[])_s.Dash.Clone();

    // ---- text styles ----

    internal string Lang
    {
        get => _s.Lang;
        set => _s.Lang = value;
    }

    internal string Font
    {
        get => _s.FontText;
        set
        {
            if (CanvasStyleValues.TryParseFont(value, _owner.BaseFontSizePx, out CanvasFont f, out string text))
            {
                _s.Font = f;
                _s.FontText = text;
            }
        }
    }

    internal CanvasTextAlign TextAlign
    {
        get => _s.TextAlign;
        set => _s.TextAlign = value;
    }

    internal CanvasTextBaseline TextBaseline
    {
        get => _s.TextBaseline;
        set => _s.TextBaseline = value;
    }

    internal CanvasDirection Direction
    {
        get => _s.Direction;
        set => _s.Direction = value;
    }

    internal string LetterSpacing
    {
        get => _s.LetterSpacing;
        set
        {
            if (CanvasStyleValues.TryParseLength(value, _s.Font.SizePx, out _))
            {
                _s.LetterSpacing = Length(value);
            }
        }
    }

    internal string WordSpacing
    {
        get => _s.WordSpacing;
        set
        {
            if (CanvasStyleValues.TryParseLength(value, _s.Font.SizePx, out _))
            {
                _s.WordSpacing = Length(value);
            }
        }
    }

    // A spacing length reads back as it was written (trimmed), and font-relative units are resolved against the font in force when the text is drawn.
    private static string Length(string given) => given.Trim();

    private double SpacingPx(string spacing) => CanvasStyleValues.TryParseLength(spacing, _s.Font.SizePx, out double px) ? px : 0;

    internal CanvasFontKerning FontKerning
    {
        get => _s.FontKerning;
        set => _s.FontKerning = value;
    }

    internal CanvasFontStretch FontStretch
    {
        get => _s.FontStretch;
        set => _s.FontStretch = value;
    }

    internal CanvasFontVariantCaps FontVariantCaps
    {
        get => _s.FontVariantCaps;
        set => _s.FontVariantCaps = value;
    }

    internal CanvasTextRendering TextRendering
    {
        get => _s.TextRendering;
        set => _s.TextRendering = value;
    }

    // ---- gradients and patterns ----

    internal static CanvasGradient CreateLinearGradient(double x0, double y0, double x1, double y1) => CanvasGradient.Create(CanvasPaintKind.LinearGradient, [x0, y0, x1, y1]);

    internal static CanvasGradient CreateRadialGradient(double x0, double y0, double r0, double x1, double y1, double r1)
    {
        if (r0 < 0 || r1 < 0)
        {
            throw WebErrors.Dom("The radius provided (" + (r0 < 0 ? r0 : r1) + ") is negative.", "IndexSizeError");
        }

        return CanvasGradient.Create(CanvasPaintKind.RadialGradient, [x0, y0, r0, x1, y1, r1]);
    }

    internal static CanvasGradient CreateConicGradient(double startAngle, double x, double y) => CanvasGradient.Create(CanvasPaintKind.ConicGradient, [x, y, startAngle]);

    // The pixels a source gives, as a surface the caller must not keep: null when the source has none yet (an image still loading).
    internal static void CheckOriginClean(ICanvasBitmapOwner owner)
    {
        if (!owner.OriginClean)
        {
            throw WebErrors.Dom("The canvas holds cross-origin data.", "SecurityError");
        }
    }

    // Without an image loader of the document's own: an image of another origin taints unless it asks for CORS.
    private static bool IsOriginClean(HTMLImageElement image) => image.GetAttribute("crossorigin") is not null || image.Ctx.DocumentUrl is not { } document
        || !Uri.TryCreate(document, image.Src, out Uri? src) || src.Scheme is not ("http" or "https") || Fetch.Cors.OriginOf(src) == WebContext.OriginOf(document);

    // An img element's pixels, as many per CSS pixel as density says, and whether what they are drawn on may still be read. Both come from
    // the response of the request the element shows. Only when the document does not load images itself is the host asked for the element's
    // pixels, and the element's address for whether they are foreign.
    internal static ICanvasSurface? ImageSurface(ICanvasHost host, HTMLImageElement image, out bool originClean, out double density)
    {
        density = 1;
        if (image.Ctx.Images is not { } images)
        {
            originClean = IsOriginClean(image);
            return host.GetImage(image);
        }

        originClean = true;
        if (images.PictureOf(image.MNode) is not var (picture, pictureDensity))
        {
            return null;
        }

        originClean = !picture.Opaque;
        density = pictureDensity;
        return images.PixelsOf(picture, host);
    }

    private ICanvasSurface? SourceSurface(CanvasImageSource source, out bool originClean, out double density)
    {
        originClean = true;
        density = 1;
        switch (source.Index)
        {
            case 1:
                return _owner.CanvasHost is { } images ? ImageSurface(images, source.As1(), out originClean, out density) : null;
            case 3:
                return _owner.CanvasHost is { } frames ? source.As3().FrameSurface(frames, out originClean) : null;

            case 4:
                {
                    HTMLCanvasElement c = source.As4();
                    originClean = ((ICanvasBitmapOwner)c).OriginClean;
                    if (c.Width == 0 || c.Height == 0)
                    {
                        throw WebErrors.Dom("The image argument is a canvas element with a width or height of 0.", "InvalidStateError");
                    }

                    return c.Surface;
                }

            case 5:
                {
                    ImageBitmap b = source.As5();
                    originClean = b.OriginClean;
                    return b.Surface ?? throw WebErrors.Dom("The image source is detached.", "InvalidStateError");
                }

            case 6:
                {
                    OffscreenCanvas o = source.As6();
                    originClean = ((ICanvasBitmapOwner)o).OriginClean;
                    if (o.Width == 0 || o.Height == 0)
                    {
                        throw WebErrors.Dom("The image argument is a canvas with a width or height of 0.", "InvalidStateError");
                    }

                    return o.Surface;
                }

            default:
                return null;
        }
    }

    internal CanvasPattern? CreatePattern(CanvasImageSource image, string repetition)
    {
        bool rx, ry;
        switch (repetition ?? "")
        {
            case "" or "repeat":
                rx = ry = true;
                break;
            case "repeat-x":
                rx = true;
                ry = false;
                break;
            case "repeat-y":
                rx = false;
                ry = true;
                break;
            case "no-repeat":
                rx = ry = false;
                break;
            default:
                throw WebErrors.Dom("The provided type ('" + repetition + "') is not recognized.", "SyntaxError");
        }

        ICanvasSurface? src = SourceSurface(image, out bool originClean, out _);
        return src is null ? null : CanvasPattern.Create(src.Clone(), rx, ry, originClean);
    }

    // ---- state for operations ----

    // Text is not an image to script: its pictures are smoothed whatever imageSmoothingEnabled says.
    private CanvasDrawState MakeState(bool shadows, double pictureAlpha) => new()
    {
        Transform = _s.Transform,
        Clip = _s.Clip,
        GlobalAlpha = _s.GlobalAlpha * pictureAlpha,
        Composite = _s.Composite,
        ShadowColor = shadows ? _s.ShadowColor : CanvasColor.Transparent,
        ShadowOffsetX = shadows ? _s.ShadowOffsetX : 0,
        ShadowOffsetY = shadows ? _s.ShadowOffsetY : 0,
        ShadowBlur = shadows ? _s.ShadowBlur : 0,
    };

    private CanvasDrawState MakeState(bool shadows) => new()
    {
        Transform = _s.Transform,
        Clip = _s.Clip,
        GlobalAlpha = _s.GlobalAlpha,
        Composite = _s.Composite,
        ShadowColor = shadows ? _s.ShadowColor : CanvasColor.Transparent,
        ShadowOffsetX = shadows ? _s.ShadowOffsetX : 0,
        ShadowOffsetY = shadows ? _s.ShadowOffsetY : 0,
        ShadowBlur = shadows ? _s.ShadowBlur : 0,
        SmoothImages = _s.SmoothingEnabled,
        SmoothingQuality = (int)_s.SmoothingQuality,
    };

    private CanvasPaint PaintOf(object style) => style switch
    {
        CanvasColor c => CanvasPaint.FromColor(c),
        CanvasGradient g => g.ToPaint(),
        CanvasPattern p => new CanvasPaint { Kind = CanvasPaintKind.Pattern, Image = p.Image, RepeatX = p.RepeatX, RepeatY = p.RepeatY, PatternTransform = p.Transform, Smooth = _s.SmoothingEnabled },
        _ => CanvasPaint.FromColor(CanvasColor.Black),
    };

    private CanvasStrokeStyle StrokeOf() => new(_s.LineWidth, _s.LineCap, _s.LineJoin, _s.MiterLimit, _s.Dash, _s.DashOffset);

    private bool CanDraw(out ICanvasSurface surface)
    {
        surface = null!;
        if (Surface is not { } s || !_s.Transform.IsFinite || _s.Transform.Determinant == 0)
        {
            return false;
        }

        surface = s;
        return true;
    }

    // ---- rectangles ----

    private static CanvasShape RectShape(double x, double y, double w, double h) => new(
        [CanvasPathVerb.MoveTo, CanvasPathVerb.LineTo, CanvasPathVerb.LineTo, CanvasPathVerb.LineTo, CanvasPathVerb.Close],
        [x, y, x + w, y, x + w, y + h, x, y + h]);

    internal void ClearRect(double x, double y, double w, double h)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h) || w == 0 || h == 0 || !CanDraw(out ICanvasSurface s))
        {
            return;
        }

        s.Erase(RectShape(x, y, w, h), MakeState(false));
        _owner.BitmapChanged();
    }

    internal void FillRect(double x, double y, double w, double h)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h) || w == 0 || h == 0 || !CanDraw(out ICanvasSurface s))
        {
            return;
        }

        s.Fill(RectShape(x, y, w, h), CanvasFillRule.Nonzero, PaintOf(_s.FillObject), MakeState(true));
        _owner.BitmapChanged();
    }

    internal void StrokeRect(double x, double y, double w, double h)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h) || (w == 0 && h == 0) || !CanDraw(out ICanvasSurface s))
        {
            return;
        }

        s.Stroke(RectShape(x, y, w, h), StrokeOf(), PaintOf(_s.StrokeObject), MakeState(true));
        _owner.BitmapChanged();
    }

    // ---- the current default path ----

    internal void BeginPath() => _path.Clear();

    internal void ClosePath() => _path.ClosePath();

    internal void MoveTo(double x, double y) => _path.MoveTo(x, y, _s.Transform);

    internal void LineTo(double x, double y) => _path.LineTo(x, y, _s.Transform);

    internal void QuadraticCurveTo(double cpx, double cpy, double x, double y) => _path.QuadraticCurveTo(cpx, cpy, x, y, _s.Transform);

    internal void BezierCurveTo(double cp1x, double cp1y, double cp2x, double cp2y, double x, double y) => _path.BezierCurveTo(cp1x, cp1y, cp2x, cp2y, x, y, _s.Transform);

    internal void ArcTo(double x1, double y1, double x2, double y2, double radius) => _path.ArcTo(x1, y1, x2, y2, radius, _s.Transform);

    internal void Rect(double x, double y, double w, double h) => _path.Rect(x, y, w, h, _s.Transform);

    internal void RoundRect(double x, double y, double w, double h, Union<double, DOMPointInit, IReadOnlyList<Union<double, DOMPointInit>>> radii)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h))
        {
            return;
        }

        if (CanvasRadii.TryNormalize(radii, out (double X, double Y)[]? r))
        {
            _path.RoundRect(x, y, w, h, r!, _s.Transform);
        }
    }

    internal void Arc(double x, double y, double radius, double startAngle, double endAngle, bool counterclockwise) =>
        _path.Ellipse(x, y, radius, radius, 0, startAngle, endAngle, counterclockwise, _s.Transform);

    internal void Ellipse(double x, double y, double radiusX, double radiusY, double rotation, double startAngle, double endAngle, bool counterclockwise) =>
        _path.Ellipse(x, y, radiusX, radiusY, rotation, startAngle, endAngle, counterclockwise, _s.Transform);

    // The current default path as a user-space shape (it is kept in device space).
    private CanvasShape? DefaultPathInUserSpace() => _s.Transform.TryInvert(out CanvasTransform inv) ? _path.ToShape(inv) : null;

    internal void Fill(CanvasFillRule fillRule)
    {
        if (!CanDraw(out ICanvasSurface s) || DefaultPathInUserSpace() is not { } shape)
        {
            return;
        }

        s.Fill(shape, fillRule, PaintOf(_s.FillObject), MakeState(true));
        _owner.BitmapChanged();
    }

    internal void Fill(Path2D path, CanvasFillRule fillRule)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!CanDraw(out ICanvasSurface s))
        {
            return;
        }

        s.Fill(path.Data.ToShape(), fillRule, PaintOf(_s.FillObject), MakeState(true));
        _owner.BitmapChanged();
    }

    internal void Stroke()
    {
        if (!CanDraw(out ICanvasSurface s) || DefaultPathInUserSpace() is not { } shape)
        {
            return;
        }

        s.Stroke(shape, StrokeOf(), PaintOf(_s.StrokeObject), MakeState(true));
        _owner.BitmapChanged();
    }

    internal void Stroke(Path2D path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!CanDraw(out ICanvasSurface s))
        {
            return;
        }

        s.Stroke(path.Data.ToShape(), StrokeOf(), PaintOf(_s.StrokeObject), MakeState(true));
        _owner.BitmapChanged();
    }

    private void AddClip(CanvasShape deviceShape, CanvasFillRule rule) =>
        _s.Clip = [.. _s.Clip, new CanvasClip(deviceShape, rule)];

    internal void Clip(CanvasFillRule fillRule) => AddClip(_path.ToShape(), fillRule);

    internal void Clip(Path2D path, CanvasFillRule fillRule)
    {
        ArgumentNullException.ThrowIfNull(path);
        AddClip(path.Data.ToShape(_s.Transform), fillRule);
    }

    // HTML §4.12.5.1: the point is in canvas coordinates, not mapped through the current transformation matrix; the default path is kept in them.
    internal bool IsPointInPath(double x, double y, CanvasFillRule fillRule) =>
        double.IsFinite(x) && double.IsFinite(y) && CanvasPathData.Contains(_path.ToShape(), x, y, fillRule);

    internal bool IsPointInPath(Path2D path, double x, double y, CanvasFillRule fillRule)
    {
        ArgumentNullException.ThrowIfNull(path);
        return double.IsFinite(x) && double.IsFinite(y) && CanvasPathData.Contains(path.Data.ToShape(_s.Transform), x, y, fillRule);
    }

    internal bool IsPointInStroke(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !CanDraw(out ICanvasSurface s) || DefaultPathInUserSpace() is not { } shape)
        {
            return false;
        }

        return s.IsPointInStroke(shape, StrokeOf(), _s.Transform, x, y);
    }

    internal bool IsPointInStroke(Path2D path, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(path);
        return double.IsFinite(x) && double.IsFinite(y) && CanDraw(out ICanvasSurface s) && s.IsPointInStroke(path.Data.ToShape(), StrokeOf(), _s.Transform, x, y);
    }

    internal static void DrawFocusIfNeeded(Dom.Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
    }

    internal static void DrawFocusIfNeeded(Path2D path, Dom.Element element)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(element);
    }

    // ---- text ----

    private CanvasFont EffectiveFont()
    {
        CanvasFont f = _s.Font;
        if (_s.FontStretch != CanvasFontStretch.Normal)
        {
            f = f with { StretchPercent = _s.FontStretch switch { CanvasFontStretch.UltraCondensed => 50, CanvasFontStretch.ExtraCondensed => 62.5, CanvasFontStretch.Condensed => 75, CanvasFontStretch.SemiCondensed => 87.5, CanvasFontStretch.SemiExpanded => 112.5, CanvasFontStretch.Expanded => 125, CanvasFontStretch.ExtraExpanded => 150, CanvasFontStretch.UltraExpanded => 200, _ => 100 } };
        }

        if (_s.FontVariantCaps != CanvasFontVariantCaps.Normal)
        {
            f = f with { SmallCaps = true };
        }

        return f;
    }

    private bool IsRtl => _s.Direction == CanvasDirection.Rtl || (_s.Direction == CanvasDirection.Inherit && _owner.RightToLeft);

    private CanvasTextLayout? Layout(string text)
    {
        if (_owner.CanvasHost is not { } host)
        {
            return null;
        }

        // HTML §4.12.5.1: ASCII whitespace in the text becomes a space.
        string prepared = text;
        if (text.AsSpan().IndexOfAny("\t\n\f\r\v") >= 0)
        {
            prepared = text.Replace('\t', ' ').Replace('\n', ' ').Replace('\f', ' ').Replace('\r', ' ').Replace('\v', ' ');
        }

        var style = new CanvasTextStyle(IsRtl, SpacingPx(_s.LetterSpacing), SpacingPx(_s.WordSpacing), (int)_s.FontKerning, (int)_s.TextRendering, _s.Lang == "inherit" ? _owner.Language : _s.Lang);
        return host.LayoutText(prepared, EffectiveFont(), style);
    }

    // The glyph shape moved to where the text goes for the alignment and baseline, and where (x, y) is the anchor point.
    private (CanvasShape Shape, double AlignX, double BaselineY, double Width) Place(CanvasTextLayout lay, double x, double y, double? maxWidth)
    {
        double width = lay.Width;
        double scale = maxWidth is { } mw && width > mw ? mw / width : 1;
        double w = width * scale;
        bool rtl = IsRtl;
        double shift = _s.TextAlign switch
        {
            CanvasTextAlign.Left => 0,
            CanvasTextAlign.Right => -w,
            CanvasTextAlign.Center => -w / 2,
            CanvasTextAlign.Start => rtl ? -w : 0,
            _ => rtl ? 0 : -w,
        };
        double baselineOffset = BaselineOffset(lay);
        double by = y - baselineOffset;
        var m = new CanvasTransform(scale, 0, 0, 1, x + shift, by);
        return (lay.Shape.Transformed(m), shift, baselineOffset, w);
    }

    // Where the chosen baseline lies relative to the alphabetic one, y down.
    private double BaselineOffset(CanvasTextLayout lay) => _s.TextBaseline switch
    {
        CanvasTextBaseline.Top => -lay.EmAscent,
        CanvasTextBaseline.Hanging => lay.HangingBaseline,
        CanvasTextBaseline.Middle => (lay.EmDescent - lay.EmAscent) / 2,
        CanvasTextBaseline.Ideographic => lay.IdeographicBaseline,
        CanvasTextBaseline.Bottom => lay.EmDescent,
        _ => 0,
    };

    internal void FillText(string text, double x, double y, double? maxWidth)
    {
        ArgumentNullException.ThrowIfNull(text);
        DrawText(text, x, y, maxWidth, fill: true);
    }

    internal void StrokeText(string text, double x, double y, double? maxWidth)
    {
        ArgumentNullException.ThrowIfNull(text);
        DrawText(text, x, y, maxWidth, fill: false);
    }

    private void DrawText(string text, double x, double y, double? maxWidth, bool fill)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || (maxWidth is { } m && (double.IsNaN(m) || m <= 0)) || !CanDraw(out ICanvasSurface s) || Layout(text) is not { } lay || (lay.Shape.IsEmpty && lay.Pictures.Count == 0))
        {
            return;
        }

        var placed = Place(lay, x, y, maxWidth);
        if (!placed.Shape.IsEmpty)
        {
            if (fill)
            {
                s.Fill(placed.Shape, CanvasFillRule.Nonzero, PaintOf(_s.FillObject), MakeState(true));
            }
            else
            {
                s.Stroke(placed.Shape, StrokeOf(), PaintOf(_s.StrokeObject), MakeState(true));
            }
        }

        if (lay.Pictures.Count > 0)
        {
            DrawPictures(s, lay, x + placed.AlignX, y - placed.BaselineY, lay.Width > 0 ? placed.Width / lay.Width : 1, fill ? _s.FillObject : _s.StrokeObject);
        }

        _owner.BitmapChanged();
    }

    // Colour glyphs keep their own colours; of the text's paint they take the alpha, and fonts that ask for it the colour.
    private void DrawPictures(ICanvasSurface s, CanvasTextLayout lay, double originX, double originY, double squeeze, object style)
    {
        CanvasColor color = style as CanvasColor? ?? CanvasColor.Black;
        CanvasTransform t = _s.Transform;
        double scale = Math.Max(Math.Sqrt((t.A * t.A) + (t.B * t.B)), Math.Sqrt((t.C * t.C) + (t.D * t.D)));
        CanvasDrawState state = MakeState(true, color.A);
        foreach (CanvasTextPicture picture in lay.Pictures)
        {
            if (picture.Render(scale, color with { A = 1 }) is { } drawn)
            {
                CanvasRect to = drawn.Destination;
                s.DrawImage(drawn.Image, new CanvasRect(0, 0, drawn.Image.Width, drawn.Image.Height), new CanvasRect(originX + (to.X * squeeze), originY + to.Y, to.Width * squeeze, to.Height), state);
            }
        }
    }

    internal TextMetrics MeasureText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Layout(text) is not { } lay)
        {
            return TextMetrics.Create(new double[12]);
        }

        var placed = Place(lay, 0, 0, null);
        double b = placed.BaselineY; // offset of the textBaseline line from the alphabetic baseline, y down
        double left = 0, right = 0, asc = 0, desc = 0;
        bool inked = CanvasPathData.Bounds(placed.Shape, out double minX, out double minY, out double maxX, out double maxY);
        foreach (CanvasTextPicture picture in lay.Pictures)
        {
            CanvasRect box = picture.Bounds;
            double l = placed.AlignX + box.X, top = box.Y - placed.BaselineY;
            (minX, minY) = inked ? (Math.Min(minX, l), Math.Min(minY, top)) : (l, top);
            (maxX, maxY) = inked ? (Math.Max(maxX, l + box.Width), Math.Max(maxY, top + box.Height)) : (l + box.Width, top + box.Height);
            inked = true;
        }

        if (inked)
        {
            left = -minX;
            right = maxX;
            asc = -minY;
            desc = maxY;
        }

        double[] v =
        [
            placed.Width, left, right,
            lay.FontAscent + b, lay.FontDescent - b,
            asc, desc,
            lay.EmAscent + b, lay.EmDescent - b,
            b - lay.HangingBaseline, b, b - lay.IdeographicBaseline,
        ];
        return TextMetrics.Create(v);
    }

    // ---- images ----

    internal void DrawImage(CanvasImageSource image, double dx, double dy) => DrawImageCore(image, null, dx, dy, null, null);

    internal void DrawImage(CanvasImageSource image, double dx, double dy, double dw, double dh) => DrawImageCore(image, null, dx, dy, dw, dh);

    internal void DrawImage(CanvasImageSource image, double sx, double sy, double sw, double sh, double dx, double dy, double dw, double dh) =>
        DrawImageCore(image, new CanvasRect(sx, sy, sw, sh), dx, dy, dw, dh);

    private void DrawImageCore(CanvasImageSource image, CanvasRect? src, double dx, double dy, double? dw, double? dh)
    {
        ICanvasSurface? source = SourceSurface(image, out bool originClean, out double density);
        if (source is null || !CanDraw(out ICanvasSurface s))
        {
            return;
        }

        _owner.OriginClean &= originClean;

        if (!double.IsFinite(dx) || !double.IsFinite(dy) || (dw is { } w0 && !double.IsFinite(w0)) || (dh is { } h0 && !double.IsFinite(h0))
            || (src is { } sr && (!double.IsFinite(sr.X) || !double.IsFinite(sr.Y) || !double.IsFinite(sr.Width) || !double.IsFinite(sr.Height))))
        {
            return;
        }

        double sx = 0, sy = 0, sw = source.Width, sh = source.Height;
        if (src is { } r)
        {
            (sx, sy, sw, sh) = (r.X, r.Y, r.Width, r.Height);
        }

        // An image drawn at its own size takes its size in CSS pixels; a source rectangle is in the pixels of its bitmap (as Chrome has it).
        double dW = dw ?? sw / density, dH = dh ?? sh / density;
        if (sw == 0 || sh == 0 || dW == 0 || dH == 0)
        {
            return;
        }

        // Negative extents flip the rectangle: the origin moves to the other corner (HTML §4.12.5.1 drawImage step "normalize").
        double sxn = sw < 0 ? sx + sw : sx, syn = sh < 0 ? sy + sh : sy, swn = Math.Abs(sw), shn = Math.Abs(sh);
        double dxn = dW < 0 ? dx + dW : dx, dyn = dH < 0 ? dy + dH : dy, dwn = Math.Abs(dW), dhn = Math.Abs(dH);

        // The source rectangle is clipped to the image and the destination shrinks in proportion.
        double cx0 = Math.Max(sxn, 0), cy0 = Math.Max(syn, 0), cx1 = Math.Min(sxn + swn, source.Width), cy1 = Math.Min(syn + shn, source.Height);
        if (cx1 <= cx0 || cy1 <= cy0)
        {
            return;
        }

        double kx = dwn / swn, ky = dhn / shn;
        var srcRect = new CanvasRect(cx0, cy0, cx1 - cx0, cy1 - cy0);
        var dstRect = new CanvasRect(dxn + ((cx0 - sxn) * kx), dyn + ((cy0 - syn) * ky), (cx1 - cx0) * kx, (cy1 - cy0) * ky);
        // Drawing a canvas onto itself reads its own pixels as they were before the call.
        ICanvasSurface from = ReferenceEquals(source, s) ? source.Clone() : source;
        try
        {
            s.DrawImage(from, srcRect, dstRect, MakeState(true));
        }
        finally
        {
            if (!ReferenceEquals(from, source))
            {
                from.Dispose();
            }
        }

        _owner.BitmapChanged();
    }

    // ---- pixels ----

    private ImageData NewImageData(uint w, uint h, ImageDataSettings? settings, PredefinedColorSpace? inherit = null)
    {
        PredefinedColorSpace space = settings?.ColorSpace ?? inherit ?? _settings.ColorSpace;
        if ((long)w * h > ImageData.MaxPixels)
        {
            throw WebErrors.RangeError("The requested image data is too large.");
        }

        return (settings?.PixelFormat ?? ImageDataPixelFormat.RgbaUnorm8) == ImageDataPixelFormat.RgbaFloat16
            ? ImageData.CreateHalf(w, h, new Half[(long)w * h * 4], space)
            : ImageData.Create(w, h, new byte[(long)w * h * 4], space);
    }

    internal ImageData CreateImageData(int sw, int sh, ImageDataSettings? settings)
    {
        if (sw == 0 || sh == 0)
        {
            throw WebErrors.Dom("The source width and height must be nonzero.", "IndexSizeError");
        }

        return NewImageData((uint)Math.Abs((long)sw), (uint)Math.Abs((long)sh), settings);
    }

    internal ImageData CreateImageData(ImageData imageData)
    {
        ArgumentNullException.ThrowIfNull(imageData);
        return NewImageData(imageData.Width, imageData.Height, new ImageDataSettings { PixelFormat = imageData.PixelFormat }, imageData.ColorSpace);
    }

    internal ImageData GetImageData(int sx, int sy, int sw, int sh, ImageDataSettings? settings)
    {
        CheckOriginClean(_owner);
        if (sw == 0 || sh == 0)
        {
            throw WebErrors.Dom("The source width and height must be nonzero.", "IndexSizeError");
        }

        long x = sx, y = sy, w = sw, h = sh;
        if (w < 0)
        {
            x += w;
            w = -w;
        }

        if (h < 0)
        {
            y += h;
            h = -h;
        }

        ImageData data = NewImageData((uint)w, (uint)h, settings);
        if (Surface is { } surface)
        {
            if (data.Data.Is1)
            {
                surface.GetPixels((int)x, (int)y, (int)w, (int)h, data.Data.As1().Span);
            }
            else
            {
                byte[] bytes = new byte[w * h * 4];
                surface.GetPixels((int)x, (int)y, (int)w, (int)h, bytes);
                Span<Half> half = data.Data.As2().Span;
                for (int i = 0; i < bytes.Length; i++)
                {
                    half[i] = (Half)(bytes[i] / 255f);
                }
            }
        }

        return data;
    }

    internal void PutImageData(ImageData imageData, int dx, int dy) => PutImageData(imageData, dx, dy, 0, 0, (int)imageData.Width, (int)imageData.Height);

    internal void PutImageData(ImageData imageData, int dx, int dy, int dirtyX, int dirtyY, int dirtyWidth, int dirtyHeight)
    {
        ArgumentNullException.ThrowIfNull(imageData);
        long w = imageData.Width, h = imageData.Height;
        long rx = dirtyX, ry = dirtyY, rw = dirtyWidth, rh = dirtyHeight;
        if (rw < 0)
        {
            rx += rw;
            rw = -rw;
        }

        if (rh < 0)
        {
            ry += rh;
            rh = -rh;
        }

        long x0 = Math.Max(rx, 0), y0 = Math.Max(ry, 0), x1 = Math.Min(rx + rw, w), y1 = Math.Min(ry + rh, h);
        if (x1 <= x0 || y1 <= y0 || Surface is not { } surface)
        {
            return;
        }

        int cw = (int)(x1 - x0), ch = (int)(y1 - y0);
        byte[] rows = new byte[(long)cw * ch * 4];
        for (int row = 0; row < ch; row++)
        {
            long srcIndex = (((y0 + row) * w) + x0) * 4;
            Span<byte> dst = rows.AsSpan(row * cw * 4, cw * 4);
            if (imageData.Data.Is1)
            {
                imageData.Data.As1().Span.Slice((int)srcIndex, cw * 4).CopyTo(dst);
            }
            else
            {
                ReadOnlySpan<Half> src = imageData.Data.As2().Span.Slice((int)srcIndex, cw * 4);
                for (int i = 0; i < dst.Length; i++)
                {
                    dst[i] = (byte)Math.Clamp((int)Math.Round((float)src[i] * 255f), 0, 255);
                }
            }
        }

        surface.PutPixels(dx + (int)x0, dy + (int)y0, cw, ch, rows);
        _owner.BitmapChanged();
    }
}
