using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Geometry;

/// <summary>
/// Geometry Interfaces §6 <c>DOMMatrixReadOnly</c>: a 4x4 matrix in column-major element order (<c>m11</c>..<c>m14</c> is the first column,
/// <c>m41</c>..<c>m43</c> the translation) and the <c>is2D</c> flag. The transformation methods return new matrices; the mutable
/// <see cref="DOMMatrix"/> changes itself.
/// </summary>
public partial class DOMMatrixReadOnly
{
    // Element (column c, row r) lives at [c * 4 + r], so index 0 is m11, 1 is m12, 4 is m21, 12 is m41 (§6, "m11 element").
    internal double[] Elements = Identity();
    internal bool TwoD = true;

    internal static double[] Identity() => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

    private partial void Construct(Union<string, IReadOnlyList<double>>? init) => Initialize(init);

    // §6.3 "the DOMMatrixReadOnly(init) and DOMMatrix(init) constructors".
    internal void Initialize(Union<string, IReadOnlyList<double>>? init)
    {
        if (init is not { } u || u.Index == 0)
        {
            return;
        }
        if (u.Is1)
        {
            Parse(u.As1(), out Elements, out TwoD);
            return;
        }
        var list = u.As2();
        var (e, twoD) = FromArray([.. list]);
        Elements = e;
        TwoD = twoD;
    }

    private static double[] From2D(double a, double b, double c, double d, double e, double f) => [a, b, 0, 0, c, d, 0, 0, 0, 0, 1, 0, e, f, 0, 1];

    /// <summary>Implements <c>a</c>/<c>m11</c>.</summary>
    public virtual partial double A => Elements[0];

    /// <summary>Implements <c>b</c>/<c>m12</c>.</summary>
    public virtual partial double B => Elements[1];

    /// <summary>Implements <c>c</c>/<c>m21</c>.</summary>
    public virtual partial double C => Elements[4];

    /// <summary>Implements <c>d</c>/<c>m22</c>.</summary>
    public virtual partial double D => Elements[5];

    /// <summary>Implements <c>e</c>/<c>m41</c>.</summary>
    public virtual partial double E => Elements[12];

    /// <summary>Implements <c>f</c>/<c>m42</c>.</summary>
    public virtual partial double F => Elements[13];

    /// <summary>Implements <c>m11</c>.</summary>
    public virtual partial double M11 => Elements[0];

    /// <summary>Implements <c>m12</c>.</summary>
    public virtual partial double M12 => Elements[1];

    /// <summary>Implements <c>m13</c>.</summary>
    public virtual partial double M13 => Elements[2];

    /// <summary>Implements <c>m14</c>.</summary>
    public virtual partial double M14 => Elements[3];

    /// <summary>Implements <c>m21</c>.</summary>
    public virtual partial double M21 => Elements[4];

    /// <summary>Implements <c>m22</c>.</summary>
    public virtual partial double M22 => Elements[5];

    /// <summary>Implements <c>m23</c>.</summary>
    public virtual partial double M23 => Elements[6];

    /// <summary>Implements <c>m24</c>.</summary>
    public virtual partial double M24 => Elements[7];

    /// <summary>Implements <c>m31</c>.</summary>
    public virtual partial double M31 => Elements[8];

    /// <summary>Implements <c>m32</c>.</summary>
    public virtual partial double M32 => Elements[9];

    /// <summary>Implements <c>m33</c>.</summary>
    public virtual partial double M33 => Elements[10];

    /// <summary>Implements <c>m34</c>.</summary>
    public virtual partial double M34 => Elements[11];

    /// <summary>Implements <c>m41</c>.</summary>
    public virtual partial double M41 => Elements[12];

    /// <summary>Implements <c>m42</c>.</summary>
    public virtual partial double M42 => Elements[13];

    /// <summary>Implements <c>m43</c>.</summary>
    public virtual partial double M43 => Elements[14];

    /// <summary>Implements <c>m44</c>.</summary>
    public virtual partial double M44 => Elements[15];

    /// <summary>Implements <c>is2D</c>: false once a 3D operation or element was involved.</summary>
    public virtual partial bool Is2D => TwoD;

    /// <summary>Implements <c>isIdentity</c>.</summary>
    public virtual partial bool IsIdentity
    {
        get
        {
            double[] id = Identity();
            for (int i = 0; i < 16; i++)
            {
                if (Elements[i] != id[i])
                {
                    return false;
                }
            }
            return true;
        }
    }

    // ---- creating (§6.1, §6.3) ----

    /// <summary>Makes a mutable matrix with the given elements.</summary>
    internal static DOMMatrix Make(double[] elements, bool twoD)
    {
        var m = new DOMMatrix();
        Array.Copy(elements, m.Elements, 16);
        m.TwoD = twoD;
        return m;
    }

    /// <summary>§6.1 "validate and fixup": the elements and is2D a <see cref="DOMMatrixInit"/> describes.</summary>
    /// <exception cref="System.ArgumentException">The aliases disagree, or 3D values contradict <c>is2D: true</c>.</exception>
    internal static (double[] Elements, bool TwoD) FromInit(DOMMatrixInit? init)
    {
        init ??= new DOMMatrixInit();
        double m11 = Pick(init.A, init.M11, 1, "a", "m11");
        double m12 = Pick(init.B, init.M12, 0, "b", "m12");
        double m21 = Pick(init.C, init.M21, 0, "c", "m21");
        double m22 = Pick(init.D, init.M22, 1, "d", "m22");
        double m41 = Pick(init.E, init.M41, 0, "e", "m41");
        double m42 = Pick(init.F, init.M42, 0, "f", "m42");
        bool has3D = !IsZero(init.M13) || !IsZero(init.M14) || !IsZero(init.M23) || !IsZero(init.M24) || !IsZero(init.M31) || !IsZero(init.M32)
            || !IsZero(init.M34) || !IsZero(init.M43) || init.M33 != 1 || init.M44 != 1;
        if (init.Is2D == true && has3D)
        {
            throw WebErrors.TypeError("is2D is true but the matrix has 3D values.");
        }
        bool twoD = init.Is2D ?? !has3D;
        double[] e = [m11, m12, init.M13, init.M14, m21, m22, init.M23, init.M24, init.M31, init.M32, init.M33, init.M34, m41, m42, init.M43, init.M44];
        return (e, twoD);
    }

    private static bool IsZero(double v) => v == 0;

    // "SameValueZero(a, m11) is false" with both present is a TypeError; one present wins over the default.
    private static double Pick(double? alias, double? element, double fallback, string aliasName, string elementName)
    {
        if (alias is { } a && element is { } e && !(a == e || (double.IsNaN(a) && double.IsNaN(e))))
        {
            throw WebErrors.TypeError("The members " + aliasName + " and " + elementName + " must have the same value.");
        }
        return element ?? alias ?? fallback;
    }

    /// <summary>Implements <c>DOMMatrixReadOnly.fromMatrix(other)</c>.</summary>
    /// <param name="other">The dictionary; null is the identity.</param>
    public static partial DOMMatrixReadOnly FromMatrix(DOMMatrixInit? other)
    {
        var (e, twoD) = FromInit(other);
        return MakeReadOnly(e, twoD);
    }

    /// <summary>Implements <c>DOMMatrixReadOnly.fromFloat32Array(array32)</c>: 6 or 16 elements.</summary>
    /// <exception cref="System.ArgumentException">The array has another length.</exception>
    public static partial DOMMatrixReadOnly FromFloat32Array(Memory<float> array32)
    {
        var (e, twoD) = FromArray(Widen(array32));
        return MakeReadOnly(e, twoD);
    }

    /// <summary>Implements <c>DOMMatrixReadOnly.fromFloat64Array(array64)</c>: 6 or 16 elements.</summary>
    /// <exception cref="System.ArgumentException">The array has another length.</exception>
    public static partial DOMMatrixReadOnly FromFloat64Array(Memory<double> array64)
    {
        var (e, twoD) = FromArray(array64.ToArray());
        return MakeReadOnly(e, twoD);
    }

    internal static double[] Widen(Memory<float> array)
    {
        var s = array.Span;
        double[] values = new double[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            values[i] = s[i];
        }
        return values;
    }

    private static DOMMatrixReadOnly MakeReadOnly(double[] elements, bool twoD)
    {
        var m = new DOMMatrixReadOnly();
        Array.Copy(elements, m.Elements, 16);
        m.TwoD = twoD;
        return m;
    }

    internal static (double[] Elements, bool TwoD) FromArray(double[] values)
    {
        switch (values.Length)
        {
            case 6:
                return (From2D(values[0], values[1], values[2], values[3], values[4], values[5]), true);
            case 16:
                return (values, false);
            default:
                throw WebErrors.TypeError("A matrix is made from 6 or 16 numbers, not " + values.Length + ".");
        }
    }

    // ---- immutable transformations (§6.5): copy, then the matching ...Self operation ----

    private DOMMatrix Copy() => Make(Elements, TwoD);

    /// <summary>Implements <c>translate(tx, ty, tz)</c>.</summary>
    public virtual partial DOMMatrix Translate(double tx, double ty, double tz) => Copy().TranslateSelf(tx, ty, tz);

    /// <summary>Implements <c>scale(scaleX, scaleY, scaleZ, originX, originY, originZ)</c>; a missing <c>scaleY</c> is <c>scaleX</c>.</summary>
    public virtual partial DOMMatrix Scale(double scaleX, double? scaleY, double scaleZ, double originX, double originY, double originZ) =>
        Copy().ScaleSelf(scaleX, scaleY ?? scaleX, scaleZ, originX, originY, originZ);

    /// <summary>Implements <c>scaleNonUniform(scaleX, scaleY)</c>.</summary>
    public virtual partial DOMMatrix ScaleNonUniform(double scaleX, double scaleY) => Copy().ScaleSelf(scaleX, scaleY, 1, 0, 0, 0);

    /// <summary>Implements <c>scale3d(scale, originX, originY, originZ)</c>.</summary>
    public virtual partial DOMMatrix Scale3d(double scale, double originX, double originY, double originZ) => Copy().Scale3dSelf(scale, originX, originY, originZ);

    /// <summary>Implements <c>rotate(rotX, rotY, rotZ)</c>.</summary>
    public virtual partial DOMMatrix Rotate(double rotX, double? rotY, double? rotZ) => Copy().RotateSelf(rotX, rotY, rotZ);

    /// <summary>Implements <c>rotateFromVector(x, y)</c>.</summary>
    public virtual partial DOMMatrix RotateFromVector(double x, double y) => Copy().RotateFromVectorSelf(x, y);

    /// <summary>Implements <c>rotateAxisAngle(x, y, z, angle)</c>.</summary>
    public virtual partial DOMMatrix RotateAxisAngle(double x, double y, double z, double angle) => Copy().RotateAxisAngleSelf(x, y, z, angle);

    /// <summary>Implements <c>skewX(sx)</c>.</summary>
    public virtual partial DOMMatrix SkewX(double sx) => Copy().SkewXSelf(sx);

    /// <summary>Implements <c>skewY(sy)</c>.</summary>
    public virtual partial DOMMatrix SkewY(double sy) => Copy().SkewYSelf(sy);

    /// <summary>Implements <c>multiply(other)</c>: this matrix times <paramref name="other"/>.</summary>
    public virtual partial DOMMatrix Multiply(DOMMatrixInit? other) => Copy().MultiplySelf(other);

    /// <summary>Implements <c>flipX()</c>.</summary>
    public virtual partial DOMMatrix FlipX() => Copy().PostMultiply(From2D(-1, 0, 0, 1, 0, 0), true);

    /// <summary>Implements <c>flipY()</c>.</summary>
    public virtual partial DOMMatrix FlipY() => Copy().PostMultiply(From2D(1, 0, 0, -1, 0, 0), true);

    /// <summary>Implements <c>inverse()</c>: all <c>NaN</c> when the matrix cannot be inverted.</summary>
    public virtual partial DOMMatrix Inverse() => Copy().InvertSelf();

    /// <summary>Implements <c>transformPoint(point)</c>.</summary>
    public virtual partial DOMPoint TransformPoint(DOMPointInit? point)
    {
        var (x, y, z, w) = Transform(Elements, point?.X ?? 0, point?.Y ?? 0, point?.Z ?? 0, point?.W ?? 1);
        return new DOMPoint(x, y, z, w);
    }

    /// <summary>§6 "transform a point with a matrix": the point as a column vector times the matrix.</summary>
    internal static (double X, double Y, double Z, double W) Transform(double[] m, double x, double y, double z, double w) =>
    (
        (m[0] * x) + (m[4] * y) + (m[8] * z) + (m[12] * w),
        (m[1] * x) + (m[5] * y) + (m[9] * z) + (m[13] * w),
        (m[2] * x) + (m[6] * y) + (m[10] * z) + (m[14] * w),
        (m[3] * x) + (m[7] * y) + (m[11] * z) + (m[15] * w)
    );

    /// <summary>Implements <c>toFloat32Array()</c>: the 16 elements, column-major.</summary>
    public virtual partial Memory<float> ToFloat32Array()
    {
        float[] f = new float[16];
        for (int i = 0; i < 16; i++)
        {
            f[i] = (float)Elements[i];
        }
        return f;
    }

    /// <summary>Implements <c>toFloat64Array()</c>: the 16 elements, column-major.</summary>
    public virtual partial Memory<double> ToFloat64Array() => (double[])Elements.Clone();

    /// <summary>Implements the stringifier: a CSS <c>matrix()</c> or <c>matrix3d()</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when an element is not finite.</exception>
    public override partial string ToString()
    {
        foreach (double v in Elements)
        {
            if (!double.IsFinite(v))
            {
                throw new DomException("The matrix has a value that CSS cannot write.", "InvalidStateError");
            }
        }
        int[] order = TwoD ? [0, 1, 4, 5, 12, 13] : [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
        var parts = new string[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            parts[i] = Number(Elements[order[i]]);
        }
        return (TwoD ? "matrix(" : "matrix3d(") + string.Join(", ", parts) + ")";
    }

    // ECMAScript Number::toString for the finite values a matrix holds: shortest round-trip digits, no exponent for 1e-7 <= |v| < 1e21.
    private static string Number(double v)
    {
        if (v == 0)
        {
            return "0";
        }
        string r = v.ToString("R", CultureInfo.InvariantCulture);
        if (r.Contains('E', StringComparison.Ordinal))
        {
            double abs = Math.Abs(v);
            if (abs >= 1e-6 && abs < 1e21)
            {
                r = ((decimal)v).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                int e = r.IndexOf('E', StringComparison.Ordinal);
                string mant = r[..e];
                int exp = int.Parse(r[(e + 1)..], CultureInfo.InvariantCulture);
                r = mant + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString(CultureInfo.InvariantCulture);
            }
        }
        return r;
    }

    /// <summary>Implements <c>toJSON()</c>: the 16 elements, <c>is2D</c> and <c>isIdentity</c> as plain data.</summary>
    public virtual partial object ToJSON()
    {
        var d = new Dictionary<string, object>
        {
            ["a"] = A, ["b"] = B, ["c"] = C, ["d"] = D, ["e"] = E, ["f"] = F,
            ["m11"] = M11, ["m12"] = M12, ["m13"] = M13, ["m14"] = M14,
            ["m21"] = M21, ["m22"] = M22, ["m23"] = M23, ["m24"] = M24,
            ["m31"] = M31, ["m32"] = M32, ["m33"] = M33, ["m34"] = M34,
            ["m41"] = M41, ["m42"] = M42, ["m43"] = M43, ["m44"] = M44,
            ["is2D"] = Is2D, ["isIdentity"] = IsIdentity,
        };
        return d;
    }

    // ---- the mutating algorithms, shared by the matrix classes (§6.6) ----

    /// <summary>Post-multiplies <paramref name="other"/> (this = this × other); <paramref name="otherTwoD"/> keeps the 2D flag only when both are 2D.</summary>
    internal DOMMatrix PostMultiply(double[] other, bool otherTwoD)
    {
        Elements = Multiply(Elements, other);
        TwoD &= otherTwoD;
        return (DOMMatrix)this;
    }

    internal DOMMatrix PreMultiply(double[] other, bool otherTwoD)
    {
        Elements = Multiply(other, Elements);
        TwoD &= otherTwoD;
        return (DOMMatrix)this;
    }

    // R = A × B for column-vector matrices stored column-major.
    private static double[] Multiply(double[] a, double[] b)
    {
        double[] r = new double[16];
        for (int col = 0; col < 4; col++)
        {
            for (int row = 0; row < 4; row++)
            {
                double sum = 0;
                for (int k = 0; k < 4; k++)
                {
                    sum += a[(k * 4) + row] * b[(col * 4) + k];
                }
                r[(col * 4) + row] = sum;
            }
        }
        return r;
    }

    internal DOMMatrix TranslateCore(double tx, double ty, double tz)
    {
        double[] t = Identity();
        t[12] = tx;
        t[13] = ty;
        t[14] = tz;
        PostMultiply(t, true);
        if (tz != 0)
        {
            TwoD = false;
        }
        return (DOMMatrix)this;
    }

    internal DOMMatrix ScaleCore(double sx, double sy, double sz, double ox, double oy, double oz)
    {
        TranslateCore(ox, oy, oz);
        double[] s = Identity();
        s[0] = sx;
        s[5] = sy;
        s[10] = sz;
        PostMultiply(s, true);
        TranslateCore(-ox, -oy, -oz);
        if (sz != 1)
        {
            TwoD = false;
        }
        return (DOMMatrix)this;
    }

    internal DOMMatrix Scale3dCore(double scale, double ox, double oy, double oz)
    {
        TranslateCore(ox, oy, oz);
        double[] s = Identity();
        s[0] = scale;
        s[5] = scale;
        s[10] = scale;
        PostMultiply(s, true);
        TranslateCore(-ox, -oy, -oz);
        if (scale != 1)
        {
            TwoD = false;
        }
        return (DOMMatrix)this;
    }

    internal DOMMatrix RotateCore(double rotX, double? rotY, double? rotZ)
    {
        if (rotY is null && rotZ is null)
        {
            rotZ = rotX;
            rotX = 0;
            rotY = 0;
        }
        double ry = rotY ?? 0;
        double rz = rotZ ?? 0;
        if (rotX != 0 || ry != 0)
        {
            TwoD = false;
        }
        PostMultiply(RotationMatrix(0, 0, 1, rz), true);
        PostMultiply(RotationMatrix(0, 1, 0, ry), true);
        PostMultiply(RotationMatrix(1, 0, 0, rotX), true);
        return (DOMMatrix)this;
    }

    internal DOMMatrix RotateFromVectorCore(double x, double y)
    {
        double angle = x == 0 && y == 0 ? 0 : Math.Atan2(y, x) * 180 / Math.PI;
        return PostMultiply(RotationMatrix(0, 0, 1, angle), true);
    }

    internal DOMMatrix RotateAxisAngleCore(double x, double y, double z, double angle)
    {
        if (x != 0 || y != 0)
        {
            TwoD = false;
        }
        return PostMultiply(RotationMatrix(x, y, z, angle), true);
    }

    // CSS Transforms 2 "rotate3d": the matrix for a rotation of <angleDegrees> around the vector, which is normalised first; a zero vector rotates nothing.
    internal static double[] RotationMatrix(double x, double y, double z, double angleDegrees)
    {
        double len = Math.Sqrt((x * x) + (y * y) + (z * z));
        if (len == 0)
        {
            return Identity();
        }
        x /= len;
        y /= len;
        z /= len;
        double half = angleDegrees * Math.PI / 360;
        double sc = Math.Sin(half) * Math.Cos(half);
        double sq = Math.Sin(half) * Math.Sin(half);
        double[] m = Identity();
        m[0] = 1 - (2 * ((y * y) + (z * z)) * sq);
        m[1] = 2 * ((x * y * sq) + (z * sc));
        m[2] = 2 * ((x * z * sq) - (y * sc));
        m[4] = 2 * ((x * y * sq) - (z * sc));
        m[5] = 1 - (2 * ((x * x) + (z * z)) * sq);
        m[6] = 2 * ((y * z * sq) + (x * sc));
        m[8] = 2 * ((x * z * sq) + (y * sc));
        m[9] = 2 * ((y * z * sq) - (x * sc));
        m[10] = 1 - (2 * ((x * x) + (y * y)) * sq);
        return m;
    }

    internal DOMMatrix SkewCore(double degrees, bool alongX)
    {
        double[] s = Identity();
        double t = Math.Tan(degrees * Math.PI / 180);
        if (alongX)
        {
            s[4] = t;
        }
        else
        {
            s[1] = t;
        }
        return PostMultiply(s, true);
    }

    internal DOMMatrix InvertCore()
    {
        double[]? inverse = Invert(Elements);
        if (inverse is null)
        {
            for (int i = 0; i < 16; i++)
            {
                Elements[i] = double.NaN;
            }
            TwoD = false;
        }
        else
        {
            Elements = inverse;
        }
        return (DOMMatrix)this;
    }

    // General 4x4 inverse by Gauss-Jordan elimination with partial pivoting; null for a singular matrix or one with non-finite elements.
    private static double[]? Invert(double[] m)
    {
        double[,] a = new double[4, 8];
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                double v = m[(c * 4) + r];
                if (!double.IsFinite(v))
                {
                    return null;
                }
                a[r, c] = v;
            }
            a[r, 4 + r] = 1;
        }
        for (int col = 0; col < 4; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < 4; r++)
            {
                if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col]))
                {
                    pivot = r;
                }
            }
            if (a[pivot, col] == 0)
            {
                return null;
            }
            if (pivot != col)
            {
                for (int c = 0; c < 8; c++)
                {
                    (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
                }
            }
            double p = a[col, col];
            for (int c = 0; c < 8; c++)
            {
                a[col, c] /= p;
            }
            for (int r = 0; r < 4; r++)
            {
                if (r == col)
                {
                    continue;
                }
                double f = a[r, col];
                if (f == 0)
                {
                    continue;
                }
                for (int c = 0; c < 8; c++)
                {
                    a[r, c] -= f * a[col, c];
                }
            }
        }
        double[] result = new double[16];
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                double v = a[r, 4 + c];
                if (!double.IsFinite(v))
                {
                    return null;
                }
                result[(c * 4) + r] = v;
            }
        }
        return result;
    }

    // ---- parsing a transform list (§6.2) ----

    // "Parse a string into an abstract matrix": absolute lengths only, no keywords but none.
    internal static void Parse(string text, out double[] elements, out bool twoD)
    {
        string s = text.Trim();
        elements = Identity();
        twoD = true;
        if (s.Length == 0 || s.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var parser = new TransformParser(s);
        if (!parser.TryParse(out double[]? parsed, out bool parsed2D))
        {
            throw new DomException("The transform list is not valid or uses relative units.", "SyntaxError");
        }
        elements = parsed!;
        twoD = parsed2D;
    }

    private sealed class TransformParser(string text)
    {
        private int _pos;

        public bool TryParse(out double[]? result, out bool twoD)
        {
            var m = new DOMMatrix();
            result = null;
            twoD = true;
            SkipSpace();
            while (_pos < text.Length)
            {
                if (!Function(m))
                {
                    return false;
                }
                SkipSpace();
            }
            result = m.Elements;
            twoD = m.TwoD;
            return true;
        }

        private void SkipSpace()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
            {
                _pos++;
            }
        }

        private bool Function(DOMMatrix m)
        {
            int start = _pos;
            while (_pos < text.Length && (char.IsAsciiLetterOrDigit(text[_pos]) || text[_pos] == '-'))
            {
                _pos++;
            }
            if (_pos == start || _pos >= text.Length || text[_pos] != '(')
            {
                return false;
            }
            string name = text[start.._pos].ToLowerInvariant();
            _pos++;
            var args = new List<(double Value, string Unit)>();
            SkipSpace();
            if (_pos < text.Length && text[_pos] == ')')
            {
                _pos++;
            }
            else
            {
                while (true)
                {
                    SkipSpace();
                    if (!Argument(out var arg))
                    {
                        return false;
                    }
                    args.Add(arg);
                    SkipSpace();
                    if (_pos >= text.Length)
                    {
                        return false;
                    }
                    if (text[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (text[_pos] == ')')
                    {
                        _pos++;
                        break;
                    }
                    return false;
                }
            }
            return Apply(m, name, args);
        }

        private bool Argument(out (double Value, string Unit) arg)
        {
            arg = default;
            int start = _pos;
            if (_pos < text.Length && (text[_pos] is '+' or '-'))
            {
                _pos++;
            }
            while (_pos < text.Length && (char.IsAsciiDigit(text[_pos]) || text[_pos] == '.'))
            {
                _pos++;
            }
            if (_pos < text.Length && text[_pos] is 'e' or 'E' && _pos + 1 < text.Length && (char.IsAsciiDigit(text[_pos + 1]) || text[_pos + 1] is '+' or '-'))
            {
                _pos += 2;
                while (_pos < text.Length && char.IsAsciiDigit(text[_pos]))
                {
                    _pos++;
                }
            }
            if (!double.TryParse(text.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v))
            {
                return false;
            }
            int unitStart = _pos;
            while (_pos < text.Length && (char.IsAsciiLetter(text[_pos]) || text[_pos] == '%'))
            {
                _pos++;
            }
            arg = (v, text[unitStart.._pos].ToLowerInvariant());
            return true;
        }

        // A length in px: unitless zero or an absolute unit (§6.2: relative units make the whole string invalid).
        private static bool Length(in (double Value, string Unit) a, out double px)
        {
            px = 0;
            switch (a.Unit)
            {
                case "":
                    return a.Value == 0;
                case "px":
                    px = a.Value;
                    return true;
                case "cm":
                    px = a.Value * 96 / 2.54;
                    return true;
                case "mm":
                    px = a.Value * 96 / 25.4;
                    return true;
                case "q":
                    px = a.Value * 96 / 101.6;
                    return true;
                case "in":
                    px = a.Value * 96;
                    return true;
                case "pt":
                    px = a.Value * 96 / 72;
                    return true;
                case "pc":
                    px = a.Value * 16;
                    return true;
                default:
                    return false;
            }
        }

        private static bool Angle(in (double Value, string Unit) a, out double degrees)
        {
            degrees = 0;
            switch (a.Unit)
            {
                case "":
                    return a.Value == 0;
                case "deg":
                    degrees = a.Value;
                    return true;
                case "rad":
                    degrees = a.Value * 180 / Math.PI;
                    return true;
                case "grad":
                    degrees = a.Value * 0.9;
                    return true;
                case "turn":
                    degrees = a.Value * 360;
                    return true;
                default:
                    return false;
            }
        }

        private static bool Number(in (double Value, string Unit) a, out double v)
        {
            v = a.Value;
            return a.Unit.Length == 0;
        }

        private static bool Apply(DOMMatrix m, string name, List<(double Value, string Unit)> a)
        {
            double[] v = new double[16];
            int n = a.Count;
            switch (name)
            {
                case "matrix" when n == 6:
                    for (int i = 0; i < 6; i++)
                    {
                        if (!Number(a[i], out v[i]))
                        {
                            return false;
                        }
                    }
                    m.PostMultiply(From2D(v[0], v[1], v[2], v[3], v[4], v[5]), true);
                    return true;
                case "matrix3d" when n == 16:
                    for (int i = 0; i < 16; i++)
                    {
                        if (!Number(a[i], out v[i]))
                        {
                            return false;
                        }
                    }
                    m.PostMultiply(v, false);
                    return true;
                case "translate" when n is 1 or 2:
                {
                    double y = 0;
                    if (!Length(a[0], out double x) || (n == 2 && !Length(a[1], out y)))
                    {
                        return false;
                    }
                    m.TranslateCore(x, y, 0);
                    return true;
                }
                case "translatex" when n == 1:
                    return Length(a[0], out double tx) && Done(m.TranslateCore(tx, 0, 0));
                case "translatey" when n == 1:
                    return Length(a[0], out double ty) && Done(m.TranslateCore(0, ty, 0));
                case "translatez" when n == 1:
                    return Length(a[0], out double tz) && Done(Not2D(m.TranslateCore(0, 0, tz)));
                case "translate3d" when n == 3:
                    return Length(a[0], out double x3) && Length(a[1], out double y3) && Length(a[2], out double z3) && Done(Not2D(m.TranslateCore(x3, y3, z3)));
                case "scale" when n is 1 or 2:
                {
                    if (!Number(a[0], out double sx) || (n == 2 && !Number(a[1], out _)))
                    {
                        return false;
                    }
                    double sy = n == 2 ? a[1].Value : sx;
                    m.ScaleCore(sx, sy, 1, 0, 0, 0);
                    return true;
                }
                case "scalex" when n == 1:
                    return Number(a[0], out double s1) && Done(m.ScaleCore(s1, 1, 1, 0, 0, 0));
                case "scaley" when n == 1:
                    return Number(a[0], out double s2) && Done(m.ScaleCore(1, s2, 1, 0, 0, 0));
                case "scalez" when n == 1:
                    return Number(a[0], out double s3) && Done(Not2D(m.ScaleCore(1, 1, s3, 0, 0, 0)));
                case "scale3d" when n == 3:
                    return Number(a[0], out double a0) && Number(a[1], out double a1) && Number(a[2], out double a2) && Done(Not2D(m.ScaleCore(a0, a1, a2, 0, 0, 0)));
                case "rotate" when n == 1:
                    return Angle(a[0], out double r) && Done(m.PostMultiply(RotationMatrix(0, 0, 1, r), true));
                case "rotatez" when n == 1:
                    return Angle(a[0], out double rz) && Done(Not2D(m.PostMultiply(RotationMatrix(0, 0, 1, rz), true)));
                case "rotatex" when n == 1:
                    return Angle(a[0], out double rx) && Done(Not2D(m.PostMultiply(RotationMatrix(1, 0, 0, rx), true)));
                case "rotatey" when n == 1:
                    return Angle(a[0], out double ry) && Done(Not2D(m.PostMultiply(RotationMatrix(0, 1, 0, ry), true)));
                case "rotate3d" when n == 4:
                    return Number(a[0], out double ax) && Number(a[1], out double ay) && Number(a[2], out double az) && Angle(a[3], out double ang)
                        && Done(Not2D(m.PostMultiply(RotationMatrix(ax, ay, az, ang), true)));
                case "skewx" when n == 1:
                    return Angle(a[0], out double kx) && Done(m.SkewCore(kx, true));
                case "skewy" when n == 1:
                    return Angle(a[0], out double ky) && Done(m.SkewCore(ky, false));
                case "skew" when n is 1 or 2:
                {
                    if (!Angle(a[0], out double ax2))
                    {
                        return false;
                    }
                    double ay2 = 0;
                    if (n == 2 && !Angle(a[1], out ay2))
                    {
                        return false;
                    }
                    double[] k = Identity();
                    k[4] = Math.Tan(ax2 * Math.PI / 180);
                    k[1] = Math.Tan(ay2 * Math.PI / 180);
                    m.PostMultiply(k, true);
                    return true;
                }
                case "perspective" when n == 1:
                {
                    if (!Length(a[0], out double d))
                    {
                        return false;
                    }
                    double[] p = Identity();
                    p[11] = -1 / Math.Max(d, 1);
                    m.PostMultiply(p, false);
                    return true;
                }
                default:
                    return false;
            }
        }

        private static bool Done(DOMMatrix _) => true;

        private static DOMMatrix Not2D(DOMMatrix m)
        {
            m.TwoD = false;
            return m;
        }
    }
}

public partial class DOMMatrix
{
    private partial void Construct(Union<string, IReadOnlyList<double>>? init) => Initialize(init);

    private void SetElement(int index, double value, bool twoDValue)
    {
        Elements[index] = value;
        if (!twoDValue)
        {
            TwoD = false;
        }
    }

    private partial void SetA(double value) => Elements[0] = value;

    private partial void SetB(double value) => Elements[1] = value;

    private partial void SetC(double value) => Elements[4] = value;

    private partial void SetD(double value) => Elements[5] = value;

    private partial void SetE(double value) => Elements[12] = value;

    private partial void SetF(double value) => Elements[13] = value;

    private partial void SetM11(double value) => Elements[0] = value;

    private partial void SetM12(double value) => Elements[1] = value;

    private partial void SetM13(double value) => SetElement(2, value, value == 0);

    private partial void SetM14(double value) => SetElement(3, value, value == 0);

    private partial void SetM21(double value) => Elements[4] = value;

    private partial void SetM22(double value) => Elements[5] = value;

    private partial void SetM23(double value) => SetElement(6, value, value == 0);

    private partial void SetM24(double value) => SetElement(7, value, value == 0);

    private partial void SetM31(double value) => SetElement(8, value, value == 0);

    private partial void SetM32(double value) => SetElement(9, value, value == 0);

    private partial void SetM33(double value) => SetElement(10, value, value == 1);

    private partial void SetM34(double value) => SetElement(11, value, value == 0);

    private partial void SetM41(double value) => Elements[12] = value;

    private partial void SetM42(double value) => Elements[13] = value;

    private partial void SetM43(double value) => SetElement(14, value, value == 0);

    private partial void SetM44(double value) => SetElement(15, value, value == 1);

    /// <summary>Implements <c>multiplySelf(other)</c>: this = this × other.</summary>
    public virtual partial DOMMatrix MultiplySelf(DOMMatrixInit? other)
    {
        var (e, twoD) = FromInit(other);
        return PostMultiply(e, twoD);
    }

    /// <summary>Implements <c>preMultiplySelf(other)</c>: this = other × this.</summary>
    public virtual partial DOMMatrix PreMultiplySelf(DOMMatrixInit? other)
    {
        var (e, twoD) = FromInit(other);
        return PreMultiply(e, twoD);
    }

    /// <summary>Implements <c>translateSelf(tx, ty, tz)</c>.</summary>
    public virtual partial DOMMatrix TranslateSelf(double tx, double ty, double tz) => TranslateCore(tx, ty, tz);

    /// <summary>Implements <c>scaleSelf(scaleX, scaleY, scaleZ, originX, originY, originZ)</c>; a missing <c>scaleY</c> is <c>scaleX</c>.</summary>
    public virtual partial DOMMatrix ScaleSelf(double scaleX, double? scaleY, double scaleZ, double originX, double originY, double originZ) =>
        ScaleCore(scaleX, scaleY ?? scaleX, scaleZ, originX, originY, originZ);

    /// <summary>Implements <c>scale3dSelf(scale, originX, originY, originZ)</c>.</summary>
    public virtual partial DOMMatrix Scale3dSelf(double scale, double originX, double originY, double originZ) => Scale3dCore(scale, originX, originY, originZ);

    /// <summary>Implements <c>rotateSelf(rotX, rotY, rotZ)</c>.</summary>
    public virtual partial DOMMatrix RotateSelf(double rotX, double? rotY, double? rotZ) => RotateCore(rotX, rotY, rotZ);

    /// <summary>Implements <c>rotateFromVectorSelf(x, y)</c>.</summary>
    public virtual partial DOMMatrix RotateFromVectorSelf(double x, double y) => RotateFromVectorCore(x, y);

    /// <summary>Implements <c>rotateAxisAngleSelf(x, y, z, angle)</c>.</summary>
    public virtual partial DOMMatrix RotateAxisAngleSelf(double x, double y, double z, double angle) => RotateAxisAngleCore(x, y, z, angle);

    /// <summary>Implements <c>skewXSelf(sx)</c>.</summary>
    public virtual partial DOMMatrix SkewXSelf(double sx) => SkewCore(sx, true);

    /// <summary>Implements <c>skewYSelf(sy)</c>.</summary>
    public virtual partial DOMMatrix SkewYSelf(double sy) => SkewCore(sy, false);

    /// <summary>Implements <c>invertSelf()</c>: every element becomes <c>NaN</c> and <c>is2D</c> false when the matrix cannot be inverted.</summary>
    public virtual partial DOMMatrix InvertSelf() => InvertCore();

    /// <summary>Implements <c>setMatrixValue(transformList)</c>.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> when the list is not a valid transform list with absolute lengths.</exception>
    public virtual partial DOMMatrix SetMatrixValue(string transformList)
    {
        ArgumentNullException.ThrowIfNull(transformList);
        Parse(transformList, out double[] e, out bool twoD);
        Elements = e;
        TwoD = twoD;
        return this;
    }

    /// <summary>Implements <c>DOMMatrix.fromMatrix(other)</c>.</summary>
    /// <param name="other">The dictionary; null is the identity.</param>
    public static new DOMMatrix FromMatrix(DOMMatrixInit? other)
    {
        var (e, twoD) = FromInit(other);
        return Make(e, twoD);
    }

    /// <summary><c>DOMMatrix.fromMatrix()</c>: the identity.</summary>
    public static new DOMMatrix FromMatrix() => FromMatrix(null);

    /// <summary>Implements <c>DOMMatrix.fromFloat32Array(array32)</c>.</summary>
    public static new DOMMatrix FromFloat32Array(Memory<float> array32)
    {
        var (e, twoD) = FromArray(Widen(array32));
        return Make(e, twoD);
    }

    /// <summary>Implements <c>DOMMatrix.fromFloat64Array(array64)</c>.</summary>
    public static new DOMMatrix FromFloat64Array(Memory<double> array64)
    {
        var (e, twoD) = FromArray(array64.ToArray());
        return Make(e, twoD);
    }
}

public partial class DOMPointReadOnly
{
    /// <summary>Implements <c>matrixTransform(matrix)</c>: the point transformed by the matrix the dictionary describes.</summary>
    public virtual partial DOMPoint MatrixTransform(DOMMatrixInit? matrix)
    {
        var (e, _) = DOMMatrixReadOnly.FromInit(matrix);
        var (x, y, z, w) = DOMMatrixReadOnly.Transform(e, X, Y, Z, W);
        return new DOMPoint(x, y, z, w);
    }
}
