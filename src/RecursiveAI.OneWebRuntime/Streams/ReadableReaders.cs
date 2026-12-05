using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Streams;

/// <summary>What a stream asks of its controller (the [[CancelSteps]], [[PullSteps]] and [[ReleaseSteps]] internal methods).</summary>
internal interface IReadableController
{
    StreamPromise CancelSteps(object? reason);

    void PullSteps(ReadRequest request);

    void ReleaseSteps();
}

/// <summary>Behaviour of <c>ReadableStreamDefaultReader</c> (Streams Standard §4.3).</summary>
public partial class ReadableStreamDefaultReader
{
    internal ReadableStream? Stream;
    internal StreamPromise ClosedPromise = StreamPromise.Create();
    internal List<ReadRequest> ReadRequests = [];

    private partial void Construct(ReadableStream stream)
    {
        if (stream.Locked)
        {
            throw StreamOps.TypeError("ReadableStreamDefaultReader: the stream is already locked");
        }

        Stream = stream;
        stream.Reader = this;
        ClosedPromise = InitialClosedPromise(stream);
    }

    internal static StreamPromise InitialClosedPromise(ReadableStream stream)
    {
        if (stream.State == ReadableState.Readable)
        {
            return StreamPromise.Create();
        }

        if (stream.State == ReadableState.Closed)
        {
            return StreamPromise.Resolved();
        }

        StreamPromise p = StreamPromise.Rejected(stream.StoredError);
        p.MarkAsHandled();
        return p;
    }

    /// <summary>Completes when the stream closes; faults when it errors or the lock is released.</summary>
    public virtual partial Task Closed => ClosedPromise.ToVoidTask();

    /// <summary>Reads the next chunk.</summary>
    public virtual partial Task<ReadableStreamReadResult> Read() => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return Task.FromException<ReadableStreamReadResult>(StreamOps.TypeError("ReadableStreamDefaultReader.Read: the reader has been released"));
        }

        StreamPromise promise = StreamPromise.Create();
        ReadRequest request = new(
            chunk => promise.Resolve(ReadableStream.MakeResult(chunk, false)),
            () => promise.Resolve(ReadableStream.MakeResult(null, true)),
            e => promise.Reject(e));
        ReaderRead(this, request);
        return promise.ToTask<ReadableStreamReadResult>();
    });

    /// <summary>Releases the lock; pending reads are rejected.</summary>
    public virtual partial void ReleaseLock() => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return;
        }

        GenericRelease(Stream, ClosedPromise, out ClosedPromise);
        Stream.Controller!.ReleaseSteps();
        Stream.Reader = null;
        Stream = null;
        List<ReadRequest> requests = ReadRequests;
        ReadRequests = [];
        WebApiException e = StreamOps.TypeError("ReadableStreamDefaultReader: the reader was released");
        foreach (ReadRequest r in requests)
        {
            r.ErrorSteps(e);
        }
    });

    /// <summary>Cancels the stream.</summary>
    public virtual partial Task Cancel(object? reason) => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return Task.FromException(StreamOps.TypeError("ReadableStreamDefaultReader.Cancel: the reader has been released"));
        }

        return ReadableStream.CancelStream(Stream, reason).ToVoidTask();
    });

    internal static void GenericRelease(ReadableStream stream, StreamPromise closed, out StreamPromise newClosed)
    {
        WebApiException e = StreamOps.TypeError("The reader was released");
        if (stream.State == ReadableState.Readable)
        {
            closed.Reject(e);
            newClosed = closed;
        }
        else
        {
            newClosed = StreamPromise.Rejected(e);
        }

        newClosed.MarkAsHandled();
    }

    /// <summary>ReadableStreamDefaultReaderRead (§4.3).</summary>
    internal static void ReaderRead(ReadableStreamDefaultReader reader, ReadRequest request)
    {
        ReadableStream stream = reader.Stream!;
        stream.Disturbed = true;
        if (stream.State == ReadableState.Closed)
        {
            request.CloseSteps();
        }
        else if (stream.State == ReadableState.Errored)
        {
            request.ErrorSteps(stream.StoredError);
        }
        else
        {
            stream.Controller!.PullSteps(request);
        }
    }
}

/// <summary>Behaviour of <c>ReadableStreamBYOBReader</c> (Streams Standard §4.4).</summary>
public partial class ReadableStreamBYOBReader
{
    internal ReadableStream? Stream;
    internal StreamPromise ClosedPromise = StreamPromise.Create();
    internal List<ReadIntoRequest> ReadIntoRequests = [];

    private partial void Construct(ReadableStream stream)
    {
        if (stream.Locked)
        {
            throw StreamOps.TypeError("ReadableStreamBYOBReader: the stream is already locked");
        }

        if (stream.Controller is not ReadableByteStreamController)
        {
            throw StreamOps.TypeError("ReadableStreamBYOBReader: the stream is not a byte stream");
        }

        Stream = stream;
        stream.Reader = this;
        ClosedPromise = ReadableStreamDefaultReader.InitialClosedPromise(stream);
    }

    /// <summary>Completes when the stream closes.</summary>
    public virtual partial Task Closed => ClosedPromise.ToVoidTask();

    /// <summary>Reads into the view (§4.4 <c>read(view, options)</c>); the result carries the filled view.</summary>
    public virtual partial Task<ReadableStreamReadResult> Read(object view, ReadableStreamBYOBReaderReadOptions? options) => Microtasks.Call(() =>
    {
        ByteView v;
        try
        {
            v = ByteView.From(view, "ReadableStreamBYOBReader.Read");
        }
        catch (WebApiException e)
        {
            return Task.FromException<ReadableStreamReadResult>(e);
        }

        ulong min = options?.Min ?? 1;
        if (v.ByteLength == 0)
        {
            return Task.FromException<ReadableStreamReadResult>(StreamOps.TypeError("ReadableStreamBYOBReader.Read: the view must have a non-zero byteLength"));
        }

        if (v.Buffer.Length == 0)
        {
            return Task.FromException<ReadableStreamReadResult>(StreamOps.TypeError("ReadableStreamBYOBReader.Read: the view's buffer must have a non-zero byteLength"));
        }

        if (min == 0)
        {
            return Task.FromException<ReadableStreamReadResult>(StreamOps.TypeError("ReadableStreamBYOBReader.Read: options.min must be greater than 0"));
        }

        if (min > (ulong)(v.ByteLength / v.ElementSize))
        {
            return Task.FromException<ReadableStreamReadResult>(new WebApiException(WebErrorKind.RangeError, "ReadableStreamBYOBReader.Read: options.min must not exceed the view's length"));
        }

        if (Stream is null)
        {
            return Task.FromException<ReadableStreamReadResult>(StreamOps.TypeError("ReadableStreamBYOBReader.Read: the reader has been released"));
        }

        StreamPromise promise = StreamPromise.Create();
        ReadIntoRequest request = new(
            chunk => promise.Resolve(ReadableStream.MakeResult(chunk, false)),
            chunk => promise.Resolve(ReadableStream.MakeResult(chunk, true)),
            e => promise.Reject(e));
        ReaderRead(this, v, (int)min, request);
        return promise.ToTask<ReadableStreamReadResult>();
    });

    /// <summary>Releases the lock.</summary>
    public virtual partial void ReleaseLock() => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return;
        }

        ReadableStreamDefaultReader.GenericRelease(Stream, ClosedPromise, out ClosedPromise);
        Stream.Controller!.ReleaseSteps();
        Stream.Reader = null;
        Stream = null;
        List<ReadIntoRequest> requests = ReadIntoRequests;
        ReadIntoRequests = [];
        WebApiException e = StreamOps.TypeError("ReadableStreamBYOBReader: the reader was released");
        foreach (ReadIntoRequest r in requests)
        {
            r.ErrorSteps(e);
        }
    });

    /// <summary>Cancels the stream.</summary>
    public virtual partial Task Cancel(object? reason) => Microtasks.Call(() =>
    {
        if (Stream is null)
        {
            return Task.FromException(StreamOps.TypeError("ReadableStreamBYOBReader.Cancel: the reader has been released"));
        }

        return ReadableStream.CancelStream(Stream, reason).ToVoidTask();
    });

    internal static void ReaderRead(ReadableStreamBYOBReader reader, ByteView view, int min, ReadIntoRequest request)
    {
        ReadableStream stream = reader.Stream!;
        stream.Disturbed = true;
        if (stream.State == ReadableState.Errored)
        {
            request.ErrorSteps(stream.StoredError);
        }
        else
        {
            ReadableByteStreamController.PullInto((ReadableByteStreamController)stream.Controller!, view, min, request);
        }
    }
}

/// <summary>Behaviour of <c>ReadableStreamDefaultController</c> (Streams Standard §4.5).</summary>
public partial class ReadableStreamDefaultController : IReadableController
{
    private ReadableStream _stream = null!;
    private readonly SizedQueue _queue = new();
    private bool _closeRequested;
    private bool _pullAgain;
    private bool _pulling;
    private bool _started;
    private double _strategyHwm;
    private Func<object?, double> _size = static _ => 1;
    private Func<StreamPromise>? _pull;
    private Func<object?, StreamPromise>? _cancel;

    /// <summary>Creates a controller for a stream to set up (script cannot construct one: "Illegal constructor").</summary>
    internal ReadableStreamDefaultController(bool internalOnly)
        : this()
    {
        _ = internalOnly;
    }

    /// <summary>The desired size to fill the stream's queue, null when errored.</summary>
    public virtual partial double? DesiredSize => GetDesiredSize(this);

    /// <summary>Closes the stream once the queue is drained.</summary>
    public virtual partial void Close()
    {
        if (!CanCloseOrEnqueue(this))
        {
            throw StreamOps.TypeError("ReadableStreamDefaultController.Close: the stream is not in a state that permits close");
        }

        Microtasks.Call(() => Close(this));
    }

    /// <summary>Enqueues a chunk.</summary>
    public virtual partial void Enqueue(object? chunk)
    {
        if (!CanCloseOrEnqueue(this))
        {
            throw StreamOps.TypeError("ReadableStreamDefaultController.Enqueue: the stream is not in a state that permits enqueue");
        }

        Microtasks.Call(() => Enqueue(this, chunk));
    }

    /// <summary>Errors the stream.</summary>
    public virtual partial void Error(object? e) => Microtasks.Call(() => ErrorController(this, e));

    internal static double? GetDesiredSize(ReadableStreamDefaultController c) => c._stream.State switch
    {
        ReadableState.Errored => null,
        ReadableState.Closed => 0,
        _ => c._strategyHwm - c._queue.TotalSize,
    };

    internal static bool CanCloseOrEnqueue(ReadableStreamDefaultController c) => c._stream.State == ReadableState.Readable && !c._closeRequested;

    internal static bool ShouldCallPullInternal(ReadableStreamDefaultController c) => ShouldCallPull(c);

    private static bool ShouldCallPull(ReadableStreamDefaultController c)
    {
        ReadableStream stream = c._stream;
        if (!CanCloseOrEnqueue(c) || !c._started)
        {
            return false;
        }

        if (stream.Locked && ReadableStream.NumReadRequests(stream) > 0)
        {
            return true;
        }

        return GetDesiredSize(c) > 0;
    }

    private static void CallPullIfNeeded(ReadableStreamDefaultController c)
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

    private static void ClearAlgorithms(ReadableStreamDefaultController c)
    {
        c._pull = null;
        c._cancel = null;
        c._size = static _ => 1;
    }

    internal static void Close(ReadableStreamDefaultController c)
    {
        if (!CanCloseOrEnqueue(c))
        {
            return;
        }

        c._closeRequested = true;
        if (c._queue.Count == 0)
        {
            ClearAlgorithms(c);
            ReadableStream.CloseStream(c._stream);
        }
    }

    internal static void Enqueue(ReadableStreamDefaultController c, object? chunk)
    {
        if (!CanCloseOrEnqueue(c))
        {
            return;
        }

        ReadableStream stream = c._stream;
        if (stream.Locked && ReadableStream.NumReadRequests(stream) > 0)
        {
            ReadableStream.FulfillReadRequest(stream, chunk, false);
        }
        else
        {
            try
            {
                double size = c._size(chunk);
                c._queue.Enqueue(chunk, size);
            }
            catch (Exception e)
            {
                ErrorController(c, e);
                throw;
            }
        }

        CallPullIfNeeded(c);
    }

    internal static void ErrorController(ReadableStreamDefaultController c, object? e)
    {
        if (c._stream.State != ReadableState.Readable)
        {
            return;
        }

        c._queue.Reset();
        ClearAlgorithms(c);
        ReadableStream.ErrorStream(c._stream, e);
    }

    /// <summary>SetUpReadableStreamDefaultController (§4.5).</summary>
    internal static void SetUp(
        ReadableStream stream,
        ReadableStreamDefaultController controller,
        Func<object?> start,
        Func<StreamPromise> pull,
        Func<object?, StreamPromise> cancel,
        double hwm,
        Func<object?, double> size)
    {
        controller._stream = stream;
        controller._queue.Reset();
        controller._started = controller._closeRequested = controller._pullAgain = controller._pulling = false;
        controller._size = size;
        controller._strategyHwm = hwm;
        controller._pull = pull;
        controller._cancel = cancel;
        stream.Controller = controller;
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
            controller._started = true;
            CallPullIfNeeded(controller);
        });
        startPromise.UponRejection(e => ErrorController(controller, e));
    }

    internal static void SetUpFromUnderlyingSource(ReadableStream stream, UnderlyingSource? source, double hwm, Func<object?, double> size)
    {
        ReadableStreamDefaultController controller = new(true);
        Union<ReadableStreamDefaultController, ReadableByteStreamController> arg = new(controller);
        SetUp(
            stream,
            controller,
            () => source?.Start?.Invoke(arg),
            () => source?.Pull is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => source.Pull(arg)),
            reason => source?.Cancel is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => source.Cancel(reason)),
            hwm,
            size);
    }

    StreamPromise IReadableController.CancelSteps(object? reason)
    {
        _queue.Reset();
        StreamPromise result = _cancel!(reason);
        ClearAlgorithms(this);
        return result;
    }

    void IReadableController.PullSteps(ReadRequest request)
    {
        if (_queue.Count > 0)
        {
            object? chunk = _queue.Dequeue();
            if (_closeRequested && _queue.Count == 0)
            {
                ClearAlgorithms(this);
                ReadableStream.CloseStream(_stream);
            }
            else
            {
                CallPullIfNeeded(this);
            }

            request.ChunkSteps(chunk);
        }
        else
        {
            ((ReadableStreamDefaultReader)_stream.Reader!).ReadRequests.Add(request);
            CallPullIfNeeded(this);
        }
    }

    void IReadableController.ReleaseSteps()
    {
    }
}
