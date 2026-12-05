// The animated attribute interfaces (SVG 2 §4.? "SVGAnimated*"): each pairs a base value that reflects the content attribute with an
// animated value. No animation engine changes attributes here, so the animated value is always the base value, read only.
using System;
using System.Globalization;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Svg;

public partial class SVGAnimatedLength
{
    private readonly SVGLength _base = null!;
    private readonly SVGLength _anim = null!;

    internal SVGAnimatedLength(Element element, string attribute, string? fallback, char axis) : this()
    {
        _base = new SVGLength(element, attribute, fallback, axis, readOnly: false);
        _anim = new SVGLength(element, attribute, fallback, axis, readOnly: true);
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial SVGLength BaseVal => _base;

    /// <summary>Implements <c>animVal</c>: the base value, read only.</summary>
    public virtual partial SVGLength AnimVal => _anim;
}

public partial class SVGAnimatedLengthList
{
    private readonly SVGLengthList _base = null!;
    private readonly SVGLengthList _anim = null!;

    internal SVGAnimatedLengthList(Element element, string attribute, char axis) : this()
    {
        _base = new SVGLengthList(element, attribute, axis, readOnly: false);
        _anim = new SVGLengthList(element, attribute, axis, readOnly: true);
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial SVGLengthList BaseVal => _base;

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial SVGLengthList AnimVal => _anim;
}

public partial class SVGAnimatedNumberList
{
    private readonly SVGNumberList _base = null!;
    private readonly SVGNumberList _anim = null!;

    internal SVGAnimatedNumberList(Element element, string attribute) : this()
    {
        _base = new SVGNumberList(element, attribute, readOnly: false);
        _anim = new SVGNumberList(element, attribute, readOnly: true);
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial SVGNumberList BaseVal => _base;

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial SVGNumberList AnimVal => _anim;
}

public partial class SVGAnimatedTransformList
{
    private readonly SVGTransformList _base = null!;
    private readonly SVGTransformList _anim = null!;

    internal SVGAnimatedTransformList(Element element, string attribute) : this()
    {
        _base = new SVGTransformList(element, attribute, readOnly: false);
        _anim = new SVGTransformList(element, attribute, readOnly: true);
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial SVGTransformList BaseVal => _base;

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial SVGTransformList AnimVal => _anim;
}

public partial class SVGAnimatedNumber
{
    private readonly SvgAttr _attr = null!;
    private readonly double _default;

    internal SVGAnimatedNumber(Element element, string attribute, double fallback) : this()
    {
        _attr = new SvgAttr(element, attribute, null);
        _default = fallback;
    }

    private float Read()
    {
        string? text = _attr.Current;
        int i = 0;
        if (text is not null)
        {
            SvgNumbers.SkipWs(text, ref i);
            if (SvgNumbers.TryNumber(text, ref i, out double v))
            {
                SvgNumbers.SkipWs(text, ref i);
                if (i == text.Length)
                {
                    return (float)v;
                }
            }
        }

        return (float)_default;
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial float BaseVal
    {
        get => Read();
        set => _attr.Write(SvgNumbers.Format(value));
    }

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial float AnimVal => Read();
}

public partial class SVGAnimatedInteger
{
    private readonly SvgAttr _attr = null!;
    private readonly int _default;

    internal SVGAnimatedInteger(Element element, string attribute, int fallback) : this()
    {
        _attr = new SvgAttr(element, attribute, null);
        _default = fallback;
    }

    private int Read() => int.TryParse(_attr.Current?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v) ? v : _default;

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial int BaseVal
    {
        get => Read();
        set => _attr.Write(value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial int AnimVal => Read();
}

public partial class SVGAnimatedBoolean
{
    private readonly SvgAttr _attr = null!;
    private readonly bool _default;

    internal SVGAnimatedBoolean(Element element, string attribute, bool fallback) : this()
    {
        _attr = new SvgAttr(element, attribute, null);
        _default = fallback;
    }

    private bool Read() => _attr.Current?.Trim() switch { "true" => true, "false" => false, _ => _default };

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial bool BaseVal
    {
        get => Read();
        set => _attr.Write(value ? "true" : "false");
    }

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial bool AnimVal => Read();
}

public partial class SVGAnimatedEnumeration
{
    private readonly SvgAttr _attr = null!;
    private readonly string[] _keywords = null!;
    private readonly ushort _default;

    /// <summary>An enumeration attribute: <paramref name="keywords"/> are the attribute values for the numbers 1, 2, …; 0 is "unknown".</summary>
    internal SVGAnimatedEnumeration(Element element, string attribute, string[] keywords, ushort fallback) : this()
    {
        _attr = new SvgAttr(element, attribute, null);
        _keywords = keywords;
        _default = fallback;
    }

    private ushort Read()
    {
        string? text = _attr.Current?.Trim();
        if (text is null)
        {
            return _default;
        }

        int k = Array.IndexOf(_keywords, text);
        return k < 0 ? (ushort)0 : (ushort)(k + 1);
    }

    /// <summary>Implements <c>baseVal</c>. Setting a number that names no keyword throws a <c>TypeError</c>.</summary>
    public virtual partial ushort BaseVal
    {
        get => Read();
        set
        {
            if (value == 0 || value > _keywords.Length)
            {
                throw WebErrors.TypeError("The value " + value.ToString(CultureInfo.InvariantCulture) + " is not one of the enumeration's values.");
            }

            _attr.Write(_keywords[value - 1]);
        }
    }

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial ushort AnimVal => Read();
}

public partial class SVGAnimatedString
{
    private readonly SvgAttr _attr = null!;
    private readonly Element _element = null!;
    private readonly bool _href;

    internal SVGAnimatedString(Element element, string attribute, bool href = false) : this()
    {
        _element = element;
        _attr = new SvgAttr(element, attribute, null);
        _href = href;
    }

    private string Read()
    {
        string? text = _attr.Current;
        if (text is null && _href)
        {
            // SVG 2 §6.? href: the deprecated xlink:href is read when href is missing.
            text = _element.MNode.GetAttributeNS("http://www.w3.org/1999/xlink", "href");
        }

        return text ?? string.Empty;
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial string BaseVal
    {
        get => Read();
        set => _attr.Write(value);
    }

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial string AnimVal => Read();
}

public partial class SVGAnimatedRect
{
    private readonly SvgAttr _attr = null!;
    private readonly DOMRect _base = null!;
    private readonly DOMRect _anim = null!;

    internal SVGAnimatedRect(Element element, string attribute) : this()
    {
        _attr = new SvgAttr(element, attribute, null);
        _base = new DOMRect();
        _anim = new DOMRect();
    }

    /// <summary>The rectangle of a <c>viewBox</c>-style attribute, or false when it is missing or invalid (SVG 2 §8.? the <c>viewBox</c> attribute: four numbers, width and height not negative).</summary>
    internal static bool TryParseBox(string? text, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        if (text is null || text.Length > 1024)
        {
            return false;
        }

        double[] v = new double[4];
        int i = 0;
        SvgNumbers.SkipWs(text, ref i);
        for (int k = 0; k < 4; k++)
        {
            if (!SvgNumbers.TryNumber(text, ref i, out v[k]))
            {
                return false;
            }

            SvgNumbers.SkipWsComma(text, ref i);
        }

        if (i != text.Length || v[2] < 0 || v[3] < 0)
        {
            return false;
        }

        (x, y, w, h) = (v[0], v[1], v[2], v[3]);
        return true;
    }

    // The rectangle objects are the same each time ([SameObject]) and are refreshed from the attribute when read. Changing a rectangle does
    // not write the attribute back: DOMRect carries no link to its owner.
    private DOMRect Refresh(DOMRect rect)
    {
        if (!TryParseBox(_attr.Current, out double x, out double y, out double w, out double h))
        {
            x = y = w = h = 0;
        }

        rect.Set(x, y, w, h);
        return rect;
    }

    /// <summary>Implements <c>baseVal</c>: the <c>viewBox</c> as a rectangle, all zero when the attribute is missing.</summary>
    public virtual partial DOMRect BaseVal => Refresh(_base);

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial DOMRect AnimVal => Refresh(_anim);
}

public partial class SVGAnimatedPreserveAspectRatio
{
    private readonly SVGPreserveAspectRatio _base = null!;
    private readonly SVGPreserveAspectRatio _anim = null!;

    internal SVGAnimatedPreserveAspectRatio(Element element, string attribute) : this()
    {
        _base = new SVGPreserveAspectRatio(element, attribute, readOnly: false);
        _anim = new SVGPreserveAspectRatio(element, attribute, readOnly: true);
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial SVGPreserveAspectRatio BaseVal => _base;

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial SVGPreserveAspectRatio AnimVal => _anim;
}

public partial class SVGAnimatedAngle
{
    private readonly SVGAngle _base = null!;
    private readonly SVGAngle _anim = null!;

    internal SVGAnimatedAngle(Element element, string attribute) : this()
    {
        _base = new SVGAngle(element, attribute);
        _anim = new SVGAngle(element, attribute);
    }

    /// <summary>Implements <c>baseVal</c>.</summary>
    public virtual partial SVGAngle BaseVal => _base;

    /// <summary>Implements <c>animVal</c>.</summary>
    public virtual partial SVGAngle AnimVal => _anim;
}
