using System;
using System.Buffers;
using System.Runtime.InteropServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Streams;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// Buffer sources between script and C# (Web IDL §3.2.25 "ArrayBuffer", "ArrayBufferView", "BufferSource"; ECMA-262 §25.1 and §23.2). The
/// bytes are reached through the script engine's buffer API, never through script.
/// </summary>
/// <remarks>
/// Arguments of an <c>ArrayBuffer</c>, <c>SharedArrayBuffer</c> or <c>DataView</c> type are a copy of the bytes at the moment of the call (Web IDL
/// "get a copy of the bytes held by the buffer source"). Arguments of a typed-array type, and buffer sources of a wide union (<see cref="ToView"/>),
/// alias the script's bytes so a member that fills its argument (<c>crypto.getRandomValues</c>, <c>encodeInto</c>) writes into the caller's
/// buffer; the memory is valid for the duration of the call and must not be kept. A detached buffer, and a view that is out of bounds, hold no
/// bytes (Web IDL "get a copy of the bytes held by the buffer source", step 2; ECMA-262 IsViewOutOfBounds): they read as empty and are never an error.
/// </remarks>
internal static class Buffers
{
    private static JsObject? Source(JsValue v) => v.AsObject is { } o && JsRealm.IsBufferSource(o) ? o : null;

    /// <summary>Whether the value is an <c>ArrayBuffer</c>, <c>SharedArrayBuffer</c>, typed array or <c>DataView</c>.</summary>
    public static bool IsBufferSource(WebRealm realm, JsValue v)
    {
        _ = realm;
        return Source(v) is not null;
    }

    private static bool HasBytes(JsObject o) =>
        !JsRealm.IsDetached(o) && (!(JsRealm.IsTypedArray(o) || JsRealm.IsDataView(o)) || !JsRealm.GetViewInfo(o).IsOutOfBounds);

    /// <summary>A copy of the bytes of a buffer source; false when the value is not one. Detached and out-of-bounds sources are empty.</summary>
    public static bool TryBytes(WebRealm realm, JsValue v, out byte[] bytes)
    {
        if (Source(v) is not { } o)
        {
            bytes = [];
            return false;
        }

        bytes = HasBytes(o) ? realm.Js.GetBytes(o).ToArray() : [];
        return true;
    }

    /// <summary>Converts a buffer source argument to a copy of its bytes.</summary>
    /// <exception cref="JsException">The value is not a buffer source: a <c>TypeError</c> naming the member and argument.</exception>
    public static Memory<byte> ToBytes(in Arg a, JsValue v) =>
        TryBytes(a.Realm, v, out byte[] bytes) ? bytes : throw a.Fail("an ArrayBuffer or ArrayBufferView", v);

    /// <summary>An <c>ArrayBuffer</c> argument: not a view and not shared (Web IDL §3.2.25 ArrayBuffer, step 2).</summary>
    public static Memory<byte> ToArrayBuffer(in Arg a, JsValue v) =>
        Source(v) is { } o && JsRealm.IsArrayBuffer(o) ? ToBytes(a, v) : throw a.Fail("an ArrayBuffer", v);

    /// <summary>A <c>SharedArrayBuffer</c> argument.</summary>
    public static Memory<byte> ToSharedArrayBuffer(in Arg a, JsValue v) =>
        Source(v) is { } o && JsRealm.IsSharedArrayBuffer(o) ? ToBytes(a, v) : throw a.Fail("a SharedArrayBuffer", v);

    /// <summary>A <c>DataView</c> argument.</summary>
    public static Memory<byte> ToDataView(in Arg a, JsValue v) =>
        Source(v) is { } o && JsRealm.IsDataView(o) ? ToBytes(a, v) : throw a.Fail("a DataView", v);

    /// <summary>
    /// A typed-array argument of one element type: the script's own bytes (an alias, no copy), as <see cref="Memory{T}"/> of the element type.
    /// A view of another element type, or anything else, is a <c>TypeError</c>.
    /// </summary>
    public static Memory<T> ToTyped<T>(in Arg a, JsValue v, JsTypedArrayKind kind) where T : unmanaged
    {
        if (Source(v) is not { } o || !JsRealm.IsTypedArray(o) || JsRealm.GetViewInfo(o).Kind != kind)
        {
            throw a.Fail("a " + kind, v);
        }

        if (!HasBytes(o))
        {
            return Memory<T>.Empty;
        }

        Memory<byte> bytes = a.Realm.Js.GetWritableMemory(o);
        if (typeof(T) == typeof(byte))
        {
            return (Memory<T>)(object)bytes;
        }

        return new ReinterpretedMemory<T>(bytes).Memory;
    }

    /// <summary>
    /// A buffer source inside a wide union (<c>object</c> in C#): a <see cref="ByteView"/> over the script's own array when the engine's block is an
    /// array, else over a copy. <see cref="ByteView.IsIntegerTypedArray"/> tells <c>getRandomValues</c> what the script passed.
    /// </summary>
    public static ByteView ToView(WebRealm realm, JsObject o)
    {
        var source = JsValue.FromObject(o);
        var info = JsRealm.IsTypedArray(o) || JsRealm.IsDataView(o) ? JsRealm.GetViewInfo(o) : default;
        bool integer = JsRealm.IsTypedArray(o) && info.Kind is not (JsTypedArrayKind.Float16Array or JsTypedArrayKind.Float32Array or JsTypedArrayKind.Float64Array);
        int elementSize = JsRealm.IsTypedArray(o) ? info.ElementSize : 1;
        JsTypedArrayKind? kind = JsRealm.IsTypedArray(o) ? info.Kind : JsRealm.IsDataView(o) ? null : JsTypedArrayKind.Uint8Array;
        if (!HasBytes(o))
        {
            return new ByteView([], 0, 0, elementSize) { Kind = kind, IsIntegerTypedArray = integer, Source = source };
        }

        Memory<byte> memory = realm.Js.GetWritableMemory(o);
        if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)memory, out ArraySegment<byte> seg) && seg.Array is { } array)
        {
            return new ByteView(array, seg.Offset, seg.Count, elementSize) { Kind = kind, IsIntegerTypedArray = integer, Source = source };
        }

        byte[] copy = memory.ToArray();
        return new ByteView(copy, 0, copy.Length, elementSize) { Kind = kind, IsIntegerTypedArray = integer, Source = source };
    }

    /// <summary>
    /// A byte stream's chunk as script reads it: a view of the chunk's kind, at the chunk's offset in a copy of its whole buffer, so a
    /// BYOB reader can go on using the buffer it handed over.
    /// </summary>
    public static JsValue FromChunk(WebRealm realm, Streams.ByteView chunk)
    {
        JsObject buffer = realm.Js.NewArrayBuffer(chunk.Buffer);
        return JsValue.FromObject(chunk.Kind is { } kind
            ? realm.Js.NewTypedArray(kind, buffer, chunk.ByteOffset, chunk.ByteLength / chunk.ElementSize)
            : realm.Js.NewDataView(buffer, chunk.ByteOffset, chunk.ByteLength));
    }

    /// <summary>Converts bytes to a new <c>ArrayBuffer</c> (or, when <paramref name="view"/> is set, a <c>Uint8Array</c> over one).</summary>
    public static JsValue FromBytes(WebRealm realm, ReadOnlyMemory<byte> bytes, bool view)
    {
        JsObject buffer = realm.Js.NewArrayBuffer(bytes.Span);
        return JsValue.FromObject(view ? realm.Js.NewTypedArray(JsTypedArrayKind.Uint8Array, buffer) : buffer);
    }

    private sealed record SharedView(WebRealm Realm, JsValue Value);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], SharedView> s_shared = new();

    /// <summary>Converts elements to a new typed array of <paramref name="kind"/>.</summary>
    public static JsValue FromTyped<T>(WebRealm realm, ReadOnlyMemory<T> elements, JsTypedArrayKind kind) where T : unmanaged
    {
        // HTML §4.12.5.1 ImageData.data is a live Uint8ClampedArray over the object's own pixels, and the same object every time: script writes
        // reach the C# side and back. A whole array is shared with the engine instead of copied; every other buffer result is a copy.
        if (typeof(T) == typeof(byte) && kind == JsTypedArrayKind.Uint8ClampedArray && MemoryMarshal.TryGetArray(elements, out ArraySegment<T> seg) && seg.Array is byte[] whole && seg.Offset == 0 && seg.Count == whole.Length)
        {
            if (s_shared.TryGetValue(whole, out SharedView? cached) && ReferenceEquals(cached.Realm, realm))
            {
                return cached.Value;
            }

            JsValue created = JsValue.FromObject(realm.Js.NewTypedArray(kind, realm.Js.NewArrayBuffer(whole)));
            s_shared.AddOrUpdate(whole, new SharedView(realm, created));
            return created;
        }

        // The span covers exactly elements.Length * sizeof(T) bytes of memory the caller handed us.
        ReadOnlySpan<byte> raw = MemoryMarshal.AsBytes(elements.Span);
        JsObject buffer = realm.Js.NewArrayBuffer(raw);
        return JsValue.FromObject(realm.Js.NewTypedArray(kind, buffer));
    }

    /// <summary>Memory of element type <typeparamref name="T"/> over the same bytes as a block of bytes.</summary>
    private sealed class ReinterpretedMemory<T> : MemoryManager<T> where T : unmanaged
    {
        private readonly Memory<byte> _bytes;

        public ReinterpretedMemory(Memory<byte> bytes) => _bytes = bytes;

        // Cast keeps within the same bytes: the length is the byte length divided by the element size, which a typed array always divides evenly.
        public override Span<T> GetSpan() => MemoryMarshal.Cast<byte, T>(_bytes.Span);

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
