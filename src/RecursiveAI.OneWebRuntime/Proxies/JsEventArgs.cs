using System;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// Tells the runtime how to make the argument of a C# event handler whose type is a generated proxy (such as <c>CustomEvent&lt;TDetail&gt;</c>)
/// from the script event. The generator registers each event argument type its elements use from the module initializer.
/// </summary>
public static class JsEventArgs
{
    /// <summary>Registers how to wrap a script event as <typeparamref name="TArgs"/>.</summary>
    /// <typeparam name="TArgs">The handler's argument type.</typeparam>
    /// <param name="create">Wraps the event's script object: <c>handle =&gt; new CustomEvent&lt;MyDetail&gt;(handle)</c>.</param>
    public static void Register<TArgs>(Func<JsHandle, TArgs> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        Hosting.EventArgsFactory<TArgs>.Create = create;
    }
}
