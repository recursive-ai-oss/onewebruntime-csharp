using System.Linq;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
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

    /// <summary>
    /// any / object: the inverse of <see cref="Conv.Any"/>. Besides primitives and platform objects, plain C# data converts the way the structured
    /// clone would deliver it: lists to arrays, string-keyed dictionaries to objects, other dictionaries to <c>Map</c>, sets to <c>Set</c>,
    /// dates to <c>Date</c>, byte arrays to <c>ArrayBuffer</c>; shared references and cycles stay shared.
    /// </summary>
    public static JsValue Any(WebRealm realm, object? o) => Any(realm, o, null, 0);

    private const int MaxDepth = 1000;

    private static JsValue Any(WebRealm realm, object? o, Dictionary<object, JsValue>? seen, int depth)
    {
        switch (o)
        {
            case null:
                return JsValue.Null;
            case JsValue v:
                return realm.Localize is { } localize ? localize(v) : v;
            case JsObject js:
                return realm.Localize is { } adapt ? adapt(JsValue.FromObject(js)) : JsValue.FromObject(js);
            case Html.UndefinedValue:
                return JsValue.Undefined;
            case Html.NullKey:
                return JsValue.Null;
            case bool b:
                return JsValue.FromBoolean(b);
            case string s:
                return JsValue.FromString(s);
            case double d:
                return JsValue.FromNumber(d);
            case float f:
                return JsValue.FromNumber(f);
            case int i:
                return JsValue.FromNumber(i);
            case uint u:
                return JsValue.FromNumber(u);
            case long l:
                return JsValue.FromNumber(l);
            case ulong ul:
                return JsValue.FromNumber(ul);
            case short sh:
                return JsValue.FromNumber(sh);
            case ushort us:
                return JsValue.FromNumber(us);
            case byte by:
                return JsValue.FromNumber(by);
            case sbyte sb:
                return JsValue.FromNumber(sb);
            case BigInteger big:
                return JsValue.FromBigInt(big);
            case PlatformObject p:
                return realm.Wrap(p);
            case Exception exception:
                // A stream or promise carried a C# error as its reason: script sees the error value it stands for.
                return ErrorMap.RejectionValue(realm, exception);
            case DateTime dt:
                return ScriptValues.NewDate(realm, new DateTimeOffset(dt.ToUniversalTime()).ToUnixTimeMilliseconds());
            case DateTimeOffset dto:
                return ScriptValues.NewDate(realm, dto.ToUnixTimeMilliseconds());
            case Streams.ByteView view:
                return view.Source ?? Buffers.FromBytes(realm, view.Memory, true);
            case byte[] bytes:
                return Buffers.FromBytes(realm, bytes, false);
            case Memory<byte> when Streams.ReadableStream.TryGetView(o, out Streams.ByteView? chunk):
                return Buffers.FromChunk(realm, chunk!);
            case Memory<byte> mem:
                return Buffers.FromBytes(realm, mem, false);
            case IReadOnlyDictionary<string, object?> plain:
                return Record(realm, plain, Any);
            case IReadOnlyList<object?> plainList:
                return Array(realm, plainList, Any);
            case System.Collections.IEnumerable:
                return Container(realm, o, seen, depth);
            default:
                throw new InvalidOperationException("A value of type " + o.GetType().FullName + " has no script representation.");
        }
    }

    // Lists, dictionaries and sets of plain C# values; an object met twice is converted once.
    private static JsValue Container(WebRealm realm, object o, Dictionary<object, JsValue>? seen, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidOperationException("The value is nested too deeply to convert to a script value.");
        }
        seen ??= new Dictionary<object, JsValue>(ReferenceEqualityComparer.Instance);
        if (seen.TryGetValue(o, out JsValue existing))
        {
            return existing;
        }
        var js = realm.Js;
        switch (o)
        {
            case System.Collections.IDictionary dict:
                {
                    bool stringKeys = true;
                    foreach (object key in dict.Keys)
                    {
                        if (key is not string)
                        {
                            stringKeys = false;
                            break;
                        }
                    }
                    if (stringKeys)
                    {
                        JsObject obj = js.NewObject();
                        var result = JsValue.FromObject(obj);
                        seen[o] = result;
                        foreach (System.Collections.DictionaryEntry e in dict)
                        {
                            js.DefineData(obj, (string)e.Key, Any(realm, e.Value, seen, depth + 1));
                        }
                        return result;
                    }
                    JsValue map = ScriptValues.NewMap(realm);
                    seen[o] = map;
                    foreach (System.Collections.DictionaryEntry e in dict)
                    {
                        ScriptValues.MapSet(realm, map, Any(realm, e.Key, seen, depth + 1), Any(realm, e.Value, seen, depth + 1));
                    }
                    return map;
                }
            case System.Collections.IList list:
                {
                    JsObject array = js.NewArray([]);
                    var result = JsValue.FromObject(array);
                    seen[o] = result;
                    for (int i = 0; i < list.Count; i++)
                    {
                        js.Set(array, i.ToString(System.Globalization.CultureInfo.InvariantCulture), Any(realm, list[i], seen, depth + 1));
                    }
                    return result;
                }
            default:
                {
                    JsValue set = ScriptValues.NewSet(realm);
                    seen[o] = set;
                    foreach (object? item in (System.Collections.IEnumerable)o)
                    {
                        ScriptValues.SetAdd(realm, set, Any(realm, item, seen, depth + 1));
                    }
                    return set;
                }
        }
    }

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

    private static readonly ConditionalWeakTable<object, Dictionary<(string Name, WebRealm Realm), (List<object?> Sources, List<JsValue> Items, JsValue Array)>> s_frozenAttributes = new();

    /// <summary>
    /// The value of a <c>FrozenArray</c> attribute (Web IDL 3.2.27): a frozen script array, the same one on every read while the
    /// elements are the same.
    /// </summary>
    public static JsValue FrozenArray<T>(WebRealm realm, object owner, string name, IEnumerable<T>? items, Func<WebRealm, T, JsValue> convert)
    {
        if (items is null)
        {
            return JsValue.Null;
        }

        var sources = new List<object?>();
        var list = new List<JsValue>();
        foreach (T item in items)
        {
            sources.Add(item);
            list.Add(convert(realm, item));
        }

        var table = s_frozenAttributes.GetOrCreateValue(owner);
        lock (table)
        {
            if (table.TryGetValue((name, realm), out var hit) && (hit.Items.SequenceEqual(list)
                // A dictionary element converts to a new object each time: the same (immutable) dictionaries are the same elements.
                || hit.Sources.SequenceEqual(sources, ReferenceEqualityComparer.Instance)))
            {
                return hit.Array;
            }

            var array = JsValue.FromObject(realm.Js.NewArray(list));
            ScriptValues.Freeze(realm, array);
            table[(name, realm)] = (sources, list, array);
            return array;
        }
    }

    /// <summary>A script array of alternating keys and values, <c>[k0, v0, k1, v1, …]</c>, for the iterators of a <c>maplike</c> interface.</summary>
    public static JsValue Pairs<TKey, TValue>(WebRealm realm, IEnumerable<KeyValuePair<TKey, TValue>> items, Func<WebRealm, TKey, JsValue> key, Func<WebRealm, TValue, JsValue> value)
    {
        var list = new List<JsValue>();
        foreach (var pair in items)
        {
            list.Add(key(realm, pair.Key));
            list.Add(value(realm, pair.Value));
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

    private static readonly ConditionalWeakTable<object, Dictionary<(string Name, WebRealm Realm), (Task Task, JsValue Promise)>> s_promiseAttributes = new();

    /// <summary>
    /// The value of a promise-typed readonly attribute: the same promise object on every read while the C# task behind it is the same, so
    /// <c>a.ready === a.ready</c> (Web IDL 3.7.6: a readonly attribute of promise type returns the same object until the platform replaces it).
    /// </summary>
    public static JsValue CachedPromise<T>(WebRealm realm, object owner, string name, Task<T> task, Func<WebRealm, T, JsValue> convert) =>
        CachedPromise(realm, owner, name, task, () => Promise(realm, task, convert));

    public static JsValue CachedPromise(WebRealm realm, object owner, string name, Task task) =>
        CachedPromise(realm, owner, name, task, () => Promise(realm, task));

    private static JsValue CachedPromise(WebRealm realm, object owner, string name, Task task, Func<JsValue> make)
    {
        var table = s_promiseAttributes.GetOrCreateValue(owner);
        lock (table)
        {
            if (table.TryGetValue((name, realm), out var hit) && ReferenceEquals(hit.Task, task))
            {
                return hit.Promise;
            }
            JsValue promise = make();
            table[(name, realm)] = (task, promise);
            return promise;
        }
    }

    public static JsValue Promise(WebRealm realm, Task task)
    {
        if (realm.Promises is { } bridge)
        {
            return bridge.ToPromise(realm, task, TaskSource.DomManipulation);
        }
        var promise = realm.Js.NewPromise();
        Settle(realm, task, () => promise.Resolve(JsValue.Undefined), promise);
        return promise.Value;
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
