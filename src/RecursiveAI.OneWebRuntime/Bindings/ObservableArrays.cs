using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// The script face of an <c>ObservableArray&lt;T&gt;</c> attribute (Web IDL 3.10): one observable array exotic object per platform object, attribute
/// and realm, whose reads and writes go to the C# list the attribute returns. The list's own add, set and remove members hold the "set an indexed value"
/// and "delete an indexed value" algorithms, so script and C# changes share one set of checks.
/// </summary>
internal static class ObservableArrays
{
    private static readonly ConditionalWeakTable<object, Dictionary<(string Name, WebRealm Realm), JsValue>> s_arrays = new();

    /// <summary>
    /// The observable array for attribute <paramref name="name"/> of <paramref name="owner"/>: the same object on every read (Web IDL 3.7.6).
    /// <paramref name="list"/> is asked for the current backing list each time, since an attribute setter may replace it.
    /// </summary>
    public static JsValue Get<T>(WebRealm realm, object owner, string name, string member, string signature, Func<IList<T>> list,
        Func<WebRealm, T, JsValue> toScript, Func<Arg, JsValue, T> fromScript)
    {
        var table = s_arrays.GetOrCreateValue(owner);
        lock (table)
        {
            if (table.TryGetValue((name, realm), out JsValue existing))
            {
                return existing;
            }
        }

        JsRealm js = realm.Js;
        JsValue Run(ReadOnlySpan<JsValue> args, Func<JsValue, JsValue, JsValue> body)
        {
            JsValue first = args.Length > 0 ? args[0] : JsValue.Undefined, second = args.Length > 1 ? args[1] : JsValue.Undefined;
            return Binder.Guard(realm, () => body(first, second));
        }

        JsValue made = ScriptValues.NewObservableArray(
            realm,
            js.NewFunction("length", 0, (_, _) => Binder.Guard(realm, () => JsValue.FromNumber(list().Count))),
            js.NewFunction("get", 1, (_, args) => Run(args, (a0, a1) =>
            {
                IList<T> l = list();
                double i = js.ToNumber(a0);
                return i >= 0 && i < l.Count ? toScript(realm, l[(int)i]) : JsValue.Undefined;
            })),
            js.NewFunction("set", 2, (_, args) => Run(args, (a0, a1) =>
            {
                // Web IDL 3.10.9 "set the indexed value": no holes, so an index past the end fails; the value is converted before anything changes.
                IList<T> l = list();
                double index = js.ToNumber(a0);
                if (index > l.Count)
                {
                    return JsValue.FromBoolean(false);
                }

                T value = fromScript(new Arg(realm, member, signature, name + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]"), a1);
                if (index < l.Count)
                {
                    l[(int)index] = value;
                }
                else
                {
                    l.Add(value);
                }

                return JsValue.FromBoolean(true);
            })),
            js.NewFunction("setLength", 1, (_, args) => Run(args, (a0, a1) =>
            {
                // Web IDL 3.10.9 "set the length": only shrinking is allowed, and the new length must be a valid array length.
                double n = js.ToNumber(a0);
                if (!(n >= 0 && n <= uint.MaxValue && Math.Floor(n) == n))
                {
                    throw js.NewException("RangeError", "Invalid array length");
                }

                IList<T> l = list();
                if (n > l.Count)
                {
                    return JsValue.FromBoolean(false);
                }

                while (l.Count > n)
                {
                    l.RemoveAt(l.Count - 1);
                }

                return JsValue.FromBoolean(true);
            })),
            js.NewFunction("delete", 1, (_, args) => Run(args, (a0, a1) =>
            {
                // Web IDL 3.10.2: only the last item can be deleted.
                IList<T> l = list();
                double index = js.ToNumber(a0);
                if (index != l.Count - 1)
                {
                    return JsValue.FromBoolean(false);
                }

                l.RemoveAt(l.Count - 1);
                return JsValue.FromBoolean(true);
            })));
        lock (table)
        {
            if (table.TryGetValue((name, realm), out JsValue raced))
            {
                return raced;
            }

            table[(name, realm)] = made;
        }

        return made;
    }
}
