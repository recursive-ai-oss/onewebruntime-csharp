using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml.Css;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Cssom;


/// <summary>How a colour channel turns a script value into a numeric value or the keyword <c>none</c> (CSS Typed OM §4.6 "rectify a CSSColor…").</summary>
internal enum ChannelKind
{
    /// <summary>A number or a percentage.</summary>
    RgbComponent,

    /// <summary>A percentage.</summary>
    Percent,

    /// <summary>A number.</summary>
    Number,

    /// <summary>An angle.</summary>
    Angle,
}

internal static class ColorChannels
{
    /// <summary>Rectifies one channel value; a <c>SyntaxError</c> when it does not fit the channel.</summary>
    public static CSSStyleValue Rectify(Union<double, CSSNumericValue, string, CSSKeywordValue> value, ChannelKind kind)
    {
        CSSStyleValue v;
        switch (value.Index)
        {
            case 1:
                double d = value.As1();
                v = kind switch
                {
                    ChannelKind.RgbComponent or ChannelKind.Percent => new CSSUnitValue(d * 100, "percent"),
                    ChannelKind.Number => new CSSUnitValue(d, "number"),
                    _ => new CSSUnitValue(d, "deg"),
                };
                return v;
            case 3:
                v = new CSSKeywordValue(value.As3());
                break;
            case 2:
                v = value.As2();
                break;
            default:
                v = value.As4();
                break;
        }

        if (v is CSSKeywordValue k)
        {
            return string.Equals(k.Value, "none", StringComparison.OrdinalIgnoreCase) ? k : throw WebErrors.Dom("'" + k.Value + "' is not a valid colour channel.", "SyntaxError");
        }

        var n = (CSSNumericValue)v;
        NumType t = n.NType;
        bool ok = kind switch
        {
            ChannelKind.RgbComponent => (t.IsNumber() || t.Matches(BaseType.Percent)) && t.Hint is null,
            ChannelKind.Percent => t.Matches(BaseType.Percent) && t.Hint is null,
            ChannelKind.Number => t.IsNumber() && t.Hint is null,
            _ => t.Matches(BaseType.Angle) && t.Hint is null,
        };
        return ok ? n : throw WebErrors.Dom("The value '" + n + "' does not fit this colour channel.", "SyntaxError");
    }

    public static Union<double, CSSNumericValue, string, CSSKeywordValue> Out(CSSStyleValue v) =>
        v is CSSKeywordValue k ? new Union<double, CSSNumericValue, string, CSSKeywordValue>(k) : new Union<double, CSSNumericValue, string, CSSKeywordValue>((CSSNumericValue)v);

    public static Union<double, CSSNumericValue> AlphaOut(CSSStyleValue v) => (CSSNumericValue)v;

    public static string Text(CSSStyleValue v) => v.Serialize();
}

/// <summary>CSS Typed OM §4.6 <c>CSSColorValue</c>: the abstract base of the colour function classes.</summary>
public partial class CSSColorValue
{
    /// <summary>The channels as written between the parentheses of the function.</summary>
    internal virtual string FunctionText(string name, params CSSStyleValue[] channels)
    {
        var sb = new StringBuilder(name).Append('(');
        for (int i = 0; i < channels.Length - 1; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(channels[i].Serialize());
        }

        sb.Append(" / ").Append(channels[^1].Serialize()).Append(')');
        return sb.ToString();
    }

    /// <summary>Implements <c>CSSColorValue.parse(cssText)</c> (§4.6): a colour written as a function, hex or name as the matching class; a system colour as its keyword.</summary>
    /// <param name="cssText">A <c>&lt;color&gt;</c>.</param>
    /// <exception cref="DomException"><c>SyntaxError</c> when the text is not a colour.</exception>
    public static partial Union<CSSColorValue, CSSStyleValue> Parse(string cssText)
    {
        ArgumentNullException.ThrowIfNull(cssText);
        return ColorParser.Parse(cssText) ?? throw WebErrors.Dom("'" + cssText + "' is not a colour.", "SyntaxError");
    }
}

/// <summary>Reads colour text into the typed colour classes.</summary>
internal static class ColorParser
{
    public static Union<CSSColorValue, CSSStyleValue>? Parse(string text)
    {
        List<ComponentValue> parts = TypedValues.Components(CssTree.ParseComponentValueList(text).Values);
        if (parts.Count != 1)
        {
            return null;
        }

        ComponentValue cv = parts[0];
        if (cv.Kind == ComponentValueKind.Function)
        {
            return FromFunction(cv);
        }

        if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind is CssTokenKind.Ident or CssTokenKind.Hash)
        {
            string name = cv.Raw.ToString();
            if (TypedValues.IsCssWide(name))
            {
                return null;
            }

            if (!CssColor.TryParse(name, out CssColor color))
            {
                return null;
            }

            if (color.SystemName is not null)
            {
                return new Union<CSSColorValue, CSSStyleValue>(new CSSKeywordValue(name.ToLowerInvariant()));
            }

            if (color.IsCurrentColor)
            {
                return new Union<CSSColorValue, CSSStyleValue>(new CSSKeywordValue("currentcolor"));
            }

            (byte r, byte g, byte b, double a) = color.ToRgba8();
            return new Union<CSSColorValue, CSSStyleValue>(new CSSRGB(new CSSUnitValue(r, "number"), new CSSUnitValue(g, "number"), new CSSUnitValue(b, "number"), new CSSUnitValue(Math.Round(a * 100, 4), "percent")));
        }

        return null;
    }

    private static CSSNumericValue? Channel(ComponentValue cv)
    {
        if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Ident && cv.Token.ValueEqualsIgnoreCase("none"))
        {
            return null;
        }

        return TypedValues.NumericOf(cv, false);
    }

    private static Union<double, CSSNumericValue, string, CSSKeywordValue> Component(ComponentValue cv, ChannelKind kind)
    {
        if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Ident && cv.Token.ValueEqualsIgnoreCase("none"))
        {
            return new Union<double, CSSNumericValue, string, CSSKeywordValue>(new CSSKeywordValue("none"));
        }

        CSSNumericValue n = TypedValues.NumericOf(cv, false) ?? throw WebErrors.Dom("Not a colour channel.", "SyntaxError");
        _ = kind;
        return new Union<double, CSSNumericValue, string, CSSKeywordValue>(n);
    }

    private static Union<CSSColorValue, CSSStyleValue>? FromFunction(ComponentValue fn)
    {
        var args = new List<ComponentValue>();
        foreach (ComponentValue cv in fn.Children)
        {
            if (cv.IsWhitespace || (cv.Kind == ComponentValueKind.Token && (cv.Token.Kind == CssTokenKind.Comma || (cv.Token.Kind == CssTokenKind.Delim && cv.Token.Value == "/"))))
            {
                continue;
            }

            args.Add(cv);
        }

        if (args.Count is not (3 or 4))
        {
            return null;
        }

        try
        {
            string name = fn.Token.Value.ToLowerInvariant();
            Union<double, CSSNumericValue, string, CSSKeywordValue> C(int i, ChannelKind k) => Component(args[i], k);
            Union<double, CSSNumericValue, string, CSSKeywordValue> alpha = args.Count == 4 ? Alpha(args[3]) : new Union<double, CSSNumericValue, string, CSSKeywordValue>(new CSSUnitValue(100, "percent"));
            CSSColorValue? result = name switch
            {
                "rgb" or "rgba" => new CSSRGB(C(0, ChannelKind.RgbComponent), C(1, ChannelKind.RgbComponent), C(2, ChannelKind.RgbComponent), alpha),
                "hsl" or "hsla" => new CSSHSL(C(0, ChannelKind.Angle), C(1, ChannelKind.Percent), C(2, ChannelKind.Percent), alpha),
                "hwb" => new CSSHWB((CSSNumericValue)AsNumeric(C(0, ChannelKind.Angle)), AsNumberish(C(1, ChannelKind.Percent)), AsNumberish(C(2, ChannelKind.Percent)), AsNumberish(alpha)),
                "lab" => new CSSLab(C(0, ChannelKind.Percent), C(1, ChannelKind.Number), C(2, ChannelKind.Number), alpha),
                "lch" => new CSSLCH(C(0, ChannelKind.Percent), C(1, ChannelKind.Percent), C(2, ChannelKind.Angle), alpha),
                "oklab" => new CSSOKLab(C(0, ChannelKind.Percent), C(1, ChannelKind.Number), C(2, ChannelKind.Number), alpha),
                "oklch" => new CSSOKLCH(C(0, ChannelKind.Percent), C(1, ChannelKind.Percent), C(2, ChannelKind.Angle), alpha),
                _ => (CSSColorValue?)null,
            };
            return result is null ? (Union<CSSColorValue, CSSStyleValue>?)null : new Union<CSSColorValue, CSSStyleValue>(result);
        }
        catch (DomException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Union<double, CSSNumericValue, string, CSSKeywordValue> Alpha(ComponentValue cv)
    {
        CSSNumericValue n = TypedValues.NumericOf(cv, false) ?? throw WebErrors.Dom("Not an alpha value.", "SyntaxError");
        // A number alpha is read as a fraction and kept as a percentage (§4.6).
        return n is CSSUnitValue { Unit: "number" } u ? new Union<double, CSSNumericValue, string, CSSKeywordValue>(new CSSUnitValue(Math.Round(u.Value * 100, 4), "percent")) : new Union<double, CSSNumericValue, string, CSSKeywordValue>(n);
    }

    private static CSSNumericValue AsNumeric(Union<double, CSSNumericValue, string, CSSKeywordValue> c) =>
        c.Is2 ? c.As2() : throw WebErrors.Dom("The channel must be a number.", "SyntaxError");

    private static Union<double, CSSNumericValue> AsNumberish(Union<double, CSSNumericValue, string, CSSKeywordValue> c) =>
        c.Is2 ? new Union<double, CSSNumericValue>(c.As2()) : throw WebErrors.Dom("The channel must be numeric.", "SyntaxError");
}

/// <summary>CSS Typed OM §4.6 <c>CSSRGB</c>: <c>rgb()</c>.</summary>
public partial class CSSRGB
{
    private CSSStyleValue _r = null!;
    private CSSStyleValue _g = null!;
    private CSSStyleValue _b = null!;
    private CSSStyleValue _alpha = null!;

    private partial void Construct(Union<double, CSSNumericValue, string, CSSKeywordValue> r, Union<double, CSSNumericValue, string, CSSKeywordValue> g, Union<double, CSSNumericValue, string, CSSKeywordValue> b, Union<double, CSSNumericValue, string, CSSKeywordValue> alpha)
    {
        _r = ColorChannels.Rectify(r, ChannelKind.RgbComponent);
        _g = ColorChannels.Rectify(g, ChannelKind.RgbComponent);
        _b = ColorChannels.Rectify(b, ChannelKind.RgbComponent);
        _alpha = ColorChannels.Rectify(alpha, ChannelKind.Percent);
    }

    internal static Union<double, CSSNumericValue, string, CSSKeywordValue> Wide(Union<double, CSSNumericValue> v) => v.Is1 ? new Union<double, CSSNumericValue, string, CSSKeywordValue>(v.As1()) : new Union<double, CSSNumericValue, string, CSSKeywordValue>(v.As2());

    /// <summary>Implements <c>r</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a number, a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> R { get => ColorChannels.Out(_r); set => _r = ColorChannels.Rectify(value, ChannelKind.RgbComponent); }

    /// <summary>Implements <c>g</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a number, a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> G { get => ColorChannels.Out(_g); set => _g = ColorChannels.Rectify(value, ChannelKind.RgbComponent); }

    /// <summary>Implements <c>b</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a number, a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> B { get => ColorChannels.Out(_b); set => _b = ColorChannels.Rectify(value, ChannelKind.RgbComponent); }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> Alpha { get => ColorChannels.Out(_alpha); set => _alpha = ColorChannels.Rectify(value, ChannelKind.Percent); }

    internal override string Serialize() => FunctionText("rgb", _r, _g, _b, _alpha);
}

/// <summary>CSS Typed OM §4.6 <c>CSSHSL</c>: <c>hsl()</c>.</summary>
public partial class CSSHSL
{
    private CSSStyleValue _h = null!;
    private CSSStyleValue _s = null!;
    private CSSStyleValue _l = null!;
    private CSSStyleValue _alpha = null!;

    private partial void Construct(Union<double, CSSNumericValue, string, CSSKeywordValue> h, Union<double, CSSNumericValue, string, CSSKeywordValue> s, Union<double, CSSNumericValue, string, CSSKeywordValue> l, Union<double, CSSNumericValue, string, CSSKeywordValue> alpha)
    {
        _h = ColorChannels.Rectify(h, ChannelKind.Angle);
        _s = ColorChannels.Rectify(s, ChannelKind.Percent);
        _l = ColorChannels.Rectify(l, ChannelKind.Percent);
        _alpha = ColorChannels.Rectify(alpha, ChannelKind.Percent);
    }

    /// <summary>Implements <c>h</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is an angle or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> H { get => ColorChannels.Out(_h); set => _h = ColorChannels.Rectify(value, ChannelKind.Angle); }

    /// <summary>Implements <c>s</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> S { get => ColorChannels.Out(_s); set => _s = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>l</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> L { get => ColorChannels.Out(_l); set => _l = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> Alpha { get => ColorChannels.Out(_alpha); set => _alpha = ColorChannels.Rectify(value, ChannelKind.Percent); }

    internal override string Serialize() => FunctionText("hsl", _h, _s, _l, _alpha);
}

/// <summary>CSS Typed OM §4.6 <c>CSSHWB</c>: <c>hwb()</c>.</summary>
public partial class CSSHWB
{
    private CSSStyleValue _h = null!;
    private CSSStyleValue _w = null!;
    private CSSStyleValue _b = null!;
    private CSSStyleValue _alpha = null!;

    private partial void Construct(CSSNumericValue h, Union<double, CSSNumericValue> w, Union<double, CSSNumericValue> b, Union<double, CSSNumericValue> alpha)
    {
        _h = ColorChannels.Rectify(new Union<double, CSSNumericValue, string, CSSKeywordValue>(h), ChannelKind.Angle);
        _w = ColorChannels.Rectify(CSSRGB.Wide(w), ChannelKind.Percent);
        _b = ColorChannels.Rectify(CSSRGB.Wide(b), ChannelKind.Percent);
        _alpha = ColorChannels.Rectify(CSSRGB.Wide(alpha), ChannelKind.Percent);
    }

    /// <summary>Implements <c>h</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is an angle.</exception>
    public virtual partial CSSNumericValue H { get => (CSSNumericValue)_h; set => _h = ColorChannels.Rectify(new Union<double, CSSNumericValue, string, CSSKeywordValue>(value), ChannelKind.Angle); }

    /// <summary>Implements <c>w</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage.</exception>
    public virtual partial Union<double, CSSNumericValue> W { get => ColorChannels.AlphaOut(_w); set => _w = ColorChannels.Rectify(CSSRGB.Wide(value), ChannelKind.Percent); }

    /// <summary>Implements <c>b</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage.</exception>
    public virtual partial Union<double, CSSNumericValue> B { get => ColorChannels.AlphaOut(_b); set => _b = ColorChannels.Rectify(CSSRGB.Wide(value), ChannelKind.Percent); }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage.</exception>
    public virtual partial Union<double, CSSNumericValue> Alpha { get => ColorChannels.AlphaOut(_alpha); set => _alpha = ColorChannels.Rectify(CSSRGB.Wide(value), ChannelKind.Percent); }

    internal override string Serialize() => FunctionText("hwb", _h, _w, _b, _alpha);
}

/// <summary>CSS Typed OM §4.6 <c>CSSLab</c>: <c>lab()</c>.</summary>
public partial class CSSLab
{
    private CSSStyleValue _l = null!;
    private CSSStyleValue _a = null!;
    private CSSStyleValue _b = null!;
    private CSSStyleValue _alpha = null!;

    private partial void Construct(Union<double, CSSNumericValue, string, CSSKeywordValue> l, Union<double, CSSNumericValue, string, CSSKeywordValue> a, Union<double, CSSNumericValue, string, CSSKeywordValue> b, Union<double, CSSNumericValue, string, CSSKeywordValue> alpha)
    {
        _l = ColorChannels.Rectify(l, ChannelKind.Percent);
        _a = ColorChannels.Rectify(a, ChannelKind.Number);
        _b = ColorChannels.Rectify(b, ChannelKind.Number);
        _alpha = ColorChannels.Rectify(alpha, ChannelKind.Percent);
    }

    /// <summary>Implements <c>l</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> L { get => ColorChannels.Out(_l); set => _l = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>a</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a number or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> A { get => ColorChannels.Out(_a); set => _a = ColorChannels.Rectify(value, ChannelKind.Number); }

    /// <summary>Implements <c>b</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a number or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> B { get => ColorChannels.Out(_b); set => _b = ColorChannels.Rectify(value, ChannelKind.Number); }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> Alpha { get => ColorChannels.Out(_alpha); set => _alpha = ColorChannels.Rectify(value, ChannelKind.Percent); }

    internal override string Serialize() => FunctionText("lab", _l, _a, _b, _alpha);
}

/// <summary>CSS Typed OM §4.6 <c>CSSLCH</c>: <c>lch()</c>.</summary>
public partial class CSSLCH
{
    private CSSStyleValue _l = null!;
    private CSSStyleValue _c = null!;
    private CSSStyleValue _h = null!;
    private CSSStyleValue _alpha = null!;

    private partial void Construct(Union<double, CSSNumericValue, string, CSSKeywordValue> l, Union<double, CSSNumericValue, string, CSSKeywordValue> c, Union<double, CSSNumericValue, string, CSSKeywordValue> h, Union<double, CSSNumericValue, string, CSSKeywordValue> alpha)
    {
        _l = ColorChannels.Rectify(l, ChannelKind.Percent);
        _c = ColorChannels.Rectify(c, ChannelKind.Percent);
        _h = ColorChannels.Rectify(h, ChannelKind.Angle);
        _alpha = ColorChannels.Rectify(alpha, ChannelKind.Percent);
    }

    /// <summary>Implements <c>l</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> L { get => ColorChannels.Out(_l); set => _l = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>c</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> C { get => ColorChannels.Out(_c); set => _c = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>h</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is an angle or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> H { get => ColorChannels.Out(_h); set => _h = ColorChannels.Rectify(value, ChannelKind.Angle); }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> Alpha { get => ColorChannels.Out(_alpha); set => _alpha = ColorChannels.Rectify(value, ChannelKind.Percent); }

    internal override string Serialize() => FunctionText("lch", _l, _c, _h, _alpha);
}

/// <summary>CSS Typed OM §4.6 <c>CSSOKLab</c>: <c>oklab()</c>.</summary>
public partial class CSSOKLab
{
    private CSSStyleValue _l = null!;
    private CSSStyleValue _a = null!;
    private CSSStyleValue _b = null!;
    private CSSStyleValue _alpha = null!;

    private partial void Construct(Union<double, CSSNumericValue, string, CSSKeywordValue> l, Union<double, CSSNumericValue, string, CSSKeywordValue> a, Union<double, CSSNumericValue, string, CSSKeywordValue> b, Union<double, CSSNumericValue, string, CSSKeywordValue> alpha)
    {
        _l = ColorChannels.Rectify(l, ChannelKind.Percent);
        _a = ColorChannels.Rectify(a, ChannelKind.Number);
        _b = ColorChannels.Rectify(b, ChannelKind.Number);
        _alpha = ColorChannels.Rectify(alpha, ChannelKind.Percent);
    }

    /// <summary>Implements <c>l</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> L { get => ColorChannels.Out(_l); set => _l = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>a</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a number or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> A { get => ColorChannels.Out(_a); set => _a = ColorChannels.Rectify(value, ChannelKind.Number); }

    /// <summary>Implements <c>b</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a number or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> B { get => ColorChannels.Out(_b); set => _b = ColorChannels.Rectify(value, ChannelKind.Number); }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> Alpha { get => ColorChannels.Out(_alpha); set => _alpha = ColorChannels.Rectify(value, ChannelKind.Percent); }

    internal override string Serialize() => FunctionText("oklab", _l, _a, _b, _alpha);
}

/// <summary>CSS Typed OM §4.6 <c>CSSOKLCH</c>: <c>oklch()</c>.</summary>
public partial class CSSOKLCH
{
    private CSSStyleValue _l = null!;
    private CSSStyleValue _c = null!;
    private CSSStyleValue _h = null!;
    private CSSStyleValue _alpha = null!;

    private partial void Construct(Union<double, CSSNumericValue, string, CSSKeywordValue> l, Union<double, CSSNumericValue, string, CSSKeywordValue> c, Union<double, CSSNumericValue, string, CSSKeywordValue> h, Union<double, CSSNumericValue, string, CSSKeywordValue> alpha)
    {
        _l = ColorChannels.Rectify(l, ChannelKind.Percent);
        _c = ColorChannels.Rectify(c, ChannelKind.Percent);
        _h = ColorChannels.Rectify(h, ChannelKind.Angle);
        _alpha = ColorChannels.Rectify(alpha, ChannelKind.Percent);
    }

    /// <summary>Implements <c>l</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> L { get => ColorChannels.Out(_l); set => _l = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>c</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> C { get => ColorChannels.Out(_c); set => _c = ColorChannels.Rectify(value, ChannelKind.Percent); }

    /// <summary>Implements <c>h</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is an angle or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> H { get => ColorChannels.Out(_h); set => _h = ColorChannels.Rectify(value, ChannelKind.Angle); }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue, string, CSSKeywordValue> Alpha { get => ColorChannels.Out(_alpha); set => _alpha = ColorChannels.Rectify(value, ChannelKind.Percent); }

    internal override string Serialize() => FunctionText("oklch", _l, _c, _h, _alpha);
}

/// <summary>CSS Typed OM §4.6 <c>CSSColor</c>: <c>color()</c>.</summary>
public partial class CSSColor
{
    private CSSStyleValue _space = null!;
    private List<Union<double, CSSNumericValue, string, CSSKeywordValue>> _channels = [];
    private CSSStyleValue _alpha = null!;

    private partial void Construct(Union<string, CSSKeywordValue> colorSpace, IReadOnlyList<Union<double, CSSNumericValue, string, CSSKeywordValue>> channels, Union<double, CSSNumericValue> alpha)
    {
        ArgumentNullException.ThrowIfNull(channels);
        _space = colorSpace.Is2 ? colorSpace.As2() : new CSSKeywordValue(colorSpace.As1());
        _channels = [.. channels];
        _alpha = ColorChannels.Rectify(CSSRGB.Wide(alpha), ChannelKind.Percent);
    }

    /// <summary>Implements <c>colorSpace</c>.</summary>
    public virtual partial Union<string, CSSKeywordValue> ColorSpace
    {
        get => (CSSKeywordValue)_space;
        set => _space = value.Is2 ? value.As2() : new CSSKeywordValue(value.As1());
    }

    /// <summary>Implements <c>channels</c>: the channel values, each a number, a percentage or <c>none</c>.</summary>
    public virtual partial IList<Union<double, CSSNumericValue, string, CSSKeywordValue>> Channels
    {
        get => _channels;
        set => _channels = [.. value];
    }

    /// <summary>Implements <c>alpha</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> unless the value is a percentage or <c>none</c>.</exception>
    public virtual partial Union<double, CSSNumericValue> Alpha
    {
        get => ColorChannels.AlphaOut(_alpha);
        set => _alpha = ColorChannels.Rectify(CSSRGB.Wide(value), ChannelKind.Percent);
    }

    internal override string Serialize()
    {
        var sb = new StringBuilder("color(").Append(_space.Serialize());
        foreach (Union<double, CSSNumericValue, string, CSSKeywordValue> c in _channels)
        {
            sb.Append(' ').Append(ColorChannels.Rectify(c, ChannelKind.RgbComponent).Serialize());
        }

        return sb.Append(" / ").Append(_alpha.Serialize()).Append(')').ToString();
    }
}
