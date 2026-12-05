using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>C# to script value conversions for the Web IDL types (Web IDL 3.2, "converting an IDL value to an ECMAScript value").</summary>
internal static class Out
{
    public static JsValue Number(double d) => JsValue.FromNumber(d);

    public static JsValue Bool(bool b) => JsValue.FromBoolean(b);

    public static JsValue Str(string? s) => s is null ? JsValue.Null : JsValue.FromString(s);

    public static JsValue Unsupported(string what) => throw new NotSupportedException(what + " results are not supported by the bindings yet.");

    public static JsValue Platform(WebRealm realm, PlatformObject? o) => realm.Wrap(o);

    /// <summary>any / object: the inverse of <see cref="Conv.Any"/>.</summary>
    public static JsValue Any(WebRealm realm, object? o) => o switch
    {
        null => JsValue.Null,
        JsValue v => v,
        JsObject js => JsValue.FromObject(js),
        bool b => JsValue.FromBoolean(b),
        string s => JsValue.FromString(s),
        double d => JsValue.FromNumber(d),
        float f => JsValue.FromNumber(f),
        int i => JsValue.FromNumber(i),
        uint u => JsValue.FromNumber(u),
        long l => JsValue.FromNumber(l),
        ulong ul => JsValue.FromNumber(ul),
        short sh => JsValue.FromNumber(sh),
        ushort us => JsValue.FromNumber(us),
        byte by => JsValue.FromNumber(by),
        sbyte sb => JsValue.FromNumber(sb),
        BigInteger big => JsValue.FromBigInt(big),
        PlatformObject p => realm.Wrap(p),
        // Plain data a platform object hands to script (getKeyframes() entries): a dictionary is an object with its keys in order, a list an array.
        IReadOnlyDictionary<string, object?> dict => Record(realm, dict, Any),
        IReadOnlyList<object?> list => Array(realm, list, Any),
        _ => throw new InvalidOperationException("A value of type " + o.GetType().FullName + " has no script representation."),
    };

    public static JsValue Array<T>(WebRealm realm, IEnumerable<T>? items, Func<WebRealm, T, JsValue> convert)
    {
        if (items is null)
        {
            return JsValue.Null;
        }
        var list = new List<JsValue>();
        foreach (T item in items)
        {
            list.Add(convert(realm, item));
        }
        return JsValue.FromObject(realm.Js.NewArray(list));
    }

    public static JsValue Record<T>(WebRealm realm, IEnumerable<KeyValuePair<string, T>>? items, Func<WebRealm, T, JsValue> convert)
    {
        if (items is null)
        {
            return JsValue.Null;
        }
        var obj = realm.Js.NewObject();
        foreach (var kv in items)
        {
            realm.Js.DefineData(obj, kv.Key, convert(realm, kv.Value));
        }
        return JsValue.FromObject(obj);
    }

    // ---- promises ----

    /// <summary>The promise for a task (Web IDL 3.2.23): settles with the converted result or the mapped exception.</summary>
    public static JsValue Promise<T>(WebRealm realm, Task<T> task, Func<WebRealm, T, JsValue> convert)
    {
        if (realm.Promises is { } bridge)
        {
            return bridge.ToPromise(realm, task, convert, TaskSource.DomManipulation);
        }
        var promise = realm.Js.NewPromise();
        Settle(realm, task, () => promise.Resolve(convert(realm, task.Result)), promise);
        return promise.Value;
    }

    public static JsValue Promise(WebRealm realm, Task task)
    {
        if (realm.Promises is { } bridge)
        {
            return bridge.ToPromise<object?>(realm, Wait(task), static (_, _) => JsValue.Undefined, TaskSource.DomManipulation);
        }
        var promise = realm.Js.NewPromise();
        Settle(realm, task, () => promise.Resolve(JsValue.Undefined), promise);
        return promise.Value;
    }

    private static async Task<object?> Wait(Task task)
    {
        await task.ConfigureAwait(false);
        return null;
    }

    // Settles on the host's synchronization context when the task completes later; at once when it already has.
    private static void Settle(WebRealm realm, Task task, Action fulfil, JsPromise promise)
    {
        void Run()
        {
            if (task.IsCompletedSuccessfully)
            {
                fulfil();
            }
            else
            {
                promise.Reject(ErrorMap.RejectionValue(realm, task.Exception!));
            }
        }
        if (task.IsCompleted)
        {
            Run();
            return;
        }
        var context = realm.Host.SynchronizationContext ?? SynchronizationContext.Current;
        _ = task.ContinueWith(
            _ =>
            {
                if (context is null)
                {
                    Run();
                }
                else
                {
                    context.Post(static s => ((Action)s!)(), (Action)Run);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>A promise already rejected for an exception thrown before the operation could start (Web IDL 3.3.7: promise-returning operations never throw).</summary>
    public static JsValue RejectedPromise(WebRealm realm, Exception e)
    {
        var promise = realm.Js.NewPromise();
        promise.Reject(ErrorMap.RejectionValue(realm, e));
        return promise.Value;
    }
}
