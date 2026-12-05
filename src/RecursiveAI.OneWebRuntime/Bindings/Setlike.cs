using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// The script side of a <c>setlike</c> interface whose set lives in C# (Web IDL 3.7.12). The state stays in the C# object; <c>entries</c>,
/// <c>keys</c>, <c>values</c> and <c>forEach</c> work over the values as of the call, as a <c>Set</c> iterator does, so the iterators are real
/// <c>Set</c> iterators and <c>keys</c>, <c>values</c> and <c>@@iterator</c> are one function.
/// </summary>
internal static class Setlike
{
    /// <summary><c>values()</c>: a <c>Set</c> iterator over the values.</summary>
    public static JsValue Values(WebRealm realm, JsValue items) => ScriptValues.SetIterator(realm, items, 0);

    /// <summary><c>entries()</c>: a <c>Set</c> iterator over <c>[value, value]</c> pairs.</summary>
    public static JsValue Entries(WebRealm realm, JsValue items) => ScriptValues.SetIterator(realm, items, 1);

    /// <summary><c>forEach(callback, thisArg)</c>: calls the callback with the value twice and the set (3.7.12.5).</summary>
    public static JsValue ForEach(WebRealm realm, JsHostObject self, JsValue items, System.ReadOnlySpan<JsValue> args)
    {
        var callback = args.Length > 0 ? args[0] : JsValue.Undefined;
        if (!JsRealm.IsCallable(callback))
        {
            throw realm.Js.NewException("TypeError", "forEach: argument 1 is not a function.");
        }
        var thisArg = args.Length > 1 ? args[1] : JsValue.Undefined;
        var list = items.AsObject!;
        int length = (int)realm.Js.ToNumber(realm.Js.Get(list, "length"));
        for (int i = 0; i < length; i++)
        {
            var value = realm.Js.Get(list, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            realm.Js.Call(callback, thisArg, value, value, JsValue.FromObject(self));
        }
        return JsValue.Undefined;
    }

    /// <summary>Makes <c>keys</c> and <c>@@iterator</c> the same function as <c>values</c>.</summary>
    public static void DefineAliases(WebRealm realm, JsInterface iface) => ScriptValues.Alias(realm, iface.Prototype, "values", "keys");
}

/// <summary>The script side of a <c>maplike</c> interface whose map lives in C# (Web IDL 3.7.11); see <see cref="Setlike"/>.</summary>
internal static class Maplike
{
    /// <summary><c>entries()</c>: a <c>Map</c> iterator over <c>[key, value]</c> pairs; <paramref name="flat"/> is <c>[k0, v0, k1, v1, …]</c>.</summary>
    public static JsValue Entries(WebRealm realm, JsValue flat) => ScriptValues.MapIterator(realm, flat, 2);

    /// <summary><c>keys()</c>.</summary>
    public static JsValue Keys(WebRealm realm, JsValue flat) => ScriptValues.MapIterator(realm, flat, 0);

    /// <summary><c>values()</c>.</summary>
    public static JsValue Values(WebRealm realm, JsValue flat) => ScriptValues.MapIterator(realm, flat, 1);

    /// <summary><c>forEach(callback, thisArg)</c>: calls the callback with the value, the key and the map (3.7.11.5).</summary>
    public static JsValue ForEach(WebRealm realm, JsHostObject self, JsValue flat, System.ReadOnlySpan<JsValue> args)
    {
        var callback = args.Length > 0 ? args[0] : JsValue.Undefined;
        if (!JsRealm.IsCallable(callback))
        {
            throw realm.Js.NewException("TypeError", "forEach: argument 1 is not a function.");
        }
        var thisArg = args.Length > 1 ? args[1] : JsValue.Undefined;
        var list = flat.AsObject!;
        int length = (int)realm.Js.ToNumber(realm.Js.Get(list, "length"));
        for (int i = 0; i + 1 < length; i += 2)
        {
            var key = realm.Js.Get(list, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var value = realm.Js.Get(list, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            realm.Js.Call(callback, thisArg, value, key, JsValue.FromObject(self));
        }
        return JsValue.Undefined;
    }

    /// <summary>Makes <c>@@iterator</c> the same function as <c>entries</c>.</summary>
    public static void DefineAliases(WebRealm realm, JsInterface iface) => ScriptValues.Alias(realm, iface.Prototype, "entries", null);
}
