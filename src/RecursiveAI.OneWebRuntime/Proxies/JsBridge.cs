using System;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Proxies;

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

    private static JsProxyHost H => s_host ?? throw new InvalidOperationException("No JavaScript realm is available to this proxy: install a JsProxyHost (JsBridge.Host) first.");

    /// <summary>Marks an array argument as the spread of a rest parameter.</summary>
    public static JsRest Rest(object? list) => new JsRest(list);

    /// <summary>Creates a script object; the proxy constructor keeps the handle.</summary>
    public static JsHandle Construct(string moduleSpecifier, string exportName, object?[] args) => H.Construct(moduleSpecifier, exportName, args);

    /// <summary>Reads a property.</summary>
    public static T Get<T>(object target, string name) => H.Convert<T>(H.GetProperty(target, name));

    /// <summary>Writes a property.</summary>
    public static void Set<T>(object target, string name, T value) => H.SetProperty(target, name, value);

    /// <summary>Reads a static property.</summary>
    public static T GetStatic<T>(string moduleSpecifier, string exportName, string name) => H.Convert<T>(H.GetStatic(moduleSpecifier, exportName, name));

    /// <summary>Writes a static property.</summary>
    public static void SetStatic<T>(string moduleSpecifier, string exportName, string name, T value) => H.SetStatic(moduleSpecifier, exportName, name, value);

    /// <summary>Reads a module export.</summary>
    public static T GetExport<T>(string moduleSpecifier, string path) => H.Convert<T>(H.GetExport(moduleSpecifier, path));

    /// <summary>Writes a module export.</summary>
    public static void SetExport<T>(string moduleSpecifier, string path, T value) => H.SetExport(moduleSpecifier, path, value);

    /// <summary>Reads an element by key.</summary>
    public static T GetItem<T>(object target, object key) => H.Convert<T>(H.GetItem(target, key));

    /// <summary>Writes an element by key.</summary>
    public static void SetItem<T>(object target, object key, T value) => H.SetItem(target, key, value);

    /// <summary>Calls a method, discarding the result.</summary>
    public static void Invoke(object target, string name, object?[] args) => H.Invoke(target, name, args);

    /// <summary>Calls a method.</summary>
    public static T Invoke<T>(object target, string name, object?[] args) => H.Convert<T>(H.Invoke(target, name, args));

    /// <summary>Calls a method that returns a promise.</summary>
    public static Task InvokeAsync(object target, string name, object?[] args) => H.InvokeAsync(target, name, args);

    /// <summary>Calls a method that returns a promise of a value.</summary>
    public static async Task<T> InvokeAsync<T>(object target, string name, object?[] args)
    {
        JsProxyHost host = H;
        return host.Convert<T>(await host.InvokeAsync(target, name, args).ConfigureAwait(true));
    }

    /// <summary>Calls a function value, discarding the result.</summary>
    public static void Call(object target, object?[] args) => H.CallFunction(target, args);

    /// <summary>Calls a function value.</summary>
    public static T Call<T>(object target, object?[] args) => H.Convert<T>(H.CallFunction(target, args));

    /// <summary>Calls a function value that returns a promise.</summary>
    public static Task CallAsync(object target, object?[] args) => H.CallFunctionAsync(target, args);

    /// <summary>Calls a function value that returns a promise of a value.</summary>
    public static async Task<T> CallAsync<T>(object target, object?[] args)
    {
        JsProxyHost host = H;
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
        if (handler is not null) H.AddListener<TArgs>(target, eventName, handler);
    }

    /// <summary>Removes a handler; a null handler does nothing.</summary>
    public static void RemoveListener<TArgs>(object target, string eventName, EventHandler<TArgs>? handler)
    {
        if (handler is not null) H.RemoveListener<TArgs>(target, eventName, handler);
    }
}
