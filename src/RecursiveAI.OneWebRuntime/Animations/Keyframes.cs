using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Animations;

/// <summary>
/// "Process a keyframes argument" (Web Animations 1 §6.5.4 and §6.5.5): turns what <c>animate()</c> and <c>setKeyframes()</c> receive into
/// keyframes. From script that is an array or iterable of objects, or one object whose properties are lists; from C# it is a sequence of
/// dictionaries, one dictionary of lists, or <see cref="KeyframeData"/> values.
/// </summary>
internal static class Keyframes
{
    private const int MaxKeyframes = 1024;

    /// <summary>The keyframes for <paramref name="argument"/>; null (the IDL <c>null</c>) is an empty list.</summary>
    internal static List<KeyframeData> Process(object? argument)
    {
        var result = new List<KeyframeData>();
        switch (Normalize(argument))
        {
            case null:
                break;
            case List<IReadOnlyDictionary<string, object?>> sequence:
                if (sequence.Count > MaxKeyframes)
                {
                    throw WebErrors.TypeError("Too many keyframes: the limit is " + MaxKeyframes + ".");
                }
                foreach (var item in sequence)
                {
                    result.Add(FromLike(item));
                }
                break;
            case IReadOnlyDictionary<string, object?> indexed:
                PropertyIndexed(indexed, result);
                break;
        }
        Validate(result);
        return result;
    }

    // Web Animations 1 §6.5.4 "process a keyframes argument", steps 9 to 11: offsets lie in 0 to 1 and do not decrease; easings parse.
    private static void Validate(List<KeyframeData> keyframes)
    {
        double previous = 0;
        foreach (KeyframeData k in keyframes)
        {
            if (k.Offset is { } o)
            {
                if (double.IsNaN(o) || o < 0 || o > 1)
                {
                    throw WebErrors.TypeError("A keyframe offset must be between 0 and 1.");
                }
                if (o < previous)
                {
                    throw WebErrors.TypeError("Keyframe offsets must not decrease.");
                }
                previous = o;
            }
            if (k.Easing is { } e && !EasingSyntax.IsValid(e))
            {
                throw WebErrors.TypeError("'" + e + "' is not an easing function.");
            }
        }
    }

    // Script values become plain .NET data first, so one algorithm serves both languages.
    private static object? Normalize(object? argument)
    {
        switch (argument)
        {
            case null:
                return null;
            case IReadOnlyList<KeyframeData> ready:
                return ready.Select(ToLike).ToList();
            case JsValue v:
                return NormalizeScript(v);
            case IReadOnlyDictionary<string, object?> dict:
                return dict;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                return new Dictionary<string, object?>(pairs);
            case string:
                throw WebErrors.TypeError("The keyframes argument must be an object, not a string.");
            case IEnumerable items:
                var list = new List<IReadOnlyDictionary<string, object?>>();
                foreach (object? item in items)
                {
                    list.Add(item switch
                    {
                        KeyframeData k => ToLike(k),
                        IReadOnlyDictionary<string, object?> d => d,
                        IEnumerable<KeyValuePair<string, object?>> p => new Dictionary<string, object?>(p),
                        _ => throw WebErrors.TypeError("Each keyframe must be an object."),
                    });
                }
                return list;
            default:
                throw WebErrors.TypeError("The keyframes argument must be an object.");
        }
    }

    private static Dictionary<string, object?> ToLike(KeyframeData k)
    {
        var d = new Dictionary<string, object?>();
        if (k.Offset is { } o)
        {
            d["offset"] = o;
        }
        if (k.Easing is { } e)
        {
            d["easing"] = e;
        }
        if (k.Composite is { } c)
        {
            d["composite"] = c.ToIdlString();
        }
        foreach (var kv in k.Values)
        {
            d[kv.Key] = kv.Value;
        }
        return d;
    }

    private static object? NormalizeScript(JsValue v)
    {
        if (v.IsNullish)
        {
            return null;
        }
        WebRealm realm = DomHost.Ambient?.ScriptRealm ?? throw new InvalidOperationException("Script keyframes need the document's script realm.");
        JsRealm js = realm.Js;
        if (v.AsObject is not { } obj)
        {
            throw WebErrors.TypeError("The keyframes argument must be an object.");
        }
        JsValue iterator = js.Get(obj, js.WellKnownSymbol("iterator"));
        if (JsRealm.IsCallable(iterator))
        {
            // Any iterable is a sequence of keyframes: Array.from gives it as an array (ECMA-262 §23.1.2.1).
            JsValue arrayFrom = js.Get(js.Get(js.Global, "Array").AsObject!, "from");
            JsValue array = js.Call(arrayFrom, js.Get(js.Global, "Array"), v);
            var items = new List<IReadOnlyDictionary<string, object?>>();
            int length = (int)Math.Min(MaxKeyframes + 1, js.ToNumber(js.Get(array.AsObject!, "length")));
            for (int i = 0; i < length; i++)
            {
                JsValue item = js.Get(array.AsObject!, i.ToString(CultureInfo.InvariantCulture));
                if (item.AsObject is not { } itemObject)
                {
                    throw WebErrors.TypeError("Each keyframe must be an object.");
                }
                items.Add(ReadObject(js, itemObject));
            }
            return items;
        }
        return ReadObject(js, obj);
    }

    // §6.5.4 step 4: the members composite, easing and offset first, then the animatable properties in sorted order, each read once with [[Get]].
    private static Dictionary<string, object?> ReadObject(JsRealm js, JsObject o)
    {
        var d = new Dictionary<string, object?>();
        foreach (string special in new[] { "composite", "easing", "offset" })
        {
            if (js.Has(o, special))
            {
                d[special] = ReadValue(js, js.Get(o, special));
            }
        }
        var names = new List<string>();
        foreach (JsValue key in js.OwnKeys(o, onlyEnumerable: true))
        {
            string name = key.AsString;
            if (IsAnimatable(name))
            {
                names.Add(name);
            }
        }
        names.Sort(StringComparer.Ordinal);
        foreach (string name in names)
        {
            d[name] = ReadValue(js, js.Get(o, name));
        }
        return d;
    }

    // An IDL attribute name of an animatable property: a CSS property attribute that is not a transition or animation property (§6.5.4 "animation property name").
    private static bool IsAnimatable(string name) =>
        name is "cssFloat" or "cssOffset" ||
        (!name.Contains('-', StringComparison.Ordinal) && Cssom.CssPropertyNames.TryGetProperty(name, out string property) &&
         !property.StartsWith("animation", StringComparison.Ordinal) && !property.StartsWith("transition", StringComparison.Ordinal));

    private static object? ReadValue(JsRealm js, JsValue v)
    {
        if (v.IsNullish)
        {
            return null;
        }
        if (v.IsNumber)
        {
            return v.AsNumber;
        }
        if (v.IsString)
        {
            return v.AsString;
        }
        if (v.AsObject is { } obj && js.IsArray(v))
        {
            var list = new List<object?>();
            int length = (int)Math.Min(MaxKeyframes + 1, js.ToNumber(js.Get(obj, "length")));
            for (int i = 0; i < length; i++)
            {
                list.Add(ReadValue(js, js.Get(obj, i.ToString(CultureInfo.InvariantCulture))));
            }
            return list;
        }
        return js.ToDisplayString(v);
    }

    // §6.5.4 "process a keyframe-like object" with allow lists = false.
    private static KeyframeData FromLike(IReadOnlyDictionary<string, object?> like)
    {
        var k = new KeyframeData();
        foreach (var kv in like)
        {
            switch (kv.Key)
            {
                case "offset":
                    k.Offset = kv.Value is null ? null : ToNumber(kv.Value);
                    break;
                case "easing":
                    k.Easing = kv.Value is null ? null : ToText(kv.Value);
                    break;
                case "composite":
                    k.Composite = ToComposite(kv.Value);
                    break;
                case "computedOffset":
                    break;
                default:
                    if (kv.Value is IList)
                    {
                        throw WebErrors.TypeError("The value of keyframe property '" + kv.Key + "' must not be a list.");
                    }
                    if (kv.Value is not null)
                    {
                        k.Values.Add(new KeyValuePair<string, string>(CssName(kv.Key), ToText(kv.Value)));
                    }
                    break;
            }
        }
        return k;
    }

    // §6.5.5 "process a property-indexed keyframe": each property is a list (or one value); keyframes pair up the list entries.
    private static void PropertyIndexed(IReadOnlyDictionary<string, object?> like, List<KeyframeData> result)
    {
        List<object?>? offsets = null, easings = null, composites = null;
        var properties = new List<(string Name, List<object?> Values)>();
        foreach (var kv in like)
        {
            List<object?> values = kv.Value switch
            {
                null => [],
                List<object?> l => l,
                IList l => [.. l.Cast<object?>()],
                _ => [kv.Value],
            };
            switch (kv.Key)
            {
                case "offset":
                    offsets = kv.Value is null ? [null] : values;
                    break;
                case "easing":
                    easings = values;
                    break;
                case "composite":
                    composites = values;
                    break;
                case "computedOffset":
                    break;
                default:
                    properties.Add((CssName(kv.Key), values));
                    break;
            }
        }
        int count = 0;
        foreach (var p in properties)
        {
            count = Math.Max(count, p.Values.Count);
        }
        if (count > MaxKeyframes)
        {
            throw WebErrors.TypeError("Too many keyframes: the limit is " + MaxKeyframes + ".");
        }
        if (offsets is null)
        {
            // Without offsets each property spreads its values evenly over 0 to 1 and values at the same offset share a keyframe.
            var byOffset = new SortedDictionary<double, KeyframeData>();
            foreach (var (name, values) in properties)
            {
                for (int i = 0; i < values.Count; i++)
                {
                    if (values[i] is null)
                    {
                        continue;
                    }
                    double at = values.Count == 1 ? 1 : i / (double)(values.Count - 1);
                    if (!byOffset.TryGetValue(at, out KeyframeData? k))
                    {
                        byOffset[at] = k = new KeyframeData { Offset = at };
                    }
                    k.Values.Add(new KeyValuePair<string, string>(name, ToText(values[i]!)));
                }
            }
            int n = 0;
            foreach (KeyframeData k in byOffset.Values)
            {
                ApplyLists(k, n++, null, easings, composites);
                result.Add(k);
            }
            return;
        }
        for (int i = 0; i < count; i++)
        {
            var k = new KeyframeData();
            foreach (var (name, values) in properties)
            {
                if (i < values.Count && values[i] is { } v)
                {
                    k.Values.Add(new KeyValuePair<string, string>(name, ToText(v)));
                }
            }
            ApplyLists(k, i, offsets, easings, composites);
            result.Add(k);
        }
    }

    private static void ApplyLists(KeyframeData k, int i, List<object?>? offsets, List<object?>? easings, List<object?>? composites)
    {
        if (offsets is { Count: > 0 } && i < offsets.Count && offsets[i] is { } o)
        {
            k.Offset = ToNumber(o);
        }
        if (easings is { Count: > 0 })
        {
            k.Easing = ToText(easings[i % easings.Count] ?? "linear");
        }
        if (composites is { Count: > 0 })
        {
            k.Composite = ToComposite(composites[i % composites.Count]);
        }
    }

    private static CompositeOperation? ToComposite(object? v)
    {
        if (v is null)
        {
            return null;
        }
        string s = ToText(v);
        if (s == "auto")
        {
            return null;
        }
        return CompositeOperationExtensions.TryParse(s, out CompositeOperation c) ? c : throw WebErrors.TypeError("'" + s + "' is not a valid composite operation.");
    }

    private static double ToNumber(object v) => v switch
    {
        double d => d,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => d,
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => throw WebErrors.TypeError("Not a number."),
    };

    private static string ToText(object v) => v switch
    {
        string s => s,
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? string.Empty,
    };

    // §6.5.? "IDL attribute name to animation property name": camel case to hyphenated; cssFloat is float and cssOffset is offset.
    internal static string CssName(string idlName)
    {
        if (idlName == "cssFloat")
        {
            return "float";
        }
        if (idlName == "cssOffset")
        {
            return "offset";
        }
        if (idlName.Contains('-', StringComparison.Ordinal) || idlName.StartsWith("--", StringComparison.Ordinal))
        {
            return idlName;
        }
        var sb = new System.Text.StringBuilder(idlName.Length + 4);
        if (idlName.StartsWith("webkit", StringComparison.Ordinal) && idlName.Length > 6 && char.IsUpper(idlName[6]))
        {
            sb.Append('-');
        }
        foreach (char c in idlName)
        {
            if (char.IsUpper(c))
            {
                sb.Append('-').Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>The data a keyframe has as the object <c>getKeyframes()</c> returns: offset, computedOffset, easing, composite, then the properties.</summary>
    internal static IReadOnlyDictionary<string, object?> ToObject(KeyframeData k)
    {
        var d = new Dictionary<string, object?>
        {
            ["offset"] = k.Offset,
            ["computedOffset"] = k.ComputedOffset,
            ["easing"] = k.Easing ?? "linear",
            ["composite"] = k.Composite is { } c ? c.ToIdlString() : "auto",
        };
        foreach (var kv in k.Values)
        {
            d[CamelName(kv.Key)] = kv.Value;
        }
        return d;
    }

    private static string CamelName(string cssName)
    {
        if (cssName == "float")
        {
            return "cssFloat";
        }
        if (cssName.StartsWith("--", StringComparison.Ordinal))
        {
            return cssName;
        }
        var sb = new System.Text.StringBuilder(cssName.Length);
        bool up = false;
        foreach (char c in cssName.TrimStart('-'))
        {
            if (c == '-')
            {
                up = true;
            }
            else
            {
                sb.Append(up ? char.ToUpperInvariant(c) : c);
                up = false;
            }
        }
        return cssName.StartsWith("-webkit-", StringComparison.Ordinal) ? "webkit" + char.ToUpperInvariant(sb[6]) + sb.ToString(7, sb.Length - 7) : sb.ToString();
    }
}
