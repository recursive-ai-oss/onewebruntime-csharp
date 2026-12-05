using System;
using System.Runtime.InteropServices.JavaScript;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// A reference to one JavaScript object of the page: what a generated proxy holds instead of the object itself. Two handles to the same
/// page object compare equal, so proxies built from them can be compared by <see cref="JsProxy.Equals(object?)"/>.
/// </summary>
/// <remarks>Threading: a handle is used on the browser's one thread.</remarks>
public readonly struct JsHandle : IEquatable<JsHandle>
{
    private readonly int _id;

    /// <summary>Creates a handle.</summary>
    /// <param name="value">The page object.</param>
    public JsHandle(JSObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Object = value;
        _id = Interop.IdOf(value);
    }

    /// <summary>The page object the handle refers to; null for a default handle.</summary>
    public JSObject? Object { get; }

    /// <summary>The page object as a script value.</summary>
    public JsValue Value => new(Object);

    /// <summary>True for <c>default</c>, which refers to nothing.</summary>
    public bool IsEmpty => Object is null;

    /// <inheritdoc />
    public bool Equals(JsHandle other) => _id == other._id && IsEmpty == other.IsEmpty;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is JsHandle h && Equals(h);

    /// <inheritdoc />
    public override int GetHashCode() => _id;

    /// <summary>Compares two handles.</summary>
    public static bool operator ==(JsHandle left, JsHandle right) => left.Equals(right);

    /// <summary>Compares two handles.</summary>
    public static bool operator !=(JsHandle left, JsHandle right) => !left.Equals(right);
}
