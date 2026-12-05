using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Streams;

/// <summary>The states of a writable stream (Streams Standard §5.2).</summary>
internal enum WritableState
{
    Writable,
    Closed,
    Erroring,
    Errored,
}

/// <summary>Behaviour of <c>WritableStream</c> (Streams Standard §5).</summary>
public partial class WritableStream
{
    internal WritableState State;
    internal object? StoredError;
    internal WritableStreamDefaultWriter? Writer;
    internal WritableStreamDefaultController Controller = null!;
    internal StreamPromise? InFlightWriteRequest;
    internal StreamPromise? CloseRequest;
    internal StreamPromise? InFlightCloseRequest;
    internal (StreamPromise Promise, object? Reason, bool WasAlreadyErroring)? PendingAbortRequest;
    internal bool Backpressure;
    internal List<StreamPromise> WriteRequests = [];

    private partial void Construct(object? underlyingSink, QueuingStrategy? strategy)
    {
        UnderlyingSink? sink = underlyingSink as UnderlyingSink;
        if (underlyingSink is not null && sink is null)
        {
            throw StreamOps.TypeError("WritableStream: the underlying sink must be an UnderlyingSink");
        }

        if (sink?.Type is not null)
        {
            throw new WebApiException(WebErrorKind.RangeError, "WritableStream: the underlying sink's type must be undefined");
        }

        Initialize(this);
        double hwm = StreamOps.ExtractHighWaterMark(strategy, 1);
        Func<object?, double> size = StreamOps.ExtractSizeAlgorithm(strategy);
        WritableStreamDefaultController.SetUpFromUnderlyingSink(this, sink, hwm, size);
    }

    internal static void Initialize(WritableStream stream)
    {
        stream.State = WritableState.Writable;
        stream.StoredError = null;
        stream.Writer = null;
        stream.InFlightWriteRequest = stream.CloseRequest = stream.InFlightCloseRequest = null;
        stream.PendingAbortRequest = null;
        stream.WriteRequests = [];
        stream.Backpressure = false;
    }

    /// <summary>Creates a stream over algorithms (CreateWritableStream, §5.2).</summary>
    internal static WritableStream Create(
        Func<object?> start,
        Func<object?, StreamPromise> write,
        Func<StreamPromise> close,
        Func<object?, StreamPromise> abort,
        double hwm = 1,
        Func<object?, double>? size = null)
    {
        WritableStream stream = new(default(InheritanceToken));
        Initialize(stream);
        WritableStreamDefaultController controller = new(true);
        WritableStreamDefaultController.SetUp(stream, controller, start, write, close, abort, hwm, size ?? (static _ => 1));
        return stream;
    }

    /// <summary>Whether the stream is locked to a writer.</summary>
    public virtual partial bool Locked => Writer is not null;

    /// <summary>Aborts the stream: pending writes are discarded and the sink's abort runs.</summary>
    public virtual partial Task Abort(object? reason) => Microtasks.Call(() =>
    {
        if (Locked)
        {
            return Task.FromException(StreamOps.TypeError("WritableStream.Abort: the stream is locked"));
        }

        return AbortStream(this, reason).ToVoidTask();
    });

    /// <summary>Closes the stream once queued writes finish.</summary>
    public virtual partial Task Close() => Microtasks.Call(() =>
    {
        if (Locked)
        {
            return Task.FromException(StreamOps.TypeError("WritableStream.Close: the stream is locked"));
        }

        if (CloseQueuedOrInFlight(this))
        {
            return Task.FromException(StreamOps.TypeError("WritableStream.Close: the stream is already closing"));
        }

        return CloseStream(this).ToVoidTask();
    });

    /// <summary>Gets a writer and locks the stream.</summary>
    public virtual partial WritableStreamDefaultWriter GetWriter() => new(this);

    // ---- abstract operations (§5.2) ----

    internal static StreamPromise AbortStream(WritableStream stream, object? reason)
    {
        if (stream.State is WritableState.Closed or WritableState.Errored)
        {
            return StreamPromise.Resolved();
        }

        stream.Controller.SignalAbort(reason);
        if (stream.State is WritableState.Closed or WritableState.Errored)
        {
            return StreamPromise.Resolved();
        }

        if (stream.PendingAbortRequest is not null)
        {
            return stream.PendingAbortRequest.Value.Promise;
        }

        bool wasAlreadyErroring = false;
        if (stream.State == WritableState.Erroring)
        {
            wasAlreadyErroring = true;
            reason = null;
        }

        StreamPromise promise = StreamPromise.Create();
        stream.PendingAbortRequest = (promise, reason, wasAlreadyErroring);
        if (!wasAlreadyErroring)
        {
            StartErroring(stream, reason);
        }

        return promise;
    }

    internal static StreamPromise CloseStream(WritableStream stream)
    {
        if (stream.State is WritableState.Closed or WritableState.Errored)
        {
            return StreamPromise.Rejected(StreamOps.TypeError("The writable stream is closed or errored"));
        }

        StreamPromise promise = StreamPromise.Create();
        stream.CloseRequest = promise;
        WritableStreamDefaultWriter? writer = stream.Writer;
        if (writer is not null && stream.Backpressure && stream.State == WritableState.Writable)
        {
            writer.ReadyPromise.Resolve(null);
        }

        WritableStreamDefaultController.CloseController(stream.Controller);
        return promise;
    }

    internal static StreamPromise AddWriteRequest(WritableStream stream)
    {
        StreamPromise promise = StreamPromise.Create();
        stream.WriteRequests.Add(promise);
        return promise;
    }

    internal static void DealWithRejection(WritableStream stream, object? error)
    {
        if (stream.State == WritableState.Writable)
        {
            StartErroring(stream, error);
            return;
        }

        FinishErroring(stream);
    }

    internal static void StartErroring(WritableStream stream, object? reason)
    {
        stream.State = WritableState.Erroring;
        stream.StoredError = reason;
        WritableStreamDefaultWriter? writer = stream.Writer;
        if (writer is not null)
        {
            WritableStreamDefaultWriter.EnsureReadyPromiseRejected(writer, reason);
        }

        if (!HasOperationMarkedInFlight(stream) && stream.Controller.Started)
        {
            FinishErroring(stream);
        }
    }

    internal static void FinishErroring(WritableStream stream)
    {
        stream.State = WritableState.Errored;
        stream.Controller.ErrorSteps();
        object? storedError = stream.StoredError;
        foreach (StreamPromise request in stream.WriteRequests)
        {
            request.Reject(storedError);
        }

        stream.WriteRequests = [];
        if (stream.PendingAbortRequest is null)
        {
            RejectCloseAndClosedPromiseIfNeeded(stream);
            return;
        }

        (StreamPromise promise, object? reason, bool wasAlreadyErroring) = stream.PendingAbortRequest.Value;
        stream.PendingAbortRequest = null;
        if (wasAlreadyErroring)
        {
            promise.Reject(storedError);
            RejectCloseAndClosedPromiseIfNeeded(stream);
            return;
        }

        StreamPromise abortPromise = stream.Controller.AbortSteps(reason);
        abortPromise.UponFulfillment(_ =>
        {
            promise.Resolve(null);
            RejectCloseAndClosedPromiseIfNeeded(stream);
        });
        abortPromise.UponRejection(r =>
        {
            promise.Reject(r);
            RejectCloseAndClosedPromiseIfNeeded(stream);
        });
    }

    internal static void FinishInFlightWrite(WritableStream stream)
    {
        stream.InFlightWriteRequest!.Resolve(null);
        stream.InFlightWriteRequest = null;
    }

    internal static void FinishInFlightWriteWithError(WritableStream stream, object? error)
    {
        stream.InFlightWriteRequest!.Reject(error);
        stream.InFlightWriteRequest = null;
        DealWithRejection(stream, error);
    }

    internal static void FinishInFlightClose(WritableStream stream)
    {
        stream.InFlightCloseRequest!.Resolve(null);
        stream.InFlightCloseRequest = null;
        if (stream.State == WritableState.Erroring)
        {
            stream.StoredError = null;
            if (stream.PendingAbortRequest is not null)
            {
                stream.PendingAbortRequest.Value.Promise.Resolve(null);
                stream.PendingAbortRequest = null;
            }
        }

        stream.State = WritableState.Closed;
        stream.Writer?.ClosedPromise.Resolve(null);
    }

    internal static void FinishInFlightCloseWithError(WritableStream stream, object? error)
    {
        stream.InFlightCloseRequest!.Reject(error);
        stream.InFlightCloseRequest = null;
        if (stream.PendingAbortRequest is not null)
        {
            stream.PendingAbortRequest.Value.Promise.Reject(error);
            stream.PendingAbortRequest = null;
        }

        DealWithRejection(stream, error);
    }

    internal static bool CloseQueuedOrInFlight(WritableStream stream) => stream.CloseRequest is not null || stream.InFlightCloseRequest is not null;

    internal static bool HasOperationMarkedInFlight(WritableStream stream) => stream.InFlightWriteRequest is not null || stream.InFlightCloseRequest is not null;

    internal static void MarkCloseRequestInFlight(WritableStream stream)
    {
        stream.InFlightCloseRequest = stream.CloseRequest;
        stream.CloseRequest = null;
    }

    internal static void MarkFirstWriteRequestInFlight(WritableStream stream)
    {
        StreamPromise request = stream.WriteRequests[0];
        stream.WriteRequests.RemoveAt(0);
        stream.InFlightWriteRequest = request;
    }

    internal static void RejectCloseAndClosedPromiseIfNeeded(WritableStream stream)
    {
        if (stream.CloseRequest is not null)
        {
            stream.CloseRequest.Reject(stream.StoredError);
            stream.CloseRequest = null;
        }

        WritableStreamDefaultWriter? writer = stream.Writer;
        if (writer is not null)
        {
            writer.ClosedPromise.Reject(stream.StoredError);
            writer.ClosedPromise.MarkAsHandled();
        }
    }

    internal static void UpdateBackpressure(WritableStream stream, bool backpressure)
    {
        WritableStreamDefaultWriter? writer = stream.Writer;
        if (writer is not null && backpressure != stream.Backpressure)
        {
            if (backpressure)
            {
                writer.ReadyPromise = StreamPromise.Create();
            }
            else
            {
                writer.ReadyPromise.Resolve(null);
            }
        }

        stream.Backpressure = backpressure;
    }
}

/// <summary>Behaviour of <c>WritableStreamDefaultWriter</c> (Streams Standard §5.3).</summary>
public partial class WritableStreamDefaultWriter
{
    internal WritableStream? Stream;
    internal StreamPromise ClosedPromise = StreamPromise.Create();
    internal StreamPromise ReadyPromise = StreamPromise.Create();

    private partial void Construct(WritableStream stream)
    {
        if (stream.Locked)
        {
            throw StreamOps.TypeError("WritableStreamDefaultWriter: the stream is already locked");
        }

        Stream = stream;
        stream.Writer = this;
        switch (stream.State)
        {
            case WritableState.Writable:
                ReadyPromise = !WritableStream.CloseQueuedOrInFlight(stream) && stream.Backpressure ? StreamPromise.Create() : StreamPromise.Resolved();
                ClosedPromise = StreamPromise.Create();
                break;
            case WritableState.Erroring:
                ReadyPromise = StreamPromise.Rejected(stream.StoredError);
                ReadyPromise.MarkAsHandled();
                ClosedPromise = StreamPromise.Create();
                break;
            case WritableState.Closed:
                ReadyPromise = StreamPromise.Resolved();
                ClosedPromise = StreamPromise.Resolved();
                break;
            default:
                ReadyPromise = StreamPromise.Rejected(stream.StoredError);
                ReadyPromise.MarkAsHandled();
                ClosedPromise = StreamPromise.Rejected(stream.StoredError);
                ClosedPromise.MarkAsHandled();
                break;
        }
    }

    /// <summary>Completes when the stream closes; faults when it errors or the lock is released.</summary>
    public virtual partial Task Closed => ClosedPromise.ToVoidTask();

    /// <summary>The desired size to fill the queue: null when erroring or errored, 0 when closed.</summary>
    public virtual partial double? DesiredSize
    {
        get
        {
            if (Stream is null)
            {
                throw StreamOps.TypeError("WritableStreamDefaultWriter.DesiredSize: the writer has been released");
            }

            return GetDesiredSize(this);
        }
    }

    /// <summary>Completes when the desired size is positive.</summary>
    public virtual partial Task Ready => ReadyPromise.ToVoidTask();

    /// <summary>Aborts the stream.</summary>
    public virtual partial Task Abort(object? reason) => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return Task.FromException(StreamOps.TypeError("WritableStreamDefaultWriter.Abort: the writer has been released"));
        }

        return WritableStream.AbortStream(Stream, reason).ToVoidTask();
    });

    /// <summary>Closes the stream.</summary>
    public virtual partial Task Close() => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return Task.FromException(StreamOps.TypeError("WritableStreamDefaultWriter.Close: the writer has been released"));
        }

        if (WritableStream.CloseQueuedOrInFlight(Stream))
        {
            return Task.FromException(StreamOps.TypeError("WritableStreamDefaultWriter.Close: the stream is already closing"));
        }

        return CloseWriter(this).ToVoidTask();
    });

    /// <summary>Releases the lock.</summary>
    public virtual partial void ReleaseLock() => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return;
        }

        WebApiException released = StreamOps.TypeError("WritableStreamDefaultWriter: the writer was released");
        EnsureReadyPromiseRejected(this, released);
        EnsureClosedPromiseRejected(this, released);
        Stream.Writer = null;
        Stream = null;
    });

    /// <summary>Writes a chunk.</summary>
    public virtual partial Task Write(object? chunk) => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return Task.FromException(StreamOps.TypeError("WritableStreamDefaultWriter.Write: the writer has been released"));
        }

        return WriteChunk(this, chunk).ToVoidTask();
    });

    internal static StreamPromise CloseWriter(WritableStreamDefaultWriter writer) => WritableStream.CloseStream(writer.Stream!);

    internal static StreamPromise CloseWithErrorPropagation(WritableStreamDefaultWriter writer)
    {
        WritableStream stream = writer.Stream!;
        if (WritableStream.CloseQueuedOrInFlight(stream) || stream.State == WritableState.Closed)
        {
            return StreamPromise.Resolved();
        }

        if (stream.State == WritableState.Errored)
        {
            return StreamPromise.Rejected(stream.StoredError);
        }

        return CloseWriter(writer);
    }

    internal static void EnsureClosedPromiseRejected(WritableStreamDefaultWriter writer, object? error)
    {
        if (writer.ClosedPromise.IsPending)
        {
            writer.ClosedPromise.Reject(error);
        }
        else
        {
            writer.ClosedPromise = StreamPromise.Rejected(error);
        }

        writer.ClosedPromise.MarkAsHandled();
    }

    internal static void EnsureReadyPromiseRejected(WritableStreamDefaultWriter writer, object? error)
    {
        if (writer.ReadyPromise.IsPending)
        {
            writer.ReadyPromise.Reject(error);
        }
        else
        {
            writer.ReadyPromise = StreamPromise.Rejected(error);
        }

        writer.ReadyPromise.MarkAsHandled();
    }

    internal static double? GetDesiredSize(WritableStreamDefaultWriter writer)
    {
        WritableStream stream = writer.Stream!;
        return stream.State switch
        {
            WritableState.Errored or WritableState.Erroring => null,
            WritableState.Closed => 0,
            _ => WritableStreamDefaultController.GetDesiredSize(stream.Controller),
        };
    }

    internal static StreamPromise WriteChunk(WritableStreamDefaultWriter writer, object? chunk)
    {
        WritableStream stream = writer.Stream!;
        WritableStreamDefaultController controller = stream.Controller;
        double chunkSize = WritableStreamDefaultController.GetChunkSize(controller, chunk);
        if (stream != writer.Stream)
        {
            return StreamPromise.Rejected(StreamOps.TypeError("The writer was released"));
        }

        if (stream.State == WritableState.Errored)
        {
            return StreamPromise.Rejected(stream.StoredError);
        }

        if (WritableStream.CloseQueuedOrInFlight(stream) || stream.State == WritableState.Closed)
        {
            return StreamPromise.Rejected(StreamOps.TypeError("The stream is closing or closed and cannot be written to"));
        }

        if (stream.State == WritableState.Erroring)
        {
            return StreamPromise.Rejected(stream.StoredError);
        }

        StreamPromise promise = WritableStream.AddWriteRequest(stream);
        WritableStreamDefaultController.Write(controller, chunk, chunkSize);
        return promise;
    }
}

/// <summary>Behaviour of <c>WritableStreamDefaultController</c> (Streams Standard §5.4).</summary>
public partial class WritableStreamDefaultController
{
    private static readonly object s_closeSentinel = new();

    private WritableStream _stream = null!;
    private readonly SizedQueue _queue = new();
    private Func<object?, double> _size = static _ => 1;
    private double _hwm;
    private Func<object?, StreamPromise>? _write;
    private Func<StreamPromise>? _close;
    private Func<object?, StreamPromise>? _abort;
    private AbortController? _abortController;
    private bool _aborted;
    private object? _abortReason;

    internal WritableStreamDefaultController(bool internalOnly)
        : this()
    {
        _ = internalOnly;
    }

    internal bool Started { get; private set; }

    /// <summary>A signal that is aborted when the stream is aborted, so a slow sink write can stop.</summary>
    public virtual partial AbortSignal Signal
    {
        get
        {
            if (_abortController is null)
            {
                _abortController = new AbortController();
                if (_aborted)
                {
                    _abortController.Abort(_abortReason);
                }
            }

            return _abortController.Signal;
        }
    }

    /// <summary>Errors the stream.</summary>
    public virtual partial void Error(object? e) => Microtasks.Call(() =>
    {
        if (_stream.State == WritableState.Writable)
        {
            ErrorController(this, e);
        }
    });

    internal void SignalAbort(object? reason)
    {
        _aborted = true;
        _abortReason = reason;
        _abortController?.Abort(reason);
    }

    internal StreamPromise AbortSteps(object? reason)
    {
        StreamPromise result = _abort!(reason);
        ClearAlgorithms(this);
        return result;
    }

    internal void ErrorSteps() => _queue.Reset();

    internal static double GetDesiredSize(WritableStreamDefaultController c) => c._hwm - c._queue.TotalSize;

    private static bool GetBackpressure(WritableStreamDefaultController c) => GetDesiredSize(c) <= 0;

    private static void ClearAlgorithms(WritableStreamDefaultController c)
    {
        c._write = null;
        c._close = null;
        c._abort = null;
        c._size = static _ => 1;
    }

    internal static void CloseController(WritableStreamDefaultController c)
    {
        c._queue.Enqueue(s_closeSentinel, 0);
        AdvanceQueueIfNeeded(c);
    }

    internal static double GetChunkSize(WritableStreamDefaultController c, object? chunk)
    {
        try
        {
            return c._size(chunk);
        }
        catch (Exception e)
        {
            ErrorIfNeeded(c, e);
            return 1;
        }
    }

    internal static void Write(WritableStreamDefaultController c, object? chunk, double size)
    {
        try
        {
            c._queue.Enqueue(chunk, size);
        }
        catch (Exception e)
        {
            ErrorIfNeeded(c, e);
            return;
        }

        WritableStream stream = c._stream;
        if (!WritableStream.CloseQueuedOrInFlight(stream) && stream.State == WritableState.Writable)
        {
            WritableStream.UpdateBackpressure(stream, GetBackpressure(c));
        }

        AdvanceQueueIfNeeded(c);
    }

    private static void AdvanceQueueIfNeeded(WritableStreamDefaultController c)
    {
        WritableStream stream = c._stream;
        if (!c.Started || stream.InFlightWriteRequest is not null)
        {
            return;
        }

        if (stream.State == WritableState.Erroring)
        {
            WritableStream.FinishErroring(stream);
            return;
        }

        if (c._queue.Count == 0)
        {
            return;
        }

        object? value = c._queue.Peek();
        if (ReferenceEquals(value, s_closeSentinel))
        {
            ProcessClose(c);
        }
        else
        {
            ProcessWrite(c, value);
        }
    }

    internal static void ErrorIfNeeded(WritableStreamDefaultController c, object? error)
    {
        if (c._stream.State == WritableState.Writable)
        {
            ErrorController(c, error);
        }
    }

    private static void ProcessClose(WritableStreamDefaultController c)
    {
        WritableStream stream = c._stream;
        WritableStream.MarkCloseRequestInFlight(stream);
        c._queue.Dequeue();
        StreamPromise sinkClose = c._close!();
        ClearAlgorithms(c);
        sinkClose.UponFulfillment(_ => WritableStream.FinishInFlightClose(stream));
        sinkClose.UponRejection(r => WritableStream.FinishInFlightCloseWithError(stream, r));
    }

    private static void ProcessWrite(WritableStreamDefaultController c, object? chunk)
    {
        WritableStream stream = c._stream;
        WritableStream.MarkFirstWriteRequestInFlight(stream);
        StreamPromise sinkWrite = c._write!(chunk);
        sinkWrite.UponFulfillment(_ =>
        {
            WritableStream.FinishInFlightWrite(stream);
            WritableState state = stream.State;
            c._queue.Dequeue();
            if (!WritableStream.CloseQueuedOrInFlight(stream) && state == WritableState.Writable)
            {
                WritableStream.UpdateBackpressure(stream, GetBackpressure(c));
            }

            AdvanceQueueIfNeeded(c);
        });
        sinkWrite.UponRejection(r =>
        {
            if (stream.State == WritableState.Writable)
            {
                ClearAlgorithms(c);
            }

            WritableStream.FinishInFlightWriteWithError(stream, r);
        });
    }

    private static void ErrorController(WritableStreamDefaultController c, object? error)
    {
        WritableStream stream = c._stream;
        ClearAlgorithms(c);
        WritableStream.StartErroring(stream, error);
    }

    internal static void SetUp(
        WritableStream stream,
        WritableStreamDefaultController controller,
        Func<object?> start,
        Func<object?, StreamPromise> write,
        Func<StreamPromise> close,
        Func<object?, StreamPromise> abort,
        double hwm,
        Func<object?, double> size)
    {
        controller._stream = stream;
        stream.Controller = controller;
        controller._queue.Reset();
        controller.Started = false;
        controller._size = size;
        controller._hwm = hwm;
        controller._write = write;
        controller._close = close;
        controller._abort = abort;
        WritableStream.UpdateBackpressure(stream, GetBackpressure(controller));
        StreamPromise startPromise;
        try
        {
            startPromise = StreamPromise.FromTask(start() as Task ?? Task.CompletedTask);
        }
        catch (Exception e)
        {
            startPromise = StreamPromise.Rejected(e);
        }

        startPromise.UponFulfillment(_ =>
        {
            controller.Started = true;
            AdvanceQueueIfNeeded(controller);
        });
        startPromise.UponRejection(r =>
        {
            controller.Started = true;
            WritableStream.DealWithRejection(stream, r);
        });
    }

    internal static void SetUpFromUnderlyingSink(WritableStream stream, UnderlyingSink? sink, double hwm, Func<object?, double> size)
    {
        WritableStreamDefaultController controller = new(true);
        SetUp(
            stream,
            controller,
            () => sink?.Start?.Invoke(controller),
            chunk => sink?.Write is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => sink.Write(chunk, controller)),
            () => sink?.Close is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => sink.Close()),
            reason => sink?.Abort is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => sink.Abort(reason)),
            hwm,
            size);
    }
}
