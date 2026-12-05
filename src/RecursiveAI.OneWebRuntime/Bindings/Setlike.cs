using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>The script side of a <c>setlike</c> interface whose set lives in C#: iteration works over a snapshot taken when the iterator is made.</summary>
internal static class Setlike
{
    /// <summary>An iterator over the snapshot array (Web IDL 3.7.9: the values are enumerated when <c>values()</c> is called).</summary>
    public static JsValue Iterate(WebRealm realm, JsValue snapshot)
    {
        var array = snapshot.AsObject!;
        return realm.Js.Call(realm.Js.Get(array, "values"), snapshot);
    }

    /// <summary>A <c>[value, value]</c> entry.</summary>
    public static JsValue Pair(WebRealm realm, JsValue value) => JsValue.FromObject(realm.Js.NewArray([value, value]));

    /// <summary><c>forEach(callback, thisArg)</c>: calls the callback with the value twice and the set.</summary>
    public static JsValue ForEach(WebRealm realm, JsHostObject self, JsValue snapshot, System.ReadOnlySpan<JsValue> args)
    {
        var callback = args.Length > 0 ? args[0] : JsValue.Undefined;
        if (!JsRealm.IsCallable(callback))
        {
            throw realm.Js.NewException("TypeError", "forEach: argument 1 is not a function.");
        }
        var thisArg = args.Length > 1 ? args[1] : JsValue.Undefined;
        var items = snapshot.AsObject!;
        int length = (int)realm.Js.ToNumber(realm.Js.Get(items, "length"));
        for (int i = 0; i < length; i++)
        {
            var value = realm.Js.Get(items, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            realm.Js.Call(callback, thisArg, value, value, JsValue.FromObject(self));
        }
        return JsValue.Undefined;
    }

    /// <summary>Web IDL 3.7.6: <c>@@iterator</c> of an interface with an indexed getter is the realm's <c>Array.prototype.values</c>.</summary>
    public static void DefineArrayIterator(WebRealm realm, JsInterface iface)
    {
        var define = realm.Js.Evaluate("(function (p) { Object.defineProperty(p, Symbol.iterator, { value: Array.prototype.values, writable: true, configurable: true }); })", "array-iterator");
        realm.Js.Call(define, JsValue.Undefined, JsValue.FromObject(iface.Prototype));
    }

    /// <summary>Makes <c>@@iterator</c> the same function as <c>values</c>.</summary>
    public static void DefineIterator(WebRealm realm, JsInterface iface)
    {
        var define = realm.Js.Evaluate("(function (p) { Object.defineProperty(p, Symbol.iterator, { value: p.values, writable: true, configurable: true }); })", "setlike");
        realm.Js.Call(define, JsValue.Undefined, JsValue.FromObject(iface.Prototype));
    }
}
