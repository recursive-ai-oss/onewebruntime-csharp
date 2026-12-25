using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>The outcome of converting a script value to a key (IndexedDB §7.4).</summary>
internal readonly struct KeyConversion
{
    private KeyConversion(Key? key, bool invalid)
    {
        Key = key;
        IsInvalid = invalid;
    }

    /// <summary>The key, when the value converted.</summary>
    public Key? Key { get; }

    /// <summary>True for "invalid value" or "invalid type": the value is not a key.</summary>
    public bool IsInvalid { get; }

    /// <summary>A converted key.</summary>
    public static KeyConversion Of(Key key) => new(key, false);

    /// <summary>"invalid value" or "invalid type".</summary>
    public static KeyConversion Invalid => new(null, true);
}

/// <summary>
/// The part of IndexedDB that depends on what a script value is (IndexedDB §7 "ECMAScript binding" and the structured clone it
/// stores values with). The engine works on opaque values and asks this object to serialize them, to turn them into keys and back, and to
/// read or write the property a key path names. The realm's implementation is built over the script engine; <see cref="PlainValueModel"/>
/// is the interim one for the C#-only paths and tests.
/// </summary>
/// <remarks>Threading: event-loop thread. Implementations throw <see cref="DomError"/> with <c>DataCloneError</c> when a value cannot be stored.</remarks>
internal interface IIdbValueModel
{
    /// <summary>StructuredSerializeForStorage: the bytes kept in the database for a value.</summary>
    byte[] Serialize(object? value);

    /// <summary>StructuredDeserialize: a fresh value from bytes this model produced. Never fails on bytes it wrote.</summary>
    object? Deserialize(byte[] data);

    /// <summary>IndexedDB §7.4 "convert a value to a key".</summary>
    KeyConversion ToKey(object? value);

    /// <summary>IndexedDB §7.4 "convert a value to a multiEntry key": an array's members that are not keys are dropped, duplicates removed.</summary>
    KeyConversion ToMultiEntryKey(object? value);

    /// <summary>IndexedDB §7.3 "convert a key to a value".</summary>
    object? FromKey(Key key);

    /// <summary>
    /// IndexedDB §7.1 "evaluate a key path on a value" for one string key path (not a list): follows the identifiers, with the special
    /// properties (<c>length</c> of strings and arrays; <c>size</c>, <c>type</c>, <c>name</c>, <c>lastModified</c> of blobs and files).
    /// </summary>
    /// <returns>False when the path does not lead to a value ("failure").</returns>
    bool TryEvaluate(object? value, string keyPath, out object? result);

    /// <summary>IndexedDB §7.2 "check that a key could be injected into a value".</summary>
    bool CanInject(object? value, string keyPath);

    /// <summary>IndexedDB §7.2 "inject a key into a value using a key path".</summary>
    void Inject(object? value, string keyPath, Key key);
}

/// <summary>
/// Interim value model: values are <c>null</c>, <see cref="bool"/>, numbers, <see cref="string"/>, <see cref="DateTime"/> and
/// <see cref="DateTimeOffset"/>, <c>byte[]</c>, <c>List&lt;object?&gt;</c> or <c>object?[]</c> (arrays) and
/// <c>Dictionary&lt;string, object?&gt;</c> (objects). The bytes are a small tagged encoding of this one value shape. It exists so the
/// engine runs and is tested without a script realm; the realm uses a model that stores structured-clone bytes instead.
/// </summary>
internal sealed class PlainValueModel : IIdbValueModel
{
    private const int MaxDepth = 64;
    private const long DateEpochTicks = 621355968000000000L;

    /// <summary>The shared instance.</summary>
    public static PlainValueModel Instance { get; } = new();

    /// <inheritdoc />
    public byte[] Serialize(object? value)
    {
        using var ms = new System.IO.MemoryStream();
        using var w = new System.IO.BinaryWriter(ms, System.Text.Encoding.UTF8);
        Write(w, value, 0);
        w.Flush();
        return ms.ToArray();
    }

    /// <inheritdoc />
    public object? Deserialize(byte[] data)
    {
        using var ms = new System.IO.MemoryStream(data);
        using var r = new System.IO.BinaryReader(ms, System.Text.Encoding.UTF8);
        try
        {
            return Read(r, 0);
        }
        catch (Exception e) when (e is not DomError)
        {
            throw new DomError("UnknownError", "The stored value is damaged.");
        }
    }

    private static void Write(System.IO.BinaryWriter w, object? v, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new DomError("DataCloneError", "The value is nested too deeply or contains a cycle.");
        }
        switch (v)
        {
            case null:
                w.Write((byte)0);
                break;
            case bool b:
                w.Write((byte)1);
                w.Write(b);
                break;
            case string s:
                w.Write((byte)2);
                w.Write(s.Length);
                foreach (char c in s)
                {
                    w.Write((ushort)c);
                }
                break;
            case byte[] bytes:
                w.Write((byte)3);
                w.Write(bytes.Length);
                w.Write(bytes);
                break;
            case DateTime d:
                w.Write((byte)4);
                w.Write(ToMs(d));
                break;
            case DateTimeOffset d:
                w.Write((byte)4);
                w.Write(ToMs(d.UtcDateTime));
                break;
            case IReadOnlyList<object?> list:
                w.Write((byte)5);
                w.Write(list.Count);
                foreach (var item in list)
                {
                    Write(w, item, depth + 1);
                }
                break;
            case Dictionary<string, object?> dict:
                w.Write((byte)6);
                w.Write(dict.Count);
                foreach (var kv in dict)
                {
                    Write(w, kv.Key, depth + 1);
                    Write(w, kv.Value, depth + 1);
                }
                break;
            default:
                if (IsNumber(v))
                {
                    w.Write((byte)7);
                    w.Write(Convert.ToDouble(v, CultureInfo.InvariantCulture));
                    break;
                }
                throw new DomError("DataCloneError", "The value of type " + v.GetType().Name + " cannot be cloned.");
        }
    }

    private static object? Read(System.IO.BinaryReader r, int depth)
    {
        if (depth > MaxDepth + 1)
        {
            throw new System.IO.InvalidDataException("value too deep");
        }
        switch (r.ReadByte())
        {
            case 0: return null;
            case 1: return r.ReadBoolean();
            case 2:
                {
                    int n = r.ReadInt32();
                    var chars = new char[n];
                    for (int i = 0; i < n; i++)
                    {
                        chars[i] = (char)r.ReadUInt16();
                    }
                    return new string(chars);
                }
            case 3: return r.ReadBytes(r.ReadInt32());
            case 4: return FromMs(r.ReadDouble());
            case 5:
                {
                    int n = r.ReadInt32();
                    var list = new List<object?>(n);
                    for (int i = 0; i < n; i++)
                    {
                        list.Add(Read(r, depth + 1));
                    }
                    return list;
                }
            case 6:
                {
                    int n = r.ReadInt32();
                    var dict = new Dictionary<string, object?>(n, StringComparer.Ordinal);
                    for (int i = 0; i < n; i++)
                    {
                        var k = (string)Read(r, depth + 1)!;
                        dict[k] = Read(r, depth + 1);
                    }
                    return dict;
                }
            case 7: return r.ReadDouble();
            default: throw new System.IO.InvalidDataException("bad value tag");
        }
    }

    private static bool IsNumber(object v) => v is double or float or int or long or short or byte or sbyte or uint or ulong or ushort or decimal;

    private static double ToMs(DateTime d) => (d.ToUniversalTime().Ticks - DateEpochTicks) / (double)TimeSpan.TicksPerMillisecond;

    private static DateTime FromMs(double ms) => new(DateEpochTicks + (long)(ms * TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);

    /// <inheritdoc />
    public KeyConversion ToKey(object? value) => ToKeyCore(value, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);

    private static KeyConversion ToKeyCore(object? v, HashSet<object> seen, int depth)
    {
        if (depth > MaxDepth)
        {
            return KeyConversion.Invalid;
        }
        switch (v)
        {
            case string s:
                return KeyConversion.Of(Key.FromString(s));
            case DateTime d:
                return KeyConversion.Of(Key.FromDate(ToMs(d)));
            case DateTimeOffset d:
                return KeyConversion.Of(Key.FromDate(ToMs(d.UtcDateTime)));
            case byte[] b:
                return KeyConversion.Of(Key.FromBinary((byte[])b.Clone()));
            case IReadOnlyList<object?> list:
                {
                    if (!seen.Add(list))
                    {
                        return KeyConversion.Invalid;
                    }
                    var items = new Key[list.Count];
                    for (int i = 0; i < items.Length; i++)
                    {
                        var c = ToKeyCore(list[i], seen, depth + 1);
                        if (c.IsInvalid)
                        {
                            return KeyConversion.Invalid;
                        }
                        items[i] = c.Key!;
                    }
                    return KeyConversion.Of(Key.FromArray(items));
                }
            default:
                if (v is not null && IsNumber(v) && v is not bool)
                {
                    double n = System.Convert.ToDouble(v, CultureInfo.InvariantCulture);
                    return double.IsNaN(n) ? KeyConversion.Invalid : KeyConversion.Of(Key.FromNumber(n));
                }
                return KeyConversion.Invalid;
        }
    }

    /// <inheritdoc />
    public KeyConversion ToMultiEntryKey(object? value)
    {
        if (value is not IReadOnlyList<object?> list)
        {
            return ToKey(value);
        }
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { list };
        var keys = new List<Key>();
        foreach (var item in list)
        {
            var c = ToKeyCore(item, seen, 1);
            if (!c.IsInvalid && !keys.Contains(c.Key!))
            {
                keys.Add(c.Key!);
            }
        }
        return KeyConversion.Of(Key.FromArray(keys.ToArray()));
    }

    /// <inheritdoc />
    public object? FromKey(Key key) => key.Type switch
    {
        KeyType.Number => key.Number,
        KeyType.Date => FromMs(key.Number),
        KeyType.String => key.Text,
        KeyType.Binary => (byte[])key.Bytes!.Clone(),
        _ => FromItems(key.Items!),
    };

    private List<object?> FromItems(Key[] items)
    {
        var list = new List<object?>(items.Length);
        foreach (var k in items)
        {
            list.Add(FromKey(k));
        }
        return list;
    }

    /// <inheritdoc />
    public bool TryEvaluate(object? value, string keyPath, out object? result)
    {
        result = value;
        if (keyPath.Length == 0)
        {
            return true;
        }
        foreach (var id in keyPath.Split('.'))
        {
            if (result is string s && id == "length")
            {
                result = (double)s.Length;
            }
            else if (result is IReadOnlyList<object?> list && id == "length")
            {
                result = (double)list.Count;
            }
            else if (result is Dictionary<string, object?> dict && dict.TryGetValue(id, out var next) && next is not Undefined)
            {
                result = next;
            }
            else
            {
                result = null;
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc />
    public bool CanInject(object? value, string keyPath)
    {
        var ids = keyPath.Split('.');
        for (int i = 0; i < ids.Length - 1; i++)
        {
            if (value is not Dictionary<string, object?> dict)
            {
                return false;
            }
            if (!dict.TryGetValue(ids[i], out value))
            {
                return true;
            }
        }
        return value is Dictionary<string, object?> or IReadOnlyList<object?>;
    }

    /// <inheritdoc />
    public void Inject(object? value, string keyPath, Key key)
    {
        var ids = keyPath.Split('.');
        var cur = (Dictionary<string, object?>)value!;
        for (int i = 0; i < ids.Length - 1; i++)
        {
            if (!cur.TryGetValue(ids[i], out var next))
            {
                next = new Dictionary<string, object?>(StringComparer.Ordinal);
                cur[ids[i]] = next;
            }
            cur = (Dictionary<string, object?>)next!;
        }
        cur[ids[^1]] = FromKey(key);
    }

    /// <summary>Marks a property that holds JavaScript <c>undefined</c> in a plain object, so a key path treats it as missing.</summary>
    public sealed class Undefined
    {
        /// <summary>The one value.</summary>
        public static Undefined Value { get; } = new();
    }
}
