using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Streams;

/// <summary>A pull-into descriptor (Streams Standard §4.7): a buffer being filled for a reader.</summary>
internal sealed class PullIntoDescriptor
{
    internal byte[] Buffer = [];
    internal int BufferByteLength;
    internal int ByteOffset;
    internal int ByteLength;
    internal int BytesFilled;
    internal int MinimumFill;
    internal int ElementSize;
    internal RecursiveAI.OneEcma.JsTypedArrayKind? Kind = RecursiveAI.OneEcma.JsTypedArrayKind.Uint8Array;
    internal string ReaderType = "default";
}

/// <summary>Behaviour of <c>ReadableByteStreamController</c> (Streams Standard §4.7).</summary>
public partial class ReadableByteStreamController : IReadableController
{
    private sealed class QueueEntry(byte[] buffer, int byteOffset, int byteLength)
    {
        internal byte[] Buffer = buffer;
        internal int ByteOffset = byteOffset;
        internal int ByteLength = byteLength;
    }

    private ReadableStream _stream = null!;
    private readonly List<QueueEntry> _queue = [];
    private long _queueTotalSize;
    private bool _closeRequested;
    private bool _pullAgain;
    private bool _pulling;
    private bool _started;
    private double _strategyHwm;
    private int? _autoAllocateChunkSize;
    private ReadableStreamBYOBRequest? _byobRequest;
    private Func<StreamPromise>? _pull;
    private Func<object?, StreamPromise>? _cancel;
    private List<PullIntoDescriptor> _pendingPullIntos = [];

    internal ReadableByteStreamController(bool internalOnly)
        : this()
    {
        _ = internalOnly;
    }

    internal List<PullIntoDescriptor> PendingPullIntos => _pendingPullIntos;

    /// <summary>The pending BYOB request, or null.</summary>
    public virtual partial ReadableStreamBYOBRequest? ByobRequest => GetBYOBRequest(this);

    /// <summary>The desired size to fill the queue.</summary>
    public virtual partial double? DesiredSize => GetDesiredSize(this);

    /// <summary>Closes the stream once the queue is drained.</summary>
    public virtual partial void Close()
    {
        if (_closeRequested)
        {
            throw StreamOps.TypeError("ReadableByteStreamController.Close: the stream has already been requested to close");
        }

        if (_stream.State != ReadableState.Readable)
        {
            throw StreamOps.TypeError("ReadableByteStreamController.Close: the stream is not readable");
        }

        Microtasks.Call(() => Close(this));
    }

    /// <summary>Enqueues a chunk (a view whose buffer is transferred).</summary>
    public virtual partial void Enqueue(object chunk)
    {
        ByteView view = ByteView.From(chunk, "ReadableByteStreamController.Enqueue");
        if (view.ByteLength == 0)
        {
            throw StreamOps.TypeError("ReadableByteStreamController.Enqueue: the chunk must have a non-zero byteLength");
        }

        if (view.Buffer.Length == 0)
        {
            throw StreamOps.TypeError("ReadableByteStreamController.Enqueue: the chunk's buffer must have a non-zero byteLength");
        }

        if (_closeRequested)
        {
            throw StreamOps.TypeError("ReadableByteStreamController.Enqueue: the stream is closed or draining");
        }

        if (_stream.State != ReadableState.Readable)
        {
            throw StreamOps.TypeError("ReadableByteStreamController.Enqueue: the stream is not readable");
        }

        Microtasks.Call(() => Enqueue(this, view));
    }

    /// <summary>Errors the stream.</summary>
    public virtual partial void Error(object? e) => Microtasks.Call(() => ErrorController(this, e));

    internal static double? GetDesiredSize(ReadableByteStreamController c) => c._stream.State switch
    {
        ReadableState.Errored => null,
        ReadableState.Closed => 0,
        _ => c._strategyHwm - c._queueTotalSize,
    };

    private static bool ShouldCallPull(ReadableByteStreamController c)
    {
        ReadableStream stream = c._stream;
        if (stream.State != ReadableState.Readable || c._closeRequested || !c._started)
        {
            return false;
        }

        if (ReadableStream.HasDefaultReader(stream) && ReadableStream.NumReadRequests(stream) > 0)
        {
            return true;
        }

        if (ReadableStream.HasBYOBReader(stream) && ReadableStream.NumReadIntoRequests(stream) > 0)
        {
            return true;
        }

        return GetDesiredSize(c) > 0;
    }

    private static void CallPullIfNeeded(ReadableByteStreamController c)
    {
        if (!ShouldCallPull(c))
        {
            return;
        }

        if (c._pulling)
        {
            c._pullAgain = true;
            return;
        }

        c._pulling = true;
        StreamPromise pullPromise = c._pull!();
        pullPromise.UponFulfillment(_ =>
        {
            c._pulling = false;
            if (c._pullAgain)
            {
                c._pullAgain = false;
                CallPullIfNeeded(c);
            }
        });
        pullPromise.UponRejection(e => ErrorController(c, e));
    }

    private static void ClearAlgorithms(ReadableByteStreamController c)
    {
        c._pull = null;
        c._cancel = null;
    }

    private static void ClearPendingPullIntos(ReadableByteStreamController c)
    {
        InvalidateBYOBRequest(c);
        c._pendingPullIntos = [];
    }

    private static void ResetQueue(ReadableByteStreamController c)
    {
        c._queue.Clear();
        c._queueTotalSize = 0;
    }

    internal static void Close(ReadableByteStreamController c)
    {
        ReadableStream stream = c._stream;
        if (c._closeRequested || stream.State != ReadableState.Readable)
        {
            return;
        }

        if (c._queueTotalSize > 0)
        {
            c._closeRequested = true;
            return;
        }

        if (c._pendingPullIntos.Count > 0)
        {
            PullIntoDescriptor first = c._pendingPullIntos[0];
            if (first.BytesFilled % first.ElementSize != 0)
            {
                Exception e = StreamOps.TypeError("ReadableByteStreamController: the stream was closed with a partial element in the pending read");
                ErrorController(c, e);
                throw e;
            }
        }

        ClearAlgorithms(c);
        ReadableStream.CloseStream(stream);
    }

    internal static void ErrorController(ReadableByteStreamController c, object? e)
    {
        if (c._stream.State != ReadableState.Readable)
        {
            return;
        }

        ClearPendingPullIntos(c);
        ResetQueue(c);
        ClearAlgorithms(c);
        ReadableStream.ErrorStream(c._stream, e);
    }

    internal static void Enqueue(ReadableByteStreamController c, ByteView chunk)
    {
        ReadableStream stream = c._stream;
        if (c._closeRequested || stream.State != ReadableState.Readable)
        {
            return;
        }

        // §4.9.4 ReadableByteStreamControllerEnqueue step 8: TransferArrayBuffer(buffer).
        byte[] transferred = chunk.Buffer;
        int chunkOffset = chunk.ByteOffset;
        int chunkLength = chunk.ByteLength;
        chunk.Detach();
        if (c._pendingPullIntos.Count > 0)
        {
            PullIntoDescriptor firstPending = c._pendingPullIntos[0];
            InvalidateBYOBRequest(c);
            if (firstPending.ReaderType == "none")
            {
                EnqueueDetachedPullIntoToQueue(c, firstPending);
            }
        }

        if (ReadableStream.HasDefaultReader(stream))
        {
            ProcessReadRequestsUsingQueue(c);
            if (ReadableStream.NumReadRequests(stream) == 0)
            {
                EnqueueChunkToQueue(c, transferred, chunkOffset, chunkLength);
            }
            else
            {
                if (c._pendingPullIntos.Count > 0)
                {
                    ShiftPendingPullInto(c);
                }

                ReadableStream.FulfillReadRequest(stream, new ByteView(transferred, chunkOffset, chunkLength), false);
            }
        }
        else if (ReadableStream.HasBYOBReader(stream))
        {
            EnqueueChunkToQueue(c, transferred, chunkOffset, chunkLength);
            ProcessPullIntoDescriptorsUsingQueue(c);
        }
        else
        {
            EnqueueChunkToQueue(c, transferred, chunkOffset, chunkLength);
        }

        CallPullIfNeeded(c);
    }

    private static void EnqueueChunkToQueue(ReadableByteStreamController c, byte[] buffer, int byteOffset, int byteLength)
    {
        c._queue.Add(new QueueEntry(buffer, byteOffset, byteLength));
        c._queueTotalSize += byteLength;
    }

    private static void EnqueueClonedChunkToQueue(ReadableByteStreamController c, byte[] buffer, int byteOffset, int byteLength)
    {
        byte[] clone = new byte[byteLength];
        Array.Copy(buffer, byteOffset, clone, 0, byteLength);
        EnqueueChunkToQueue(c, clone, 0, byteLength);
    }

    private static void EnqueueDetachedPullIntoToQueue(ReadableByteStreamController c, PullIntoDescriptor descriptor)
    {
        if (descriptor.BytesFilled > 0)
        {
            EnqueueClonedChunkToQueue(c, descriptor.Buffer, descriptor.ByteOffset, descriptor.BytesFilled);
        }

        ShiftPendingPullInto(c);
    }

    private static bool FillPullIntoDescriptorFromQueue(ReadableByteStreamController c, PullIntoDescriptor descriptor)
    {
        int maxBytesToCopy = (int)Math.Min(c._queueTotalSize, descriptor.ByteLength - descriptor.BytesFilled);
        int maxBytesFilled = descriptor.BytesFilled + maxBytesToCopy;
        int totalBytesToCopyRemaining = maxBytesToCopy;
        bool ready = false;
        int remainderBytes = maxBytesFilled % descriptor.ElementSize;
        int maxAlignedBytes = maxBytesFilled - remainderBytes;
        if (maxAlignedBytes >= descriptor.MinimumFill)
        {
            totalBytesToCopyRemaining = maxAlignedBytes - descriptor.BytesFilled;
            ready = true;
        }

        while (totalBytesToCopyRemaining > 0)
        {
            QueueEntry head = c._queue[0];
            int bytesToCopy = Math.Min(totalBytesToCopyRemaining, head.ByteLength);
            int destStart = descriptor.ByteOffset + descriptor.BytesFilled;
            Array.Copy(head.Buffer, head.ByteOffset, descriptor.Buffer, destStart, bytesToCopy);
            if (head.ByteLength == bytesToCopy)
            {
                c._queue.RemoveAt(0);
            }
            else
            {
                head.ByteOffset += bytesToCopy;
                head.ByteLength -= bytesToCopy;
            }

            c._queueTotalSize -= bytesToCopy;
            InvalidateBYOBRequest(c);
            descriptor.BytesFilled += bytesToCopy;
            totalBytesToCopyRemaining -= bytesToCopy;
        }

        return ready;
    }

    private static void ProcessPullIntoDescriptorsUsingQueue(ReadableByteStreamController c)
    {
        while (c._pendingPullIntos.Count > 0)
        {
            if (c._queueTotalSize == 0)
            {
                return;
            }

            PullIntoDescriptor descriptor = c._pendingPullIntos[0];
            if (FillPullIntoDescriptorFromQueue(c, descriptor))
            {
                ShiftPendingPullInto(c);
                CommitPullIntoDescriptor(c._stream, descriptor);
            }
        }
    }

    private static void ProcessReadRequestsUsingQueue(ReadableByteStreamController c)
    {
        ReadableStreamDefaultReader reader = (ReadableStreamDefaultReader)c._stream.Reader!;
        while (reader.ReadRequests.Count > 0)
        {
            if (c._queueTotalSize == 0)
            {
                return;
            }

            ReadRequest request = reader.ReadRequests[0];
            reader.ReadRequests.RemoveAt(0);
            FillReadRequestFromQueue(c, request);
        }
    }

    private static void FillReadRequestFromQueue(ReadableByteStreamController c, ReadRequest request)
    {
        QueueEntry entry = c._queue[0];
        c._queue.RemoveAt(0);
        c._queueTotalSize -= entry.ByteLength;
        HandleQueueDrain(c);
        request.ChunkSteps(new ByteView(entry.Buffer, entry.ByteOffset, entry.ByteLength));
    }

    private static void HandleQueueDrain(ReadableByteStreamController c)
    {
        if (c._queueTotalSize == 0 && c._closeRequested)
        {
            ClearAlgorithms(c);
            ReadableStream.CloseStream(c._stream);
        }
        else
        {
            CallPullIfNeeded(c);
        }
    }

    private static PullIntoDescriptor ShiftPendingPullInto(ReadableByteStreamController c)
    {
        PullIntoDescriptor d = c._pendingPullIntos[0];
        c._pendingPullIntos.RemoveAt(0);
        return d;
    }

    private static void CommitPullIntoDescriptor(ReadableStream stream, PullIntoDescriptor descriptor)
    {
        bool done = stream.State == ReadableState.Closed;
        ByteView filled = ConvertPullIntoDescriptor(descriptor);
        if (descriptor.ReaderType == "default")
        {
            ReadableStream.FulfillReadRequest(stream, filled, done);
        }
        else
        {
            ReadableStream.FulfillReadIntoRequest(stream, filled, done);
        }
    }

    private static ByteView ConvertPullIntoDescriptor(PullIntoDescriptor d) =>
        new(d.Buffer, d.ByteOffset, d.BytesFilled, d.ElementSize) { Kind = d.Kind };

    internal static void PullInto(ReadableByteStreamController c, ByteView view, int min, ReadIntoRequest request)
    {
        ReadableStream stream = c._stream;
        int elementSize = view.ElementSize;
        PullIntoDescriptor descriptor = new()
        {
            Buffer = view.Buffer,
            BufferByteLength = view.Buffer.Length,
            ByteOffset = view.ByteOffset,
            ByteLength = view.ByteLength,
            BytesFilled = 0,
            MinimumFill = min * elementSize,
            ElementSize = elementSize,
            Kind = view.Kind,
            ReaderType = "byob",
        };

        // §4.9.4 ReadableByteStreamControllerPullInto step 11: the view's buffer is transferred to the descriptor.
        view.Detach();
        if (c._pendingPullIntos.Count > 0)
        {
            c._pendingPullIntos.Add(descriptor);
            ((ReadableStreamBYOBReader)stream.Reader!).ReadIntoRequests.Add(request);
            return;
        }

        if (stream.State == ReadableState.Closed)
        {
            request.CloseSteps(new ByteView(descriptor.Buffer, descriptor.ByteOffset, 0, elementSize) { Kind = descriptor.Kind });
            return;
        }

        if (c._queueTotalSize > 0)
        {
            if (FillPullIntoDescriptorFromQueue(c, descriptor))
            {
                ByteView filled = ConvertPullIntoDescriptor(descriptor);
                HandleQueueDrain(c);
                request.ChunkSteps(filled);
                return;
            }

            if (c._closeRequested)
            {
                Exception e = StreamOps.TypeError("ReadableByteStreamController: the stream was closed with a partial element pending");
                ErrorController(c, e);
                request.ErrorSteps(e);
                return;
            }
        }

        c._pendingPullIntos.Add(descriptor);
        ((ReadableStreamBYOBReader)stream.Reader!).ReadIntoRequests.Add(request);
        CallPullIfNeeded(c);
    }

    private static void RespondInClosedState(ReadableByteStreamController c, PullIntoDescriptor descriptor)
    {
        if (descriptor.ReaderType == "none")
        {
            ShiftPendingPullInto(c);
        }

        ReadableStream stream = c._stream;
        if (ReadableStream.HasBYOBReader(stream))
        {
            while (ReadableStream.NumReadIntoRequests(stream) > 0)
            {
                CommitPullIntoDescriptor(stream, ShiftPendingPullInto(c));
            }
        }
    }

    private static void RespondInReadableState(ReadableByteStreamController c, int bytesWritten, PullIntoDescriptor descriptor)
    {
        InvalidateBYOBRequest(c);
        descriptor.BytesFilled += bytesWritten;
        if (descriptor.ReaderType == "none")
        {
            EnqueueDetachedPullIntoToQueue(c, descriptor);
            ProcessPullIntoDescriptorsUsingQueue(c);
            return;
        }

        if (descriptor.BytesFilled < descriptor.MinimumFill)
        {
            return;
        }

        ShiftPendingPullInto(c);
        int remainderSize = descriptor.BytesFilled % descriptor.ElementSize;
        if (remainderSize > 0)
        {
            int end = descriptor.ByteOffset + descriptor.BytesFilled;
            EnqueueClonedChunkToQueue(c, descriptor.Buffer, end - remainderSize, remainderSize);
        }

        descriptor.BytesFilled -= remainderSize;
        CommitPullIntoDescriptor(c._stream, descriptor);
        ProcessPullIntoDescriptorsUsingQueue(c);
    }

    private static void RespondInternal(ReadableByteStreamController c, int bytesWritten)
    {
        PullIntoDescriptor descriptor = c._pendingPullIntos[0];
        InvalidateBYOBRequest(c);
        if (c._stream.State == ReadableState.Closed)
        {
            RespondInClosedState(c, descriptor);
        }
        else
        {
            RespondInReadableState(c, bytesWritten, descriptor);
        }

        CallPullIfNeeded(c);
    }

    internal static void Respond(ReadableByteStreamController c, int bytesWritten)
    {
        PullIntoDescriptor first = c._pendingPullIntos[0];
        if (c._stream.State == ReadableState.Closed)
        {
            if (bytesWritten != 0)
            {
                throw StreamOps.TypeError("ReadableStreamBYOBRequest.Respond: bytesWritten must be 0 when the stream is closed");
            }
        }
        else
        {
            if (bytesWritten == 0)
            {
                throw StreamOps.TypeError("ReadableStreamBYOBRequest.Respond: bytesWritten must be greater than 0 when the stream is readable");
            }

            if (first.BytesFilled + bytesWritten > first.ByteLength)
            {
                throw WebErrors.RangeError("ReadableStreamBYOBRequest.Respond: bytesWritten exceeds the view's length");
            }
        }

        RespondInternal(c, bytesWritten);
    }

    internal static void RespondWithNewView(ReadableByteStreamController c, ByteView view)
    {
        PullIntoDescriptor first = c._pendingPullIntos[0];
        if (c._stream.State == ReadableState.Closed)
        {
            if (view.ByteLength != 0)
            {
                throw StreamOps.TypeError("ReadableStreamBYOBRequest.RespondWithNewView: the view must be empty when the stream is closed");
            }
        }
        else if (view.ByteLength == 0)
        {
            throw StreamOps.TypeError("ReadableStreamBYOBRequest.RespondWithNewView: the view must not be empty when the stream is readable");
        }

        if (first.ByteOffset + first.BytesFilled != view.ByteOffset)
        {
            throw WebErrors.RangeError("ReadableStreamBYOBRequest.RespondWithNewView: the view does not continue where the last fill ended");
        }

        if (first.BufferByteLength != view.Buffer.Length)
        {
            throw WebErrors.RangeError("ReadableStreamBYOBRequest.RespondWithNewView: the view's buffer has a different length");
        }

        if (first.BytesFilled + view.ByteLength > first.ByteLength)
        {
            throw WebErrors.RangeError("ReadableStreamBYOBRequest.RespondWithNewView: the view is longer than the request");
        }

        int viewByteLength = view.ByteLength;
        first.Buffer = view.Buffer;
        RespondInternal(c, viewByteLength);
    }

    internal static ReadableStreamBYOBRequest? GetBYOBRequest(ReadableByteStreamController c)
    {
        if (c._byobRequest is null && c._pendingPullIntos.Count > 0)
        {
            PullIntoDescriptor first = c._pendingPullIntos[0];
            ByteView view = new(first.Buffer, first.ByteOffset + first.BytesFilled, first.ByteLength - first.BytesFilled);
            c._byobRequest = new ReadableStreamBYOBRequest(c, view);
        }

        return c._byobRequest;
    }

    internal static void InvalidateBYOBRequest(ReadableByteStreamController c)
    {
        if (c._byobRequest is null)
        {
            return;
        }

        c._byobRequest.Invalidate();
        c._byobRequest = null;
    }

    /// <summary>SetUpReadableByteStreamController (§4.7).</summary>
    internal static void SetUp(
        ReadableStream stream,
        ReadableByteStreamController controller,
        Func<object?> start,
        Func<StreamPromise> pull,
        Func<object?, StreamPromise> cancel,
        double hwm,
        int? autoAllocateChunkSize)
    {
        controller._stream = stream;
        controller._pullAgain = controller._pulling = false;
        controller._byobRequest = null;
        ResetQueue(controller);
        controller._closeRequested = controller._started = false;
        controller._strategyHwm = hwm;
        controller._pull = pull;
        controller._cancel = cancel;
        controller._autoAllocateChunkSize = autoAllocateChunkSize;
        controller._pendingPullIntos = [];
        stream.Controller = controller;
        // The start algorithm's exception is not caught: the constructor throws it (Streams §4.5 SetUpReadableStreamDefaultController step 12).
        StreamPromise startPromise = StreamOps.PromiseResolve(start());

        startPromise.UponFulfillment(_ =>
        {
            controller._started = true;
            CallPullIfNeeded(controller);
        });
        startPromise.UponRejection(e => ErrorController(controller, e));
    }

    internal static void SetUpFromUnderlyingSource(ReadableStream stream, UnderlyingSource source, double hwm)
    {
        int? autoAllocate = null;
        if (source.AutoAllocateChunkSize is not null)
        {
            if (source.AutoAllocateChunkSize.Value == 0)
            {
                throw StreamOps.TypeError("ReadableStream: autoAllocateChunkSize must be greater than 0");
            }

            if (source.AutoAllocateChunkSize.Value > int.MaxValue)
            {
                throw WebErrors.RangeError("ReadableStream: autoAllocateChunkSize is too large");
            }

            autoAllocate = (int)source.AutoAllocateChunkSize.Value;
        }

        ReadableByteStreamController controller = new(true);
        Union<ReadableStreamDefaultController, ReadableByteStreamController> arg = new(controller);
        SetUp(
            stream,
            controller,
            () => source.Start?.Invoke(arg),
            () => source.Pull is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => source.Pull(arg)),
            reason => source.Cancel is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => source.Cancel(reason)),
            hwm,
            autoAllocate);
    }

    StreamPromise IReadableController.CancelSteps(object? reason)
    {
        ClearPendingPullIntos(this);
        ResetQueue(this);
        StreamPromise result = _cancel!(reason);
        ClearAlgorithms(this);
        return result;
    }

    void IReadableController.PullSteps(ReadRequest request)
    {
        if (_queueTotalSize > 0)
        {
            FillReadRequestFromQueue(this, request);
            return;
        }

        if (_autoAllocateChunkSize is int size)
        {
            byte[] buffer;
            try
            {
                buffer = new byte[size];
            }
            catch (Exception e) when (e is OutOfMemoryException or OverflowException)
            {
                request.ErrorSteps(e);
                return;
            }

            _pendingPullIntos.Add(new PullIntoDescriptor
            {
                Buffer = buffer,
                BufferByteLength = size,
                ByteOffset = 0,
                ByteLength = size,
                BytesFilled = 0,
                MinimumFill = 1,
                ElementSize = 1,
                ReaderType = "default",
            });
        }

        ((ReadableStreamDefaultReader)_stream.Reader!).ReadRequests.Add(request);
        CallPullIfNeeded(this);
    }

    void IReadableController.ReleaseSteps()
    {
        if (_pendingPullIntos.Count > 0)
        {
            PullIntoDescriptor first = _pendingPullIntos[0];
            first.ReaderType = "none";
            _pendingPullIntos = [first];
        }
    }
}

/// <summary>Behaviour of <c>ReadableStreamBYOBRequest</c> (Streams Standard §4.6).</summary>
public partial class ReadableStreamBYOBRequest
{
    private ReadableByteStreamController? _controller;
    private ByteView? _view;

    internal ReadableStreamBYOBRequest(ReadableByteStreamController controller, ByteView view)
        : this()
    {
        _controller = controller;
        _view = view;
    }

    internal void Invalidate()
    {
        _controller = null;
        _view = null;
    }

    /// <summary>The view to fill, or null once the request is invalidated.</summary>
    public virtual partial Memory<byte>? View => _view?.Memory;

    /// <summary>Reports that <paramref name="bytesWritten"/> bytes were written to the view.</summary>
    public virtual partial void Respond(ulong bytesWritten)
    {
        if (_controller is null)
        {
            throw StreamOps.TypeError("ReadableStreamBYOBRequest.Respond: the request is no longer valid");
        }

        if (bytesWritten > int.MaxValue)
        {
            throw WebErrors.RangeError("ReadableStreamBYOBRequest.Respond: bytesWritten is too large");
        }

        ReadableByteStreamController c = _controller;
        Microtasks.Call(() => ReadableByteStreamController.Respond(c, (int)bytesWritten));
    }

    /// <summary>Responds with a different view over the same buffer.</summary>
    public virtual partial void RespondWithNewView(object view)
    {
        ByteView v = ByteView.From(view, "ReadableStreamBYOBRequest.RespondWithNewView");
        if (_controller is null)
        {
            throw StreamOps.TypeError("ReadableStreamBYOBRequest.RespondWithNewView: the request is no longer valid");
        }

        ReadableByteStreamController c = _controller;
        Microtasks.Call(() => ReadableByteStreamController.RespondWithNewView(c, v));
    }
}
