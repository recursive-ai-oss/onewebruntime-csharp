using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>Parses an enumeration's spec string; the generated <c>&lt;Enum&gt;Extensions.TryParse</c> has this shape.</summary>
internal delegate bool EnumParser<T>(string? value, out T result);

/// <summary>
/// Script value to C# conversions for the Web IDL types (Web IDL 3.2 "ECMAScript type mapping"), shared by every generated binding. A value
/// that does not convert throws the TypeError the spec requires, naming the C# member, the argument path and the types.
/// </summary>
internal static class Conv
{
    /// <summary>The result of a promise-returning callback as a task: script's promise (or plain value) is followed as <c>Promise.resolve</c> would (Web IDL 3.2.19).</summary>
    public static System.Threading.Tasks.Task PromiseTask(WebRealm realm, JsValue result) =>
        (realm.Promises ?? throw new InvalidOperationException("The realm has no promise bridge.")).ToTask(realm, result);

    /// <summary>Like <see cref="PromiseTask(WebRealm, JsValue)"/> for a promise of <typeparamref name="T"/>: the fulfilment value is converted by <paramref name="convert"/>.</summary>
    public static async System.Threading.Tasks.Task<T> PromiseTask<T>(WebRealm realm, JsValue result, Func<JsValue, T> convert)
    {
        JsValue resolved = await (realm.Promises ?? throw new InvalidOperationException("The realm has no promise bridge.")).ToTask(realm, result).ConfigureAwait(true);
        return convert(resolved);
    }

    /// <summary>The arguments from <paramref name="start"/> on, converted one by one (a variadic parameter of a callback handed to script).</summary>
    public static List<T> Variadic<T>(ReadOnlySpan<JsValue> args, int start, Func<JsValue, T> convert)
    {
        var list = new List<T>(Math.Max(0, args.Length - start));
        for (int i = start; i < args.Length; i++)
        {
            list.Add(convert(args[i]));
        }

        return list;
    }

    public static bool Boolean(JsValue v) => JsRealm.ToBoolean(v);

    // ---- numbers ----

    private static double Integer(in Arg a, JsValue v, int bits, bool signed, IntFlags flags, string name)
    {
        double x = a.Js.ToNumber(v);
        double lower = signed ? -Math.Pow(2, bits - 1) : 0;
        double upper = signed ? Math.Pow(2, bits - 1) - 1 : Math.Pow(2, bits) - 1;
        if (flags == IntFlags.EnforceRange)
        {
            if (!double.IsFinite(x))
            {
                throw a.Fail("a finite number (" + name + ", [EnforceRange])", v);
            }
            x = Math.Truncate(x);
            if (x < lower || x > upper)
            {
                throw a.Fail("a number between " + lower.ToString("R", CultureInfo.InvariantCulture) + " and " + upper.ToString("R", CultureInfo.InvariantCulture) + " (" + name + ", [EnforceRange])", v);
            }
            return x == 0 ? 0 : x;
        }
        if (!double.IsNaN(x) && flags == IntFlags.Clamp)
        {
            x = Math.Min(Math.Max(x, lower), upper);
            return Math.Round(x, MidpointRounding.ToEven) + 0.0;
        }
        if (!double.IsFinite(x) || x == 0)
        {
            return 0;
        }
        x = Math.Truncate(x);
        double modulus = Math.Pow(2, bits);
        x %= modulus;
        if (x < 0)
        {
            x += modulus;
        }
        return signed && x >= modulus / 2 ? x - modulus : x;
    }

    public static sbyte Byte(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (sbyte)Integer(a, v, 8, true, f, "byte");

    public static byte Octet(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (byte)Integer(a, v, 8, false, f, "octet");

    public static short Short(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (short)Integer(a, v, 16, true, f, "short");

    public static ushort UShort(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (ushort)Integer(a, v, 16, false, f, "unsigned short");

    public static int Long(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (int)Integer(a, v, 32, true, f, "long");

    public static uint ULong(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (uint)Integer(a, v, 32, false, f, "unsigned long");

    public static long LongLong(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (long)Integer64(a, v, true, f, "long long");

    public static ulong ULongLong(in Arg a, JsValue v, IntFlags f = IntFlags.None) => (ulong)Integer64(a, v, false, f, "unsigned long long");

    // 64-bit values cannot go through a double without losing bits in the modulo step, so the wrap-around uses BigInteger.
    private static BigInteger Integer64(in Arg a, JsValue v, bool signed, IntFlags flags, string name)
    {
        double x = a.Js.ToNumber(v);
        // Web IDL: the bounds of the 64-bit types for [EnforceRange] and [Clamp] are the safe integers, since a Number cannot name more.
        double lower = signed ? -9007199254740991.0 : 0;
        double upper = 9007199254740991.0;
        if (flags == IntFlags.EnforceRange)
        {
            if (!double.IsFinite(x))
            {
                throw a.Fail("a finite number (" + name + ", [EnforceRange])", v);
            }
            x = Math.Truncate(x);
            if (x < lower || x > upper)
            {
                throw a.Fail("a number between " + lower.ToString("R", CultureInfo.InvariantCulture) + " and " + upper.ToString("R", CultureInfo.InvariantCulture) + " (" + name + ", [EnforceRange])", v);
            }
            return new BigInteger(x);
        }
        if (!double.IsNaN(x) && flags == IntFlags.Clamp)
        {
            return new BigInteger(Math.Round(Math.Min(Math.Max(x, lower), upper), MidpointRounding.ToEven));
        }
        if (!double.IsFinite(x) || x == 0)
        {
            return BigInteger.Zero;
        }
        BigInteger modulus = BigInteger.One << 64;
        BigInteger r = BigInteger.Remainder(new BigInteger(Math.Truncate(x)), modulus);
        if (r.Sign < 0)
        {
            r += modulus;
        }
        return signed && r >= modulus / 2 ? r - modulus : r;
    }

    public static double Double(in Arg a, JsValue v)
    {
        double x = a.Js.ToNumber(v);
        return double.IsFinite(x) ? x : throw a.Fail("a finite number (double)", v, "use unrestricted double for NaN and Infinity");
    }

    public static float Float(in Arg a, JsValue v)
    {
        double x = a.Js.ToNumber(v);
        float f = (float)x;
        return double.IsFinite(x) && float.IsFinite(f) ? f : throw a.Fail("a finite number (float)", v);
    }

    public static double UnrestrictedDouble(in Arg a, JsValue v) => a.Js.ToNumber(v);

    public static float UnrestrictedFloat(in Arg a, JsValue v) => (float)a.Js.ToNumber(v);

    public static BigInteger BigInt(in Arg a, JsValue v)
    {
        if (v.IsBigInt)
        {
            return v.AsBigInt;
        }
        JsValue big = a.Js.Call(a.Js.Get(a.Js.Global, "BigInt"), JsValue.Undefined, v);
        return big.AsBigInt;
    }

    // ---- strings ----

    public static string DomString(in Arg a, JsValue v)
    {
        if (v.IsString)
        {
            return v.AsString;
        }
        if (v.IsSymbol)
        {
            throw a.Fail("a string (DOMString); a symbol cannot be converted", v);
        }
        return a.Js.Call(a.Realm.StringFunction, JsValue.Undefined, v).AsString;
    }

    public static string NullToEmptyString(in Arg a, JsValue v) => v.IsNull ? string.Empty : DomString(a, v);

    /// <summary>USVString: a DOMString with every lone surrogate replaced by U+FFFD (Web IDL 3.2.11).</summary>
    public static string UsvString(in Arg a, JsValue v)
    {
        string s = DomString(a, v);
        StringBuilder? sb = null;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool bad = char.IsLowSurrogate(c) || (char.IsHighSurrogate(c) && !(i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])));
            if (char.IsHighSurrogate(c) && !bad)
            {
                sb?.Append(c).Append(s[i + 1]);
                i++;
                continue;
            }
            if (bad)
            {
                sb ??= new StringBuilder(s, 0, i, s.Length);
                sb.Append('\uFFFD');
            }
            else
            {
                sb?.Append(c);
            }
        }
        return sb is null ? s : sb.ToString();
    }

    public static string ByteString(in Arg a, JsValue v)
    {
        string s = DomString(a, v);
        foreach (char c in s)
        {
            if (c > 0xFF)
            {
                throw a.Fail("a string of code units up to U+00FF (ByteString)", v);
            }
        }
        return s;
    }

    /// <summary>An enumeration for the attributes that ignore a value outside it (the 2D context's enumerated attributes): false instead of an error.</summary>
    public static bool TryEnum<T>(in Arg a, JsValue v, EnumParser<T> parse, out T result) => parse(DomString(a, v), out result);

    public static T Enum<T>(in Arg a, JsValue v, EnumParser<T> parse, string typeName)
    {
        string s = DomString(a, v);
        return parse(s, out T result) ? result : throw a.Fail("one of the values of the enumeration " + typeName + ", not '" + s + "'", v);
    }

    // ---- objects ----

    /// <summary>Any: null and undefined are <c>null</c>; a platform object is its C# object; a script object or symbol stays a <see cref="JsValue"/>.</summary>
    public static object? Any(in Arg a, JsValue v)
    {
        _ = a;
        if (v.IsNullish)
        {
            return null;
        }
        if (v.IsBoolean)
        {
            return v.AsBoolean;
        }
        if (v.IsNumber)
        {
            return v.AsNumber;
        }
        if (v.IsString)
        {
            return v.AsString;
        }
        if (v.IsBigInt)
        {
            return v.AsBigInt;
        }
        return v.AsObject is JsHostObject { Target: PlatformObject p } ? p : v;
    }

    /// <summary>Any for operations that clone or store the value: like <see cref="Any"/>, but script <c>undefined</c> arrives as <see cref="Html.UndefinedValue"/>, not <c>null</c>.</summary>
    public static object? AnyKeepUndefined(in Arg a, JsValue v) => v.IsUndefined ? Html.UndefinedValue.Instance : Any(a, v);

    /// <summary>Any for operations where script's <c>null</c> must stay distinct from a missing argument: it arrives as <see cref="Html.NullKey"/>.</summary>
    public static object? AnyKeepNull(in Arg a, JsValue v) => v.IsNull ? Html.NullKey.Instance : Any(a, v);

    /// <summary>object: a script object (its platform object when it is a wrapper).</summary>
    public static object Object(in Arg a, JsValue v)
    {
        if (v.AsObject is not { } o)
        {
            throw a.Fail("an object", v);
        }
        return o is JsHostObject { Target: PlatformObject p } ? p : v;
    }

    public static T Interface<T>(in Arg a, JsValue v, JsBrand brand)
        where T : class
    {
        if (a.Realm.Js.GetInterface(brand) is { } iface && iface.TryGetTarget<T>(v, out var target))
        {
            return target;
        }
        throw a.Fail(JsMarshalAn(brand.Name) + " object", v);
    }

    private static string JsMarshalAn(string name) => (name.Length > 0 && "AEIOUaeiou".Contains(name[0], StringComparison.Ordinal) ? "an " : "a ") + name;

    public static JsObject ObjectValue(in Arg a, JsValue v) => v.AsObject ?? throw a.Fail("an object", v);

    /// <summary>A conversion the bindings do not generate yet: a TypeError naming what is missing.</summary>
    /// <summary>A union wider than the generated ones is passed as an object; null and undefined arrive as null.</summary>
    public static object WideUnion(in Arg a, JsValue v) =>
        v.AsObject is { } o && JsRealm.IsBufferSource(o) ? Buffers.ToView(a.Realm, o) : Any(a, v)!;

    /// <summary>
    /// <c>(BufferSource or Blob or USVString)</c> (File API §3.1): a Blob stays itself, an ArrayBuffer or view becomes its bytes, anything else
    /// goes through the USVString conversion (so <c>8</c> becomes <c>"8"</c>).
    /// </summary>
    public static object BlobPart(in Arg a, JsValue v)
    {
        if (v.AsObject is JsHostObject { Target: Files.Blob blob })
        {
            return blob;
        }

        if (v.IsObject && Buffers.TryBytes(a.Realm, v, out byte[] bytes))
        {
            return bytes;
        }

        return UsvString(a, v);
    }

    /// <summary>
    /// A <c>Promise&lt;T&gt;</c> argument (Web IDL "converting an ECMAScript value to a Promise"): the value is resolved as a promise (PromiseResolve), and when it
    /// is fulfilled its result is converted as a <typeparamref name="T"/>; a result that does not convert rejects the task with the TypeError the conversion throws.
    /// </summary>
    public static System.Threading.Tasks.Task<T> Promise<T>(in Arg a, JsValue v, Func<Arg, JsValue, T> convert)
    {
        IPromiseBridge bridge = a.Realm.Promises ?? throw a.Fail("a promise bridge", v);
        return Settle(bridge.ToTask(a.Realm, v), a, convert);
    }

    private static async System.Threading.Tasks.Task<T> Settle<T>(System.Threading.Tasks.Task<JsValue> pending, Arg a, Func<Arg, JsValue, T> convert) =>
        convert(a, await pending.ConfigureAwait(true));

    public static T Unsupported<T>(in Arg a, JsValue v, string what) => throw a.Fail(what + " (not supported by the bindings yet)", v);

    // ---- collections ----

    public static List<T> Sequence<T>(in Arg a, JsValue v, Func<Arg, JsValue, T> convert)
    {
        var js = a.Js;
        if (v.AsObject is not { } obj)
        {
            throw a.Fail("a sequence (an iterable object)", v);
        }
        JsValue method = js.Get(obj, js.WellKnownSymbol("iterator"));
        if (!JsRealm.IsCallable(method))
        {
            throw a.Fail("a sequence (an object with a Symbol.iterator method)", v);
        }
        JsValue iterator = js.Call(method, v);
        if (iterator.AsObject is not { } it)
        {
            throw a.Fail("a sequence whose iterator is an object", v);
        }
        JsValue next = js.Get(it, "next");
        var list = new List<T>();
        while (true)
        {
            JsValue step = js.Call(next, iterator);
            if (step.AsObject is not { } result)
            {
                throw a.Fail("an iterator result object", step);
            }
            if (JsRealm.ToBoolean(js.Get(result, "done")))
            {
                return list;
            }
            list.Add(convert(a.Item(list.Count), js.Get(result, "value")));
        }
    }

    public static Dictionary<string, TValue> Record<TValue>(in Arg a, JsValue v, Func<Arg, JsValue, TValue> convertValue)
    {
        var js = a.Js;
        if (v.AsObject is not { } obj)
        {
            throw a.Fail("an object (a record)", v);
        }
        var result = new Dictionary<string, TValue>(StringComparer.Ordinal);
        foreach (JsValue key in js.OwnKeys(obj, true))
        {
            string name = key.AsString;
            result[name] = convertValue(a.Sub(name), js.TryGetData(obj, name, out JsValue data) ? data : js.Get(obj, name));
        }
        return result;
    }

    /// <summary>Reads a dictionary member: <c>undefined</c> when the dictionary is absent or the member is not there.</summary>
    public static JsValue Member(in Arg a, JsValue dictionary, string name)
    {
        if (dictionary.AsObject is not { } o)
        {
            return JsValue.Undefined;
        }
        // A data property (own or inherited) read without running script is the same [[Get]] Web IDL 3.2.20 asks for, since nothing
        // can observe it. Accessors, proxies, exotic objects, and objects not yet numbered while recording return false and take the
        // paths below, which run the getter or log the read.
        if (a.Js.TryGetData(o, name, out JsValue data))
        {
            return data;
        }
        if (a.Realm.HostCallDepth > 0)
        {
            // Web IDL 3.2.20 step: Get(O, key), made from inside the host function the script called, which is where the engine's own
            // marshaling reads it: the property read is the same, without the host operation's record keeping.
            var conv = default(JsConv);
            JsMarshal.TryMember(o, name, false, string.Empty, ref conv, out JsValue value);
            return value;
        }
        return a.Js.Get(o, name);
    }

    /// <summary>Checks that a dictionary argument is undefined, null or an object (Web IDL 3.2.20).</summary>
    public static void CheckDictionary(in Arg a, JsValue v)
    {
        if (!v.IsNullish && !v.IsObject)
        {
            throw a.Fail("an object (dictionary) or undefined", v);
        }
    }

    // ---- callbacks ----

    public static JsCallback? CallbackFunction(in Arg a, JsValue v, bool nullable, bool treatNonObjectAsNull = false)
    {
        var flags = (nullable ? JsCallbackConversion.Nullable : JsCallbackConversion.None) | (treatNonObjectAsNull ? JsCallbackConversion.TreatNonObjectAsNull : JsCallbackConversion.None);
        return JsCallbacks.ToFunction(a.Js, v, a.Member, a.Signature, a.Path, flags);
    }

    public static JsCallback? CallbackInterface(in Arg a, JsValue v, string operation, bool nullable)
    {
        var flags = nullable ? JsCallbackConversion.Nullable : JsCallbackConversion.None;
        return JsCallbacks.ToInterface(a.Js, v, operation, a.Member, a.Signature, a.Path, flags);
    }
}
