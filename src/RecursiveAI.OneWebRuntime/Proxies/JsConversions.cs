using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// Teaches the proxy host to turn a script result into a delegate or a value tuple whose type arguments only the calling code knows. The
/// generated proxies call these before they convert a result of such a type: a closed generic method per shape, so the work needs no
/// reflection and survives trimming and NativeAOT. A registration is idempotent and thread-safe to repeat.
/// </summary>
/// <remarks>
/// A script function converts to <c>Func&lt;…&gt;</c> or <c>Action&lt;…&gt;</c> (up to eight parameters): calling the delegate calls the function with the
/// arguments converted as for any proxy call and converts its result. A script array converts to a value tuple of two to seven elements, each
/// converted to its own type. Threading: the delegates call into script, so they must be called on the event-loop thread.
/// </remarks>
public static class JsConversions
{
    /// <summary>Registers a generated proxy or record class so a result of that type converts (see <see cref="IJsRegistered{TSelf}"/>).</summary>
    /// <typeparam name="T">The class.</typeparam>
    public static void Class<T>() where T : class, IJsRegistered<T> => T.RegisterSelf();
    /// <summary>Registers <c>IReadOnlyList&lt;TItem&gt;</c> as a conversion target of script arrays whose elements convert to <typeparamref name="TItem"/> (a generated proxy or record class, say).</summary>
    /// <typeparam name="TItem">The element type.</typeparam>
    public static void List<TItem>() => ListMaker<IReadOnlyList<TItem>>.Create ??= static (host, items) =>
    {
        var list = new TItem[items.Count];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = host.Convert<TItem>(items[i]);
        }
        return list;
    };
    /// <summary>Registers <c>IReadOnlyDictionary&lt;string, TValue&gt;</c> as a conversion target of script objects used as records (<c>Record&lt;string, T&gt;</c>): the own enumerable string-keyed properties, each converted to <typeparamref name="TValue"/>.</summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    public static void Dictionary<TValue>() => DictionaryMaker<IReadOnlyDictionary<string, TValue>>.Create ??= static (host, entries) =>
    {
        var map = new Dictionary<string, TValue>(entries.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, JsValue> entry in entries)
        {
            map[entry.Key] = host.Convert<TValue>(entry.Value);
        }
        return map;
    };
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 0 parameters as a conversion target of script functions.</summary>
    public static void Func<TR>()
    {
        DelegateCallbacks.Register<global::System.Func<TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<TR>>.Create ??= static handle => () => JsBridge.Call<TR>(handle, global::System.Array.Empty<object?>());
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 0 parameters as a conversion target of script functions.</summary>
    public static void Action()
    {
        DelegateCallbacks.Register<global::System.Action>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action>.Create ??= static handle => () => JsBridge.Call(handle, global::System.Array.Empty<object?>());
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 1 parameter as a conversion target of script functions.</summary>
    public static void Func<T1, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, TR>>.Create ??= static handle => (a1) => JsBridge.Call<TR>(handle, new object?[] { a1 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 1 parameter as a conversion target of script functions.</summary>
    public static void Action<T1>()
    {
        DelegateCallbacks.Register<global::System.Action<T1>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1>>.Create ??= static handle => (a1) => JsBridge.Call(handle, new object?[] { a1 });
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 2 parameters as a conversion target of script functions.</summary>
    public static void Func<T1, T2, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, T2, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, T2, TR>>.Create ??= static handle => (a1, a2) => JsBridge.Call<TR>(handle, new object?[] { a1, a2 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 2 parameters as a conversion target of script functions.</summary>
    public static void Action<T1, T2>()
    {
        DelegateCallbacks.Register<global::System.Action<T1, T2>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1, T2>>.Create ??= static handle => (a1, a2) => JsBridge.Call(handle, new object?[] { a1, a2 });
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 3 parameters as a conversion target of script functions.</summary>
    public static void Func<T1, T2, T3, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, T2, T3, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, T2, T3, TR>>.Create ??= static handle => (a1, a2, a3) => JsBridge.Call<TR>(handle, new object?[] { a1, a2, a3 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 3 parameters as a conversion target of script functions.</summary>
    public static void Action<T1, T2, T3>()
    {
        DelegateCallbacks.Register<global::System.Action<T1, T2, T3>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1, T2, T3>>.Create ??= static handle => (a1, a2, a3) => JsBridge.Call(handle, new object?[] { a1, a2, a3 });
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 4 parameters as a conversion target of script functions.</summary>
    public static void Func<T1, T2, T3, T4, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, T2, T3, T4, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, T2, T3, T4, TR>>.Create ??= static handle => (a1, a2, a3, a4) => JsBridge.Call<TR>(handle, new object?[] { a1, a2, a3, a4 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 4 parameters as a conversion target of script functions.</summary>
    public static void Action<T1, T2, T3, T4>()
    {
        DelegateCallbacks.Register<global::System.Action<T1, T2, T3, T4>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1, T2, T3, T4>>.Create ??= static handle => (a1, a2, a3, a4) => JsBridge.Call(handle, new object?[] { a1, a2, a3, a4 });
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 5 parameters as a conversion target of script functions.</summary>
    public static void Func<T1, T2, T3, T4, T5, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, T2, T3, T4, T5, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, T2, T3, T4, T5, TR>>.Create ??= static handle => (a1, a2, a3, a4, a5) => JsBridge.Call<TR>(handle, new object?[] { a1, a2, a3, a4, a5 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 5 parameters as a conversion target of script functions.</summary>
    public static void Action<T1, T2, T3, T4, T5>()
    {
        DelegateCallbacks.Register<global::System.Action<T1, T2, T3, T4, T5>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1, T2, T3, T4, T5>>.Create ??= static handle => (a1, a2, a3, a4, a5) => JsBridge.Call(handle, new object?[] { a1, a2, a3, a4, a5 });
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 6 parameters as a conversion target of script functions.</summary>
    public static void Func<T1, T2, T3, T4, T5, T6, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, T2, T3, T4, T5, T6, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, T2, T3, T4, T5, T6, TR>>.Create ??= static handle => (a1, a2, a3, a4, a5, a6) => JsBridge.Call<TR>(handle, new object?[] { a1, a2, a3, a4, a5, a6 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 6 parameters as a conversion target of script functions.</summary>
    public static void Action<T1, T2, T3, T4, T5, T6>()
    {
        DelegateCallbacks.Register<global::System.Action<T1, T2, T3, T4, T5, T6>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1, T2, T3, T4, T5, T6>>.Create ??= static handle => (a1, a2, a3, a4, a5, a6) => JsBridge.Call(handle, new object?[] { a1, a2, a3, a4, a5, a6 });
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 7 parameters as a conversion target of script functions.</summary>
    public static void Func<T1, T2, T3, T4, T5, T6, T7, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, T2, T3, T4, T5, T6, T7, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, T2, T3, T4, T5, T6, T7, TR>>.Create ??= static handle => (a1, a2, a3, a4, a5, a6, a7) => JsBridge.Call<TR>(handle, new object?[] { a1, a2, a3, a4, a5, a6, a7 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 7 parameters as a conversion target of script functions.</summary>
    public static void Action<T1, T2, T3, T4, T5, T6, T7>()
    {
        DelegateCallbacks.Register<global::System.Action<T1, T2, T3, T4, T5, T6, T7>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1, T2, T3, T4, T5, T6, T7>>.Create ??= static handle => (a1, a2, a3, a4, a5, a6, a7) => JsBridge.Call(handle, new object?[] { a1, a2, a3, a4, a5, a6, a7 });
    }
    /// <summary>Registers <c>Func&lt;…&gt;</c> with 8 parameters as a conversion target of script functions.</summary>
    public static void Func<T1, T2, T3, T4, T5, T6, T7, T8, TR>()
    {
        DelegateCallbacks.Register<global::System.Func<T1, T2, T3, T4, T5, T6, T7, T8, TR>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Func<T1, T2, T3, T4, T5, T6, T7, T8, TR>>.Create ??= static handle => (a1, a2, a3, a4, a5, a6, a7, a8) => JsBridge.Call<TR>(handle, new object?[] { a1, a2, a3, a4, a5, a6, a7, a8 });
    }
    /// <summary>Registers <c>Action&lt;…&gt;</c> with 8 parameters as a conversion target of script functions.</summary>
    public static void Action<T1, T2, T3, T4, T5, T6, T7, T8>()
    {
        DelegateCallbacks.Register<global::System.Action<T1, T2, T3, T4, T5, T6, T7, T8>>(static d => ProxyCallback.From(d));
        DelegateMaker<global::System.Action<T1, T2, T3, T4, T5, T6, T7, T8>>.Create ??= static handle => (a1, a2, a3, a4, a5, a6, a7, a8) => JsBridge.Call(handle, new object?[] { a1, a2, a3, a4, a5, a6, a7, a8 });
    }
    /// <summary>Registers the value tuple of 2 elements as a conversion target of script arrays.</summary>
    public static void Tuple<T1, T2>() => TupleMaker<(T1, T2)>.Create ??= static (host, items) => items.Count < 2 ? throw new InvalidCastException("A script array of " + items.Count + " elements cannot convert to a tuple of 2.") : (host.Convert<T1>(items[0]), host.Convert<T2>(items[1]));
    /// <summary>Registers the value tuple of 3 elements as a conversion target of script arrays.</summary>
    public static void Tuple<T1, T2, T3>() => TupleMaker<(T1, T2, T3)>.Create ??= static (host, items) => items.Count < 3 ? throw new InvalidCastException("A script array of " + items.Count + " elements cannot convert to a tuple of 3.") : (host.Convert<T1>(items[0]), host.Convert<T2>(items[1]), host.Convert<T3>(items[2]));
    /// <summary>Registers the value tuple of 4 elements as a conversion target of script arrays.</summary>
    public static void Tuple<T1, T2, T3, T4>() => TupleMaker<(T1, T2, T3, T4)>.Create ??= static (host, items) => items.Count < 4 ? throw new InvalidCastException("A script array of " + items.Count + " elements cannot convert to a tuple of 4.") : (host.Convert<T1>(items[0]), host.Convert<T2>(items[1]), host.Convert<T3>(items[2]), host.Convert<T4>(items[3]));
    /// <summary>Registers the value tuple of 5 elements as a conversion target of script arrays.</summary>
    public static void Tuple<T1, T2, T3, T4, T5>() => TupleMaker<(T1, T2, T3, T4, T5)>.Create ??= static (host, items) => items.Count < 5 ? throw new InvalidCastException("A script array of " + items.Count + " elements cannot convert to a tuple of 5.") : (host.Convert<T1>(items[0]), host.Convert<T2>(items[1]), host.Convert<T3>(items[2]), host.Convert<T4>(items[3]), host.Convert<T5>(items[4]));
    /// <summary>Registers the value tuple of 6 elements as a conversion target of script arrays.</summary>
    public static void Tuple<T1, T2, T3, T4, T5, T6>() => TupleMaker<(T1, T2, T3, T4, T5, T6)>.Create ??= static (host, items) => items.Count < 6 ? throw new InvalidCastException("A script array of " + items.Count + " elements cannot convert to a tuple of 6.") : (host.Convert<T1>(items[0]), host.Convert<T2>(items[1]), host.Convert<T3>(items[2]), host.Convert<T4>(items[3]), host.Convert<T5>(items[4]), host.Convert<T6>(items[5]));
    /// <summary>Registers the value tuple of 7 elements as a conversion target of script arrays.</summary>
    public static void Tuple<T1, T2, T3, T4, T5, T6, T7>() => TupleMaker<(T1, T2, T3, T4, T5, T6, T7)>.Create ??= static (host, items) => items.Count < 7 ? throw new InvalidCastException("A script array of " + items.Count + " elements cannot convert to a tuple of 7.") : (host.Convert<T1>(items[0]), host.Convert<T2>(items[1]), host.Convert<T3>(items[2]), host.Convert<T4>(items[3]), host.Convert<T5>(items[4]), host.Convert<T6>(items[5]), host.Convert<T7>(items[6]));
}

internal static class DictionaryMaker<T>
{
    public static Func<JsProxyHost, IReadOnlyList<KeyValuePair<string, JsValue>>, T>? Create;
}

internal static class ListMaker<T>
{
    public static Func<JsProxyHost, IReadOnlyList<JsValue>, T>? Create;
}

/// <summary>
/// How a C# delegate of a closed type becomes a script function when it arrives as a value of a generic type parameter (<c>Facet&lt;Input, Output&gt;.of(value)</c>),
/// where no generated member knows the delegate's type. A type is known here once a member that mentions it has registered its conversions; no reflection is involved.
/// </summary>
internal static class DelegateCallbacks
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<Delegate, ProxyCallback?>> s_wrappers = new();

    public static void Register<TDelegate>(Func<TDelegate, ProxyCallback?> make) where TDelegate : Delegate =>
        s_wrappers.TryAdd(typeof(TDelegate), d => make((TDelegate)d));

    public static ProxyCallback? TryWrap(Delegate d) => s_wrappers.TryGetValue(d.GetType(), out var make) ? make(d) : null;
}

internal static class DelegateMaker<T>
{
    public static Func<JsHandle, T>? Create;
}

internal static class TupleMaker<T>
{
    public static Func<JsProxyHost, IReadOnlyList<JsValue>, T>? Create;
}
