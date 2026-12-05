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

    /// <summary>The proxy as a script value, for a member typed as a script value (<c>ReactNode</c>, <c>any</c>).</summary>
    /// <param name="proxy">The proxy.</param>
    /// <returns>The script object the proxy forwards to.</returns>
    public static implicit operator RecursiveAI.OneEcma.JsValue(JsProxy proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        return proxy.Handle.Value;
    }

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

/// <summary>Implemented by generated element proxies so a host that holds property values as text (a markup template) can set them with the proxy's own conversions.</summary>
public interface IJsTextProperties
{
    /// <summary>Sets a script property from its text form: strings as is, <c>true</c>/<c>false</c>, invariant-culture numbers, enum member names.</summary>
    /// <param name="name">The script property name.</param>
    /// <param name="text">The value as text; null sets null.</param>
    /// <returns>False when the element has no such settable property of a text-convertible type, or the text does not parse.</returns>
    bool TrySetPropertyFromText(string name, string? text);
}

/// <summary>The script name of a generated property or method, or the DOM event type of a generated C# event, so a host can bind by script name without reflection over names.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Method | AttributeTargets.Event, AllowMultiple = false, Inherited = false)]
public sealed class JsNameAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    public JsNameAttribute(string name)
    {
        Name = name;
    }

    /// <summary>The script member name, or the event type for an event.</summary>
    public string Name { get; }
}

/// <summary>A named slot a generated element proxy declares (from <c>custom-elements.json</c>); repeated once per named slot. The default slot is not listed.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class JsSlotAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    public JsSlotAttribute(string name)
    {
        Name = name;
    }

    /// <summary>The slot's name.</summary>
    public string Name { get; }
}

/// <summary>
/// A script event whose <c>detail</c> the package's declarations type: what a generated C# event handler receives for a custom element
/// event declared with a detail type.
/// </summary>
/// <typeparam name="TDetail">The type of <c>detail</c>.</typeparam>
public sealed class CustomEvent<TDetail> : JsProxy
{

    /// <summary>Wraps the script event.</summary>
    public CustomEvent(JsHandle handle)
        : base(handle)
    {
    }

    /// <summary>The event's <c>detail</c> (DOM §2.3 CustomEvent).</summary>
    public TDetail Detail => JsBridge.Get<TDetail>(this, "detail");
}
