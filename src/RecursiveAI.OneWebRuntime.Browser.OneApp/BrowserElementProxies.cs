using System;
using System.Runtime.InteropServices.JavaScript;
using OneApp.Browser;
using OneUI.Components;

namespace RecursiveAI.OneWebRuntime.OneApp;

/// <summary>
/// The typed proxies of script-defined custom elements for a OneUI component running in OneApp's browser host. A template that uses an element of an
/// npm package (<c>&lt;owr-counter-card ref="{Card}" /&gt;</c>) gets the proxy class the proxy generator wrote for its tag, which is the same C# object that
/// <see cref="BrowserWeb"/> gives for the page's element.
/// </summary>
/// <remarks>
/// Threading: the browser's one thread. The host asks only after the commit that created the element was applied, so the page's element exists.
/// </remarks>
public sealed class BrowserElementProxies(ElementHost host) : IElementProxyHost
{
    /// <summary>Returns the proxy for one element: the platform object the web runtime made for the page's element, an instance of the class registered for <paramref name="tag"/>.</summary>
    /// <param name="node">The element's node id in the component's change sets.</param>
    /// <param name="tag">The tag name.</param>
    /// <returns>The proxy; the same object for the same element.</returns>
    /// <exception cref="InvalidOperationException">The element is not in the page (its commit was not applied, or it was removed).</exception>
    public object GetProxy(int node, string tag)
    {
        JSObject element = host.NodeOf(node) ?? throw new InvalidOperationException("The element for node " + node + " (" + tag + ") is not in the page.");
        return BrowserWeb.FromJSObject(element);
    }
}

/// <summary>Setup helpers for components that use script elements through typed proxies.</summary>
public static class WebElementOptions
{
    /// <summary>Gives the component's template the typed proxies of the web runtime (see <see cref="BrowserElementProxies"/>).</summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="options">The element's options.</param>
    /// <returns>The same options.</returns>
    public static ElementOptions<T> WithWebProxies<T>(this ElementOptions<T> options)
        where T : OneUI.Components.Component
    {
        ArgumentNullException.ThrowIfNull(options);
        options.ElementProxies = host => new BrowserElementProxies(host);
        return options;
    }
}
