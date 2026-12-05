using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// Script built-ins the platform needs to build and read values (<c>Date</c>, <c>Map</c>, <c>Set</c>, IndexedDB key kinds) without depending on what
/// the page did to the globals afterwards: the functions are captured once per realm, before page script runs.
/// </summary>
internal static class ScriptValues
{
    /// <summary>The kinds <see cref="KindOf"/> reports for IndexedDB key conversion (IndexedDB §7.4).</summary>
    internal enum KeyKind
    {
        None = 0,
        Number = 1,
        String = 2,
        Date = 3,
        Binary = 4,
        Array = 5,
    }

    private const string HelperSource = """
        (function () {
          const D = Date, getTime = D.prototype.getTime, isArray = Array.isArray, isView = ArrayBuffer.isView, AB = ArrayBuffer;
          const hasOwn = Object.prototype.hasOwnProperty;
          const setValues = Set.prototype.values, setEntries = Set.prototype.entries, mapKeys = Map.prototype.keys, mapValues = Map.prototype.values, mapEntries = Map.prototype.entries;
          const arrayValues = Array.prototype.values;
          const M = Map, S = Set, mapSet = M.prototype.set, setAdd = S.prototype.add;
          const isDate = v => { try { getTime.call(v); return true; } catch (e) { return false; } };
          return [
            v => typeof v === 'number' ? 1 : typeof v === 'string' ? 2 : v === null || typeof v !== 'object' ? 0 : isDate(v) ? 3 : isView(v) || v instanceof AB ? 4 : isArray(v) ? 5 : 0,
            v => getTime.call(v),
            ms => new D(ms),
            () => new M(),
            () => new S(),
            (m, k, v) => { mapSet.call(m, k, v); },
            (s, v) => { setAdd.call(s, v); },
            (o, k) => hasOwn.call(o, k),
            (items, kind) => {
              const set = new S();
              for (let i = 0; i < items.length; i++) { setAdd.call(set, items[i]); }
              return kind === 0 ? setValues.call(set) : setEntries.call(set);
            },
            (flat, kind) => {
              const map = new M();
              for (let i = 0; i + 1 < flat.length; i += 2) { mapSet.call(map, flat[i], flat[i + 1]); }
              return kind === 0 ? mapKeys.call(map) : kind === 1 ? mapValues.call(map) : mapEntries.call(map);
            },
            (proto, source, alias) => {
              const f = proto[source];
              Object.defineProperty(proto, Symbol.iterator, { value: f, writable: true, configurable: true });
              if (alias !== undefined) { Object.defineProperty(proto, alias, { value: f, writable: true, configurable: true, enumerable: true }); }
            },
            proto => { Object.defineProperty(proto, Symbol.iterator, { value: arrayValues, writable: true, configurable: true }); },
          ];
        })()
        """;

    private static JsValue[] HelpersOf(WebRealm realm)
    {
        if (realm.ValueHelpers is { } existing)
        {
            return existing;
        }

        var list = realm.Js.Evaluate(HelperSource, "value helpers");
        var helpers = new JsValue[12];
        for (int i = 0; i < helpers.Length; i++)
        {
            helpers[i] = realm.Js.Get(list.AsObject!, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        realm.ValueHelpers = helpers;
        return helpers;
    }

    /// <summary>What kind of key a script value could be, before its members are looked at.</summary>
    public static KeyKind KindOf(WebRealm realm, JsValue v) => (KeyKind)(int)realm.Js.ToNumber(realm.Js.Call(HelpersOf(realm)[0], JsValue.Undefined, v));

    /// <summary>The time value of a <c>Date</c> (NaN for an invalid date).</summary>
    public static double DateValue(WebRealm realm, JsValue date) => realm.Js.ToNumber(realm.Js.Call(HelpersOf(realm)[1], JsValue.Undefined, date));

    /// <summary>A new <c>Date</c> for a time value in milliseconds.</summary>
    public static JsValue NewDate(WebRealm realm, double milliseconds) => realm.Js.Call(HelpersOf(realm)[2], JsValue.Undefined, JsValue.FromNumber(milliseconds));

    /// <summary>A new empty <c>Map</c>.</summary>
    public static JsValue NewMap(WebRealm realm) => realm.Js.Call(HelpersOf(realm)[3], JsValue.Undefined);

    /// <summary>A new empty <c>Set</c>.</summary>
    public static JsValue NewSet(WebRealm realm) => realm.Js.Call(HelpersOf(realm)[4], JsValue.Undefined);

    /// <summary><c>map.set(key, value)</c>.</summary>
    public static void MapSet(WebRealm realm, JsValue map, JsValue key, JsValue value) => realm.Js.Call(HelpersOf(realm)[5], JsValue.Undefined, map, key, value);

    /// <summary><c>set.add(value)</c>.</summary>
    public static void SetAdd(WebRealm realm, JsValue set, JsValue value) => realm.Js.Call(HelpersOf(realm)[6], JsValue.Undefined, set, value);

    /// <summary>Whether the object has an own property of this name (IndexedDB §7.1 key paths read own properties only).</summary>
    public static bool HasOwn(WebRealm realm, JsValue obj, string name) =>
        JsRealm.ToBoolean(realm.Js.Call(HelpersOf(realm)[7], JsValue.Undefined, obj, JsValue.FromString(name)));

    /// <summary>A <c>Set</c> iterator (kind 0: values, 1: entries) over a snapshot of the values in <paramref name="items"/>, an array.</summary>
    public static JsValue SetIterator(WebRealm realm, JsValue items, int kind) =>
        realm.Js.Call(HelpersOf(realm)[8], JsValue.Undefined, items, JsValue.FromNumber(kind));

    /// <summary>A <c>Map</c> iterator (kind 0: keys, 1: values, 2: entries) over a snapshot of <paramref name="flat"/>, an array of alternating keys and values.</summary>
    public static JsValue MapIterator(WebRealm realm, JsValue flat, int kind) =>
        realm.Js.Call(HelpersOf(realm)[9], JsValue.Undefined, flat, JsValue.FromNumber(kind));

    /// <summary>
    /// Sets <c>@@iterator</c> on a prototype to <c>%Array.prototype.values%</c>, as Web IDL 3.7.6 requires of an interface with an indexed property
    /// getter and an integer <c>length</c> attribute that declares no <c>iterable</c>.
    /// </summary>
    public static void ArrayIterator(WebRealm realm, JsObject prototype) =>
        realm.Js.Call(HelpersOf(realm)[11], JsValue.Undefined, JsValue.FromObject(prototype));

    /// <summary>Makes <c>@@iterator</c> (and <paramref name="alias"/>, when given) on a prototype the very function <paramref name="source"/> is.</summary>
    public static void Alias(WebRealm realm, JsObject prototype, string source, string? alias) =>
        realm.Js.Call(HelpersOf(realm)[10], JsValue.Undefined, JsValue.FromObject(prototype), JsValue.FromString(source), alias is null ? JsValue.Undefined : JsValue.FromString(alias));
}
