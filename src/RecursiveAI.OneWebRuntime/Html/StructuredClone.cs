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

/// <summary>An <see cref="ImageBitmap"/>'s pixels; <paramref name="Moved"/> when it was transferred, so the one receiver takes the surface itself.</summary>
internal sealed record SerializedImageBitmap(Host.ICanvasSurface Surface, bool Moved) : SerializedValue
{
    // A transferred surface goes to its receiver; a copied message may be read by several, on threads of their own.
    internal ImageBitmap Receive() => ImageBitmap.Create(Moved ? Surface : Surface.Clone());
}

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
                if (t is not (byte[] or Memory<byte> or ImageBitmap { Transferable: true }) && host?.IsTransferable(t) != true)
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

    // HTML StructuredSerializeForStorage: the record outlives the message, as history.state does.
    internal bool ForStorage { get; init; }

    internal static Exception Error(string message) => WebErrors.Dom(message, "DataCloneError");

    /// <summary>The objects in the transfer list (byte arrays by their backing array), for a host that serializes script values and moves their buffers itself.</summary>
    internal IReadOnlyCollection<object> TransferList => _transfer;

    private static byte[]? BackingArray(Memory<byte> m) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)m, out ArraySegment<byte> seg) ? seg.Array : null;

    /// <summary>Serializes one value. Containers are walked with an explicit work stack, so the depth of the graph never uses the thread's stack.</summary>
    internal SerializedValue Serialize(object? value, int depth = 0)
    {
        SerializedValue root = Begin(value, depth, out Frame? first);
        if (first is null)
        {
            return root;
        }

        List<Frame> stack = [first];
        while (stack.Count > 0)
        {
            Frame f = stack[^1];
            if (f.Next == f.Items.Count)
            {
                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            object? child = f.Items[f.Next++];
            SerializedValue record = Begin(child, f.Depth + 1, out Frame? nested);
            f.Accept(record);
            if (nested is not null)
            {
                stack.Add(nested);
            }
        }

        return root;
    }

    /// <summary>One container being filled: the children still to visit, in the order the record lists them, and where each finished child goes.</summary>
    private sealed class Frame(int depth, List<object?> items, Action<SerializedValue> accept)
    {
        internal int Depth { get; } = depth;

        internal List<object?> Items { get; } = items;

        internal int Next;

        internal void Accept(SerializedValue child) => accept(child);
    }

    /// <summary>Serializes a leaf, or registers a container's record and returns the frame that fills it.</summary>
    private SerializedValue Begin(object? value, int depth, out Frame? frame)
    {
        frame = null;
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
                    List<object?> items = new(obj.Count);
                    List<string> keys = new(obj.Count);
                    foreach (KeyValuePair<string, object?> kv in obj)
                    {
                        keys.Add(kv.Key);
                        items.Add(kv.Value);
                    }

                    int n = 0;
                    frame = new Frame(depth, items, v => props.Add(new KeyValuePair<string, SerializedValue>(keys[n++], v)));
                    return record;
                }

            case IDictionary<object, object?> map:
                {
                    List<KeyValuePair<SerializedValue, SerializedValue>> entries = [];
                    SerializedMap record = new(entries);
                    _memory[value] = record;
                    List<object?> items = new(map.Count * 2);
                    foreach (KeyValuePair<object, object?> kv in map)
                    {
                        items.Add(kv.Key);
                        items.Add(kv.Value);
                    }

                    SerializedValue? pendingKey = null;
                    frame = new Frame(depth, items, v =>
                    {
                        if (pendingKey is null)
                        {
                            pendingKey = v;
                        }
                        else
                        {
                            entries.Add(new KeyValuePair<SerializedValue, SerializedValue>(pendingKey, v));
                            pendingKey = null;
                        }
                    });
                    return record;
                }

            case ISet<object?> set:
                {
                    List<SerializedValue> items_ = [];
                    SerializedSet record = new(items_);
                    _memory[value] = record;
                    frame = new Frame(depth, [.. set], items_.Add);
                    return record;
                }

            case IList<object?> list:
                {
                    List<KeyValuePair<string, SerializedValue>> props = [];
                    SerializedArray record = new(list.Count, props);
                    _memory[value] = record;
                    List<object?> items = new(list.Count);
                    for (int i = 0; i < list.Count; i++)
                    {
                        items.Add(list[i]);
                    }

                    int n = 0;
                    frame = new Frame(depth, items, v => props.Add(new KeyValuePair<string, SerializedValue>((n++).ToString(System.Globalization.CultureInfo.InvariantCulture), v)));
                    return record;
                }

            case ImageBitmap bitmap:
                {
                    // HTML, ImageBitmap serialization and transfer steps: neither a closed bitmap nor one with another origin's pixels may
                    // leave. One is not stored either.
                    if (!bitmap.Transferable || ForStorage)
                    {
                        throw Error("The ImageBitmap cannot be cloned");
                    }

                    bool moved = _transfer.Contains(bitmap);
                    return Remember(value, new SerializedImageBitmap(moved ? bitmap.Surface! : bitmap.Surface!.Clone(), moved));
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

    /// <summary>Deserializes one record. Containers are filled with an explicit work stack, so the depth of the record never uses the thread's stack.</summary>
    internal object? Deserialize(SerializedValue record)
    {
        object? root = Begin(record, out Frame? first);
        if (first is null)
        {
            return root;
        }

        List<Frame> stack = [first];
        while (stack.Count > 0)
        {
            Frame f = stack[^1];
            if (f.Next == f.Items.Count)
            {
                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            object? child = Begin(f.Items[f.Next++], out Frame? nested);
            f.Accept(child);
            if (nested is not null)
            {
                stack.Add(nested);
            }
        }

        return root;
    }

    /// <summary>One container being filled: the records still to rebuild, in order, and where each rebuilt value goes.</summary>
    private sealed class Frame(List<SerializedValue> items, Action<object?> accept)
    {
        internal List<SerializedValue> Items { get; } = items;

        internal int Next;

        internal void Accept(object? child) => accept(child);
    }

    /// <summary>Rebuilds a leaf, or creates a container, remembers it and returns the frame that fills it.</summary>
    private object? Begin(SerializedValue record, out Frame? frame)
    {
        frame = null;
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

            case SerializedImageBitmap image:
                return Remember(record, image.Receive());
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
                    List<SerializedValue> items = new(o.Properties.Count);
                    foreach (KeyValuePair<string, SerializedValue> kv in o.Properties)
                    {
                        items.Add(kv.Value);
                    }

                    int n = 0;
                    frame = new Frame(items, v => obj[o.Properties[n++].Key] = v);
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

                    List<SerializedValue> items = new(a.Properties.Count);
                    foreach (KeyValuePair<string, SerializedValue> kv in a.Properties)
                    {
                        items.Add(kv.Value);
                    }

                    int n = 0;
                    frame = new Frame(items, v =>
                    {
                        string key = a.Properties[n++].Key;
                        if (int.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index) && index < list.Count)
                        {
                            list[index] = v;
                        }
                    });
                    return list;
                }

            case SerializedMap m:
                {
                    Dictionary<object, object?> map = [];
                    _memory[record] = map;
                    List<SerializedValue> items = new(m.Entries.Count * 2);
                    foreach (KeyValuePair<SerializedValue, SerializedValue> kv in m.Entries)
                    {
                        items.Add(kv.Key);
                        items.Add(kv.Value);
                    }

                    object? pendingKey = null;
                    bool haveKey = false;
                    frame = new Frame(items, v =>
                    {
                        if (!haveKey)
                        {
                            pendingKey = v;
                            haveKey = true;
                        }
                        else
                        {
                            map[pendingKey ?? NullKey.Instance] = v;
                            haveKey = false;
                        }
                    });
                    return map;
                }

            case SerializedSet s:
                {
                    HashSet<object?> set = [];
                    _memory[record] = set;
                    frame = new Frame([.. s.Items], v => set.Add(v));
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
    internal static SerializedValue Serialize(object? value, IEnumerable<object>? transfer = null, IForeignCloneHost? host = null)
    {
        var serializer = new StructuredSerializer(host, transfer);
        SerializedValue record = serializer.Serialize(value);
        // Transferred bitmaps are detached once the whole value has serialized, whether or not it refers to them (§2.7.2).
        foreach (object t in serializer.TransferList)
        {
            if (t is ImageBitmap bitmap)
            {
                bitmap.Detach();
            }
        }

        return record;
    }

    /// <summary>StructuredDeserialize.</summary>
    internal static object? Deserialize(SerializedValue record, IForeignCloneHost? host = null, IReadOnlyDictionary<PortState, MessagePort>? ports = null) =>
        new StructuredDeserializer(host, ports).Deserialize(record);

    /// <summary><c>structuredClone(value, { transfer })</c>.</summary>
    internal static object? Clone(object? value, IEnumerable<object>? transfer = null, IForeignCloneHost? host = null) =>
        Deserialize(Serialize(value, transfer, host), host);
}
