// The basic value types of the SVG DOM (SVG 2 §4): SVGNumber, SVGLength, SVGAngle, SVGPreserveAspectRatio and SVGTransform.
// Each value is either free (made by a create method), an item of a list, or the base value of an animated attribute, in which case it
// re-reads its attribute whenever the attribute text changed and writes the attribute back when the script changes it.
using System;
using System.Globalization;
using System.Text;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Svg;

/// <summary>What a list item tells its list when script changes it, so the list writes its attribute.</summary>
internal interface ISvgListOwner
{
    /// <summary>An item of the list changed.</summary>
    void ItemChanged();

    /// <summary>True for the animated value of a list, which script cannot modify.</summary>
    bool IsReadOnly { get; }
}

/// <summary>The link between a value object and the content attribute it reflects (SVG 2 §4.? "reflect an attribute").</summary>
internal sealed class SvgAttr(Element element, string name, string? fallback)
{
    private string? _synced;
    private bool _first = true;

    /// <summary>The element.</summary>
    public Element Element => element;

    /// <summary>The attribute name.</summary>
    public string Name => name;

    /// <summary>The attribute text, or the default text when the attribute is missing.</summary>
    public string? Current => element.MNode.GetAttribute(name) ?? fallback;

    /// <summary>True (once) when the text differs from what the value last parsed or wrote.</summary>
    public bool TryRefresh(out string? text)
    {
        text = Current;
        if (!_first && string.Equals(text, _synced, StringComparison.Ordinal))
        {
            return false;
        }

        _first = false;
        _synced = text;
        return true;
    }

    /// <summary>Writes the attribute and remembers the text as parsed.</summary>
    public void Write(string text)
    {
        _first = false;
        _synced = text;
        element.SetAttribute(name, text);
    }
}

/// <summary>Number parsing for the SVG micro-syntaxes (SVG 2 §4.? lengths, number lists, transforms, path data share it).</summary>
internal static class SvgNumbers
{
    /// <summary>The longest attribute text parsed into a list or value (units of UTF-16).</summary>
    internal const int MaxText = 1 << 22;

    /// <summary>The most items a list holds.</summary>
    internal const int MaxItems = 1 << 20;

    internal static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && (s[i] is ' ' or '\t' or '\n' or '\r' or '\f'))
        {
            i++;
        }
    }

    internal static void SkipWsComma(string s, ref int i)
    {
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == ',')
        {
            i++;
            SkipWs(s, ref i);
        }
    }

    /// <summary>Reads one number (<c>[+-]digits[.digits][e[+-]digits]</c>); false and no movement when there is none.</summary>
    internal static bool TryNumber(string s, ref int i, out double value)
    {
        value = 0;
        int p = i;
        if (p < s.Length && s[p] is '+' or '-')
        {
            p++;
        }

        int digits = 0;
        while (p < s.Length && char.IsAsciiDigit(s[p]))
        {
            p++;
            digits++;
        }

        if (p < s.Length && s[p] == '.')
        {
            p++;
            while (p < s.Length && char.IsAsciiDigit(s[p]))
            {
                p++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return false;
        }

        if (p < s.Length && s[p] is 'e' or 'E')
        {
            int q = p + 1;
            if (q < s.Length && s[q] is '+' or '-')
            {
                q++;
            }

            if (q < s.Length && char.IsAsciiDigit(s[q]))
            {
                while (q < s.Length && char.IsAsciiDigit(s[q]))
                {
                    q++;
                }

                p = q;
            }
        }

        if (!double.TryParse(s.AsSpan(i, p - i), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            return false;
        }

        i = p;
        return true;
    }

    internal static string Format(double v) => Html.Reflect.NumberToString(v);

    internal static DomException ReadOnly() => new("The object is read-only.", "NoModificationAllowedError");

    internal static DomException IndexSize(uint index) => new("The index " + index.ToString(CultureInfo.InvariantCulture) + " is out of range.", "IndexSizeError");
}

/// <summary>Implements <c>SVGNumber</c> (SVG 2 §4.? basic data types).</summary>
public partial class SVGNumber
{
    internal double Number;
    internal ISvgListOwner? List;

    internal SVGNumber(double value) : this() => Number = value;

    /// <summary>Implements <c>value</c>. Setting it on the animated value of a list throws <c>NoModificationAllowedError</c>.</summary>
    public virtual partial float Value
    {
        get => (float)Number;
        set
        {
            if (List?.IsReadOnly == true)
            {
                throw SvgNumbers.ReadOnly();
            }

            Number = value;
            List?.ItemChanged();
        }
    }
}

/// <summary>Implements <c>SVGLength</c> (SVG 2 §4.? basic data types, "Length" CSS values).</summary>
public partial class SVGLength
{
    private static readonly string[] s_units = ["", "", "%", "em", "ex", "px", "cm", "mm", "in", "pt", "pc"];

    private ushort _unit = SvgLengthtypeNumber;
    private double _specified;
    private SvgAttr? _attr;
    private ISvgListOwner? _list;
    private bool _readOnly;
    private Element? _context;
    private char _axis = 'd';

    internal SVGLength(double value = 0, ushort unit = SvgLengthtypeNumber) : this()
    {
        _unit = unit;
        _specified = value;
    }

    /// <summary>A length reflecting an attribute: <paramref name="axis"/> is <c>x</c>, <c>y</c> or <c>d</c> (diagonal) for percentages.</summary>
    internal SVGLength(Element element, string attribute, string? fallback, char axis, bool readOnly) : this()
    {
        _attr = new SvgAttr(element, attribute, fallback);
        _context = element;
        _axis = axis;
        _readOnly = readOnly;
    }

    /// <summary>Makes this length an item of a list; the list's element and axis give percentages and font-relative units their meaning.</summary>
    internal void Attach(ISvgListOwner list, Element? context, char axis)
    {
        _list = list;
        _context = context;
        _axis = axis;
    }

    internal void Detach() => _list = null;

    internal ISvgListOwner? Owner => _list;

    internal static string UnitText(ushort unit) => unit < s_units.Length ? s_units[unit] : string.Empty;

    /// <summary>Parses a length (SVG 2 §4.? syntax: number, then an optional unit, with surrounding white space); false for anything else.</summary>
    internal static bool TryParse(string? text, out double value, out ushort unit)
    {
        value = 0;
        unit = SvgLengthtypeNumber;
        if (text is null || text.Length > SvgNumbers.MaxText)
        {
            return false;
        }

        int i = 0;
        SvgNumbers.SkipWs(text, ref i);
        if (!SvgNumbers.TryNumber(text, ref i, out value))
        {
            return false;
        }

        int start = i;
        while (i < text.Length && (char.IsAsciiLetter(text[i]) || text[i] == '%'))
        {
            i++;
        }

        string u = text[start..i];
        unit = 0;
        for (ushort k = 1; k < s_units.Length; k++)
        {
            if (string.Equals(u, s_units[k], StringComparison.OrdinalIgnoreCase) && (k != 1 || u.Length == 0))
            {
                unit = k;
                break;
            }
        }

        SvgNumbers.SkipWs(text, ref i);
        if (unit == 0 || i != text.Length)
        {
            value = 0;
            unit = SvgLengthtypeNumber;
            return false;
        }

        return true;
    }

    internal static string Serialize(double value, ushort unit) => SvgNumbers.Format(value) + UnitText(unit);

    private void Pull()
    {
        if (_attr is { } a && a.TryRefresh(out string? text))
        {
            if (!TryParse(text, out _specified, out _unit))
            {
                _specified = 0;
                _unit = SvgLengthtypeNumber;
            }
        }
    }

    private void Changed()
    {
        if (_readOnly || _list?.IsReadOnly == true)
        {
            throw SvgNumbers.ReadOnly();
        }
    }

    private void Push()
    {
        _attr?.Write(Serialize(_specified, _unit));
        _list?.ItemChanged();
    }

    /// <summary>Implements <c>unitType</c>.</summary>
    public virtual partial ushort UnitType
    {
        get
        {
            Pull();
            return _unit;
        }
    }

    /// <summary>Implements <c>value</c>: the length in user units (CSS pixels). Percentages resolve against the nearest viewport, <c>em</c> and <c>ex</c> against the element's font size. Setting it makes the length a plain number.</summary>
    public virtual partial float Value
    {
        get
        {
            Pull();
            return (float)ToUserUnits();
        }
        set
        {
            Changed();
            Pull();
            _unit = SvgLengthtypeNumber;
            _specified = value;
            Push();
        }
    }

    /// <summary>Implements <c>valueInSpecifiedUnits</c>.</summary>
    public virtual partial float ValueInSpecifiedUnits
    {
        get
        {
            Pull();
            return (float)_specified;
        }
        set
        {
            Changed();
            Pull();
            _specified = value;
            Push();
        }
    }

    /// <summary>Implements <c>valueAsString</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> when the text is not a length.</exception>
    public virtual partial string ValueAsString
    {
        get
        {
            Pull();
            return Serialize(_specified, _unit);
        }
        set
        {
            Changed();
            if (!TryParse(value, out double v, out ushort u))
            {
                throw new DomException("The value is not a valid length.", "SyntaxError");
            }

            _specified = v;
            _unit = u;
            Push();
        }
    }

    /// <summary>Implements <c>newValueSpecifiedUnits(unitType, valueInSpecifiedUnits)</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a unit type outside 1 to 10.</exception>
    public virtual partial void NewValueSpecifiedUnits(ushort unitType, float valueInSpecifiedUnits)
    {
        Changed();
        if (unitType is < SvgLengthtypeNumber or > SvgLengthtypePc)
        {
            throw new DomException("The unit type is not supported.", "NotSupportedError");
        }

        _unit = unitType;
        _specified = valueInSpecifiedUnits;
        Push();
    }

    /// <summary>Implements <c>convertToSpecifiedUnits(unitType)</c>: keeps the length and changes the unit it is written in.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a unit type outside 1 to 10.</exception>
    public virtual partial void ConvertToSpecifiedUnits(ushort unitType)
    {
        Changed();
        Pull();
        if (unitType is < SvgLengthtypeNumber or > SvgLengthtypePc)
        {
            throw new DomException("The unit type is not supported.", "NotSupportedError");
        }

        double user = ToUserUnits();
        double per = UnitScale(unitType, _context, _axis);
        if (per == 0)
        {
            throw new DomException("The unit cannot be resolved.", "NotSupportedError");
        }

        _specified = user / per;
        _unit = unitType;
        Push();
    }

    internal double ToUserUnits() => _specified * UnitScale(_unit, _context, _axis);

    // The size of one unit in user units. SVG 2 §4.? "unit conversions": 96 CSS pixels to the inch.
    internal static double UnitScale(ushort unit, Element? context, char axis) => unit switch
    {
        SvgLengthtypeCm => 96 / 2.54,
        SvgLengthtypeMm => 96 / 25.4,
        SvgLengthtypeIn => 96,
        SvgLengthtypePt => 96.0 / 72,
        SvgLengthtypePc => 16,
        SvgLengthtypeEms => SvgGeometry.FontSize(context),
        SvgLengthtypeExs => SvgGeometry.FontSize(context) / 2,
        SvgLengthtypePercentage => SvgGeometry.PercentBasis(context, axis) / 100,
        _ => 1,
    };
}

/// <summary>Implements <c>SVGAngle</c>.</summary>
public partial class SVGAngle
{
    private ushort _unit = SvgAngletypeUnspecified;
    private double _specified;
    private SvgAttr? _attr;

    internal SVGAngle(double value = 0) : this() => _specified = value;

    internal SVGAngle(Element element, string attribute) : this() => _attr = new SvgAttr(element, attribute, null);

    private static double Scale(ushort unit) => unit switch
    {
        SvgAngletypeRad => 180 / Math.PI,
        SvgAngletypeGrad => 0.9,
        _ => 1,
    };

    private static bool TryParse(string? text, out double value, out ushort unit)
    {
        value = 0;
        unit = SvgAngletypeUnspecified;
        if (text is null)
        {
            return false;
        }

        int i = 0;
        SvgNumbers.SkipWs(text, ref i);
        if (!SvgNumbers.TryNumber(text, ref i, out value))
        {
            return false;
        }

        string u = text[i..].Trim();
        unit = u switch
        {
            "" => SvgAngletypeUnspecified,
            "deg" => SvgAngletypeDeg,
            "rad" => SvgAngletypeRad,
            "grad" => SvgAngletypeGrad,
            _ => SvgAngletypeUnknown,
        };
        return unit != SvgAngletypeUnknown;
    }

    private void Pull()
    {
        if (_attr is { } a && a.TryRefresh(out string? text) && !TryParse(text, out _specified, out _unit))
        {
            _specified = 0;
            _unit = SvgAngletypeUnspecified;
        }
    }

    private void Push() => _attr?.Write(SvgNumbers.Format(_specified) + _unit switch { SvgAngletypeDeg => "deg", SvgAngletypeRad => "rad", SvgAngletypeGrad => "grad", _ => string.Empty });

    /// <summary>Implements <c>unitType</c>.</summary>
    public virtual partial ushort UnitType
    {
        get
        {
            Pull();
            return _unit;
        }
    }

    /// <summary>Implements <c>value</c>: the angle in degrees.</summary>
    public virtual partial float Value
    {
        get
        {
            Pull();
            return (float)(_specified * Scale(_unit));
        }
        set
        {
            Pull();
            _unit = SvgAngletypeUnspecified;
            _specified = value;
            Push();
        }
    }

    /// <summary>Implements <c>valueInSpecifiedUnits</c>.</summary>
    public virtual partial float ValueInSpecifiedUnits
    {
        get
        {
            Pull();
            return (float)_specified;
        }
        set
        {
            Pull();
            _specified = value;
            Push();
        }
    }

    /// <summary>Implements <c>valueAsString</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> when the text is not an angle.</exception>
    public virtual partial string ValueAsString
    {
        get
        {
            Pull();
            return SvgNumbers.Format(_specified) + _unit switch { SvgAngletypeDeg => "deg", SvgAngletypeRad => "rad", SvgAngletypeGrad => "grad", _ => string.Empty };
        }
        set
        {
            if (!TryParse(value, out double v, out ushort u))
            {
                throw new DomException("The value is not a valid angle.", "SyntaxError");
            }

            _specified = v;
            _unit = u;
            Push();
        }
    }

    /// <summary>Implements <c>newValueSpecifiedUnits(unitType, valueInSpecifiedUnits)</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a unit type outside 1 to 4.</exception>
    public virtual partial void NewValueSpecifiedUnits(ushort unitType, float valueInSpecifiedUnits)
    {
        if (unitType is < SvgAngletypeUnspecified or > SvgAngletypeGrad)
        {
            throw new DomException("The unit type is not supported.", "NotSupportedError");
        }

        _unit = unitType;
        _specified = valueInSpecifiedUnits;
        Push();
    }

    /// <summary>Implements <c>convertToSpecifiedUnits(unitType)</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a unit type outside 1 to 4.</exception>
    public virtual partial void ConvertToSpecifiedUnits(ushort unitType)
    {
        Pull();
        if (unitType is < SvgAngletypeUnspecified or > SvgAngletypeGrad)
        {
            throw new DomException("The unit type is not supported.", "NotSupportedError");
        }

        double deg = _specified * Scale(_unit);
        _specified = deg / Scale(unitType);
        _unit = unitType;
        Push();
    }
}

/// <summary>Implements <c>SVGPreserveAspectRatio</c> (SVG 2 §8.? the <c>preserveAspectRatio</c> attribute).</summary>
public partial class SVGPreserveAspectRatio
{
    private static readonly string[] s_aligns = ["", "none", "xMinYMin", "xMidYMin", "xMaxYMin", "xMinYMid", "xMidYMid", "xMaxYMid", "xMinYMax", "xMidYMax", "xMaxYMax"];

    private ushort _align = SvgPreserveaspectratioXmidymid;
    private ushort _meetOrSlice = SvgMeetorsliceMeet;
    private SvgAttr? _attr;
    private bool _readOnly;

    internal SVGPreserveAspectRatio(Element element, string attribute, bool readOnly) : this()
    {
        _attr = new SvgAttr(element, attribute, null);
        _readOnly = readOnly;
    }

    /// <summary>Parses the attribute syntax <c>[defer] align [meet|slice]</c>; anything else gives the defaults.</summary>
    internal static void Parse(string? text, out ushort align, out ushort meetOrSlice)
    {
        align = SvgPreserveaspectratioXmidymid;
        meetOrSlice = SvgMeetorsliceMeet;
        if (text is null)
        {
            return;
        }

        string[] parts = text.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        int k = parts.Length > 0 && parts[0] == "defer" ? 1 : 0;
        if (parts.Length <= k)
        {
            return;
        }

        int a = Array.IndexOf(s_aligns, parts[k]);
        if (a < 1)
        {
            return;
        }

        ushort ms = SvgMeetorsliceMeet;
        if (parts.Length > k + 1)
        {
            ms = parts[k + 1] switch { "meet" => SvgMeetorsliceMeet, "slice" => SvgMeetorsliceSlice, _ => (ushort)0 };
            if (ms == 0 || parts.Length > k + 2)
            {
                return;
            }
        }

        align = (ushort)a;
        meetOrSlice = ms;
    }

    private void Pull()
    {
        if (_attr is { } a && a.TryRefresh(out string? text))
        {
            Parse(text, out _align, out _meetOrSlice);
        }
    }

    private void Push()
    {
        if (_readOnly)
        {
            throw SvgNumbers.ReadOnly();
        }

        _attr?.Write(s_aligns[_align] + (_align == SvgPreserveaspectratioNone ? string.Empty : _meetOrSlice == SvgMeetorsliceSlice ? " slice" : " meet"));
    }

    /// <summary>Implements <c>align</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> outside 1 to 10.</exception>
    public virtual partial ushort Align
    {
        get
        {
            Pull();
            return _align;
        }
        set
        {
            if (_readOnly)
            {
                throw SvgNumbers.ReadOnly();
            }

            if (value is < 1 or > 10)
            {
                throw new DomException("The alignment is not supported.", "NotSupportedError");
            }

            Pull();
            _align = value;
            Push();
        }
    }

    /// <summary>Implements <c>meetOrSlice</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> outside 1 to 2.</exception>
    public virtual partial ushort MeetOrSlice
    {
        get
        {
            Pull();
            return _meetOrSlice;
        }
        set
        {
            if (_readOnly)
            {
                throw SvgNumbers.ReadOnly();
            }

            if (value is < 1 or > 2)
            {
                throw new DomException("The value is not supported.", "NotSupportedError");
            }

            Pull();
            _meetOrSlice = value;
            Push();
        }
    }
}

/// <summary>A 2D affine matrix <c>[a b c d e f]</c> with the operations the SVG DOM needs (SVG 2 §8.? transform functions).</summary>
internal readonly record struct SvgMatrix(double A, double B, double C, double D, double E, double F)
{
    public static SvgMatrix Identity => new(1, 0, 0, 1, 0, 0);

    /// <summary>This matrix applied after the argument: <c>this × inner</c>.</summary>
    public SvgMatrix Multiply(SvgMatrix o) => new(
        (A * o.A) + (C * o.B), (B * o.A) + (D * o.B),
        (A * o.C) + (C * o.D), (B * o.C) + (D * o.D),
        (A * o.E) + (C * o.F) + E, (B * o.E) + (D * o.F) + F);

    public (double X, double Y) Apply(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

    public double Determinant => (A * D) - (B * C);

    public bool TryInvert(out SvgMatrix inverse)
    {
        double det = Determinant;
        if (det == 0 || !double.IsFinite(det))
        {
            inverse = Identity;
            return false;
        }

        inverse = new SvgMatrix(D / det, -B / det, -C / det, A / det, ((C * F) - (D * E)) / det, ((B * E) - (A * F)) / det);
        return true;
    }

    public static SvgMatrix Translate(double x, double y) => new(1, 0, 0, 1, x, y);

    public static SvgMatrix Scale(double x, double y) => new(x, 0, 0, y, 0, 0);

    public static SvgMatrix Rotate(double degrees)
    {
        double r = degrees * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
        return new SvgMatrix(c, s, -s, c, 0, 0);
    }

    public static SvgMatrix SkewX(double degrees) => new(1, 0, Math.Tan(degrees * Math.PI / 180), 1, 0, 0);

    public static SvgMatrix SkewY(double degrees) => new(1, Math.Tan(degrees * Math.PI / 180), 0, 1, 0, 0);

    public DOMMatrix ToDomMatrix()
    {
        double[] e = DOMMatrix.Identity();
        e[0] = A;
        e[1] = B;
        e[4] = C;
        e[5] = D;
        e[12] = E;
        e[13] = F;
        return DOMMatrix.Make(e, true);
    }

    /// <summary>The matrix a <c>DOMMatrix2DInit</c> describes; each element falls back to its alias, then to the identity's value.</summary>
    public static SvgMatrix FromInit(DOMMatrix2DInit? i) => i is null ? Identity : new SvgMatrix(
        i.A ?? i.M11 ?? 1, i.B ?? i.M12 ?? 0, i.C ?? i.M21 ?? 0, i.D ?? i.M22 ?? 1, i.E ?? i.M41 ?? 0, i.F ?? i.M42 ?? 0);

    public static SvgMatrix From(DOMMatrix m)
    {
        double[] e = m.Elements;
        return new SvgMatrix(e[0], e[1], e[4], e[5], e[12], e[13]);
    }
}

/// <summary>Implements <c>SVGTransform</c> (SVG 2 §8.? transform list items).</summary>
public partial class SVGTransform
{
    internal ushort Kind = SvgTransformMatrix;
    internal SvgMatrix M = SvgMatrix.Identity;
    internal double AngleDegrees;
    internal double Cx, Cy;
    internal ISvgListOwner? List;

    internal SVGTransform(SvgMatrix matrix) : this() => M = matrix;

    internal SVGTransform(ushort kind, SvgMatrix matrix, double angle = 0, double cx = 0, double cy = 0) : this()
    {
        Kind = kind;
        M = matrix;
        AngleDegrees = angle;
        Cx = cx;
        Cy = cy;
    }

    internal SVGTransform Clone() => new(Kind, M, AngleDegrees, Cx, Cy);

    private void Edit()
    {
        if (List?.IsReadOnly == true)
        {
            throw SvgNumbers.ReadOnly();
        }
    }

    private void Done() => List?.ItemChanged();

    /// <summary>The attribute text of this transform, in the form the attribute grammar reads back.</summary>
    internal string Serialize() => Kind switch
    {
        SvgTransformTranslate => "translate(" + SvgNumbers.Format(M.E) + ", " + SvgNumbers.Format(M.F) + ")",
        SvgTransformScale => "scale(" + SvgNumbers.Format(M.A) + ", " + SvgNumbers.Format(M.D) + ")",
        SvgTransformRotate => Cx == 0 && Cy == 0
            ? "rotate(" + SvgNumbers.Format(AngleDegrees) + ")"
            : "rotate(" + SvgNumbers.Format(AngleDegrees) + ", " + SvgNumbers.Format(Cx) + ", " + SvgNumbers.Format(Cy) + ")",
        SvgTransformSkewx => "skewX(" + SvgNumbers.Format(AngleDegrees) + ")",
        SvgTransformSkewy => "skewY(" + SvgNumbers.Format(AngleDegrees) + ")",
        _ => "matrix(" + SvgNumbers.Format(M.A) + ", " + SvgNumbers.Format(M.B) + ", " + SvgNumbers.Format(M.C) + ", " + SvgNumbers.Format(M.D) + ", " + SvgNumbers.Format(M.E) + ", " + SvgNumbers.Format(M.F) + ")",
    };

    /// <summary>Implements <c>type</c>.</summary>
    public virtual partial ushort Type => Kind;

    /// <summary>
    /// Implements <c>matrix</c>: the transform as a matrix. Each read gives a matrix of the current value. The six numbers are single-precision
    /// values, as observed in Chrome (a <c>translate(110.923076..)</c> list item reads back as 110.92308044433594), which is what a library that
    /// rebuilds a <c>transform</c> attribute from <c>consolidate().matrix</c> then writes.
    /// </summary>
    public virtual partial DOMMatrix Matrix => new SvgMatrix((float)M.A, (float)M.B, (float)M.C, (float)M.D, (float)M.E, (float)M.F).ToDomMatrix();

    /// <summary>Implements <c>angle</c>: the angle of a rotate or skew transform, 0 for the others.</summary>
    public virtual partial float Angle => Kind is SvgTransformRotate or SvgTransformSkewx or SvgTransformSkewy ? (float)AngleDegrees : 0;

    /// <summary>Implements <c>setMatrix(matrix)</c>.</summary>
    public virtual partial void SetMatrix(DOMMatrix2DInit? matrix)
    {
        Edit();
        Kind = SvgTransformMatrix;
        M = SvgMatrix.FromInit(matrix);
        AngleDegrees = 0;
        Done();
    }

    /// <summary>Implements <c>setTranslate(tx, ty)</c>.</summary>
    public virtual partial void SetTranslate(float tx, float ty)
    {
        Edit();
        Kind = SvgTransformTranslate;
        M = SvgMatrix.Translate(tx, ty);
        AngleDegrees = 0;
        Done();
    }

    /// <summary>Implements <c>setScale(sx, sy)</c>.</summary>
    public virtual partial void SetScale(float sx, float sy)
    {
        Edit();
        Kind = SvgTransformScale;
        M = SvgMatrix.Scale(sx, sy);
        AngleDegrees = 0;
        Done();
    }

    /// <summary>Implements <c>setRotate(angle, cx, cy)</c>.</summary>
    public virtual partial void SetRotate(float angle, float cx, float cy)
    {
        Edit();
        Kind = SvgTransformRotate;
        M = SvgMatrix.Translate(cx, cy).Multiply(SvgMatrix.Rotate(angle)).Multiply(SvgMatrix.Translate(-cx, -cy));
        AngleDegrees = angle;
        Cx = cx;
        Cy = cy;
        Done();
    }

    /// <summary>Implements <c>setSkewX(angle)</c>.</summary>
    public virtual partial void SetSkewX(float angle)
    {
        Edit();
        Kind = SvgTransformSkewx;
        M = SvgMatrix.SkewX(angle);
        AngleDegrees = angle;
        Done();
    }

    /// <summary>Implements <c>setSkewY(angle)</c>.</summary>
    public virtual partial void SetSkewY(float angle)
    {
        Edit();
        Kind = SvgTransformSkewy;
        M = SvgMatrix.SkewY(angle);
        AngleDegrees = angle;
        Done();
    }

    /// <summary>Parses a transform list (SVG 2 §8.? <c>transform</c> attribute grammar). An error gives an empty list, as in the specification's error handling for the attribute.</summary>
    internal static System.Collections.Generic.List<SVGTransform> ParseList(string? text)
    {
        var list = new System.Collections.Generic.List<SVGTransform>();
        if (string.IsNullOrEmpty(text) || text.Length > SvgNumbers.MaxText)
        {
            return list;
        }

        int i = 0;
        SvgNumbers.SkipWs(text, ref i);
        // At most six arguments per transform function (matrix), a fixed size.
        Span<double> args = stackalloc double[6];
        while (i < text.Length)
        {
            int s = i;
            while (i < text.Length && char.IsAsciiLetter(text[i]))
            {
                i++;
            }

            string name = text[s..i];
            SvgNumbers.SkipWs(text, ref i);
            if (name.Length == 0 || i >= text.Length || text[i] != '(')
            {
                return [];
            }

            i++;
            SvgNumbers.SkipWs(text, ref i);
            int n = 0;
            while (i < text.Length && text[i] != ')')
            {
                if (n == 6 || !SvgNumbers.TryNumber(text, ref i, out double v))
                {
                    return [];
                }

                args[n++] = v;
                SvgNumbers.SkipWsComma(text, ref i);
            }

            if (i >= text.Length)
            {
                return [];
            }

            i++;
            SVGTransform? t = (name, n) switch
            {
                ("matrix", 6) => new SVGTransform(SvgTransformMatrix, new SvgMatrix(args[0], args[1], args[2], args[3], args[4], args[5])),
                ("translate", 1) => new SVGTransform(SvgTransformTranslate, SvgMatrix.Translate(args[0], 0)),
                ("translate", 2) => new SVGTransform(SvgTransformTranslate, SvgMatrix.Translate(args[0], args[1])),
                ("scale", 1) => new SVGTransform(SvgTransformScale, SvgMatrix.Scale(args[0], args[0])),
                ("scale", 2) => new SVGTransform(SvgTransformScale, SvgMatrix.Scale(args[0], args[1])),
                ("rotate", 1) => new SVGTransform(SvgTransformRotate, SvgMatrix.Rotate(args[0]), args[0]),
                ("rotate", 3) => new SVGTransform(SvgTransformRotate, SvgMatrix.Translate(args[1], args[2]).Multiply(SvgMatrix.Rotate(args[0])).Multiply(SvgMatrix.Translate(-args[1], -args[2])), args[0], args[1], args[2]),
                ("skewX", 1) => new SVGTransform(SvgTransformSkewx, SvgMatrix.SkewX(args[0]), args[0]),
                ("skewY", 1) => new SVGTransform(SvgTransformSkewy, SvgMatrix.SkewY(args[0]), args[0]),
                _ => null,
            };
            if (t is null || list.Count >= SvgNumbers.MaxItems)
            {
                return [];
            }

            list.Add(t);
            SvgNumbers.SkipWsComma(text, ref i);
        }

        return list;
    }

    internal static string SerializeList(System.Collections.Generic.List<SVGTransform> items)
    {
        var sb = new StringBuilder();
        for (int k = 0; k < items.Count; k++)
        {
            if (k > 0)
            {
                sb.Append(' ');
            }

            sb.Append(items[k].Serialize());
        }

        return sb.ToString();
    }

    /// <summary>The matrix of a whole transform attribute.</summary>
    internal static SvgMatrix Combine(string? text)
    {
        SvgMatrix m = SvgMatrix.Identity;
        foreach (SVGTransform t in ParseList(text))
        {
            m = m.Multiply(t.M);
        }

        return m;
    }
}
