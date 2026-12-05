using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// A C# delegate on its way to script. The generated proxies wrap every delegate-typed argument and property value with <see cref="From(Action?)"/>
/// and its overloads, which fix the delegate's parameter and result types at compile time, so converting the script arguments needs no
/// reflection. Script sees a function; calling it runs the delegate on the calling thread, which is the event-loop thread.
/// </summary>
public sealed class ProxyCallback
{
    private readonly Func<JsProxyHost, IReadOnlyList<JsValue>, object?> _call;

    private ProxyCallback(Delegate original, int length, Func<JsProxyHost, IReadOnlyList<JsValue>, object?> call)
    {
        Original = original;
        Length = length;
        _call = call;
    }

    /// <summary>The delegate the callback runs.</summary>
    public Delegate Original { get; }

    /// <summary>The number of declared parameters: the <c>length</c> of the script function.</summary>
    public int Length { get; }

    /// <summary>Runs the delegate for a call from script.</summary>
    /// <param name="host">The host that converts the arguments and result.</param>
    /// <param name="args">The script arguments; missing ones read as <c>undefined</c>.</param>
    /// <returns>The delegate's result, <see langword="null"/> for an action.</returns>
    public object? Invoke(JsProxyHost host, IReadOnlyList<JsValue> args)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(args);
        return _call(host, args);
    }

    private static JsValue At(IReadOnlyList<JsValue> args, int i) => i < args.Count ? args[i] : JsValue.Undefined;

    /// <summary>Wraps an action.</summary>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From(Action? action) => action is null ? null : new ProxyCallback(action, 0, (_, _) => { action(); return null; });

    /// <summary>Wraps an action of 1 argument; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1>(Action<T1>? action) => action is null ? null : new ProxyCallback(action, 1, (h, a) => { action(h.Convert<T1>(At(a, 0))); return null; });

    /// <summary>Wraps an action of 2 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1, T2>(Action<T1, T2>? action) => action is null ? null : new ProxyCallback(action, 2, (h, a) => { action(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1))); return null; });

    /// <summary>Wraps an action of 3 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3>(Action<T1, T2, T3>? action) => action is null ? null : new ProxyCallback(action, 3, (h, a) => { action(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2))); return null; });

    /// <summary>Wraps an action of 4 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4>(Action<T1, T2, T3, T4>? action) => action is null ? null : new ProxyCallback(action, 4, (h, a) => { action(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3))); return null; });

    /// <summary>Wraps an action of 5 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5>(Action<T1, T2, T3, T4, T5>? action) => action is null ? null : new ProxyCallback(action, 5, (h, a) => { action(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4))); return null; });

    /// <summary>Wraps an action of 6 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <typeparam name="T6">Parameter 6 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5, T6>(Action<T1, T2, T3, T4, T5, T6>? action) => action is null ? null : new ProxyCallback(action, 6, (h, a) => { action(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4)), h.Convert<T6>(At(a, 5))); return null; });

    /// <summary>Wraps an action of 7 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <typeparam name="T6">Parameter 6 type.</typeparam>
    /// <typeparam name="T7">Parameter 7 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5, T6, T7>(Action<T1, T2, T3, T4, T5, T6, T7>? action) => action is null ? null : new ProxyCallback(action, 7, (h, a) => { action(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4)), h.Convert<T6>(At(a, 5)), h.Convert<T7>(At(a, 6))); return null; });

    /// <summary>Wraps an action of 8 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <typeparam name="T6">Parameter 6 type.</typeparam>
    /// <typeparam name="T7">Parameter 7 type.</typeparam>
    /// <typeparam name="T8">Parameter 8 type.</typeparam>
    /// <param name="action">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="action"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5, T6, T7, T8>(Action<T1, T2, T3, T4, T5, T6, T7, T8>? action) => action is null ? null : new ProxyCallback(action, 8, (h, a) => { action(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4)), h.Convert<T6>(At(a, 5)), h.Convert<T7>(At(a, 6)), h.Convert<T8>(At(a, 7))); return null; });

    /// <summary>Wraps a function with no arguments.</summary>
    /// <typeparam name="TResult">The result type; it is passed to script as a proxy call argument is.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<TResult>(Func<TResult>? function) => function is null ? null : new ProxyCallback(function, 0, (_, _) => function());

    /// <summary>Wraps a function of 1 argument; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, TResult>(Func<T1, TResult>? function) => function is null ? null : new ProxyCallback(function, 1, (h, a) => function(h.Convert<T1>(At(a, 0))));

    /// <summary>Wraps a function of 2 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, TResult>(Func<T1, T2, TResult>? function) => function is null ? null : new ProxyCallback(function, 2, (h, a) => function(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1))));

    /// <summary>Wraps a function of 3 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, TResult>(Func<T1, T2, T3, TResult>? function) => function is null ? null : new ProxyCallback(function, 3, (h, a) => function(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2))));

    /// <summary>Wraps a function of 4 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, TResult>(Func<T1, T2, T3, T4, TResult>? function) => function is null ? null : new ProxyCallback(function, 4, (h, a) => function(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3))));

    /// <summary>Wraps a function of 5 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5, TResult>(Func<T1, T2, T3, T4, T5, TResult>? function) => function is null ? null : new ProxyCallback(function, 5, (h, a) => function(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4))));

    /// <summary>Wraps a function of 6 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <typeparam name="T6">Parameter 6 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5, T6, TResult>(Func<T1, T2, T3, T4, T5, T6, TResult>? function) => function is null ? null : new ProxyCallback(function, 6, (h, a) => function(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4)), h.Convert<T6>(At(a, 5))));

    /// <summary>Wraps a function of 7 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <typeparam name="T6">Parameter 6 type.</typeparam>
    /// <typeparam name="T7">Parameter 7 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5, T6, T7, TResult>(Func<T1, T2, T3, T4, T5, T6, T7, TResult>? function) => function is null ? null : new ProxyCallback(function, 7, (h, a) => function(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4)), h.Convert<T6>(At(a, 5)), h.Convert<T7>(At(a, 6))));

    /// <summary>Wraps a function of 8 arguments; each script argument is converted to the parameter's type.</summary>
    /// <typeparam name="T1">Parameter 1 type.</typeparam>
    /// <typeparam name="T2">Parameter 2 type.</typeparam>
    /// <typeparam name="T3">Parameter 3 type.</typeparam>
    /// <typeparam name="T4">Parameter 4 type.</typeparam>
    /// <typeparam name="T5">Parameter 5 type.</typeparam>
    /// <typeparam name="T6">Parameter 6 type.</typeparam>
    /// <typeparam name="T7">Parameter 7 type.</typeparam>
    /// <typeparam name="T8">Parameter 8 type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="function">The delegate, or null.</param>
    /// <returns>The callback, or null when <paramref name="function"/> is null.</returns>
    public static ProxyCallback? From<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult>? function) => function is null ? null : new ProxyCallback(function, 8, (h, a) => function(h.Convert<T1>(At(a, 0)), h.Convert<T2>(At(a, 1)), h.Convert<T3>(At(a, 2)), h.Convert<T4>(At(a, 3)), h.Convert<T5>(At(a, 4)), h.Convert<T6>(At(a, 5)), h.Convert<T7>(At(a, 6)), h.Convert<T8>(At(a, 7))));
}
