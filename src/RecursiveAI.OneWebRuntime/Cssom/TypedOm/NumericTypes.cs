using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>The base types of a numeric value's type (CSS Typed OM §4.3.2), in the specification's order.</summary>
internal enum BaseType
{
    Length,
    Angle,
    Time,
    Frequency,
    Resolution,
    Flex,
    Percent,
}

/// <summary>The units Typed OM knows: for each its base type, the canonical unit of its compatibility set and the ratio to that unit.</summary>
internal static class TypedUnits
{
    internal readonly record struct UnitInfo(string Name, BaseType Type, string Canonical, double Ratio);

    private static readonly Dictionary<string, UnitInfo> s_byLower = Build();

    private static Dictionary<string, UnitInfo> Build()
    {
        var map = new Dictionary<string, UnitInfo>(StringComparer.Ordinal);
        void Add(string name, BaseType type, string canonical, double ratio) => map[name.ToLowerInvariant()] = new UnitInfo(name.ToLowerInvariant(), type, canonical.ToLowerInvariant(), ratio);

        foreach (string u in new[]
        {
            "cap", "ch", "em", "ex", "ic", "lh", "rcap", "rch", "rem", "rex", "ric", "rlh",
            "vw", "vh", "vi", "vb", "vmin", "vmax", "svw", "svh", "svi", "svb", "svmin", "svmax",
            "lvw", "lvh", "lvi", "lvb", "lvmin", "lvmax", "dvw", "dvh", "dvi", "dvb", "dvmin", "dvmax",
            "cqw", "cqh", "cqi", "cqb", "cqmin", "cqmax",
        })
        {
            Add(u, BaseType.Length, u, 1);
        }

        // CSS Values 4 §6.2: absolute lengths, with px canonical (96 px to the inch).
        Add("px", BaseType.Length, "px", 1);
        Add("cm", BaseType.Length, "px", 96 / 2.54);
        Add("mm", BaseType.Length, "px", 96 / 25.4);
        Add("Q", BaseType.Length, "px", 96 / 101.6);
        Add("in", BaseType.Length, "px", 96);
        Add("pt", BaseType.Length, "px", 96 / 72.0);
        Add("pc", BaseType.Length, "px", 16);
        Add("deg", BaseType.Angle, "deg", 1);
        Add("grad", BaseType.Angle, "deg", 0.9);
        Add("rad", BaseType.Angle, "deg", 180 / Math.PI);
        Add("turn", BaseType.Angle, "deg", 360);
        Add("s", BaseType.Time, "s", 1);
        Add("ms", BaseType.Time, "s", 0.001);
        Add("Hz", BaseType.Frequency, "Hz", 1);
        Add("kHz", BaseType.Frequency, "Hz", 1000);
        Add("dppx", BaseType.Resolution, "dppx", 1);
        Add("x", BaseType.Resolution, "dppx", 1);
        Add("dpi", BaseType.Resolution, "dppx", 1 / 96.0);
        Add("dpcm", BaseType.Resolution, "dppx", 2.54 / 96);
        Add("fr", BaseType.Flex, "fr", 1);
        return map;
    }

    /// <summary>The unit named <paramref name="unit"/> in any case, with the spelling the specification gives it; false for <c>number</c>, <c>percent</c> and anything unknown.</summary>
    public static bool TryGet(string unit, out UnitInfo info) => s_byLower.TryGetValue(unit.ToLowerInvariant(), out info);

    /// <summary>The spelling a CSSUnitValue stores for a unit (ASCII lower case, as browsers expose it), or null when it is none.</summary>
    public static string? Canonicalize(string unit)
    {
        string lower = unit.ToLowerInvariant();
        if (lower is "number" or "percent")
        {
            return lower;
        }

        return s_byLower.TryGetValue(lower, out UnitInfo info) ? info.Name : null;
    }

    public static bool Compatible(string a, string b)
    {
        if (a == b)
        {
            return true;
        }

        return TryGet(a, out UnitInfo ia) && TryGet(b, out UnitInfo ib) && ia.Type == ib.Type && ia.Canonical == ib.Canonical;
    }

    /// <summary>The factor that turns a value in <paramref name="from"/> into <paramref name="to"/>; both must be compatible.</summary>
    public static double Ratio(string from, string to) => s_byLower[from.ToLowerInvariant()].Ratio / s_byLower[to.ToLowerInvariant()].Ratio;
}

/// <summary>A numeric value's type (CSS Typed OM §4.3.2): an integer exponent per base type and an optional percent hint.</summary>
internal sealed class NumType
{
    private readonly int[] _p = new int[7];

    public BaseType? Hint { get; private set; }

    public int this[BaseType t]
    {
        get => _p[(int)t];
        set => _p[(int)t] = value;
    }

    public NumType Copy()
    {
        var c = new NumType { Hint = Hint };
        Array.Copy(_p, c._p, _p.Length);
        return c;
    }

    /// <summary>Create a type from a string unit; null when the unit is unknown.</summary>
    public static NumType? FromUnit(string unit)
    {
        var t = new NumType();
        switch (unit)
        {
            case "number":
                return t;
            case "percent":
                t[BaseType.Percent] = 1;
                return t;
        }

        if (!TypedUnits.TryGet(unit, out TypedUnits.UnitInfo info))
        {
            return null;
        }

        t[info.Type] = 1;
        return t;
    }

    private void ApplyHint(BaseType hint)
    {
        Hint = hint;
        if (hint != BaseType.Percent)
        {
            this[hint] += this[BaseType.Percent];
            this[BaseType.Percent] = 0;
        }
    }

    private bool SameNonZero(NumType other)
    {
        for (int i = 0; i < _p.Length; i++)
        {
            if (_p[i] != other._p[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Add two types (§4.3.2); null when they cannot be added.</summary>
    public static NumType? Add(NumType a, NumType b)
    {
        a = a.Copy();
        b = b.Copy();
        if (a.Hint is { } ha && b.Hint is { } hb && ha != hb)
        {
            return null;
        }

        if (a.Hint is { } h1 && b.Hint is null)
        {
            b.ApplyHint(h1);
        }
        else if (b.Hint is { } h2 && a.Hint is null)
        {
            a.ApplyHint(h2);
        }

        if (a.SameNonZero(b))
        {
            var r = a.Copy();
            r.Hint = a.Hint;
            return r;
        }

        bool aPct = a[BaseType.Percent] != 0;
        bool bPct = b[BaseType.Percent] != 0;
        bool other = false;
        for (int i = 0; i < 6; i++)
        {
            if (a._p[i] != 0 || b._p[i] != 0)
            {
                other = true;
            }
        }

        if ((aPct || bPct) && other)
        {
            for (int i = 0; i < 6; i++)
            {
                var hint = (BaseType)i;
                NumType a2 = a.Copy();
                NumType b2 = b.Copy();
                if (a2.Hint is null)
                {
                    a2.ApplyHint(hint);
                }

                if (b2.Hint is null)
                {
                    b2.ApplyHint(hint);
                }

                if (a2.SameNonZero(b2))
                {
                    NumType r = a2.Copy();
                    r.Hint = hint;
                    return r;
                }
            }
        }

        return null;
    }

    /// <summary>Multiply two types (§4.3.2); null when they cannot be multiplied.</summary>
    public static NumType? Multiply(NumType a, NumType b)
    {
        a = a.Copy();
        b = b.Copy();
        if (a.Hint is { } ha && b.Hint is { } hb && ha != hb)
        {
            return null;
        }

        if (a.Hint is { } h1 && b.Hint is null)
        {
            b.ApplyHint(h1);
        }
        else if (b.Hint is { } h2 && a.Hint is null)
        {
            a.ApplyHint(h2);
        }

        var r = a.Copy();
        for (int i = 0; i < r._p.Length; i++)
        {
            r._p[i] += b._p[i];
        }

        r.Hint = a.Hint;
        return r;
    }

    public NumType Invert()
    {
        var r = new NumType { Hint = Hint };
        for (int i = 0; i < _p.Length; i++)
        {
            r._p[i] = -_p[i];
        }

        return r;
    }

    /// <summary>True when the only non-zero entry is the base type with exponent 1 (§4.3.2 "matches").</summary>
    public bool Matches(BaseType t)
    {
        for (int i = 0; i < _p.Length; i++)
        {
            if (_p[i] != (i == (int)t ? 1 : 0))
            {
                return false;
            }
        }

        return true;
    }

    public bool IsNumber()
    {
        foreach (int e in _p)
        {
            if (e != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>"Matches &lt;length-percentage&gt;" and the like: the type is the base type alone, or the base type with a percent hint, or percent alone.</summary>
    public bool MatchesWithPercent(BaseType t)
    {
        if (Matches(t))
        {
            return true;
        }

        if (Matches(BaseType.Percent))
        {
            return true;
        }

        // A percent resolved against the base type carries that base type as its hint, folded into the exponent.
        return Hint == t && Matches(t);
    }

    public CSSNumericType ToDictionary()
    {
        int? Get(BaseType t) => this[t] == 0 ? null : this[t];
        return new CSSNumericType
        {
            Length = Get(BaseType.Length),
            Angle = Get(BaseType.Angle),
            Time = Get(BaseType.Time),
            Frequency = Get(BaseType.Frequency),
            Resolution = Get(BaseType.Resolution),
            Flex = Get(BaseType.Flex),
            Percent = Get(BaseType.Percent),
            PercentHint = Hint is { } h ? (CSSNumericBaseType)(int)h : null,
        };
    }
}
