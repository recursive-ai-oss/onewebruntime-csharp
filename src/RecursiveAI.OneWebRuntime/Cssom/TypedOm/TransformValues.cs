using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Cssom;


/// <summary>Helpers the transform components share.</summary>
internal static class TransformMath
{
    /// <summary>"Matches &lt;length-percentage&gt;" (§4.3.2).</summary>
    public static bool IsLengthPercentage(CSSNumericValue v)
    {
        NumType t = v.NType;
        return (t.Matches(BaseType.Length) && t.Hint is null or BaseType.Length) || (t.Matches(BaseType.Percent) && t.Hint is null);
    }

    public static bool IsLength(CSSNumericValue v) => v.NType.Matches(BaseType.Length) && v.NType.Hint is null;

    public static bool IsAngle(CSSNumericValue v) => v.NType.Matches(BaseType.Angle) && v.NType.Hint is null;

    public static bool IsNumber(CSSNumericValue v) => v.NType.IsNumber() && v.NType.Hint is null;

    public static CSSNumericValue Length(CSSNumericValue v, string what) =>
        IsLength(v) ? v : throw WebErrors.TypeError(what + " must be a length.");

    public static CSSNumericValue LengthPercentage(CSSNumericValue v, string what) =>
        IsLengthPercentage(v) ? v : throw WebErrors.TypeError(what + " must be a length or percentage.");

    public static CSSNumericValue Angle(CSSNumericValue v, string what) =>
        IsAngle(v) ? v : throw WebErrors.TypeError(what + " must be an angle.");

    public static CSSNumericValue Number(Union<double, CSSNumericValue> v, string what)
    {
        CSSNumericValue r = CSSNumericValue.Rectify(v);
        return IsNumber(r) ? r : throw WebErrors.TypeError(what + " must be a number.");
    }

    /// <summary>The value in px, or a TypeError for relative lengths and percentages (§4.4 toMatrix).</summary>
    public static double Px(CSSNumericValue v)
    {
        try
        {
            return v.To("px").Value;
        }
        catch (ArgumentException)
        {
            throw WebErrors.TypeError("The length '" + v + "' is not an absolute length, so no matrix can be made from it.");
        }
    }

    public static double Degrees(CSSNumericValue v) => v.To("deg").Value;

    public static double Plain(CSSNumericValue v) => v.To("number").Value;

    public static DOMMatrix Identity() => DOMMatrixReadOnly.Make(DOMMatrixReadOnly.Identity(), true);

    /// <summary>A matrix with the 2D flag set as the component says; a flattened matrix keeps only the 2D entries.</summary>
    public static DOMMatrix Finish(DOMMatrix m, bool is2D)
    {
        if (!is2D)
        {
            return DOMMatrixReadOnly.Make(m.Elements, false);
        }

        double[] e = DOMMatrixReadOnly.Identity();
        e[0] = m.Elements[0];
        e[1] = m.Elements[1];
        e[4] = m.Elements[4];
        e[5] = m.Elements[5];
        e[12] = m.Elements[12];
        e[13] = m.Elements[13];
        return DOMMatrixReadOnly.Make(e, true);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSTransformComponent</c>: one transform function.</summary>
public partial class CSSTransformComponent
{
    private bool _is2D = true;

    /// <summary>Implements <c>is2D</c>; skew and perspective components ignore the setter.</summary>
    public virtual partial bool Is2D
    {
        get => _is2D;
        set => _is2D = value;
    }

    internal void SetIs2D(bool value) => _is2D = value;

    /// <summary>The §6.6 serialization.</summary>
    internal virtual string Serialize() => string.Empty;

    /// <summary>Implements the stringifier (§6.6).</summary>
    public override partial string ToString() => Serialize();

    /// <summary>Implements <c>toMatrix()</c> (§4.4).</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when a length is not absolute.</exception>
    public virtual partial DOMMatrix ToMatrix() => throw new InvalidOperationException();
}

/// <summary>CSS Typed OM §4.4 <c>CSSTransformValue</c>: a list of transform components.</summary>
public partial class CSSTransformValue
{
    private readonly List<CSSTransformComponent> _items = [];

    private partial void Construct(IReadOnlyList<CSSTransformComponent> transforms)
    {
        ArgumentNullException.ThrowIfNull(transforms);
        if (transforms.Count == 0)
        {
            throw WebErrors.TypeError("A CSSTransformValue needs at least one transform component.");
        }

        _items.AddRange(transforms);
    }

    internal static CSSTransformValue Of(List<CSSTransformComponent> items)
    {
        var v = new CSSTransformValue(items);
        return v;
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => (uint)_items.Count;

    /// <summary>Implements <c>is2D</c>: true when every component is 2D.</summary>
    public virtual partial bool Is2D
    {
        get
        {
            foreach (CSSTransformComponent c in _items)
            {
                if (!c.Is2D)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Implements <c>toMatrix()</c>: the product of the components' matrices.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when a component has a length that is not absolute.</exception>
    public virtual partial DOMMatrix ToMatrix()
    {
        DOMMatrix m = TransformMath.Identity();
        foreach (CSSTransformComponent c in _items)
        {
            DOMMatrix f = c.ToMatrix();
            m = m.PostMultiply(f.Elements, f.TwoD);
        }

        return m;
    }

    /// <summary>Implements the indexed getter and setter (§4.4): setting the index one past the end appends; further out is a <c>RangeError</c>.</summary>
    /// <param name="index">Zero-based.</param>
    /// <exception cref="ArgumentOutOfRangeException">The getter past the end (script sees <c>undefined</c>); the setter more than one past the end.</exception>
    public virtual partial CSSTransformComponent this[uint index]
    {
        get => index < _items.Count ? _items[(int)index] : throw new ArgumentOutOfRangeException(nameof(index));
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (index < _items.Count)
            {
                _items[(int)index] = value;
            }
            else if (index == _items.Count)
            {
                _items.Add(value);
            }
            else
            {
                throw WebErrors.RangeError("The index " + index + " is past the end of the list.");
            }
        }
    }

    /// <summary>Implements the iterator.</summary>
    public virtual partial IEnumerator<CSSTransformComponent> GetEnumerator() => _items.GetEnumerator();

    internal override string Serialize()
    {
        var parts = new List<string>(_items.Count);
        foreach (CSSTransformComponent c in _items)
        {
            parts.Add(c.Serialize());
        }

        return string.Join(" ", parts);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSTranslate</c>.</summary>
public partial class CSSTranslate
{
    private CSSNumericValue _x = null!;
    private CSSNumericValue _y = null!;
    private CSSNumericValue _z = null!;

    private partial void Construct(CSSNumericValue x, CSSNumericValue y, CSSNumericValue? z)
    {
        _x = TransformMath.LengthPercentage(x, "x");
        _y = TransformMath.LengthPercentage(y, "y");
        if (z is not null)
        {
            _z = TransformMath.Length(z, "z");
            SetIs2D(false);
        }
        else
        {
            _z = new CSSUnitValue(0, "px");
            SetIs2D(true);
        }
    }

    /// <summary>Implements <c>x</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a length or percentage.</exception>
    public virtual partial CSSNumericValue X
    {
        get => _x;
        set => _x = TransformMath.LengthPercentage(value, "x");
    }

    /// <summary>Implements <c>y</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a length or percentage.</exception>
    public virtual partial CSSNumericValue Y
    {
        get => _y;
        set => _y = TransformMath.LengthPercentage(value, "y");
    }

    /// <summary>Implements <c>z</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a length.</exception>
    public virtual partial CSSNumericValue Z
    {
        get => _z;
        set => _z = TransformMath.Length(value, "z");
    }

    internal override string Serialize() => Is2D
        ? "translate(" + _x.Serialize() + ", " + _y.Serialize() + ")"
        : "translate3d(" + _x.Serialize() + ", " + _y.Serialize() + ", " + _z.Serialize() + ")";

    /// <summary>Implements <c>toMatrix()</c>.</summary>
    public override DOMMatrix ToMatrix()
    {
        double x = TransformMath.Px(_x);
        double y = TransformMath.Px(_y);
        double z = Is2D ? 0 : TransformMath.Px(_z);
        return TransformMath.Finish(TransformMath.Identity().Translate(x, y, z), Is2D);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSRotate</c>.</summary>
public partial class CSSRotate
{
    private CSSNumericValue _x = null!;
    private CSSNumericValue _y = null!;
    private CSSNumericValue _z = null!;
    private CSSNumericValue _angle = null!;

    private partial void Construct(CSSNumericValue angle)
    {
        _angle = TransformMath.Angle(angle, "angle");
        _x = new CSSUnitValue(0, "number");
        _y = new CSSUnitValue(0, "number");
        _z = new CSSUnitValue(1, "number");
        SetIs2D(true);
    }

    private partial void Construct(Union<double, CSSNumericValue> x, Union<double, CSSNumericValue> y, Union<double, CSSNumericValue> z, CSSNumericValue angle)
    {
        _angle = TransformMath.Angle(angle, "angle");
        _x = TransformMath.Number(x, "x");
        _y = TransformMath.Number(y, "y");
        _z = TransformMath.Number(z, "z");
        SetIs2D(false);
    }

    /// <summary>Implements <c>x</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a number.</exception>
    public virtual partial Union<double, CSSNumericValue> X
    {
        get => _x;
        set => _x = TransformMath.Number(value, "x");
    }

    /// <summary>Implements <c>y</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a number.</exception>
    public virtual partial Union<double, CSSNumericValue> Y
    {
        get => _y;
        set => _y = TransformMath.Number(value, "y");
    }

    /// <summary>Implements <c>z</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a number.</exception>
    public virtual partial Union<double, CSSNumericValue> Z
    {
        get => _z;
        set => _z = TransformMath.Number(value, "z");
    }

    /// <summary>Implements <c>angle</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is an angle.</exception>
    public virtual partial CSSNumericValue Angle
    {
        get => _angle;
        set => _angle = TransformMath.Angle(value, "angle");
    }

    internal override string Serialize() => Is2D
        ? "rotate(" + _angle.Serialize() + ")"
        : "rotate3d(" + _x.Serialize() + ", " + _y.Serialize() + ", " + _z.Serialize() + "," + _angle.Serialize() + ")";

    /// <summary>Implements <c>toMatrix()</c>.</summary>
    public override DOMMatrix ToMatrix()
    {
        double angle = TransformMath.Degrees(_angle);
        DOMMatrix m = Is2D
            ? TransformMath.Identity().RotateAxisAngle(0, 0, 1, angle)
            : TransformMath.Identity().RotateAxisAngle(TransformMath.Plain(_x), TransformMath.Plain(_y), TransformMath.Plain(_z), angle);
        return TransformMath.Finish(m, Is2D);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSScale</c>.</summary>
public partial class CSSScale
{
    private CSSNumericValue _x = null!;
    private CSSNumericValue _y = null!;
    private CSSNumericValue _z = null!;

    private partial void Construct(Union<double, CSSNumericValue> x, Union<double, CSSNumericValue> y, Union<double, CSSNumericValue>? z)
    {
        _x = TransformMath.Number(x, "x");
        _y = TransformMath.Number(y, "y");
        if (z is { } zz)
        {
            _z = TransformMath.Number(zz, "z");
            SetIs2D(false);
        }
        else
        {
            _z = new CSSUnitValue(1, "number");
            SetIs2D(true);
        }
    }

    /// <summary>Implements <c>x</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a number.</exception>
    public virtual partial Union<double, CSSNumericValue> X
    {
        get => _x;
        set => _x = TransformMath.Number(value, "x");
    }

    /// <summary>Implements <c>y</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a number.</exception>
    public virtual partial Union<double, CSSNumericValue> Y
    {
        get => _y;
        set => _y = TransformMath.Number(value, "y");
    }

    /// <summary>Implements <c>z</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is a number.</exception>
    public virtual partial Union<double, CSSNumericValue> Z
    {
        get => _z;
        set => _z = TransformMath.Number(value, "z");
    }

    internal override string Serialize()
    {
        if (!Is2D)
        {
            return "scale3d(" + _x.Serialize() + ", " + _y.Serialize() + ", " + _z.Serialize() + ")";
        }

        return _x.Equals_([_y]) ? "scale(" + _x.Serialize() + ")" : "scale(" + _x.Serialize() + ", " + _y.Serialize() + ")";
    }

    /// <summary>Implements <c>toMatrix()</c>.</summary>
    public override DOMMatrix ToMatrix()
    {
        double z = Is2D ? 1 : TransformMath.Plain(_z);
        return TransformMath.Finish(TransformMath.Identity().Scale(TransformMath.Plain(_x), TransformMath.Plain(_y), z, 0, 0, 0), Is2D);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSSkew</c>.</summary>
public partial class CSSSkew
{
    private CSSNumericValue _ax = null!;
    private CSSNumericValue _ay = null!;

    private partial void Construct(CSSNumericValue ax, CSSNumericValue ay)
    {
        _ax = TransformMath.Angle(ax, "ax");
        _ay = TransformMath.Angle(ay, "ay");
    }

    /// <summary>Implements <c>is2D</c>; always true, the setter does nothing.</summary>
    public override bool Is2D
    {
        get => true;
        set { }
    }

    /// <summary>Implements <c>ax</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is an angle.</exception>
    public virtual partial CSSNumericValue Ax
    {
        get => _ax;
        set => _ax = TransformMath.Angle(value, "ax");
    }

    /// <summary>Implements <c>ay</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is an angle.</exception>
    public virtual partial CSSNumericValue Ay
    {
        get => _ay;
        set => _ay = TransformMath.Angle(value, "ay");
    }

    internal override string Serialize() =>
        _ay is CSSUnitValue { Value: 0 } ? "skew(" + _ax.Serialize() + ")" : "skew(" + _ax.Serialize() + ", " + _ay.Serialize() + ")";

    /// <summary>Implements <c>toMatrix()</c>.</summary>
    public override DOMMatrix ToMatrix()
    {
        double[] e = DOMMatrixReadOnly.Identity();
        e[4] = Math.Tan(TransformMath.Degrees(_ax) * Math.PI / 180);
        e[1] = Math.Tan(TransformMath.Degrees(_ay) * Math.PI / 180);
        return DOMMatrixReadOnly.Make(e, true);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSSkewX</c>.</summary>
public partial class CSSSkewX
{
    private CSSNumericValue _ax = null!;

    private partial void Construct(CSSNumericValue ax) => _ax = TransformMath.Angle(ax, "ax");

    /// <summary>Implements <c>is2D</c>; always true, the setter does nothing.</summary>
    public override bool Is2D
    {
        get => true;
        set { }
    }

    /// <summary>Implements <c>ax</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is an angle.</exception>
    public virtual partial CSSNumericValue Ax
    {
        get => _ax;
        set => _ax = TransformMath.Angle(value, "ax");
    }

    internal override string Serialize() => "skewX(" + _ax.Serialize() + ")";

    /// <summary>Implements <c>toMatrix()</c>.</summary>
    public override DOMMatrix ToMatrix()
    {
        double[] e = DOMMatrixReadOnly.Identity();
        e[4] = Math.Tan(TransformMath.Degrees(_ax) * Math.PI / 180);
        return DOMMatrixReadOnly.Make(e, true);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSSkewY</c>.</summary>
public partial class CSSSkewY
{
    private CSSNumericValue _ay = null!;

    private partial void Construct(CSSNumericValue ay) => _ay = TransformMath.Angle(ay, "ay");

    /// <summary>Implements <c>is2D</c>; always true, the setter does nothing.</summary>
    public override bool Is2D
    {
        get => true;
        set { }
    }

    /// <summary>Implements <c>ay</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> unless the value is an angle.</exception>
    public virtual partial CSSNumericValue Ay
    {
        get => _ay;
        set => _ay = TransformMath.Angle(value, "ay");
    }

    internal override string Serialize() => "skewY(" + _ay.Serialize() + ")";

    /// <summary>Implements <c>toMatrix()</c>.</summary>
    public override DOMMatrix ToMatrix()
    {
        double[] e = DOMMatrixReadOnly.Identity();
        e[1] = Math.Tan(TransformMath.Degrees(_ay) * Math.PI / 180);
        return DOMMatrixReadOnly.Make(e, true);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSPerspective</c>.</summary>
public partial class CSSPerspective
{
    private CSSNumericValue? _length;
    private CSSKeywordValue? _none;

    private partial void Construct(Union<CSSNumericValue, string, CSSKeywordValue> length)
    {
        Set(length);
        SetIs2D(false);
    }

    private void Set(Union<CSSNumericValue, string, CSSKeywordValue> value)
    {
        if (value.Is1)
        {
            _length = TransformMath.Length(value.As1(), "length");
            _none = null;
            return;
        }

        CSSKeywordValue keyword = value.Is3 ? value.As3() : new CSSKeywordValue(value.As2());
        if (!string.Equals(keyword.Value, "none", StringComparison.OrdinalIgnoreCase))
        {
            throw WebErrors.TypeError("The perspective must be a length or none.");
        }

        _none = keyword;
        _length = null;
    }

    /// <summary>Implements <c>is2D</c>; always false, the setter does nothing.</summary>
    public override bool Is2D
    {
        get => false;
        set { }
    }

    /// <summary>Implements <c>length</c>: a length or the keyword <c>none</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for anything else.</exception>
    public virtual partial Union<CSSNumericValue, string, CSSKeywordValue> Length
    {
        get => _length is not null ? new Union<CSSNumericValue, string, CSSKeywordValue>(_length) : new Union<CSSNumericValue, string, CSSKeywordValue>(_none!);
        set => Set(value);
    }

    internal override string Serialize() => "perspective(" + (_length is CSSUnitValue u ? u.SerializeMin(0) : _length?.Serialize() ?? "none") + ")";

    /// <summary>Implements <c>toMatrix()</c>.</summary>
    public override DOMMatrix ToMatrix()
    {
        double[] e = DOMMatrixReadOnly.Identity();
        if (_length is not null)
        {
            double d = TransformMath.Px(_length);
            if (d > 0)
            {
                e[11] = -1 / d;
            }
        }

        return DOMMatrixReadOnly.Make(e, false);
    }
}

/// <summary>CSS Typed OM §4.4 <c>CSSMatrixComponent</c>.</summary>
public partial class CSSMatrixComponent
{
    private DOMMatrix _matrix = null!;

    private partial void Construct(DOMMatrixReadOnly matrix, CSSMatrixComponentOptions? options)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        _matrix = DOMMatrixReadOnly.Make((double[])matrix.Elements.Clone(), matrix.TwoD);
        SetIs2D(options?.Is2D ?? matrix.Is2D);
    }

    /// <summary>Implements <c>matrix</c>: the matrix the component holds; changing it changes the component.</summary>
    public virtual partial DOMMatrix Matrix
    {
        get => _matrix;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _matrix = value;
        }
    }

    internal override string Serialize() => _matrix.ToString();

    /// <summary>Implements <c>toMatrix()</c>: a new matrix, flattened to 2D when the component is.</summary>
    public override DOMMatrix ToMatrix() => TransformMath.Finish(DOMMatrixReadOnly.Make((double[])_matrix.Elements.Clone(), _matrix.TwoD), Is2D);
}
