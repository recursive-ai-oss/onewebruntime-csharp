// The SVG element interfaces (SVG 2 §4 "SVG DOM"): creation by name, the members every SVG element has, and each interface's reflected
// attributes. Geometry (bounding boxes, matrices, path length, text metrics) is in SvgGeometry.cs.
using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Html;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;
using OneFocus = RecursiveAI.OneHtml.Events.Focus;

namespace RecursiveAI.OneWebRuntime.Svg;

/// <summary>Makes the object for an element in the SVG namespace: the interface of its local name (SVG 2 §4.? "the element interfaces"), or <see cref="SVGElement"/> for a name without an interface here.</summary>
internal static class SvgFactory
{
    public static Element Create(MutableNode n) => n.LocalName switch
    {
        "a" => SVGAElement.New(),
        "circle" => SVGCircleElement.New(),
        "defs" => SVGDefsElement.New(),
        "desc" => SVGDescElement.New(),
        "ellipse" => SVGEllipseElement.New(),
        "foreignObject" => SVGForeignObjectElement.New(),
        "g" => SVGGElement.New(),
        "image" => SVGImageElement.New(),
        "line" => SVGLineElement.New(),
        "linearGradient" => SVGLinearGradientElement.New(),
        "marker" => SVGMarkerElement.New(),
        "metadata" => SVGMetadataElement.New(),
        "path" => SVGPathElement.New(),
        "clipPath" => SVGClipPathElement.New(),
        "mask" => SVGMaskElement.New(),
        "pattern" => SVGPatternElement.New(),
        "polygon" => SVGPolygonElement.New(),
        "polyline" => SVGPolylineElement.New(),
        "radialGradient" => SVGRadialGradientElement.New(),
        "rect" => SVGRectElement.New(),
        "script" => SVGScriptElement.New(),
        "stop" => SVGStopElement.New(),
        "style" => SVGStyleElement.New(),
        "svg" => SVGSVGElement.New(),
        "switch" => SVGSwitchElement.New(),
        "symbol" => SVGSymbolElement.New(),
        "text" => SVGTextElement.New(),
        "textPath" => SVGTextPathElement.New(),
        "title" => SVGTitleElement.New(),
        "tspan" => SVGTSpanElement.New(),
        "use" => SVGUseElement.New(),
        "view" => SVGViewElement.New(),
        _ => SVGElement.New(),
    };
}

public partial class SVGElement
{
    private Dictionary<string, object>? _animated;
    private CSSStyleProperties? _inlineStyle;
    private DomStringMapImpl? _dataset;
    private string? _nonce;
    private string? _nonceAttribute;

    internal static SVGElement New() => new();

    /// <summary>The animated attribute object for <paramref name="attribute"/>, made once: each accessor returns the same object every time ([SameObject]).</summary>
    internal T Animated<T>(string attribute, Func<T> make) where T : class
    {
        _animated ??= new Dictionary<string, object>(StringComparer.Ordinal);
        if (!_animated.TryGetValue(attribute, out object? value))
        {
            _animated[attribute] = value = make();
        }

        return (T)value;
    }

    internal SVGAnimatedLength AnimLength(string attribute, string? fallback = "0", char axis = 'd') =>
        Animated(attribute, () => new SVGAnimatedLength(this, attribute, fallback, axis));

    internal SVGAnimatedString AnimString(string attribute, bool href = false) => Animated(attribute, () => new SVGAnimatedString(this, attribute, href));

    internal SVGAnimatedRect AnimRect(string attribute) => Animated(attribute, () => new SVGAnimatedRect(this, attribute));

    internal SVGAnimatedPreserveAspectRatio AnimAspect() => Animated("preserveAspectRatio", () => new SVGAnimatedPreserveAspectRatio(this, "preserveAspectRatio"));

    internal SVGAnimatedTransformList AnimTransform(string attribute) => Animated(attribute, () => new SVGAnimatedTransformList(this, attribute));

    internal SVGAnimatedEnumeration AnimEnum(string attribute, string[] keywords, ushort fallback) =>
        Animated(attribute, () => new SVGAnimatedEnumeration(this, attribute, keywords, fallback));

    internal SVGAnimatedLengthList AnimLengthList(string attribute, char axis) => Animated(attribute, () => new SVGAnimatedLengthList(this, attribute, axis));

    internal SVGStringList StringList(string attribute, bool comma) => Animated(attribute, () => new SVGStringList(this, attribute, comma, readOnly: false));

    /// <summary>The nearest <c>svg</c> ancestor, or null for the outermost <c>svg</c> and for an element outside an <c>svg</c>.</summary>
    private SVGSVGElement? NearestSvgAncestor()
    {
        for (Node? n = ParentNode; n is SVGElement; n = n.ParentNode)
        {
            if (n is SVGSVGElement s)
            {
                return s;
            }
        }

        return null;
    }

    /// <summary>Implements <c>ownerSVGElement</c> (SVG 2 §4.? SVGElement): the nearest ancestor <c>svg</c> element, null for the outermost.</summary>
    public virtual partial SVGSVGElement? OwnerSVGElement => NearestSvgAncestor();

    /// <summary>Implements <c>viewportElement</c>: the element that establishes the viewport, the nearest ancestor <c>svg</c>.</summary>
    public virtual partial SVGElement? ViewportElement => NearestSvgAncestor();

    /// <summary>Implements <c>dataset</c> (HTML §3.2.6.6 <c>HTMLOrSVGElement</c>): one map per element.</summary>
    public virtual partial Html.DOMStringMap Dataset => _dataset ??= new DomStringMapImpl(this);

    /// <summary>Implements <c>nonce</c> with nonce hiding, as for HTML elements.</summary>
    public virtual partial string Nonce
    {
        get => _nonce is { } n && string.Equals(_nonceAttribute, GetAttribute("nonce"), StringComparison.Ordinal) ? n : GetAttribute("nonce") ?? string.Empty;
        set
        {
            _nonce = value;
            _nonceAttribute = GetAttribute("nonce");
        }
    }

    internal void HideNonce()
    {
        string nonce = Nonce;
        SetAttribute("nonce", string.Empty);
        _nonce = nonce;
        _nonceAttribute = string.Empty;
    }

    /// <summary>Implements <c>tabIndex</c>: the parsed attribute, else -1 (an SVG element is not focusable unless it has one).</summary>
    protected virtual partial int TabIndexCore
    {
        get => Reflect.ParseInteger(GetAttribute("tabindex")) is { } p && p >= int.MinValue && p <= int.MaxValue ? (int)p : -1;
        set => SetAttribute("tabindex", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Implements <c>style</c> (CSSOM §6.6.3): a declaration block over the <c>style</c> attribute, the same object each time.</summary>
    public virtual partial CSSStyleProperties Style => _inlineStyle ??= new CSSStyleProperties(new InlineBacking(this));

    /// <summary>Implements <c>focus(options)</c> (HTML §6.6.4): focuses an element that has a <c>tabindex</c>; any other SVG element is not focusable and nothing happens.</summary>
    public virtual partial void Focus(FocusOptions? options)
    {
        if (HasAttribute("tabindex") && Ctx.InputLayout is { } input)
        {
            input.Focus(MNode, options?.PreventScroll ?? false, options?.FocusVisible);
        }
    }

    /// <summary>Implements <c>blur()</c>.</summary>
    public virtual partial void Blur()
    {
        if (OneFocus.FocusedElement(Ctx.Document) == MNode)
        {
            if (Ctx.InputLayout is { } input)
            {
                input.Blur();
            }
            else
            {
                OneFocus.Unfocus(MNode, Ctx.HighResNow, Ctx.EventHooks);
            }
        }
    }
}

public partial class SVGGraphicsElement
{
    internal static new SVGGraphicsElement New() => new();

    /// <summary>Implements <c>transform</c>.</summary>
    public virtual partial SVGAnimatedTransformList Transform => AnimTransform("transform");

    /// <summary>Implements <c>requiredExtensions</c> (SVG 2 §5.? conditional processing).</summary>
    public virtual partial SVGStringList RequiredExtensions => StringList("requiredExtensions", comma: false);

    /// <summary>Implements <c>systemLanguage</c>.</summary>
    public virtual partial SVGStringList SystemLanguage => StringList("systemLanguage", comma: true);

    /// <summary>
    /// Implements <c>getBBox(options)</c> (SVG 2 §8.? "bounding boxes"): the object bounding box in the element's own user space, without its
    /// <c>transform</c>. <c>stroke: true</c> widens it by half the stroke width; markers and clipping are not part of it. An element without
    /// geometry (not rendered, an empty group) gives an all-zero rectangle.
    /// </summary>
    public virtual partial DOMRect GetBBox(SVGBoundingBoxOptions? options)
    {
        SvgBox box = SvgGeometry.ObjectBox(this);
        if (!box.Valid)
        {
            return new DOMRect(0, 0, 0, 0);
        }

        if (options?.Stroke == true && SvgGeometry.StrokeWidth(this) is var sw and > 0)
        {
            box = SvgBox.FromEdges(box.X - (sw / 2), box.Y - (sw / 2), box.Right + (sw / 2), box.Bottom + (sw / 2));
        }

        return new DOMRect(box.X, box.Y, box.W, box.H);
    }

    /// <summary>Implements <c>getCTM()</c>: the matrix from the element's user space to the nearest viewport's, null when the element is not in an <c>svg</c> tree.</summary>
    public virtual partial DOMMatrix? GetCTM() => SvgGeometry.Ctm(this)?.ToDomMatrix();

    /// <summary>Implements <c>getScreenCTM()</c>: the matrix from the element's user space to the page's client coordinates, null when the element is not rendered.</summary>
    public virtual partial DOMMatrix? GetScreenCTM() => SvgGeometry.ScreenCtm(this)?.ToDomMatrix();
}

public partial class SVGGeometryElement
{
    internal static new SVGGeometryElement New() => new();

    /// <summary>Implements <c>pathLength</c>.</summary>
    public virtual partial SVGAnimatedNumber PathLength => Animated("pathLength", () => new SVGAnimatedNumber(this, "pathLength", 0));

    private bool UsesEvenOdd => SvgGeometry.Computed(this, "fill-rule") == "evenodd";

    /// <summary>Implements <c>isPointInFill(point)</c> (SVG 2 §9.? geometry methods): whether the point, in the element's user space, is inside the shape by <c>fill-rule</c>.</summary>
    public virtual partial bool IsPointInFill(DOMPointInit? point)
    {
        // A shape with no area (a line, a single point) has no fill to be inside of, even though its points lie on its own edge.
        if (SvgGeometry.ShapeOf(this) is not { } shape || !SvgGeometry.Flatten(shape, 2).Exists(p => p.Points.Count >= 3))
        {
            return false;
        }

        return CanvasPathData.Contains(shape, point?.X ?? 0, point?.Y ?? 0, UsesEvenOdd ? CanvasFillRule.Evenodd : CanvasFillRule.Nonzero);
    }

    /// <summary>Implements <c>isPointInStroke(point)</c>: whether the point is within half the stroke width of the outline. Line caps and joins are not modelled.</summary>
    public virtual partial bool IsPointInStroke(DOMPointInit? point)
    {
        if (SvgGeometry.ShapeOf(this) is not { } shape)
        {
            return false;
        }

        double width = SvgGeometry.StrokeWidth(this);
        return width > 0 && SvgGeometry.DistanceToOutline(shape, point?.X ?? 0, point?.Y ?? 0) <= width / 2;
    }

    /// <summary>Implements <c>getTotalLength()</c>: the length of the outline in user units (the <c>pathLength</c> attribute does not scale it).</summary>
    public virtual partial float GetTotalLength() => SvgGeometry.ShapeOf(this) is { } shape ? (float)SvgGeometry.Length(shape, shape.Verbs.Length > 6 ? 200 : 2048) : 0;

    /// <summary>Implements <c>getPointAtLength(distance)</c>: the point that far along the outline, clamped to its ends.</summary>
    public virtual partial DOMPoint GetPointAtLength(float distance)
    {
        if (SvgGeometry.ShapeOf(this) is not { } shape)
        {
            return new DOMPoint(0, 0);
        }

        (double x, double y) = SvgGeometry.PointAt(shape, distance);
        return new DOMPoint(x, y);
    }
}

public partial class SVGGElement { internal static new SVGGElement New() => new(); }

public partial class SVGDefsElement { internal static new SVGDefsElement New() => new(); }

public partial class SVGDescElement { internal static new SVGDescElement New() => new(); }

public partial class SVGTitleElement { internal static new SVGTitleElement New() => new(); }

public partial class SVGMetadataElement { internal static new SVGMetadataElement New() => new(); }

public partial class SVGSwitchElement { internal static new SVGSwitchElement New() => new(); }

public partial class SVGTSpanElement { internal static new SVGTSpanElement New() => new(); }

public partial class SVGTextElement { internal static new SVGTextElement New() => new(); }

public partial class SVGViewElement
{
    internal static new SVGViewElement New() => new();

    /// <summary>Implements <c>viewBox</c>.</summary>
    public virtual partial SVGAnimatedRect ViewBox => AnimRect("viewBox");

    /// <summary>Implements <c>preserveAspectRatio</c>.</summary>
    public virtual partial SVGAnimatedPreserveAspectRatio PreserveAspectRatio => AnimAspect();
}

public partial class SVGSymbolElement
{
    internal static new SVGSymbolElement New() => new();

    /// <summary>Implements <c>viewBox</c>.</summary>
    public virtual partial SVGAnimatedRect ViewBox => AnimRect("viewBox");

    /// <summary>Implements <c>preserveAspectRatio</c>.</summary>
    public virtual partial SVGAnimatedPreserveAspectRatio PreserveAspectRatio => AnimAspect();
}

public partial class SVGRectElement
{
    internal static new SVGRectElement New() => new();

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial SVGAnimatedLength X => AnimLength("x", "0", 'x');

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial SVGAnimatedLength Y => AnimLength("y", "0", 'y');

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial SVGAnimatedLength Width => AnimLength("width", "0", 'x');

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial SVGAnimatedLength Height => AnimLength("height", "0", 'y');

    /// <summary>Implements <c>rx</c>.</summary>
    public virtual partial SVGAnimatedLength Rx => AnimLength("rx", "0", 'x');

    /// <summary>Implements <c>ry</c>.</summary>
    public virtual partial SVGAnimatedLength Ry => AnimLength("ry", "0", 'y');
}

public partial class SVGCircleElement
{
    internal static new SVGCircleElement New() => new();

    /// <summary>Implements <c>cx</c>.</summary>
    public virtual partial SVGAnimatedLength Cx => AnimLength("cx", "0", 'x');

    /// <summary>Implements <c>cy</c>.</summary>
    public virtual partial SVGAnimatedLength Cy => AnimLength("cy", "0", 'y');

    /// <summary>Implements <c>r</c>.</summary>
    public virtual partial SVGAnimatedLength R => AnimLength("r", "0", 'd');
}

public partial class SVGEllipseElement
{
    internal static new SVGEllipseElement New() => new();

    /// <summary>Implements <c>cx</c>.</summary>
    public virtual partial SVGAnimatedLength Cx => AnimLength("cx", "0", 'x');

    /// <summary>Implements <c>cy</c>.</summary>
    public virtual partial SVGAnimatedLength Cy => AnimLength("cy", "0", 'y');

    /// <summary>Implements <c>rx</c>.</summary>
    public virtual partial SVGAnimatedLength Rx => AnimLength("rx", "0", 'x');

    /// <summary>Implements <c>ry</c>.</summary>
    public virtual partial SVGAnimatedLength Ry => AnimLength("ry", "0", 'y');
}

public partial class SVGLineElement
{
    internal static new SVGLineElement New() => new();

    /// <summary>Implements <c>x1</c>.</summary>
    public virtual partial SVGAnimatedLength X1 => AnimLength("x1", "0", 'x');

    /// <summary>Implements <c>y1</c>.</summary>
    public virtual partial SVGAnimatedLength Y1 => AnimLength("y1", "0", 'y');

    /// <summary>Implements <c>x2</c>.</summary>
    public virtual partial SVGAnimatedLength X2 => AnimLength("x2", "0", 'x');

    /// <summary>Implements <c>y2</c>.</summary>
    public virtual partial SVGAnimatedLength Y2 => AnimLength("y2", "0", 'y');
}

public partial class SVGPolylineElement
{
    internal static new SVGPolylineElement New() => new();

    /// <summary>Implements <c>points</c>.</summary>
    public virtual partial SVGPointList Points => Animated("points", () => new SVGPointList(this, "points", readOnly: false));

    /// <summary>Implements <c>animatedPoints</c>: the points, read only (nothing animates them).</summary>
    public virtual partial SVGPointList AnimatedPoints => Animated("points#anim", () => new SVGPointList(this, "points", readOnly: true));
}

public partial class SVGPolygonElement
{
    internal static new SVGPolygonElement New() => new();

    /// <summary>Implements <c>points</c>.</summary>
    public virtual partial SVGPointList Points => Animated("points", () => new SVGPointList(this, "points", readOnly: false));

    /// <summary>Implements <c>animatedPoints</c>: the points, read only (nothing animates them).</summary>
    public virtual partial SVGPointList AnimatedPoints => Animated("points#anim", () => new SVGPointList(this, "points", readOnly: true));
}

public partial class SVGImageElement
{
    internal static new SVGImageElement New() => new();

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial SVGAnimatedLength X => AnimLength("x", "0", 'x');

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial SVGAnimatedLength Y => AnimLength("y", "0", 'y');

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial SVGAnimatedLength Width => AnimLength("width", "0", 'x');

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial SVGAnimatedLength Height => AnimLength("height", "0", 'y');

    /// <summary>Implements <c>preserveAspectRatio</c>.</summary>
    public virtual partial SVGAnimatedPreserveAspectRatio PreserveAspectRatio => AnimAspect();

    /// <summary>Implements <c>crossOrigin</c>.</summary>
    public virtual partial string? CrossOrigin
    {
        get => Reflect.GetStringOrNull(this, "crossorigin");
        set => Reflect.SetStringOrNull(this, "crossorigin", value);
    }

    /// <summary>Implements <c>referrerPolicy</c>.</summary>
    public virtual partial string ReferrerPolicy
    {
        get => Reflect.GetString(this, "referrerpolicy");
        set => Reflect.SetString(this, "referrerpolicy", value);
    }

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial SVGAnimatedString Href => AnimString("href", href: true);
}

public partial class SVGForeignObjectElement
{
    internal static new SVGForeignObjectElement New() => new();

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial SVGAnimatedLength X => AnimLength("x", "0", 'x');

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial SVGAnimatedLength Y => AnimLength("y", "0", 'y');

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial SVGAnimatedLength Width => AnimLength("width", "0", 'x');

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial SVGAnimatedLength Height => AnimLength("height", "0", 'y');
}

public partial class SVGUseElement
{
    internal static new SVGUseElement New() => new();

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial SVGAnimatedLength X => AnimLength("x", "0", 'x');

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial SVGAnimatedLength Y => AnimLength("y", "0", 'y');

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial SVGAnimatedLength Width => AnimLength("width", "0", 'x');

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial SVGAnimatedLength Height => AnimLength("height", "0", 'y');

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial SVGAnimatedString Href => AnimString("href", href: true);
}

public partial class SVGAElement
{
    internal static new SVGAElement New() => new();

    /// <summary>Implements <c>target</c>.</summary>
    public virtual partial SVGAnimatedString Target => AnimString("target");

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial SVGAnimatedString Href => AnimString("href", href: true);
}

public partial class SVGScriptElement
{
    internal static new SVGScriptElement New() => new();

    /// <summary>Implements <c>type</c>.</summary>
    public virtual partial string Type
    {
        get => Reflect.GetString(this, "type");
        set => Reflect.SetString(this, "type", value);
    }

    /// <summary>Implements <c>crossOrigin</c>.</summary>
    public virtual partial string? CrossOrigin
    {
        get => Reflect.GetStringOrNull(this, "crossorigin");
        set => Reflect.SetStringOrNull(this, "crossorigin", value);
    }

    /// <summary>Implements <c>referrerPolicy</c>.</summary>
    public virtual partial string ReferrerPolicy
    {
        get => Reflect.GetString(this, "referrerpolicy");
        set => Reflect.SetString(this, "referrerpolicy", value);
    }

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial SVGAnimatedString Href => AnimString("href", href: true);
}

public partial class SVGStyleElement
{
    internal static new SVGStyleElement New() => new();

    /// <summary>Implements <c>type</c>.</summary>
    public virtual partial string Type
    {
        get => Reflect.GetString(this, "type");
        set => Reflect.SetString(this, "type", value);
    }

    /// <summary>Implements <c>media</c>.</summary>
    public virtual partial string Media
    {
        get => Reflect.GetString(this, "media");
        set => Reflect.SetString(this, "media", value);
    }

    /// <summary>Implements <c>title</c>.</summary>
    public virtual partial string Title
    {
        get => Reflect.GetString(this, "title");
        set => Reflect.SetString(this, "title", value);
    }

    /// <summary>Implements <c>disabled</c>: whether the element's sheet is disabled; false without a sheet.</summary>
    public virtual partial bool Disabled
    {
        get => Sheet?.Disabled ?? false;
        set
        {
            if (Sheet is { } sheet)
            {
                sheet.Disabled = value;
            }
        }
    }

    /// <summary>Implements <c>sheet</c>: the element's style sheet, null when it is not connected.</summary>
    public virtual partial CSSStyleSheet? Sheet => Ctx.Styles.SheetOf(MNode);
}

public partial class SVGStopElement
{
    internal static new SVGStopElement New() => new();

    /// <summary>Implements <c>offset</c>.</summary>
    public virtual partial SVGAnimatedNumber Offset => Animated("offset", () => new SVGAnimatedNumber(this, "offset", 0));
}

public partial class SVGLinearGradientElement
{
    internal static new SVGLinearGradientElement New() => new();

    /// <summary>Implements <c>x1</c>.</summary>
    public virtual partial SVGAnimatedLength X1 => AnimLength("x1", "0%", 'x');

    /// <summary>Implements <c>y1</c>.</summary>
    public virtual partial SVGAnimatedLength Y1 => AnimLength("y1", "0%", 'y');

    /// <summary>Implements <c>x2</c>.</summary>
    public virtual partial SVGAnimatedLength X2 => AnimLength("x2", "100%", 'x');

    /// <summary>Implements <c>y2</c>.</summary>
    public virtual partial SVGAnimatedLength Y2 => AnimLength("y2", "0%", 'y');
}

public partial class SVGRadialGradientElement
{
    internal static new SVGRadialGradientElement New() => new();

    /// <summary>Implements <c>cx</c>.</summary>
    public virtual partial SVGAnimatedLength Cx => AnimLength("cx", "50%", 'x');

    /// <summary>Implements <c>cy</c>.</summary>
    public virtual partial SVGAnimatedLength Cy => AnimLength("cy", "50%", 'y');

    /// <summary>Implements <c>r</c>.</summary>
    public virtual partial SVGAnimatedLength R => AnimLength("r", "50%", 'd');

    /// <summary>Implements <c>fx</c>.</summary>
    public virtual partial SVGAnimatedLength Fx => AnimLength("fx", "50%", 'x');

    /// <summary>Implements <c>fy</c>.</summary>
    public virtual partial SVGAnimatedLength Fy => AnimLength("fy", "50%", 'y');

    /// <summary>Implements <c>fr</c>.</summary>
    public virtual partial SVGAnimatedLength Fr => AnimLength("fr", "0%", 'd');
}

public partial class SVGGradientElement
{
    /// <summary>Implements <c>gradientUnits</c>.</summary>
    public virtual partial SVGAnimatedEnumeration GradientUnits => AnimEnum("gradientUnits", ["userSpaceOnUse", "objectBoundingBox"], SVGUnitTypes.SvgUnitTypeObjectboundingbox);

    /// <summary>Implements <c>gradientTransform</c>.</summary>
    public virtual partial SVGAnimatedTransformList GradientTransform => AnimTransform("gradientTransform");

    /// <summary>Implements <c>spreadMethod</c>.</summary>
    public virtual partial SVGAnimatedEnumeration SpreadMethod => AnimEnum("spreadMethod", ["pad", "reflect", "repeat"], SvgSpreadmethodPad);

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial SVGAnimatedString Href => AnimString("href", href: true);
}

public partial class SVGPatternElement
{
    internal static new SVGPatternElement New() => new();

    /// <summary>Implements <c>patternUnits</c>.</summary>
    public virtual partial SVGAnimatedEnumeration PatternUnits => AnimEnum("patternUnits", ["userSpaceOnUse", "objectBoundingBox"], SVGUnitTypes.SvgUnitTypeObjectboundingbox);

    /// <summary>Implements <c>patternContentUnits</c>.</summary>
    public virtual partial SVGAnimatedEnumeration PatternContentUnits => AnimEnum("patternContentUnits", ["userSpaceOnUse", "objectBoundingBox"], SVGUnitTypes.SvgUnitTypeUserspaceonuse);

    /// <summary>Implements <c>patternTransform</c>.</summary>
    public virtual partial SVGAnimatedTransformList PatternTransform => AnimTransform("patternTransform");

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial SVGAnimatedLength X => AnimLength("x", "0", 'x');

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial SVGAnimatedLength Y => AnimLength("y", "0", 'y');

    /// <summary>Implements <c>width</c>.</summary>
    public virtual partial SVGAnimatedLength Width => AnimLength("width", "0", 'x');

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial SVGAnimatedLength Height => AnimLength("height", "0", 'y');

    /// <summary>Implements <c>viewBox</c>.</summary>
    public virtual partial SVGAnimatedRect ViewBox => AnimRect("viewBox");

    /// <summary>Implements <c>preserveAspectRatio</c>.</summary>
    public virtual partial SVGAnimatedPreserveAspectRatio PreserveAspectRatio => AnimAspect();

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial SVGAnimatedString Href => AnimString("href", href: true);
}

public partial class SVGMarkerElement
{
    internal static new SVGMarkerElement New() => new();

    /// <summary>Implements <c>refX</c>.</summary>
    public virtual partial SVGAnimatedLength RefX => AnimLength("refX", "0", 'x');

    /// <summary>Implements <c>refY</c>.</summary>
    public virtual partial SVGAnimatedLength RefY => AnimLength("refY", "0", 'y');

    /// <summary>Implements <c>markerUnits</c>.</summary>
    public virtual partial SVGAnimatedEnumeration MarkerUnits => AnimEnum("markerUnits", ["userSpaceOnUse", "strokeWidth"], SvgMarkerunitsStrokewidth);

    /// <summary>Implements <c>markerWidth</c>.</summary>
    public virtual partial SVGAnimatedLength MarkerWidth => AnimLength("markerWidth", "3", 'x');

    /// <summary>Implements <c>markerHeight</c>.</summary>
    public virtual partial SVGAnimatedLength MarkerHeight => AnimLength("markerHeight", "3", 'y');

    /// <summary>Implements <c>orientAngle</c>.</summary>
    public virtual partial SVGAnimatedAngle OrientAngle => Animated("orient", () => new SVGAnimatedAngle(this, "orient"));

    /// <summary>Implements <c>orient</c>.</summary>
    public virtual partial string Orient
    {
        get => Reflect.GetString(this, "orient");
        set => Reflect.SetString(this, "orient", value);
    }

    /// <summary>Implements <c>viewBox</c>.</summary>
    public virtual partial SVGAnimatedRect ViewBox => AnimRect("viewBox");

    /// <summary>Implements <c>preserveAspectRatio</c>.</summary>
    public virtual partial SVGAnimatedPreserveAspectRatio PreserveAspectRatio => AnimAspect();

    /// <summary>Implements <c>setOrientToAuto()</c>.</summary>
    public virtual partial void SetOrientToAuto() => SetAttribute("orient", "auto");

    /// <summary>Implements <c>setOrientToAngle(angle)</c>.</summary>
    public virtual partial void SetOrientToAngle(SVGAngle angle) => SetAttribute("orient", angle.ValueAsString);
}

public partial class SVGTextContentElement
{
    /// <summary>Implements <c>textLength</c>.</summary>
    public virtual partial SVGAnimatedLength TextLength => AnimLength("textLength", "0", 'x');

    /// <summary>Implements <c>lengthAdjust</c>.</summary>
    public virtual partial SVGAnimatedEnumeration LengthAdjust => AnimEnum("lengthAdjust", ["spacing", "spacingAndGlyphs"], LengthadjustSpacing);

    private string RunText => SvgGeometry.TextOf(this);

    // The characters are the UTF-16 units of the text as drawn on one line; one text run in one font, so each position follows from the
    // width of the prefix before it.
    private double PrefixWidth(int count) => count <= 0 ? 0 : SvgGeometry.Measure(this, RunText[..Math.Min(count, RunText.Length)]).Width;

    private void CheckChar(uint index)
    {
        if (index >= RunText.Length)
        {
            throw new DomException("The character index " + index + " is out of range.", "IndexSizeError");
        }
    }

    /// <summary>Implements <c>getNumberOfChars()</c>.</summary>
    public virtual partial int GetNumberOfChars() => RunText.Length;

    /// <summary>Implements <c>getComputedTextLength()</c>: the advance of the text in user units.</summary>
    public virtual partial float GetComputedTextLength() => RunText.Length == 0 ? 0 : (float)SvgGeometry.Measure(this, RunText).Width;

    /// <summary>Implements <c>getSubStringLength(charnum, nchars)</c>.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> when <paramref name="charnum"/> is past the last character.</exception>
    public virtual partial float GetSubStringLength(uint charnum, uint nchars)
    {
        CheckChar(charnum);
        int end = (int)Math.Min((long)charnum + nchars, RunText.Length);
        return (float)(PrefixWidth(end) - PrefixWidth((int)charnum));
    }

    /// <summary>Implements <c>getStartPositionOfChar(charnum)</c>.</summary>
    public virtual partial DOMPoint GetStartPositionOfChar(uint charnum)
    {
        CheckChar(charnum);
        (double x, double y) = SvgGeometry.TextOrigin(this, PrefixWidth(RunText.Length));
        return new DOMPoint(x + PrefixWidth((int)charnum), y);
    }

    /// <summary>Implements <c>getEndPositionOfChar(charnum)</c>.</summary>
    public virtual partial DOMPoint GetEndPositionOfChar(uint charnum)
    {
        CheckChar(charnum);
        (double x, double y) = SvgGeometry.TextOrigin(this, PrefixWidth(RunText.Length));
        return new DOMPoint(x + PrefixWidth((int)charnum + 1), y);
    }

    /// <summary>Implements <c>getExtentOfChar(charnum)</c>: the cell of the character, from the font's ascent to its descent.</summary>
    public virtual partial DOMRect GetExtentOfChar(uint charnum)
    {
        CheckChar(charnum);
        (double w, double asc, double desc) = SvgGeometry.Measure(this, RunText);
        (double x, double y) = SvgGeometry.TextOrigin(this, w);
        double start = PrefixWidth((int)charnum), end = PrefixWidth((int)charnum + 1);
        return new DOMRect(x + start, y - asc, end - start, asc + desc);
    }

    /// <summary>Implements <c>getRotationOfChar(charnum)</c>: 0, as no rotation is applied to characters.</summary>
    public virtual partial float GetRotationOfChar(uint charnum)
    {
        CheckChar(charnum);
        return 0;
    }

    /// <summary>Implements <c>getCharNumAtPosition(point)</c>: the character whose cell holds the point, -1 for none.</summary>
    public virtual partial int GetCharNumAtPosition(DOMPointInit? point)
    {
        string run = RunText;
        (double w, double asc, double desc) = SvgGeometry.Measure(this, run);
        (double x, double y) = SvgGeometry.TextOrigin(this, w);
        double px = point?.X ?? 0, py = point?.Y ?? 0;
        if (py < y - asc || py > y + desc)
        {
            return -1;
        }

        for (int i = 0; i < run.Length; i++)
        {
            if (px >= x + PrefixWidth(i) && px < x + PrefixWidth(i + 1))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Implements <c>selectSubString(charnum, nchars)</c>: a text selection of SVG text is not modelled, so only the index is checked.</summary>
    public virtual partial void SelectSubString(uint charnum, uint nchars) => CheckChar(charnum);
}

public partial class SVGTextPositioningElement
{
    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial SVGAnimatedLengthList X => AnimLengthList("x", 'x');

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial SVGAnimatedLengthList Y => AnimLengthList("y", 'y');

    /// <summary>Implements <c>dx</c>.</summary>
    public virtual partial SVGAnimatedLengthList Dx => AnimLengthList("dx", 'x');

    /// <summary>Implements <c>dy</c>.</summary>
    public virtual partial SVGAnimatedLengthList Dy => AnimLengthList("dy", 'y');

    /// <summary>Implements <c>rotate</c>.</summary>
    public virtual partial SVGAnimatedNumberList Rotate => Animated("rotate", () => new SVGAnimatedNumberList(this, "rotate"));
}

public partial class SVGTextPathElement
{
    internal static new SVGTextPathElement New() => new();

    /// <summary>Implements <c>startOffset</c>.</summary>
    public virtual partial SVGAnimatedLength StartOffset => AnimLength("startOffset", "0", 'x');

    /// <summary>Implements <c>method</c>.</summary>
    public virtual partial SVGAnimatedEnumeration Method => AnimEnum("method", ["align", "stretch"], TextpathMethodtypeAlign);

    /// <summary>Implements <c>spacing</c>.</summary>
    public virtual partial SVGAnimatedEnumeration Spacing => AnimEnum("spacing", ["auto", "exact"], TextpathSpacingtypeAuto);

    /// <summary>Implements <c>side</c>.</summary>
    public virtual partial SVGAnimatedEnumeration Side => AnimEnum("side", ["left", "right"], TextpathSidetypeLeft);

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial SVGAnimatedString Href => AnimString("href", href: true);
}

public partial class SVGSVGElement
{
    private float _currentScale = 1;
    private DOMPoint? _currentTranslate;

    internal static new SVGSVGElement New() => new();

    /// <summary>Implements <c>x</c>.</summary>
    public virtual partial SVGAnimatedLength X => AnimLength("x", "0", 'x');

    /// <summary>Implements <c>y</c>.</summary>
    public virtual partial SVGAnimatedLength Y => AnimLength("y", "0", 'y');

    /// <summary>Implements <c>width</c>: <c>100%</c> when the attribute is missing.</summary>
    public virtual partial SVGAnimatedLength Width => AnimLength("width", "100%", 'x');

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial SVGAnimatedLength Height => AnimLength("height", "100%", 'y');

    /// <summary>Implements <c>currentScale</c>. The user's zoom is stored and has no effect on layout.</summary>
    public virtual partial float CurrentScale
    {
        get => _currentScale;
        set => _currentScale = value;
    }

    /// <summary>Implements <c>currentTranslate</c>. The user's pan is stored and has no effect on layout.</summary>
    public virtual partial DOMPoint CurrentTranslate => _currentTranslate ??= new DOMPoint(0, 0);

    /// <summary>Implements <c>viewBox</c>.</summary>
    public virtual partial SVGAnimatedRect ViewBox => AnimRect("viewBox");

    /// <summary>Implements <c>preserveAspectRatio</c>.</summary>
    public virtual partial SVGAnimatedPreserveAspectRatio PreserveAspectRatio => AnimAspect();

    private List<SVGGraphicsElement> GraphicsDescendants()
    {
        var order = new List<SVGGraphicsElement>();
        void Walk(Element e)
        {
            if (e is SVGGraphicsElement g)
            {
                order.Add(g);
            }

            for (Element? c = e.FirstElementChild; c is not null; c = c.NextElementSibling)
            {
                Walk(c);
            }
        }

        for (Element? c = FirstElementChild; c is not null; c = c.NextElementSibling)
        {
            Walk(c);
        }

        return order;
    }

    // The box of an element in this svg's user space: its object box moved through the matrices between the element and the svg.
    private SvgBox BoxInSvg(SVGGraphicsElement e)
    {
        SvgBox box = SvgGeometry.ObjectBox(e);
        if (!box.Valid)
        {
            return box;
        }

        SvgMatrix m = SvgMatrix.Identity;
        for (Node? n = e; n is SVGElement el && n != this; n = n.ParentNode)
        {
            m = SvgGeometry.Local(el).Multiply(m);
        }

        return box.Transform(m);
    }

    private static SvgBox Rect(DOMRect r) => new(r.X, r.Y, r.Width, r.Height, true);

    private static bool Intersects(SvgBox a, SvgBox b) => a.X <= b.Right && b.X <= a.Right && a.Y <= b.Bottom && b.Y <= a.Bottom;

    /// <summary>Implements <c>getIntersectionList(rect, referenceElement)</c>: the graphics elements whose boxes meet the rectangle (in this svg's user space), in tree order. Boxes stand in for outlines.</summary>
    public virtual partial NodeList GetIntersectionList(DOMRect rect, SVGElement? referenceElement) =>
        new StaticNodeList(MatchingElements(Rect(rect), referenceElement, enclosed: false));

    /// <summary>Implements <c>getEnclosureList(rect, referenceElement)</c>: the graphics elements whose boxes lie inside the rectangle.</summary>
    public virtual partial NodeList GetEnclosureList(DOMRect rect, SVGElement? referenceElement) =>
        new StaticNodeList(MatchingElements(Rect(rect), referenceElement, enclosed: true));

    private List<Node> MatchingElements(SvgBox area, SVGElement? reference, bool enclosed)
    {
        var found = new List<Node>();
        foreach (SVGGraphicsElement g in GraphicsDescendants())
        {
            if (g is SVGGElement or SVGSVGElement || (reference is not null && !(reference == g || reference.Contains(g))))
            {
                continue;
            }

            SvgBox box = BoxInSvg(g);
            if (box.Valid && (enclosed ? box.X >= area.X && box.Y >= area.Y && box.Right <= area.Right && box.Bottom <= area.Bottom : Intersects(box, area)))
            {
                found.Add(g);
            }
        }

        return found;
    }

    /// <summary>Implements <c>checkIntersection(element, rect)</c>.</summary>
    public virtual partial bool CheckIntersection(SVGElement element, DOMRect rect) =>
        element is SVGGraphicsElement g && BoxInSvg(g) is { Valid: true } box && Intersects(box, Rect(rect));

    /// <summary>Implements <c>checkEnclosure(element, rect)</c>.</summary>
    public virtual partial bool CheckEnclosure(SVGElement element, DOMRect rect)
    {
        SvgBox area = Rect(rect);
        return element is SVGGraphicsElement g && BoxInSvg(g) is { Valid: true } box && box.X >= area.X && box.Y >= area.Y && box.Right <= area.Right && box.Bottom <= area.Bottom;
    }

    /// <summary>Implements <c>deselectAll()</c>: clears the document's selection.</summary>
    public virtual partial void DeselectAll() => OwnerDocument?.GetSelection()?.RemoveAllRanges();

    /// <summary>Implements <c>createSVGNumber()</c>.</summary>
    public virtual partial SVGNumber CreateSVGNumber() => new(0);

    /// <summary>Implements <c>createSVGLength()</c>.</summary>
    public virtual partial SVGLength CreateSVGLength() => new(0);

    /// <summary>Implements <c>createSVGAngle()</c>.</summary>
    public virtual partial SVGAngle CreateSVGAngle() => new(0);

    /// <summary>Implements <c>createSVGPoint()</c>.</summary>
    public virtual partial DOMPoint CreateSVGPoint() => new(0, 0);

    /// <summary>Implements <c>createSVGMatrix()</c>: the identity matrix.</summary>
    public virtual partial DOMMatrix CreateSVGMatrix() => SvgMatrix.Identity.ToDomMatrix();

    /// <summary>Implements <c>createSVGRect()</c>.</summary>
    public virtual partial DOMRect CreateSVGRect() => new(0, 0, 0, 0);

    /// <summary>Implements <c>createSVGTransform()</c>: a matrix transform that is the identity.</summary>
    public virtual partial SVGTransform CreateSVGTransform() => new(SvgMatrix.Identity);

    /// <summary>Implements <c>createSVGTransformFromMatrix(matrix)</c>.</summary>
    public virtual partial SVGTransform CreateSVGTransformFromMatrix(DOMMatrix2DInit? matrix) => new(SvgMatrix.FromInit(matrix));

    /// <summary>Implements <c>getElementById(elementId)</c>: the first descendant with that <c>id</c>.</summary>
    public virtual partial Element? GetElementById(string elementId)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        Element? Find(Element e)
        {
            for (Element? c = e.FirstElementChild; c is not null; c = c.NextElementSibling)
            {
                if (c.Id == elementId)
                {
                    return c;
                }

                if (Find(c) is { } deeper)
                {
                    return deeper;
                }
            }

            return null;
        }

        return Find(this);
    }

    /// <summary>Implements <c>suspendRedraw(maxWaitMilliseconds)</c>: redraw is never suspended; returns 1.</summary>
    public virtual partial uint SuspendRedraw(uint maxWaitMilliseconds) => 1;

    /// <summary>Implements <c>unsuspendRedraw(suspendHandleID)</c>: nothing to do.</summary>
    public virtual partial void UnsuspendRedraw(uint suspendHandleID)
    {
    }

    /// <summary>Implements <c>unsuspendRedrawAll()</c>: nothing to do.</summary>
    public virtual partial void UnsuspendRedrawAll()
    {
    }

    /// <summary>Implements <c>forceRedraw()</c>: nothing to do.</summary>
    public virtual partial void ForceRedraw()
    {
    }
}
