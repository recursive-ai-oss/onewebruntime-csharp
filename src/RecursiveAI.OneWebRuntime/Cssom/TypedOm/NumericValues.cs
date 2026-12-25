using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Cssom;


/// <summary>One thing left to write of a math value: text, or a value with how it is to be written.</summary>
internal readonly record struct MathPart(string? Text, CSSNumericValue? Value = null, bool Nested = false, bool Parenless = false)
{
    public static implicit operator MathPart(string text) => new(text);
}

/// <summary>A term of a sum value (CSS Typed OM §4.3.1): a number and a map of units to integer powers, kept sorted by unit.</summary>
internal sealed class SumTerm(double value, List<KeyValuePair<string, int>> units)
{
    public double Value { get; set; } = value;

    public List<KeyValuePair<string, int>> Units { get; } = units;

    public bool SameUnits(SumTerm other)
    {
        if (Units.Count != other.Units.Count)
        {
            return false;
        }

        for (int i = 0; i < Units.Count; i++)
        {
            if (Units[i].Key != other.Units[i].Key || Units[i].Value != other.Units[i].Value)
            {
                return false;
            }
        }

        return true;
    }

    public NumType? ToType()
    {
        NumType? result = new();
        foreach (KeyValuePair<string, int> u in Units)
        {
            NumType? t = NumType.FromUnit(u.Key);
            if (t is null)
            {
                return null;
            }

            foreach (BaseType b in Enum.GetValues<BaseType>())
            {
                t[b] *= u.Value;
            }

            result = NumType.Multiply(result, t);
            if (result is null)
            {
                return null;
            }
        }

        return result;
    }

    /// <summary>The product of two unit maps, with zero powers removed (§4.3.1).</summary>
    public static List<KeyValuePair<string, int>> MultiplyUnits(List<KeyValuePair<string, int>> a, List<KeyValuePair<string, int>> b)
    {
        var map = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, int> kv in a)
        {
            map[kv.Key] = kv.Value;
        }

        foreach (KeyValuePair<string, int> kv in b)
        {
            map[kv.Key] = map.TryGetValue(kv.Key, out int p) ? p + kv.Value : kv.Value;
        }

        var list = new List<KeyValuePair<string, int>>();
        foreach (KeyValuePair<string, int> kv in map)
        {
            if (kv.Value != 0)
            {
                list.Add(kv);
            }
        }

        return list;
    }
}

/// <summary>Number formatting and numeric helpers shared by serialization and parsing.</summary>
internal static class TypedNumbers
{
    /// <summary>CSSOM §6.7.2 "serialize a CSS component value" for a number: the shortest text that reads back as the same double.</summary>
    public static string Number(double d)
    {
        if (d == 0)
        {
            return double.IsNegative(d) ? "-0" : "0";
        }

        string s = d.ToString("R", CultureInfo.InvariantCulture);
        int e = s.IndexOf('E');
        if (e < 0)
        {
            return s;
        }

        // The invariant culture writes 1E+21; CSS writes 1e21.
        string mantissa = s.Substring(0, e);
        string exp = s.Substring(e + 1);
        if (exp[0] == '+')
        {
            exp = exp.Substring(1);
        }

        return mantissa + "e" + exp;
    }

    public static string WithUnit(double value, string unit, double? minimumPx = null)
    {
        string unitText = unit switch { "number" => string.Empty, "percent" => "%", _ => unit };
        string text;
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            string n = double.IsNaN(value) ? "NaN" : value > 0 ? "infinity" : "-infinity";
            text = "calc(" + n + (unitText.Length == 0 ? string.Empty : " * 1" + unitText) + ")";
        }
        else
        {
            text = Number(value) + unitText;
        }

        if (minimumPx is { } min && unit == "px" && value < min && !text.StartsWith("calc(", StringComparison.Ordinal))
        {
            text = "calc(" + text + ")";
        }

        return text;
    }
}

/// <summary>CSS Typed OM §4.3 <c>CSSNumericValue</c>: a number, percentage or dimension, or arithmetic over them.</summary>
public partial class CSSNumericValue
{
    /// <summary>The type of the value (§4.3.2).</summary>
    internal virtual NumType NType => throw new InvalidOperationException();

    /// <summary>§4.3.1 "rectify a numberish value".</summary>
    internal static CSSNumericValue Rectify(Union<double, CSSNumericValue> v) => v.Is2 ? v.As2() : new CSSUnitValue(v.As1(), "number");

    internal static List<CSSNumericValue> RectifyAll(IReadOnlyList<Union<double, CSSNumericValue>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = new List<CSSNumericValue>(values.Count);
        foreach (Union<double, CSSNumericValue> v in values)
        {
            list.Add(Rectify(v));
        }

        return list;
    }

    private static List<Union<double, CSSNumericValue>> Wrap(List<CSSNumericValue> values)
    {
        var list = new List<Union<double, CSSNumericValue>>(values.Count);
        foreach (CSSNumericValue v in values)
        {
            list.Add(v);
        }

        return list;
    }

    /// <summary>Adds the types of every item; null when they cannot be added.</summary>
    internal static NumType? AddTypes(List<CSSNumericValue> values)
    {
        NumType? t = values[0].NType;
        for (int i = 1; i < values.Count && t is not null; i++)
        {
            t = NumType.Add(t, values[i].NType);
        }

        return t;
    }

    internal static NumType? MultiplyTypes(List<CSSNumericValue> values)
    {
        NumType? t = values[0].NType;
        for (int i = 1; i < values.Count && t is not null; i++)
        {
            t = NumType.Multiply(t, values[i].NType);
        }

        return t;
    }

    private static bool AllSameUnit(List<CSSNumericValue> values, out string unit)
    {
        unit = string.Empty;
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not CSSUnitValue u || (i > 0 && u.Unit != unit))
            {
                return false;
            }

            unit = u.Unit;
        }

        return true;
    }

    /// <summary>§4.3.1 "negate".</summary>
    internal CSSNumericValue Negated() => this switch
    {
        CSSMathNegate n => n.Value,
        CSSUnitValue u => new CSSUnitValue(-u.Value, u.Unit),
        _ => new CSSMathNegate(this),
    };

    /// <summary>§4.3.1 "invert".</summary>
    internal CSSNumericValue Inverted()
    {
        switch (this)
        {
            case CSSMathInvert i:
                return i.Value;
            case CSSUnitValue { Unit: "number" } u:
                if (u.Value == 0)
                {
                    throw WebErrors.RangeError("Cannot divide by zero.");
                }

                return new CSSUnitValue(1 / u.Value, "number");
            default:
                return new CSSMathInvert(this);
        }
    }

    /// <summary>Implements <c>add</c> (§4.3.1): the sum, as one unit value when every term shares a unit.</summary>
    /// <param name="values">The terms to add.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the types cannot be added.</exception>
    public virtual partial CSSNumericValue Add(params IReadOnlyList<Union<double, CSSNumericValue>> values) => AddCore(RectifyAll(values));

    private CSSNumericValue AddCore(List<CSSNumericValue> values)
    {
        if (this is CSSMathSum sum)
        {
            values.InsertRange(0, sum.Items);
        }
        else
        {
            values.Insert(0, this);
        }

        if (AllSameUnit(values, out string unit))
        {
            double total = ((CSSUnitValue)values[0]).Value;
            for (int i = 1; i < values.Count; i++)
            {
                total += ((CSSUnitValue)values[i]).Value;
            }

            return new CSSUnitValue(total, unit);
        }

        if (AddTypes(values) is null)
        {
            throw WebErrors.TypeError("The values cannot be added: their types are incompatible.");
        }

        return new CSSMathSum(Wrap(values));
    }

    /// <summary>Implements <c>sub</c> (§4.3.1): the sum with each term negated.</summary>
    /// <param name="values">The terms to subtract.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the types cannot be added.</exception>
    public virtual partial CSSNumericValue Sub(params IReadOnlyList<Union<double, CSSNumericValue>> values)
    {
        List<CSSNumericValue> list = RectifyAll(values);
        for (int i = 0; i < list.Count; i++)
        {
            list[i] = list[i].Negated();
        }

        return AddCore(list);
    }

    /// <summary>Implements <c>mul</c> (§4.3.1): the product, as one unit value when at most one term has a unit.</summary>
    /// <param name="values">The factors.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the types cannot be multiplied.</exception>
    public virtual partial CSSNumericValue Mul(params IReadOnlyList<Union<double, CSSNumericValue>> values) => MulCore(RectifyAll(values));

    private CSSNumericValue MulCore(List<CSSNumericValue> values)
    {
        if (this is CSSMathProduct product)
        {
            values.InsertRange(0, product.Items);
        }
        else
        {
            values.Insert(0, this);
        }

        int withUnit = 0;
        string unit = "number";
        bool allUnits = true;
        foreach (CSSNumericValue v in values)
        {
            if (v is not CSSUnitValue u)
            {
                allUnits = false;
                break;
            }

            if (u.Unit != "number")
            {
                withUnit++;
                unit = u.Unit;
            }
        }

        if (allUnits && withUnit <= 1)
        {
            double total = ((CSSUnitValue)values[0]).Value;
            for (int i = 1; i < values.Count; i++)
            {
                total *= ((CSSUnitValue)values[i]).Value;
            }

            return new CSSUnitValue(total, unit);
        }

        if (MultiplyTypes(values) is null)
        {
            throw WebErrors.TypeError("The values cannot be multiplied: their types are incompatible.");
        }

        return new CSSMathProduct(Wrap(values));
    }

    /// <summary>Implements <c>div</c> (§4.3.1): the product with each factor inverted.</summary>
    /// <param name="values">The divisors.</param>
    /// <exception cref="ArgumentOutOfRangeException">A <c>RangeError</c> for a number divisor of zero.</exception>
    public virtual partial CSSNumericValue Div(params IReadOnlyList<Union<double, CSSNumericValue>> values)
    {
        List<CSSNumericValue> list = RectifyAll(values);
        for (int i = 0; i < list.Count; i++)
        {
            list[i] = list[i].Inverted();
        }

        return MulCore(list);
    }

    /// <summary>Implements <c>min</c> (§4.3.1).</summary>
    /// <param name="values">Further candidates.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the types cannot be added.</exception>
    public virtual partial CSSNumericValue Min(params IReadOnlyList<Union<double, CSSNumericValue>> values) => MinMax(values, isMin: true);

    /// <summary>Implements <c>max</c> (§4.3.1).</summary>
    /// <param name="values">Further candidates.</param>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the types cannot be added.</exception>
    public virtual partial CSSNumericValue Max(params IReadOnlyList<Union<double, CSSNumericValue>> values) => MinMax(values, isMin: false);

    private CSSNumericValue MinMax(IReadOnlyList<Union<double, CSSNumericValue>> arguments, bool isMin)
    {
        List<CSSNumericValue> values = RectifyAll(arguments);
        if (isMin ? this is CSSMathMin : this is CSSMathMax)
        {
            values.InsertRange(0, ((CSSMathValue)this).MathItems);
        }
        else
        {
            values.Insert(0, this);
        }

        if (AllSameUnit(values, out string unit))
        {
            double best = ((CSSUnitValue)values[0]).Value;
            for (int i = 1; i < values.Count; i++)
            {
                double v = ((CSSUnitValue)values[i]).Value;
                best = isMin ? Math.Min(best, v) : Math.Max(best, v);
            }

            return new CSSUnitValue(best, unit);
        }

        if (AddTypes(values) is null)
        {
            throw WebErrors.TypeError("The values have incompatible types.");
        }

        return isMin ? new CSSMathMin(Wrap(values)) : new CSSMathMax(Wrap(values));
    }

    /// <summary>Implements <c>equals</c> (§4.3.1): structural equality with every argument, in order.</summary>
    /// <param name="value">The values to compare with.</param>
#pragma warning disable CA1707 // The generator names IDL equals() Equals_ because Equals is taken by object; the underscore is its rule, not a choice made here.
    public virtual partial bool Equals_(params IReadOnlyList<Union<double, CSSNumericValue>> value)
#pragma warning restore CA1707
    {
        foreach (CSSNumericValue other in RectifyAll(value))
        {
            if (!EqualNumeric(this, other))
            {
                return false;
            }
        }

        return true;
    }

    // Math values nest as deeply as script likes and may share operands, so the walks over them keep their own stacks and are bounded.
    private const int MaxTreeSteps = 1 << 22;
    private const int MaxSumTerms = 1 << 16;
    private const int MaxSerializedLength = 1 << 26;

    private static void Step(ref int steps)
    {
        if (++steps > MaxTreeSteps)
        {
            throw WebErrors.RangeError("The math value is too large.");
        }
    }

    /// <summary>The values an operation works on; none for a unit value.</summary>
    internal virtual IReadOnlyList<CSSNumericValue> Operands => [];

    private static bool EqualNumeric(CSSNumericValue first, CSSNumericValue second)
    {
        var work = new Stack<(CSSNumericValue A, CSSNumericValue B)>();
        work.Push((first, second));
        int steps = 0;
        while (work.TryPop(out (CSSNumericValue A, CSSNumericValue B) pair))
        {
            Step(ref steps);
            (CSSNumericValue a, CSSNumericValue b) = pair;
            if (a.GetType() != b.GetType())
            {
                return false;
            }

            if (a is CSSUnitValue ua)
            {
                var ub = (CSSUnitValue)b;
                if (ua.Unit != ub.Unit || !ua.Value.Equals(ub.Value))
                {
                    return false;
                }

                continue;
            }

            IReadOnlyList<CSSNumericValue> xa = a.Operands;
            IReadOnlyList<CSSNumericValue> xb = b.Operands;
            if (xa.Count == 0 || xa.Count != xb.Count)
            {
                return false;
            }

            for (int i = xa.Count - 1; i >= 0; i--)
            {
                work.Push((xa[i], xb[i]));
            }
        }

        return true;
    }

    /// <summary>§4.3.1 "create a sum value"; null for failure.</summary>
    internal List<SumTerm>? CreateSum()
    {
        // Operands before the operation that uses them.
        var work = new Stack<(CSSNumericValue Value, bool OperandsDone)>();
        var done = new Stack<List<SumTerm>>();
        work.Push((this, false));
        int steps = 0;
        while (work.TryPop(out (CSSNumericValue Value, bool OperandsDone) next))
        {
            Step(ref steps);
            (CSSNumericValue value, bool operandsDone) = next;
            IReadOnlyList<CSSNumericValue> operands = value.Operands;
            if (!operandsDone && operands.Count > 0)
            {
                work.Push((value, true));
                for (int i = operands.Count - 1; i >= 0; i--)
                {
                    work.Push((operands[i], false));
                }

                continue;
            }

            var sums = new List<SumTerm>[operands.Count];
            for (int i = sums.Length - 1; i >= 0; i--)
            {
                sums[i] = done.Pop();
            }

            // A failure anywhere fails the whole value.
            if (value.SumOf(sums) is not { } sum)
            {
                return null;
            }

            done.Push(sum);
        }

        return done.Pop();
    }

    private List<SumTerm>? SumOf(List<SumTerm>[] operands)
    {
        switch (this)
        {
            case CSSUnitValue u:
                {
                    string unit = u.Unit;
                    double value = u.Value;
                    if (TypedUnits.TryGet(unit, out TypedUnits.UnitInfo info) && info.Canonical != unit)
                    {
                        value *= info.Ratio;
                        unit = info.Canonical;
                    }

                    var units = new List<KeyValuePair<string, int>>();
                    if (unit != "number")
                    {
                        units.Add(new KeyValuePair<string, int>(unit, 1));
                    }

                    return [new SumTerm(value, units)];
                }

            case CSSMathSum:
                {
                    var terms = new List<SumTerm>();
                    foreach (List<SumTerm> sub in operands)
                    {
                        foreach (SumTerm t in sub)
                        {
                            SumTerm? existing = terms.Find(x => x.SameUnits(t));
                            if (existing is null)
                            {
                                Keep(terms, t);
                            }
                            else
                            {
                                existing.Value += t.Value;
                            }
                        }
                    }

                    NumType? type = null;
                    foreach (SumTerm t in terms)
                    {
                        NumType? tt = t.ToType();
                        if (tt is null)
                        {
                            return null;
                        }

                        type = type is null ? tt : NumType.Add(type, tt);
                        if (type is null)
                        {
                            return null;
                        }
                    }

                    return terms;
                }

            case CSSMathNegate:
                foreach (SumTerm t in operands[0])
                {
                    t.Value = -t.Value;
                }

                return operands[0];

            case CSSMathProduct:
                {
                    List<SumTerm> acc = [new SumTerm(1, [])];
                    foreach (List<SumTerm> next in operands)
                    {
                        var temp = new List<SumTerm>();
                        foreach (SumTerm a in acc)
                        {
                            foreach (SumTerm b in next)
                            {
                                Keep(temp, new SumTerm(a.Value * b.Value, SumTerm.MultiplyUnits(a.Units, b.Units)));
                            }
                        }

                        acc = temp;
                    }

                    return acc;
                }

            case CSSMathInvert:
                {
                    List<SumTerm> inner = operands[0];
                    if (inner.Count > 1)
                    {
                        return null;
                    }

                    SumTerm t = inner[0];
                    var units = new List<KeyValuePair<string, int>>();
                    foreach (KeyValuePair<string, int> kv in t.Units)
                    {
                        units.Add(new KeyValuePair<string, int>(kv.Key, -kv.Value));
                    }

                    return [new SumTerm(1 / t.Value, units)];
                }

            case CSSMathMin or CSSMathMax:
                {
                    bool isMin = this is CSSMathMin;
                    SumTerm? best = null;
                    foreach (List<SumTerm> s in operands)
                    {
                        if (s.Count != 1 || (best is not null && !best.SameUnits(s[0])))
                        {
                            return null;
                        }

                        if (best is null || (isMin ? s[0].Value < best.Value : s[0].Value > best.Value))
                        {
                            best = s[0];
                        }
                    }

                    return best is null ? null : [best];
                }

            default:
                return null;
        }
    }

    // A product of sums multiplies out, so the number of terms is bounded.
    private static void Keep(List<SumTerm> terms, SumTerm term)
    {
        if (terms.Count >= MaxSumTerms)
        {
            throw WebErrors.RangeError("The math value has too many terms.");
        }

        terms.Add(term);
    }

    private static CSSUnitValue? ToUnitValue(SumTerm item)
    {
        if (item.Units.Count > 1)
        {
            return null;
        }

        if (item.Units.Count == 0)
        {
            return new CSSUnitValue(item.Value, "number");
        }

        return item.Units[0].Value != 1 ? null : new CSSUnitValue(item.Value, item.Units[0].Key);
    }

    /// <summary>Implements <c>to</c> (§4.3.1): the value in one unit.</summary>
    /// <param name="unit">A unit.</param>
    /// <exception cref="DomException"><c>SyntaxError</c> for an unknown unit.</exception>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the value cannot be expressed in the unit.</exception>
    public virtual partial CSSUnitValue To(string unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        string target = TypedUnits.Canonicalize(unit) ?? throw WebErrors.Dom("'" + unit + "' is not a unit.", "SyntaxError");
        List<SumTerm>? sum = CreateSum();
        if (sum is null || sum.Count != 1)
        {
            throw WebErrors.TypeError("The value cannot be converted to a single unit.");
        }

        CSSUnitValue? item = ToUnitValue(sum[0]);
        if (item is null || !TypedUnits.Compatible(item.Unit, target))
        {
            throw WebErrors.TypeError("The value cannot be converted to '" + target + "'.");
        }

        return item.Unit == target ? item : new CSSUnitValue(item.Value * TypedUnits.Ratio(item.Unit, target), target);
    }

    /// <summary>Implements <c>toSum</c> (§4.3.1): the value as a sum of unit values in the given units, or its simplest sum when none are given.</summary>
    /// <param name="units">Target units.</param>
    /// <exception cref="DomException"><c>SyntaxError</c> for an unknown unit.</exception>
    /// <exception cref="ArgumentException">A <c>TypeError</c> when the value cannot be expressed that way.</exception>
    public virtual partial CSSMathSum ToSum(params IReadOnlyList<string> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        var targets = new List<string>();
        foreach (string u in units)
        {
            targets.Add(TypedUnits.Canonicalize(u) ?? throw WebErrors.Dom("'" + u + "' is not a unit.", "SyntaxError"));
        }

        List<SumTerm>? sum = CreateSum();
        if (sum is null)
        {
            throw WebErrors.TypeError("The value cannot be expressed as a sum.");
        }

        var values = new List<CSSUnitValue>();
        foreach (SumTerm t in sum)
        {
            values.Add(ToUnitValue(t) ?? throw WebErrors.TypeError("The value cannot be expressed as a sum of unit values."));
        }

        if (targets.Count == 0)
        {
            values.Sort((a, b) => string.CompareOrdinal(a.Unit, b.Unit));
            return new CSSMathSum(Wrap(values.ConvertAll(v => (CSSNumericValue)v)));
        }

        var result = new List<CSSNumericValue>();
        foreach (string unit in targets)
        {
            double total = 0;
            for (int i = values.Count - 1; i >= 0; i--)
            {
                if (TypedUnits.Compatible(values[i].Unit, unit))
                {
                    total += values[i].Value * TypedUnits.Ratio(values[i].Unit, unit);
                    values.RemoveAt(i);
                }
            }

            result.Add(new CSSUnitValue(total, unit));
        }

        if (values.Count > 0)
        {
            throw WebErrors.TypeError("The value has units that were not asked for.");
        }

        return new CSSMathSum(Wrap(result));
    }

    /// <summary>Implements <c>type()</c> (§4.3.1): the non-zero exponents of the type and its percent hint.</summary>
    public virtual partial CSSNumericType Type() => NType.ToDictionary();

    /// <summary>Implements <c>CSSNumericValue.parse(cssText)</c> (§4.3.1): a number, percentage, dimension or math function.</summary>
    /// <param name="cssText">One numeric component value.</param>
    /// <exception cref="DomException"><c>SyntaxError</c> when the text is not one numeric value.</exception>
    public static partial CSSNumericValue Parse(string cssText)
    {
        ArgumentNullException.ThrowIfNull(cssText);
        return TypedValues.ParseNumeric(cssText) ?? throw WebErrors.Dom("'" + cssText + "' is not a numeric value.", "SyntaxError");
    }

    /// <summary>§6.3: the serialization with nesting state for math values.</summary>
    /// <summary>Appends what this value writes, in order: text, and the operands still to be written.</summary>
    internal virtual void Expand(bool nested, bool parenless, List<MathPart> parts) => parts.Add(Serialize());

    /// <summary>The text of a math value (§6.5).</summary>
    private protected string SerializeTree()
    {
        var sb = new StringBuilder();
        var work = new Stack<MathPart>();
        var parts = new List<MathPart>();
        work.Push(new MathPart(null, this));
        int steps = 0;
        while (work.TryPop(out MathPart next))
        {
            Step(ref steps);
            if (sb.Length > MaxSerializedLength)
            {
                throw WebErrors.RangeError("The math value is too large to serialize.");
            }

            if (next.Value is not { } value)
            {
                sb.Append(next.Text);
                continue;
            }

            parts.Clear();
            value.Expand(next.Nested, next.Parenless, parts);
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                work.Push(parts[i]);
            }
        }

        return sb.ToString();
    }
}

/// <summary>CSS Typed OM §4.3.3 <c>CSSUnitValue</c>: a number with a unit, or a bare number or percentage.</summary>
public partial class CSSUnitValue
{
    private double _value;
    private string _unit = "number";
    private NumType? _type;

    private partial void Construct(double value, string unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        _unit = TypedUnits.Canonicalize(unit) ?? throw WebErrors.TypeError("'" + unit + "' is not a valid unit.");
        _value = value;
    }

    internal override NumType NType => _type ??= NumType.FromUnit(_unit)!;

    /// <summary>Implements <c>value</c>.</summary>
    public virtual partial double Value
    {
        get => _value;
        set => _value = value;
    }

    /// <summary>Implements <c>unit</c>: the unit in lower case, <c>number</c> or <c>percent</c>.</summary>
    public virtual partial string Unit => _unit;

    internal override string Serialize() => TypedNumbers.WithUnit(_value, _unit);


    internal string SerializeMin(double minimumPx) => TypedNumbers.WithUnit(_value, _unit, minimumPx);
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSNumericArray</c>: a read-only list of numeric values.</summary>
public partial class CSSNumericArray
{
    private readonly IReadOnlyList<CSSNumericValue> _items = [];

    internal CSSNumericArray(IReadOnlyList<CSSNumericValue> items)
        : this()
    {
        _items = items;
    }

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => (uint)_items.Count;

    /// <summary>Implements the indexed getter.</summary>
    /// <param name="index">Zero-based.</param>
    /// <exception cref="ArgumentOutOfRangeException">Past the end (script sees <c>undefined</c>).</exception>
    public virtual partial CSSNumericValue this[uint index] => index < _items.Count ? _items[(int)index] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Implements the iterator.</summary>
    public virtual partial IEnumerator<CSSNumericValue> GetEnumerator() => _items.GetEnumerator();
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathValue</c>: a numeric value built from other numeric values.</summary>
public partial class CSSMathValue
{
    /// <summary>The operands of a sum, product, minimum or maximum.</summary>
    internal virtual IReadOnlyList<CSSNumericValue> MathItems => [];

    internal override IReadOnlyList<CSSNumericValue> Operands => MathItems;

    /// <summary>Implements <c>operator</c>.</summary>
    public virtual partial CSSMathOperator Operator => throw new InvalidOperationException();

    internal override string Serialize() => SerializeTree();
}

/// <summary>The operand-list classes: sum, product, minimum and maximum share their storage.</summary>
internal static class MathOperands
{
    public static List<CSSNumericValue> Take(IReadOnlyList<Union<double, CSSNumericValue>> args, bool needsOne, Func<List<CSSNumericValue>, NumType?> typeOf, string what)
    {
        List<CSSNumericValue> items = CSSNumericValue.RectifyAll(args);
        if (needsOne && items.Count == 0)
        {
            throw WebErrors.Dom("A " + what + " needs at least one value.", "SyntaxError");
        }

        if (items.Count > 0 && typeOf(items) is null)
        {
            throw WebErrors.TypeError("The values of a " + what + " have incompatible types.");
        }

        return items;
    }
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathSum</c>.</summary>
public partial class CSSMathSum
{
    private List<CSSNumericValue> _items = [];
    private CSSNumericArray? _array;

    private NumType _type = null!;

    private partial void Construct(params IReadOnlyList<Union<double, CSSNumericValue>> args)
    {
        _items = MathOperands.Take(args, true, AddTypes, "CSSMathSum");
        _type = AddTypes(_items)!;
    }

    internal List<CSSNumericValue> Items => _items;

    internal override IReadOnlyList<CSSNumericValue> MathItems => _items;

    internal override NumType NType => _type;

    /// <summary>Implements <c>values</c>.</summary>
    public virtual partial CSSNumericArray Values => _array ??= new CSSNumericArray(_items);

    /// <summary>Implements <c>operator</c>: <c>sum</c>.</summary>
    public override CSSMathOperator Operator => CSSMathOperator.Sum;

    internal override void Expand(bool nested, bool parenless, List<MathPart> parts)
    {
        parts.Add(parenless ? string.Empty : nested ? "(" : "calc(");
        parts.Add(new MathPart(null, _items[0], true));
        for (int i = 1; i < _items.Count; i++)
        {
            if (_items[i] is CSSMathNegate n)
            {
                parts.Add(" - ");
                parts.Add(new MathPart(null, n.Value, true));
            }
            else
            {
                parts.Add(" + ");
                parts.Add(new MathPart(null, _items[i], true));
            }
        }

        parts.Add(parenless ? string.Empty : ")");
    }
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathProduct</c>.</summary>
public partial class CSSMathProduct
{
    private List<CSSNumericValue> _items = [];
    private CSSNumericArray? _array;

    private NumType _type = null!;

    private partial void Construct(params IReadOnlyList<Union<double, CSSNumericValue>> args)
    {
        _items = MathOperands.Take(args, true, MultiplyTypes, "CSSMathProduct");
        _type = MultiplyTypes(_items)!;
    }

    internal List<CSSNumericValue> Items => _items;

    internal override IReadOnlyList<CSSNumericValue> MathItems => _items;

    internal override NumType NType => _type;

    /// <summary>Implements <c>values</c>.</summary>
    public virtual partial CSSNumericArray Values => _array ??= new CSSNumericArray(_items);

    /// <summary>Implements <c>operator</c>: <c>product</c>.</summary>
    public override CSSMathOperator Operator => CSSMathOperator.Product;

    internal override void Expand(bool nested, bool parenless, List<MathPart> parts)
    {
        parts.Add(parenless ? string.Empty : nested ? "(" : "calc(");
        parts.Add(new MathPart(null, _items[0], true));
        for (int i = 1; i < _items.Count; i++)
        {
            if (_items[i] is CSSMathInvert n)
            {
                parts.Add(" / ");
                parts.Add(new MathPart(null, n.Value, true));
            }
            else
            {
                parts.Add(" * ");
                parts.Add(new MathPart(null, _items[i], true));
            }
        }

        parts.Add(parenless ? string.Empty : ")");
    }
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathMin</c>.</summary>
public partial class CSSMathMin
{
    private List<CSSNumericValue> _items = [];
    private CSSNumericArray? _array;

    private NumType _type = null!;

    private partial void Construct(params IReadOnlyList<Union<double, CSSNumericValue>> args)
    {
        _items = MathOperands.Take(args, true, AddTypes, "CSSMathMin");
        _type = AddTypes(_items)!;
    }

    internal override IReadOnlyList<CSSNumericValue> MathItems => _items;

    internal override NumType NType => _type;

    /// <summary>Implements <c>values</c>.</summary>
    public virtual partial CSSNumericArray Values => _array ??= new CSSNumericArray(_items);

    /// <summary>Implements <c>operator</c>: <c>min</c>.</summary>
    public override CSSMathOperator Operator => CSSMathOperator.Min;

    internal override void Expand(bool nested, bool parenless, List<MathPart> parts) => FunctionParts("min", _items, parts);

    internal static void FunctionParts(string name, IReadOnlyList<CSSNumericValue> items, List<MathPart> parts)
    {
        parts.Add(name + "(");
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                parts.Add(", ");
            }

            parts.Add(new MathPart(null, items[i], true, true));
        }

        parts.Add(")");
    }
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathMax</c>.</summary>
public partial class CSSMathMax
{
    private List<CSSNumericValue> _items = [];
    private CSSNumericArray? _array;

    private NumType _type = null!;

    private partial void Construct(params IReadOnlyList<Union<double, CSSNumericValue>> args)
    {
        _items = MathOperands.Take(args, true, AddTypes, "CSSMathMax");
        _type = AddTypes(_items)!;
    }

    internal override IReadOnlyList<CSSNumericValue> MathItems => _items;

    internal override NumType NType => _type;

    /// <summary>Implements <c>values</c>.</summary>
    public virtual partial CSSNumericArray Values => _array ??= new CSSNumericArray(_items);

    /// <summary>Implements <c>operator</c>: <c>max</c>.</summary>
    public override CSSMathOperator Operator => CSSMathOperator.Max;

    internal override void Expand(bool nested, bool parenless, List<MathPart> parts) => CSSMathMin.FunctionParts("max", _items, parts);
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathClamp</c>.</summary>
public partial class CSSMathClamp
{
    private CSSNumericValue _lower = null!;
    private CSSNumericValue _value = null!;
    private CSSNumericValue _upper = null!;
    private NumType _type = null!;

    private partial void Construct(Union<double, CSSNumericValue> lower, Union<double, CSSNumericValue> value, Union<double, CSSNumericValue> upper)
    {
        var items = new List<CSSNumericValue> { Rectify(lower), Rectify(value), Rectify(upper) };
        if (AddTypes(items) is null)
        {
            throw WebErrors.TypeError("The values of a CSSMathClamp have incompatible types.");
        }

        _lower = items[0];
        _value = items[1];
        _upper = items[2];
        _type = AddTypes(items)!;
    }

    internal override IReadOnlyList<CSSNumericValue> Operands => [_lower, _value, _upper];

    internal override NumType NType => _type;

    /// <summary>Implements <c>lower</c>.</summary>
    public virtual partial CSSNumericValue Lower => _lower;

    /// <summary>Implements <c>value</c>.</summary>
    public virtual partial CSSNumericValue Value => _value;

    /// <summary>Implements <c>upper</c>.</summary>
    public virtual partial CSSNumericValue Upper => _upper;

    /// <summary>Implements <c>operator</c>: <c>clamp</c>.</summary>
    public override CSSMathOperator Operator => CSSMathOperator.Clamp;

    internal override void Expand(bool nested, bool parenless, List<MathPart> parts) => CSSMathMin.FunctionParts("clamp", Operands, parts);
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathNegate</c>.</summary>
public partial class CSSMathNegate
{
    private CSSNumericValue _value = null!;
    private NumType _type = null!;

    internal CSSMathNegate(CSSNumericValue value)
        : this()
    {
        _value = value;
        _type = value.NType;
    }

    private partial void Construct(Union<double, CSSNumericValue> arg)
    {
        _value = Rectify(arg);
        _type = _value.NType;
    }

    internal override IReadOnlyList<CSSNumericValue> Operands => [_value];

    internal override NumType NType => _type;

    /// <summary>Implements <c>value</c>.</summary>
    public virtual partial CSSNumericValue Value => _value;

    /// <summary>Implements <c>operator</c>: <c>negate</c>.</summary>
    public override CSSMathOperator Operator => CSSMathOperator.Negate;

    internal override void Expand(bool nested, bool parenless, List<MathPart> parts)
    {
        parts.Add(parenless ? string.Empty : nested ? "(" : "calc(");
        parts.Add("-");
        parts.Add(new MathPart(null, _value, true));
        parts.Add(parenless ? string.Empty : ")");
    }
}

/// <summary>CSS Typed OM §4.3.4 <c>CSSMathInvert</c>.</summary>
public partial class CSSMathInvert
{
    private CSSNumericValue _value = null!;
    private NumType _type = null!;

    internal CSSMathInvert(CSSNumericValue value)
        : this()
    {
        _value = value;
        _type = value.NType.Invert();
    }

    private partial void Construct(Union<double, CSSNumericValue> arg)
    {
        _value = Rectify(arg);
        _type = _value.NType.Invert();
    }

    internal override IReadOnlyList<CSSNumericValue> Operands => [_value];

    internal override NumType NType => _type;

    /// <summary>Implements <c>value</c>.</summary>
    public virtual partial CSSNumericValue Value => _value;

    /// <summary>Implements <c>operator</c>: <c>invert</c>.</summary>
    public override CSSMathOperator Operator => CSSMathOperator.Invert;

    internal override void Expand(bool nested, bool parenless, List<MathPart> parts)
    {
        parts.Add(parenless ? string.Empty : nested ? "(" : "calc(");
        parts.Add("1 / ");
        parts.Add(new MathPart(null, _value, true));
        parts.Add(parenless ? string.Empty : ")");
    }
}
