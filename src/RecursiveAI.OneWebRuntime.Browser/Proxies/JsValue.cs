using System;

namespace RecursiveAI.OneEcma;

/// <summary>
/// A JavaScript value as the typed proxies pass it where a member is typed <c>any</c> or <c>unknown</c>. The generated proxies name this type;
/// in the browser a value is the page's own, so this is a thin holder of what the interop layer hands out: null, a string, a number, a boolean,
/// or a page object.
/// </summary>
/// <remarks>
/// The browser backend declares the type in the namespace the generated proxies expect so that code generated for the engine's
/// package compiles unchanged. Do not reference both this package and the engine's script package in one project.
/// </remarks>
public readonly struct JsValue : IEquatable<JsValue>
{
    private readonly object? _raw;
    private readonly bool _defined;

    /// <summary>Wraps a value made by the interop layer.</summary>
    /// <param name="raw">Null, a string, a double, a boolean or a page object.</param>
    public JsValue(object? raw)
    {
        _raw = raw;
        _defined = true;
    }

    /// <summary>The value script reads as <c>undefined</c>.</summary>
    public static JsValue Undefined => default;

    /// <summary>The value script reads as <c>null</c>.</summary>
    public static JsValue Null => new(null);

    /// <summary>True for <see cref="Undefined"/>.</summary>
    public bool IsUndefined => !_defined;

    /// <summary>The held value: null, a string, a double, a boolean or a page object.</summary>
    public object? Raw => _raw;

    /// <inheritdoc />
    public bool Equals(JsValue other) => _defined == other._defined && Equals(_raw, other._raw);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is JsValue v && Equals(v);

    /// <inheritdoc />
    public override int GetHashCode() => _raw?.GetHashCode() ?? 0;

    /// <summary>Compares two values.</summary>
    public static bool operator ==(JsValue left, JsValue right) => left.Equals(right);

    /// <summary>Compares two values.</summary>
    public static bool operator !=(JsValue left, JsValue right) => !left.Equals(right);
}
