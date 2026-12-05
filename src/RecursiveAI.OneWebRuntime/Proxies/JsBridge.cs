using System;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>Implemented by every generated proxy and record class: registers how the runtime makes the class from a script object.</summary>
/// <typeparam name="TSelf">The class itself.</typeparam>
public interface IJsRegistered<TSelf>
    where TSelf : class
{
    /// <summary>Registers the class with the runtime; called before a result of this type is converted, so a generic class closed over any arguments is known.</summary>
    static abstract void RegisterSelf();
}

/// <summary>
/// The calls generated proxies make. Each forwards to the installed <see cref="JsProxyHost"/> and converts the result to the member's C#
/// type. Application code does not call this class.
/// </summary>
/// <remarks>Threading: the event-loop thread, like the host it forwards to.</remarks>
public static class JsBridge
{
    private static JsProxyHost? s_host;

    /// <summary>The host proxies use. Set once by the code that creates the realm (and cleared when it is disposed); proxies used with none installed throw <see cref="InvalidOperationException"/>.</summary>
    public static JsProxyHost? Host
    {
        get => s_host;
        set => s_host = value;
    }

    private static Func<object, JsProxyHost?>? s_resolver;

    /// <summary>
    /// Finds the host of the realm a target belongs to, so several script environments in one process (several windows, tests) each reach their own
    /// objects; members without a target (module-level ones) use <see cref="Host"/>. Set by the platform's host; null: <see cref="Host"/> for all.
    /// </summary>
    public static Func<object, JsProxyHost?>? HostResolver
    {
        get => s_resolver;
        set => s_resolver = value;
    }

    private static JsProxyHost HostOf(object target) => s_resolver?.Invoke(target) ?? H;

    private static JsProxyHost H => s_host ?? throw new InvalidOperationException("No JavaScript realm is available to this proxy: install a JsProxyHost (JsBridge.Host) first.");

    /// <summary>Marks an array argument as the spread of a rest parameter.</summary>
    public static JsRest Rest(object? list) => new JsRest(list);

    /// <summary>Creates a script object; the proxy constructor keeps the handle.</summary>
    public static JsHandle Construct(string moduleSpecifier, string exportName, object?[] args) => H.Construct(moduleSpecifier, exportName, args);

    /// <summary>Reads a property.</summary>
    public static T Get<T>(object target, string name) => HostOf(target).Convert<T>(HostOf(target).GetProperty(target, name));

    /// <summary>Writes a property.</summary>
    public static void Set<T>(object target, string name, T value) => HostOf(target).SetProperty(target, name, value);

    /// <summary>Reads a static property.</summary>
    public static T GetStatic<T>(string moduleSpecifier, string exportName, string name) => H.Convert<T>(H.GetStatic(moduleSpecifier, exportName, name));

    /// <summary>Writes a static property.</summary>
    public static void SetStatic<T>(string moduleSpecifier, string exportName, string name, T value) => H.SetStatic(moduleSpecifier, exportName, name, value);

    /// <summary>Reads a module export.</summary>
    public static T GetExport<T>(string moduleSpecifier, string path) => H.Convert<T>(H.GetExport(moduleSpecifier, path));

    /// <summary>Writes a module export.</summary>
    public static void SetExport<T>(string moduleSpecifier, string path, T value) => H.SetExport(moduleSpecifier, path, value);

    /// <summary>Reads an element by key.</summary>
    public static T GetItem<T>(object target, object key) => HostOf(target).Convert<T>(HostOf(target).GetItem(target, key));

    /// <summary>Writes an element by key.</summary>
    public static void SetItem<T>(object target, object key, T value) => HostOf(target).SetItem(target, key, value);

    /// <summary>Calls a method, discarding the result.</summary>
    public static void Invoke(object target, string name, object?[] args) => HostOf(target).Invoke(target, name, args);

    /// <summary>Calls a method.</summary>
    public static T Invoke<T>(object target, string name, object?[] args) => HostOf(target).Convert<T>(HostOf(target).Invoke(target, name, args));

    /// <summary>Calls a method that returns a promise.</summary>
    public static Task InvokeAsync(object target, string name, object?[] args) => HostOf(target).InvokeAsync(target, name, args);

    /// <summary>Calls a method that returns a promise of a value.</summary>
    public static async Task<T> InvokeAsync<T>(object target, string name, object?[] args)
    {
        JsProxyHost host = HostOf(target);
        return host.Convert<T>(await host.InvokeAsync(target, name, args).ConfigureAwait(true));
    }

    /// <summary>Calls a function value, discarding the result.</summary>
    public static void Call(object target, object?[] args) => HostOf(target).CallFunction(target, args);

    /// <summary>Calls a function value.</summary>
    public static T Call<T>(object target, object?[] args) => HostOf(target).Convert<T>(HostOf(target).CallFunction(target, args));

    /// <summary>Calls a function value that returns a promise.</summary>
    public static Task CallAsync(object target, object?[] args) => HostOf(target).CallFunctionAsync(target, args);

    /// <summary>Calls a function value that returns a promise of a value.</summary>
    public static async Task<T> CallAsync<T>(object target, object?[] args)
    {
        JsProxyHost host = HostOf(target);
        return host.Convert<T>(await host.CallFunctionAsync(target, args).ConfigureAwait(true));
    }

    /// <summary>Calls a static method, discarding the result.</summary>
    public static void InvokeStatic(string moduleSpecifier, string exportName, string name, object?[] args) => H.InvokeStatic(moduleSpecifier, exportName, name, args);

    /// <summary>Calls a static method.</summary>
    public static T InvokeStatic<T>(string moduleSpecifier, string exportName, string name, object?[] args) => H.Convert<T>(H.InvokeStatic(moduleSpecifier, exportName, name, args));

    /// <summary>Calls a static method that returns a promise.</summary>
    public static Task InvokeStaticAsync(string moduleSpecifier, string exportName, string name, object?[] args) => H.InvokeStaticAsync(moduleSpecifier, exportName, name, args);

    /// <summary>Calls a static method that returns a promise of a value.</summary>
    public static async Task<T> InvokeStaticAsync<T>(string moduleSpecifier, string exportName, string name, object?[] args)
    {
        JsProxyHost host = H;
        return host.Convert<T>(await host.InvokeStaticAsync(moduleSpecifier, exportName, name, args).ConfigureAwait(true));
    }

    /// <summary>Calls a module function, discarding the result.</summary>
    public static void InvokeExport(string moduleSpecifier, string path, object?[] args) => H.InvokeExport(moduleSpecifier, path, args);

    /// <summary>Calls a module function.</summary>
    public static T InvokeExport<T>(string moduleSpecifier, string path, object?[] args) => H.Convert<T>(H.InvokeExport(moduleSpecifier, path, args));

    /// <summary>Calls a module function that returns a promise.</summary>
    public static Task InvokeExportAsync(string moduleSpecifier, string path, object?[] args) => H.InvokeExportAsync(moduleSpecifier, path, args);

    /// <summary>Calls a module function that returns a promise of a value.</summary>
    public static async Task<T> InvokeExportAsync<T>(string moduleSpecifier, string path, object?[] args)
    {
        JsProxyHost host = H;
        return host.Convert<T>(await host.InvokeExportAsync(moduleSpecifier, path, args).ConfigureAwait(true));
    }

    /// <summary>Subscribes a handler to a script event; a null handler does nothing.</summary>
    public static void AddListener<TArgs>(object target, string eventName, EventHandler<TArgs>? handler)
    {
        if (handler is not null) HostOf(target).AddListener<TArgs>(target, eventName, handler);
    }

    /// <summary>Removes a handler; a null handler does nothing.</summary>
    public static void RemoveListener<TArgs>(object target, string eventName, EventHandler<TArgs>? handler)
    {
        if (handler is not null) HostOf(target).RemoveListener<TArgs>(target, eventName, handler);
    }

    // Result-returning calls for a result that is a generated proxy or record class. The class registers itself first, which is how the
    // runtime knows how to make a generic class closed over arguments it has not seen before, without reflection.

    /// <summary>Like <see cref="Get{T}"/> for a generated class.</summary>
    public static T GetR<T>(object target, string name) where T : class, IJsRegistered<T> { T.RegisterSelf(); return Get<T>(target, name); }

    /// <summary>Like <see cref="Invoke{T}(object, string, object?[])"/> for a generated class.</summary>
    public static T InvokeR<T>(object target, string name, object?[] args) where T : class, IJsRegistered<T> { T.RegisterSelf(); return Invoke<T>(target, name, args); }

    /// <summary>Like <see cref="Call{T}"/> for a generated class.</summary>
    public static T CallR<T>(object target, object?[] args) where T : class, IJsRegistered<T> { T.RegisterSelf(); return Call<T>(target, args); }

    /// <summary>Like <see cref="GetStatic{T}"/> for a generated class.</summary>
    public static T GetStaticR<T>(string moduleSpecifier, string exportName, string name) where T : class, IJsRegistered<T> { T.RegisterSelf(); return GetStatic<T>(moduleSpecifier, exportName, name); }

    /// <summary>Like <see cref="InvokeStatic{T}"/> for a generated class.</summary>
    public static T InvokeStaticR<T>(string moduleSpecifier, string exportName, string name, object?[] args) where T : class, IJsRegistered<T> { T.RegisterSelf(); return InvokeStatic<T>(moduleSpecifier, exportName, name, args); }

    /// <summary>Like <see cref="GetExport{T}"/> for a generated class.</summary>
    public static T GetExportR<T>(string moduleSpecifier, string path) where T : class, IJsRegistered<T> { T.RegisterSelf(); return GetExport<T>(moduleSpecifier, path); }

    /// <summary>Like <see cref="InvokeExport{T}"/> for a generated class.</summary>
    public static T InvokeExportR<T>(string moduleSpecifier, string path, object?[] args) where T : class, IJsRegistered<T> { T.RegisterSelf(); return InvokeExport<T>(moduleSpecifier, path, args); }

    /// <summary>Makes the script value for a C# value in the installed realm (what the implicit conversions to <c>JsValue</c> of records use).</summary>
    /// <param name="value">The value.</param>
    /// <returns>The script value.</returns>
    public static RecursiveAI.OneEcma.JsValue ToValue(object? value) => H.ToValue(value);

    /// <summary>Registers how to wrap a script object as proxy class <typeparamref name="T"/>; called from the class's static constructor.</summary>
    /// <typeparam name="T">The proxy class.</typeparam>
    /// <param name="create">Makes the proxy for a handle.</param>
    public static void RegisterProxy<T>(Func<JsHandle, T> create)
        where T : JsProxy
    {
        ArgumentNullException.ThrowIfNull(create);
        ProxyMaker<T>.Create = create;
    }
}

internal static class ProxyMaker<T>
{
    public static Func<JsHandle, T>? Create;
}
