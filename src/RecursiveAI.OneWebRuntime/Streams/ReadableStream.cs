using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Streams;

/// <summary>The states of a readable stream (Streams Standard §4.2).</summary>
internal enum ReadableState
{
    Readable,
    Closed,
    Errored,
}

/// <summary>
/// A view onto an ArrayBuffer for byte streams: the backing array, the window into it and the element size of the typed array it
/// stands for (1 for <c>Uint8Array</c> and <c>DataView</c>). Passing a view to a stream transfers the buffer to it.
/// </summary>
internal sealed class ByteView
{
    internal ByteView(byte[] buffer, int byteOffset, int byteLength, int elementSize = 1)
    {
        Buffer = buffer;
        ByteOffset = byteOffset;
        ByteLength = byteLength;
        ElementSize = elementSize;
    }

    /// <summary>The backing array; empty once the view is detached.</summary>
    internal byte[] Buffer { get; private set; }

    /// <summary>The start of the window; 0 once detached.</summary>
    internal int ByteOffset { get; private set; }

    /// <summary>The length of the window; 0 once detached.</summary>
    internal int ByteLength { get; private set; }

    /// <summary>
    /// Whether the buffer was transferred away (ECMA-262 DetachArrayBuffer). A .NET array cannot be detached, so a transfer marks the
    /// view instead: it reads as zero-length and a stream refuses it, as it would a detached buffer. A raw array the caller keeps is
    /// not affected; bindings detach the script's own ArrayBuffer.
    /// </summary>
    internal bool IsDetached { get; private set; }

    /// <summary>Marks the view detached (the buffer now belongs to whoever received it).</summary>
    internal void Detach()
    {
        Buffer = [];
        ByteOffset = 0;
        ByteLength = 0;
        IsDetached = true;
    }

    internal int ElementSize { get; }

    /// <summary>The kind of typed array the view is; null for a <c>DataView</c>.</summary>
    internal RecursiveAI.OneEcma.JsTypedArrayKind? Kind { get; init; } = RecursiveAI.OneEcma.JsTypedArrayKind.Uint8Array;

    /// <summary>False when script gave an <c>ArrayBuffer</c>, a <c>DataView</c> or a floating-point typed array (what <c>crypto.getRandomValues</c> refuses).</summary>
    internal bool IsIntegerTypedArray { get; init; } = true;

    /// <summary>The script object this view stands for, when it came from script, so a member that returns its argument returns that very object.</summary>
    internal RecursiveAI.OneEcma.JsValue? Source { get; init; }

    internal Memory<byte> Memory => Buffer.AsMemory(ByteOffset, ByteLength);

    /// <summary>
    /// Converts a value a caller gave as a view: a <see cref="ByteView"/>, a byte array or a <see cref="Memory{T}"/> over one. A
    /// <see cref="Memory{T}"/> that does not wrap an array cannot be transferred to a stream and is a TypeError.
    /// </summary>
    internal static ByteView From(object? value, string member)
    {
        switch (value)
        {
            case ByteView v:
                if (v.IsDetached)
                {
                    throw WebErrors.TypeError(member + ": the view's buffer is detached");
                }

                return v;
            case byte[] a:
                return new ByteView(a, 0, a.Length);
            case ArraySegment<byte> s when s.Array is not null:
                return new ByteView(s.Array, s.Offset, s.Count);
            case Memory<byte> m:
                // Bounded: TryGetArray returns the array and the window of this very Memory, nothing beyond it.
                if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)m, out ArraySegment<byte> seg) && seg.Array is not null)
                {
                    return new ByteView(seg.Array, seg.Offset, seg.Count);
                }

                break;
        }

        throw WebErrors.TypeError(member + ": the argument must be an ArrayBufferView over an ArrayBuffer");
    }
}

/// <summary>A read request (Streams Standard §4.2): what a reader does with the next chunk, with the close and with an error.</summary>
internal sealed class ReadRequest(Action<object?> chunk, Action close, Action<object?> error)
{
    internal Action<object?> ChunkSteps { get; } = chunk;

    internal Action CloseSteps { get; } = close;

    internal Action<object?> ErrorSteps { get; } = error;
}

/// <summary>A read-into request: like <see cref="ReadRequest"/> but the close steps get the (possibly empty) view.</summary>
internal sealed class ReadIntoRequest(Action<object?> chunk, Action<object?> close, Action<object?> error)
{
    internal Action<object?> ChunkSteps { get; } = chunk;

    internal Action<object?> CloseSteps { get; } = close;

    internal Action<object?> ErrorSteps { get; } = error;
}

/// <summary>The queue-with-sizes of the Streams Standard (§8.1).</summary>
internal sealed class SizedQueue
{
    private readonly LinkedList<(object? Value, double Size)> _items = new();

    internal double TotalSize { get; private set; }

    internal int Count => _items.Count;

    internal void Enqueue(object? value, double size)
    {
        if (double.IsNaN(size) || size < 0 || double.IsPositiveInfinity(size))
        {
            throw WebErrors.RangeError("The chunk size must be a finite, non-negative number");
        }

        _items.AddLast((value, size));
        TotalSize += size;
    }

    internal object? Dequeue()
    {
        (object? value, double size) = _items.First!.Value;
        _items.RemoveFirst();
        TotalSize = Math.Max(0, TotalSize - size);
        if (_items.Count == 0)
        {
            TotalSize = 0;
        }

        return value;
    }

    internal object? Peek() => _items.First!.Value.Value;

    internal void Reset()
    {
        _items.Clear();
        TotalSize = 0;
    }
}

/// <summary>Reads a script value into its generated dictionary type.</summary>
internal delegate T DictionaryReader<T>(in Bindings.Arg a, RecursiveAI.OneEcma.JsValue v);

/// <summary>Shared abstract operations: strategy extraction and conversions (Streams Standard §8).</summary>
internal static class StreamOps
{
    /// <summary>
    /// Converts the <c>object</c> argument of a stream constructor to its dictionary (Streams §5.2.3 step 2, §6.2.3 step 2, §7.2.3 step 2):
    /// a C# caller passes the dictionary itself, script passes the object, which is read here, after the strategy arguments were converted.
    /// </summary>
    internal static T? ToDictionary<T>(object? value, string member, string path, DictionaryReader<T> fromJs)
        where T : class
    {
        switch (value)
        {
            case null:
            case T:
                return value as T;
            case RecursiveAI.OneEcma.JsValue script when Hosting.ScriptingContext.Current is { } context:
                var arg = new Bindings.Arg(context.Realm, member, member, path);
                return fromJs(arg, script);
            case PlatformObject:
                return null;
            default:
                throw TypeError(member + ": the " + path + " must be an object");
        }
    }

    internal static double ExtractHighWaterMark(QueuingStrategy? strategy, double defaultHwm)
    {
        if (strategy?.HighWaterMark is null)
        {
            return defaultHwm;
        }

        double hwm = strategy.HighWaterMark.Value;
        if (double.IsNaN(hwm) || hwm < 0)
        {
            throw WebErrors.RangeError("The highWaterMark must be a non-negative number");
        }

        return hwm;
    }

    internal static Func<object?, double> ExtractSizeAlgorithm(QueuingStrategy? strategy)
    {
        QueuingStrategySize? size = strategy?.Size;
        return size is null ? static _ => 1 : chunk => size(chunk);
    }

    /// <summary>
    /// A promise resolved with a callback's result (ECMA-262 PromiseResolve): a promise or task is followed, a script promise or thenable is
    /// awaited through the realm's bridge, any other value fulfils at once.
    /// </summary>
    internal static StreamPromise PromiseResolve(object? value)
    {
        switch (value)
        {
            case null:
                return StreamPromise.Resolved();
            case StreamPromise promise:
                return promise;
            case Task task:
                return StreamPromise.FromTask(task);
            case RecursiveAI.OneEcma.JsValue script when Hosting.ScriptingContext.Current is { } context && script.IsObject:
                return StreamPromise.FromTask(context.Bridge.ToTask(context.Realm, script));
            default:
                return StreamPromise.Resolved(value);
        }
    }

    /// <summary>Starts a user callback result as a promise; a thrown exception becomes a rejected promise.</summary>
    internal static StreamPromise PromiseCall(Func<object?> call)
    {
        try
        {
            return StreamPromise.FromTask(call() as Task ?? Task.CompletedTask);
        }
        catch (Exception e)
        {
            return StreamPromise.Rejected(e);
        }
    }

    /// <summary>Unwraps a rejection reason into an exception for a faulted task.</summary>
    internal static Exception AsException(object? reason) => reason as Exception ?? new StreamRejectedException(reason);

    internal static Exception TypeError(string message) => WebErrors.TypeError(message);
}

/// <summary>Behaviour of <c>ReadableStream</c> (Streams Standard §4).</summary>
public partial class ReadableStream
{
    internal ReadableState State;
    internal object? StoredError;
    internal bool Disturbed;
    internal object? Reader;
    internal IReadableController? Controller;

    private partial void Construct(object? underlyingSource, QueuingStrategy? strategy)
    {
        UnderlyingSource? source = StreamOps.ToDictionary(underlyingSource, "ReadableStream constructor", "underlyingSource", UnderlyingSourceJs.FromJs);

        InitializeReadableStream(this);
        if (source?.Type == ReadableStreamType.Bytes)
        {
            if (strategy?.Size is not null)
            {
                throw WebErrors.RangeError("ReadableStream: a byte stream does not take a size function");
            }

            double hwm = StreamOps.ExtractHighWaterMark(strategy, 0);
            ReadableByteStreamController.SetUpFromUnderlyingSource(this, source, hwm);
        }
        else
        {
            double hwm = StreamOps.ExtractHighWaterMark(strategy, 1);
            Func<object?, double> size = StreamOps.ExtractSizeAlgorithm(strategy);
            ReadableStreamDefaultController.SetUpFromUnderlyingSource(this, source, hwm, size);
        }
    }

    internal static void InitializeReadableStream(ReadableStream stream)
    {
        stream.State = ReadableState.Readable;
        stream.Reader = null;
        stream.StoredError = null;
        stream.Disturbed = false;
    }

    /// <summary>Creates a stream over algorithms (CreateReadableStream, §4.2): the internal factory other APIs use.</summary>
    internal static ReadableStream Create(Func<object?> start, Func<StreamPromise> pull, Func<object?, StreamPromise> cancel, double hwm = 1, Func<object?, double>? size = null)
    {
        ReadableStream stream = new(default(InheritanceToken));
        InitializeReadableStream(stream);
        ReadableStreamDefaultController controller = new(true);
        ReadableStreamDefaultController.SetUp(stream, controller, start, pull, cancel, hwm, size ?? (static _ => 1));
        return stream;
    }

    /// <summary>Creates a byte stream over algorithms (CreateReadableByteStream).</summary>
    internal static ReadableStream CreateByte(Func<object?> start, Func<StreamPromise> pull, Func<object?, StreamPromise> cancel, int? autoAllocateChunkSize = null)
    {
        ReadableStream stream = new(default(InheritanceToken));
        InitializeReadableStream(stream);
        ReadableByteStreamController controller = new(true);
        ReadableByteStreamController.SetUp(stream, controller, start, pull, cancel, 0, autoAllocateChunkSize);
        return stream;
    }

    /// <summary>Whether the stream is locked to a reader.</summary>
    public virtual partial bool Locked => Reader is not null;

    /// <summary>Cancels the stream, signalling the underlying source that the consumer has lost interest.</summary>
    public virtual partial Task Cancel(object? reason) => Microtasks.Call(() =>
    {
        if (Locked)
        {
            return Task.FromException(StreamOps.TypeError("ReadableStream.Cancel: the stream is locked"));
        }

        return CancelStream(this, reason).ToVoidTask();
    });

    /// <summary>Gets a default reader, or a BYOB reader with <c>mode: "byob"</c>.</summary>
    public virtual partial Union<ReadableStreamDefaultReader, ReadableStreamBYOBReader> GetReader(ReadableStreamGetReaderOptions? options)
    {
        if (options?.Mode is null)
        {
            return new Union<ReadableStreamDefaultReader, ReadableStreamBYOBReader>(new ReadableStreamDefaultReader(this));
        }

        return new Union<ReadableStreamDefaultReader, ReadableStreamBYOBReader>(new ReadableStreamBYOBReader(this));
    }

    /// <summary>Pipes this stream through a transform pair and returns the readable side.</summary>
    public virtual partial ReadableStream PipeThrough(ReadableWritablePair transform, StreamPipeOptions? options)
    {
        if (Locked)
        {
            throw StreamOps.TypeError("ReadableStream.PipeThrough: the source stream is locked");
        }

        if (transform.Writable.Locked)
        {
            throw StreamOps.TypeError("ReadableStream.PipeThrough: the destination stream is locked");
        }

        StreamPromise promise = Microtasks.Call(() => PipeTo(this, transform.Writable, options?.PreventClose ?? false, options?.PreventAbort ?? false, options?.PreventCancel ?? false, options?.Signal));
        promise.MarkAsHandled();
        return transform.Readable;
    }

    /// <summary>Pipes this stream to a writable stream.</summary>
    public virtual partial Task PipeTo(WritableStream destination, StreamPipeOptions? options)
    {
        if (Locked)
        {
            return Task.FromException(StreamOps.TypeError("ReadableStream.PipeTo: the source stream is locked"));
        }

        if (destination.Locked)
        {
            return Task.FromException(StreamOps.TypeError("ReadableStream.PipeTo: the destination stream is locked"));
        }

        return Microtasks.Call(() => PipeTo(this, destination, options?.PreventClose ?? false, options?.PreventAbort ?? false, options?.PreventCancel ?? false, options?.Signal).ToVoidTask());
    }

    /// <summary>Splits the stream in two branches that each receive every chunk.</summary>
    public virtual partial IReadOnlyList<ReadableStream> Tee()
    {
        if (Locked)
        {
            throw StreamOps.TypeError("ReadableStream.Tee: the stream is locked");
        }

        return Microtasks.Call(() => Controller is ReadableByteStreamController ? TeeByte(this) : TeeDefault(this, false));
    }

    /// <summary>Iterates the chunks (<c>values()</c>); disposing the enumerator cancels the stream unless prevented.</summary>
    public virtual partial IAsyncEnumerator<object?> GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken) => Iterate(false, cancellationToken);

    /// <summary>Iterates with options (<c>values({ preventCancel })</c>).</summary>
    public IAsyncEnumerator<object?> Values(ReadableStreamIteratorOptions? options) => Iterate(options?.PreventCancel ?? false, default);

    private async IAsyncEnumerator<object?> Iterate(bool preventCancel, System.Threading.CancellationToken ct)
    {
        ReadableStreamDefaultReader reader = new(this);
        bool finished = false;
        try
        {
            while (true)
            {
                ReadableStreamReadResult result = await reader.Read().WaitAsync(ct).ConfigureAwait(false);
                if (result.Done == true)
                {
                    finished = true;
                    yield break;
                }

                yield return result.Value;
            }
        }
        finally
        {
            if (!finished && !preventCancel && State == ReadableState.Readable)
            {
                await Microtasks.Call(() => ReleaseAndCancel(reader)).ConfigureAwait(false);
            }

            if (this.Reader == reader)
            {
                reader.ReleaseLock();
            }
        }
    }

    private Task ReleaseAndCancel(ReadableStreamDefaultReader reader)
    {
        StreamPromise p = CancelStream(this, null);
        return p.ToVoidTask();
    }

    /// <summary>Creates a stream from an async enumerable (<c>ReadableStream.from</c>, §4.2.4 "ReadableStreamFromIterable").</summary>
    public static partial ReadableStream From(IAsyncEnumerable<object?> asyncIterable)
    {
        IAsyncEnumerator<object?> enumerator = asyncIterable.GetAsyncEnumerator();
        ReadableStream? stream = null;
        stream = Create(
            static () => null,
            () => StreamPromise.FromTask(PullFromIterator(stream!, enumerator)),
            reason => StreamPromise.FromTask(CancelIterator(enumerator)),
            0);
        return stream;
    }

    private static async Task PullFromIterator(ReadableStream stream, IAsyncEnumerator<object?> enumerator)
    {
        bool has = await enumerator.MoveNextAsync().ConfigureAwait(false);
        var controller = (ReadableStreamDefaultController)stream.Controller!;
        if (!has)
        {
            ReadableStreamDefaultController.Close(controller);
        }
        else
        {
            ReadableStreamDefaultController.Enqueue(controller, enumerator.Current);
        }
    }

    private static async Task CancelIterator(IAsyncEnumerator<object?> enumerator) => await enumerator.DisposeAsync().ConfigureAwait(false);

    // ---- abstract operations (§4.2) ----

    internal static StreamPromise CancelStream(ReadableStream stream, object? reason)
    {
        stream.Disturbed = true;
        if (stream.State == ReadableState.Closed)
        {
            return StreamPromise.Resolved();
        }

        if (stream.State == ReadableState.Errored)
        {
            return StreamPromise.Rejected(stream.StoredError);
        }

        CloseStream(stream);
        if (stream.Reader is ReadableStreamBYOBReader byob)
        {
            List<ReadIntoRequest> requests = byob.ReadIntoRequests;
            byob.ReadIntoRequests = [];
            foreach (ReadIntoRequest r in requests)
            {
                r.CloseSteps(null);
            }
        }

        StreamPromise sourceCancel = stream.Controller!.CancelSteps(reason);
        return sourceCancel.Then(static _ => null);
    }

    internal static void CloseStream(ReadableStream stream)
    {
        stream.State = ReadableState.Closed;
        object? reader = stream.Reader;
        if (reader is null)
        {
            return;
        }

        if (reader is ReadableStreamDefaultReader def)
        {
            def.ClosedPromise.Resolve(null);
            List<ReadRequest> requests = def.ReadRequests;
            def.ReadRequests = [];
            foreach (ReadRequest r in requests)
            {
                r.CloseSteps();
            }
        }
        else
        {
            ((ReadableStreamBYOBReader)reader).ClosedPromise.Resolve(null);
        }
    }

    internal static void ErrorStream(ReadableStream stream, object? e)
    {
        stream.State = ReadableState.Errored;
        stream.StoredError = e;
        object? reader = stream.Reader;
        if (reader is null)
        {
            return;
        }

        if (reader is ReadableStreamDefaultReader def)
        {
            def.ClosedPromise.Reject(e);
            def.ClosedPromise.MarkAsHandled();
            List<ReadRequest> requests = def.ReadRequests;
            def.ReadRequests = [];
            foreach (ReadRequest r in requests)
            {
                r.ErrorSteps(e);
            }
        }
        else
        {
            ReadableStreamBYOBReader byob = (ReadableStreamBYOBReader)reader;
            byob.ClosedPromise.Reject(e);
            byob.ClosedPromise.MarkAsHandled();
            List<ReadIntoRequest> requests = byob.ReadIntoRequests;
            byob.ReadIntoRequests = [];
            foreach (ReadIntoRequest r in requests)
            {
                r.ErrorSteps(e);
            }
        }
    }

    internal static void FulfillReadRequest(ReadableStream stream, object? chunk, bool done)
    {
        ReadableStreamDefaultReader reader = (ReadableStreamDefaultReader)stream.Reader!;
        ReadRequest request = reader.ReadRequests[0];
        reader.ReadRequests.RemoveAt(0);
        if (done)
        {
            request.CloseSteps();
        }
        else
        {
            request.ChunkSteps(chunk);
        }
    }

    internal static void FulfillReadIntoRequest(ReadableStream stream, object? chunk, bool done)
    {
        ReadableStreamBYOBReader reader = (ReadableStreamBYOBReader)stream.Reader!;
        ReadIntoRequest request = reader.ReadIntoRequests[0];
        reader.ReadIntoRequests.RemoveAt(0);
        if (done)
        {
            request.CloseSteps(chunk);
        }
        else
        {
            request.ChunkSteps(chunk);
        }
    }

    internal static int NumReadRequests(ReadableStream stream) => stream.Reader is ReadableStreamDefaultReader r ? r.ReadRequests.Count : 0;

    internal static int NumReadIntoRequests(ReadableStream stream) => stream.Reader is ReadableStreamBYOBReader r ? r.ReadIntoRequests.Count : 0;

    internal static bool HasDefaultReader(ReadableStream stream) => stream.Reader is ReadableStreamDefaultReader;

    internal static bool HasBYOBReader(ReadableStream stream) => stream.Reader is ReadableStreamBYOBReader;

    // C# reads a byte chunk as Memory<byte>; script gets the view it stands for, found again through the boxed memory.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ByteView> s_chunkViews = new();

    internal static bool TryGetView(object chunk, out ByteView? view) => s_chunkViews.TryGetValue(chunk, out view);

    internal static ReadableStreamReadResult MakeResult(object? value, bool done)
    {
        if (value is ByteView v)
        {
            value = v.Memory;
            s_chunkViews.Add(value, v);
        }

        return new() { Value = value, Done = done };
    }
}
