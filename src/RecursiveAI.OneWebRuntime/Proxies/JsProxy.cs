using System;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// Base class of the typed C# proxies the generator writes for classes and interfaces of a JavaScript package. A proxy holds a
/// <see cref="JsHandle"/> and forwards every member to the script object through <see cref="JsBridge"/>.
/// </summary>
/// <remarks>
/// Two proxies for the same script object are equal. Custom elements do not use this class: they are platform elements
/// (<c>HTMLElement</c> subclasses), so the one-instance identity of the DOM applies to them.
/// </remarks>
public abstract class JsProxy : IEquatable<JsProxy>
{
    /// <summary>Wraps the script object.</summary>
    protected JsProxy(JsHandle handle)
    {
        Handle = handle;
    }

    /// <summary>The script object this proxy forwards to.</summary>
    public JsHandle Handle { get; }

    /// <inheritdoc />
    public bool Equals(JsProxy? other) => other is not null && Handle == other.Handle;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is JsProxy p && Equals(p);

    /// <inheritdoc />
    public override int GetHashCode() => Handle.GetHashCode();
}

/// <summary>Implemented by generated proxy classes so the host can wrap a script object as <typeparamref name="TSelf"/> without reflection.</summary>
/// <typeparam name="TSelf">The proxy type.</typeparam>
public interface IJsProxyFactory<TSelf>
    where TSelf : JsProxy
{
    /// <summary>Creates the proxy for a script object.</summary>
    static abstract TSelf Wrap(JsHandle handle);
}

/// <summary>Marks a generated custom element proxy with its tag and the module that defines it, so the host can pick the C# type for a tag name.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class JsElementAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    public JsElementAttribute(string tagName)
    {
        TagName = tagName;
    }

    /// <summary>The tag name the element is registered under.</summary>
    public string TagName { get; }

    /// <summary>The module specifier that registers the element when imported, or null when the package registers it on first use.</summary>
    public string? Module { get; set; }
}

/// <summary>
/// A script event whose <c>detail</c> the package's declarations type: what a generated C# event handler receives for a custom element
/// event declared with a detail type.
/// </summary>
/// <typeparam name="TDetail">The type of <c>detail</c>.</typeparam>
public sealed class CustomEvent<TDetail> : JsProxy
{
    // Lets the host make this type from an event's script wrapper without reflection (see ScriptProxyHost.AddListener).
    static CustomEvent() => Hosting.EventArgsFactory<CustomEvent<TDetail>>.Create = static handle => new CustomEvent<TDetail>(handle);

    /// <summary>Wraps the script event.</summary>
    public CustomEvent(JsHandle handle)
        : base(handle)
    {
    }

    /// <summary>The event's <c>detail</c> (DOM §2.3 CustomEvent).</summary>
    public TDetail Detail => JsBridge.Get<TDetail>(this, "detail");
}
