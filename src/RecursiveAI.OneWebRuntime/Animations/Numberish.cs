using System;
using RecursiveAI.OneWebRuntime.Cssom;

namespace RecursiveAI.OneWebRuntime.Animations;

/// <summary>
/// CSSNumberish (CSS Typed OM §4): times and durations of the animation model are plain milliseconds in this implementation. A script-made
/// <c>CSSUnitValue</c> in <c>ms</c> or <c>s</c> is accepted anywhere a time is, and reads give plain numbers.
/// </summary>
internal static class Numberish
{
    /// <summary>The milliseconds a <c>CSSNumberish</c> stands for; NaN for null (an unresolved time).</summary>
    /// <exception cref="System.InvalidOperationException">A TypeError in script: The value is not a time (Web Animations §3.4.1: only time units are valid).</exception>
    internal static double ToMilliseconds(Union<double, CSSNumericValue>? value) => value switch
    {
        null => double.NaN,
        { } u when u.Is1 => u.As1(),
        { } u => ToMilliseconds(u.As2()),
    };

    internal static double? ToNullableMilliseconds(Union<double, CSSNumericValue>? value) =>
        value is null ? null : ToMilliseconds(value);

    internal static double ToMilliseconds(CSSNumericValue value) => value switch
    {
        CSSUnitValue { Unit: "millisecond" or "ms" } v => v.Value,
        CSSUnitValue { Unit: "second" or "s" } v => v.Value * 1000,
        _ => throw WebErrors.TypeError("The value is not a time in milliseconds or seconds."),
    };
}
