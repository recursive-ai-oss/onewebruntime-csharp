using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// A reference to one JavaScript object in one realm: what a generated proxy holds instead of the object itself. Two handles to the same
/// script object compare equal, so proxies built from them can be compared by <see cref="JsProxy.Equals(object?)"/>.
/// </summary>
/// <remarks>Threading: a handle is used on the event-loop thread of its realm, like the realm itself.</remarks>
public readonly struct JsHandle : System.IEquatable<JsHandle>
{
    /// <summary>Creates a handle.</summary>
    /// <param name="realm">The realm the object lives in.</param>
    /// <param name="value">The script value; an object for every proxy, which the host checks when it first uses the handle.</param>
    public JsHandle(WebRealm realm, JsValue value)
    {
        Realm = realm;
        Value = value;
    }

    /// <summary>The realm the object lives in; null for a default handle.</summary>
    public WebRealm? Realm { get; }

    /// <summary>The script value the handle refers to.</summary>
    public JsValue Value { get; }

    /// <summary>True for <c>default</c>, which refers to nothing.</summary>
    public bool IsEmpty => Realm is null;

    /// <inheritdoc />
    public bool Equals(JsHandle other) => ReferenceEquals(Realm, other.Realm) && Value.Equals(other.Value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is JsHandle h && Equals(h);

    /// <inheritdoc />
    public override int GetHashCode() => System.HashCode.Combine(Realm, Value);

    /// <summary>Compares two handles.</summary>
    public static bool operator ==(JsHandle left, JsHandle right) => left.Equals(right);

    /// <summary>Compares two handles.</summary>
    public static bool operator !=(JsHandle left, JsHandle right) => !left.Equals(right);
}
