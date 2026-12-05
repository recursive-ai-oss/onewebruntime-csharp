using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using RecursiveAI.OneWebRuntime.Files;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The seam for values this assembly cannot look inside: script objects of a realm. The host that owns the realm (the bindings, or the
/// engine's own structured clone once it exists) supplies one so <c>structuredClone</c> and <c>postMessage</c> can serialize them.
/// </summary>
internal interface IForeignCloneHost
{
    /// <summary>Serializes a value this assembly does not know, or returns null when the host does not know it either.</summary>
    SerializedValue? Serialize(object value, StructuredSerializer serializer);

    /// <summary>Rebuilds a value the host serialized earlier.</summary>
    object? Deserialize(SerializedForeign value, StructuredDeserializer deserializer);

    /// <summary>True when <paramref name="value"/> may appear in a transfer list although it is not a buffer (a <c>MessagePort</c>). The host then serializes it through <see cref="Serialize"/>.</summary>
    bool IsTransferable(object value) => false;

    /// <summary>Rebuilds a value the host serialized earlier, given the ports a message transferred (by their state) so the host can hand the receiving realm the objects the message event lists.</summary>
    object? Deserialize(SerializedForeign value, StructuredDeserializer deserializer, IReadOnlyDictionary<PortState, MessagePort>? ports) => Deserialize(value, deserializer);
}

/// <summary>A serialized value (HTML §2.7 "serialized record"): immutable data that any realm or thread can turn back into a value.</summary>
internal abstract record SerializedValue;

internal sealed record SerializedPrimitive(object? Value) : SerializedValue;

internal sealed record SerializedDate(double Milliseconds) : SerializedValue;

internal sealed record SerializedArrayBuffer(byte[] Bytes) : SerializedValue;

internal sealed record SerializedView(SerializedValue Buffer, int ByteOffset, int ByteLength, int ElementSize) : SerializedValue;

internal sealed record SerializedArray(int Length, List<KeyValuePair<string, SerializedValue>> Properties) : SerializedValue;

internal sealed record SerializedObject(List<KeyValuePair<string, SerializedValue>> Properties) : SerializedValue;

internal sealed record SerializedMap(List<KeyValuePair<SerializedValue, SerializedValue>> Entries) : SerializedValue;

internal sealed record SerializedSet(List<SerializedValue> Items) : SerializedValue;

internal sealed record SerializedBlob(BlobBytes Bytes, string Type) : SerializedValue;

internal sealed record SerializedFile(BlobBytes Bytes, string Type, string Name, long LastModified) : SerializedValue;

internal sealed record SerializedFileList(List<SerializedFile> Files) : SerializedValue;

internal sealed record SerializedForeign(object Payload) : SerializedValue;

/// <summary>A [Serializable] platform object other than the file types: its tag and the bytes of <see cref="PlatformCloneState"/>.</summary>
internal sealed record SerializedPlatform(string Tag, byte[] Payload) : SerializedValue;

/// <summary>
/// StructuredSerializeInternal (HTML §2.7.3) over C# values: <c>null</c>, booleans, numbers, strings, <see cref="BigInteger"/>,
/// <see cref="DateTime"/>/<see cref="DateTimeOffset"/>, byte arrays and <see cref="Memory{T}"/> of byte (ArrayBuffer), lists and arrays
/// (Array), <see cref="IDictionary{TKey,TValue}"/> with string keys (plain Object) or object keys (Map), <see cref="ISet{T}"/> (Set),
/// <see cref="Blob"/>, <see cref="File"/> and <see cref="FileList"/>. Anything else goes to the <see cref="IForeignCloneHost"/> or is a
/// DataCloneError. Cycles and shared references keep their shape through the memory map. Nesting deeper than
/// <see cref="MaxDepth"/> is a DataCloneError rather than a stack overflow.
/// </summary>
internal sealed class StructuredSerializer
{
    /// <summary>The deepest nesting accepted.</summary>
    internal const int MaxDepth = 2000;

    private readonly Dictionary<object, SerializedValue> _memory = new(ReferenceEqualityComparer.Instance);
    private readonly IForeignCloneHost? _host;
    private readonly HashSet<object> _transfer = new(ReferenceEqualityComparer.Instance);

    internal StructuredSerializer(IForeignCloneHost? host, IEnumerable<object>? transfer)
    {
        _host = host;
        if (transfer is not null)
        {
            foreach (object t in transfer)
            {
                if (t is not (byte[] or Memory<byte>) && host?.IsTransferable(t) != true)
                {
                    throw Error("Value not transferable");
                }

                if (!_transfer.Add(t is Memory<byte> m ? BackingArray(m) ?? t : t))
                {
                    throw Error("Transfer list contains the same object twice");
                }
            }
        }
    }

    internal static Exception Error(string message) => WebErrors.Dom(message, "DataCloneError");

    /// <summary>The objects in the transfer list (byte arrays by their backing array), for a host that serializes script values and moves their buffers itself.</summary>
    internal IReadOnlyCollection<object> TransferList => _transfer;

    private static byte[]? BackingArray(Memory<byte> m) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)m, out ArraySegment<byte> seg) ? seg.Array : null;

    /// <summary>Serializes one value.</summary>
    internal SerializedValue Serialize(object? value, int depth = 0)
    {
        if (depth > MaxDepth)
        {
            throw Error("The value is nested too deeply to be cloned");
        }

        switch (value)
        {
            case null:
            case bool:
            case string:
            case BigInteger:
            case UndefinedValue:
                return new SerializedPrimitive(value);
            case double or float or int or uint or long or ulong or short or ushort or byte or sbyte:
                return new SerializedPrimitive(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture));
        }

        if (_memory.TryGetValue(value, out SerializedValue? seen))
        {
            return seen;
        }

        switch (value)
        {
            case DateTime dt:
                return new SerializedDate(new DateTimeOffset(dt.ToUniversalTime()).ToUnixTimeMilliseconds());
            case DateTimeOffset dto:
                return new SerializedDate(dto.ToUnixTimeMilliseconds());
            case byte[] bytes:
                return Remember(value, new SerializedArrayBuffer(_transfer.Contains(bytes) ? bytes : (byte[])bytes.Clone()));
            case Memory<byte> mem:
                {
                    byte[] copy = mem.ToArray();
                    return new SerializedArrayBuffer(copy);
                }

            case Streams.ByteView view:
                {
                    SerializedValue buffer = Serialize(view.Buffer, depth + 1);
                    return new SerializedView(buffer, view.ByteOffset, view.ByteLength, view.ElementSize);
                }

            case Blob blob when blob is not File:
                return Remember(value, new SerializedBlob(blob.Bytes_, blob.Type));
            case File file:
                return Remember(value, new SerializedFile(file.Bytes_, file.Type, file.Name, file.LastModified));
            case FileList list:
                {
                    List<SerializedFile> files = [];
                    for (uint i = 0; i < list.Length; i++)
                    {
                        File f = list.Item(i)!;
                        files.Add(new SerializedFile(f.Bytes_, f.Type, f.Name, f.LastModified));
                    }

                    return Remember(value, new SerializedFileList(files));
                }

            case IDictionary<string, object?> obj:
                {
                    List<KeyValuePair<string, SerializedValue>> props = [];
                    SerializedObject record = new(props);
                    _memory[value] = record;
                    foreach (KeyValuePair<string, object?> kv in obj)
                    {
                        props.Add(new KeyValuePair<string, SerializedValue>(kv.Key, Serialize(kv.Value, depth + 1)));
                    }

                    return record;
                }

            case IDictionary<object, object?> map:
                {
                    List<KeyValuePair<SerializedValue, SerializedValue>> entries = [];
                    SerializedMap record = new(entries);
                    _memory[value] = record;
                    foreach (KeyValuePair<object, object?> kv in map)
                    {
                        entries.Add(new KeyValuePair<SerializedValue, SerializedValue>(Serialize(kv.Key, depth + 1), Serialize(kv.Value, depth + 1)));
                    }

                    return record;
                }

            case ISet<object?> set:
                {
                    List<SerializedValue> items = [];
                    SerializedSet record = new(items);
                    _memory[value] = record;
                    foreach (object? item in set)
                    {
                        items.Add(Serialize(item, depth + 1));
                    }

                    return record;
                }

            case IList<object?> list:
                {
                    List<KeyValuePair<string, SerializedValue>> props = [];
                    SerializedArray record = new(list.Count, props);
                    _memory[value] = record;
                    for (int i = 0; i < list.Count; i++)
                    {
                        props.Add(new KeyValuePair<string, SerializedValue>(i.ToString(System.Globalization.CultureInfo.InvariantCulture), Serialize(list[i], depth + 1)));
                    }

                    return record;
                }

            case Delegate:
                throw Error("A function could not be cloned");
        }

        if (PlatformCloneState.Serialize(value) is { } platform)
        {
            return Remember(value, new SerializedPlatform(platform.Tag, platform.Payload));
        }

        SerializedValue? foreign = _host?.Serialize(value, this);
        if (foreign is not null)
        {
            return Remember(value, foreign);
        }

        throw Error(value.GetType().Name + " object could not be cloned");
    }

    private SerializedValue Remember(object key, SerializedValue record)
    {
        _memory[key] = record;
        return record;
    }
}

/// <summary>StructuredDeserialize (HTML §2.7.4): rebuilds values from serialized records, keeping shared references shared.</summary>
internal sealed class StructuredDeserializer
{
    private readonly Dictionary<SerializedValue, object?> _memory = new(ReferenceEqualityComparer.Instance);
    private readonly IForeignCloneHost? _host;

    private readonly IReadOnlyDictionary<PortState, MessagePort>? _ports;

    internal StructuredDeserializer(IForeignCloneHost? host, IReadOnlyDictionary<PortState, MessagePort>? ports = null)
    {
        _host = host;
        _ports = ports;
    }

    /// <summary>Deserializes one record.</summary>
    internal object? Deserialize(SerializedValue record)
    {
        if (record is SerializedPrimitive p)
        {
            return p.Value;
        }

        if (_memory.TryGetValue(record, out object? seen))
        {
            return seen;
        }

        switch (record)
        {
            case SerializedDate d:
                return Remember(record, DateTimeOffset.FromUnixTimeMilliseconds((long)d.Milliseconds));
            case SerializedArrayBuffer ab:
                return Remember(record, ab.Bytes);
            case SerializedView v:
                {
                    byte[] buffer = (byte[])Deserialize(v.Buffer)!;
                    return new Streams.ByteView(buffer, v.ByteOffset, v.ByteLength, v.ElementSize);
                }

            case SerializedBlob b:
                return Remember(record, new Blob(b.Bytes, b.Type));
            case SerializedFile f:
                return Remember(record, new File(f.Bytes, f.Name, f.Type, f.LastModified));
            case SerializedFileList fl:
                {
                    List<File> files = [];
                    foreach (SerializedFile sf in fl.Files)
                    {
                        files.Add((File)Deserialize(sf)!);
                    }

                    return Remember(record, new FileList(files));
                }

            case SerializedObject o:
                {
                    Dictionary<string, object?> obj = [];
                    _memory[record] = obj;
                    foreach (KeyValuePair<string, SerializedValue> kv in o.Properties)
                    {
                        obj[kv.Key] = Deserialize(kv.Value);
                    }

                    return obj;
                }

            case SerializedArray a:
                {
                    List<object?> list = new(a.Length);
                    _memory[record] = list;
                    for (int i = 0; i < a.Length; i++)
                    {
                        list.Add(null);
                    }

                    foreach (KeyValuePair<string, SerializedValue> kv in a.Properties)
                    {
                        if (int.TryParse(kv.Key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index) && index < list.Count)
                        {
                            list[index] = Deserialize(kv.Value);
                        }
                    }

                    return list;
                }

            case SerializedMap m:
                {
                    Dictionary<object, object?> map = [];
                    _memory[record] = map;
                    foreach (KeyValuePair<SerializedValue, SerializedValue> kv in m.Entries)
                    {
                        map[Deserialize(kv.Key) ?? NullKey.Instance] = Deserialize(kv.Value);
                    }

                    return map;
                }

            case SerializedSet s:
                {
                    HashSet<object?> set = [];
                    _memory[record] = set;
                    foreach (SerializedValue item in s.Items)
                    {
                        set.Add(Deserialize(item));
                    }

                    return set;
                }

            case SerializedPlatform platform:
                return Remember(record, PlatformCloneState.Deserialize(platform.Tag, platform.Payload) ?? throw StructuredSerializer.Error("The serialized " + platform.Tag + " is not known"));
            case SerializedForeign foreign:
                return Remember(record, _host?.Deserialize(foreign, this, _ports) ?? throw StructuredSerializer.Error("The value cannot be cloned in this realm"));
        }

        throw StructuredSerializer.Error("Unknown serialized value");
    }

    private object? Remember(SerializedValue key, object? value)
    {
        _memory[key] = value;
        return value;
    }
}

/// <summary>Stands for <c>null</c> as a Map key, which a .NET dictionary cannot hold.</summary>
internal sealed class NullKey
{
    private NullKey()
    {
    }

    internal static NullKey Instance { get; } = new();
}

/// <summary>structuredClone and the serialize/deserialize pair (HTML §2.7), for use inside one realm and as the seam to others.</summary>
internal static class StructuredClone
{
    /// <summary>StructuredSerializeWithTransfer (§2.7.2): serializes and returns the record; the buffers in <paramref name="transfer"/> move instead of copying.</summary>
    internal static SerializedValue Serialize(object? value, IEnumerable<object>? transfer = null, IForeignCloneHost? host = null) =>
        new StructuredSerializer(host, transfer).Serialize(value);

    /// <summary>StructuredDeserialize.</summary>
    internal static object? Deserialize(SerializedValue record, IForeignCloneHost? host = null, IReadOnlyDictionary<PortState, MessagePort>? ports = null) =>
        new StructuredDeserializer(host, ports).Deserialize(record);

    /// <summary><c>structuredClone(value, { transfer })</c>.</summary>
    internal static object? Clone(object? value, IEnumerable<object>? transfer = null, IForeignCloneHost? host = null) =>
        Deserialize(Serialize(value, transfer, host), host);
}
