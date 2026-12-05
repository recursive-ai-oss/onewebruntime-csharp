using System;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Streams;

/// <summary>Behaviour of <c>TransformStream</c> (Streams Standard §6).</summary>
public partial class TransformStream
{
    internal ReadableStream ReadableSide = null!;
    internal WritableStream WritableSide = null!;
    internal bool? Backpressure;
    internal StreamPromise? BackpressureChangePromise;
    internal TransformStreamDefaultController? ControllerObject;

    private partial void Construct(object? transformer, QueuingStrategy? writableStrategy, QueuingStrategy? readableStrategy)
    {
        Transformer? dict = transformer as Transformer;
        if (transformer is not null && dict is null)
        {
            throw StreamOps.TypeError("TransformStream: the transformer must be a Transformer");
        }

        if (dict?.ReadableType is not null)
        {
            throw new WebApiException(WebErrorKind.RangeError, "TransformStream: the transformer's readableType must be undefined");
        }

        if (dict?.WritableType is not null)
        {
            throw new WebApiException(WebErrorKind.RangeError, "TransformStream: the transformer's writableType must be undefined");
        }

        double readableHwm = StreamOps.ExtractHighWaterMark(readableStrategy, 0);
        Func<object?, double> readableSize = StreamOps.ExtractSizeAlgorithm(readableStrategy);
        double writableHwm = StreamOps.ExtractHighWaterMark(writableStrategy, 1);
        Func<object?, double> writableSize = StreamOps.ExtractSizeAlgorithm(writableStrategy);
        StreamPromise startPromise = StreamPromise.Create();
        Initialize(startPromise, writableHwm, writableSize, readableHwm, readableSize);
        TransformStreamDefaultController controller = new(true);
        controller.SetUp(this, dict);
        if (dict?.Start is not null)
        {
            startPromise.Resolve(dict.Start(controller));
        }
        else
        {
            startPromise.Resolve(null);
        }
    }

    private void Initialize(StreamPromise startPromise, double writableHwm, Func<object?, double> writableSize, double readableHwm, Func<object?, double> readableSize)
    {
        WritableSide = WritableStream.Create(
            () => startPromise,
            chunk => SinkWrite(chunk),
            () => SinkClose(),
            reason => SinkAbort(reason),
            writableHwm,
            writableSize);
        ReadableSide = ReadableStream.Create(
            () => startPromise,
            () => SourcePull(),
            reason => SourceCancel(reason),
            readableHwm,
            readableSize);
        Backpressure = null;
        BackpressureChangePromise = null;
        SetBackpressure(true);
        ControllerObject = null;
    }

    /// <summary>The readable side.</summary>
    public virtual partial ReadableStream Readable => ReadableSide;

    /// <summary>The writable side.</summary>
    public virtual partial WritableStream Writable => WritableSide;

    internal void SetBackpressure(bool backpressure)
    {
        BackpressureChangePromise?.Resolve(null);
        BackpressureChangePromise = StreamPromise.Create();
        Backpressure = backpressure;
    }

    internal void ErrorStream(object? e)
    {
        ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)ReadableSide.Controller!, e);
        ErrorWritableAndUnblockWrite(e);
    }

    internal void ErrorWritableAndUnblockWrite(object? e)
    {
        ControllerObject!.ClearAlgorithms();
        WritableStreamDefaultController.ErrorIfNeeded(WritableSide.Controller, e);
        UnblockWrite();
    }

    internal void UnblockWrite()
    {
        if (Backpressure == true)
        {
            SetBackpressure(false);
        }
    }

    private StreamPromise PerformTransform(object? chunk)
    {
        StreamPromise p = ControllerObject!.TransformAlgorithm!(chunk);
        return p.Then(null, r =>
        {
            ErrorStream(r);
            throw StreamOps.AsException(r);
        });
    }

    private StreamPromise SinkWrite(object? chunk)
    {
        if (Backpressure == true)
        {
            return BackpressureChangePromise!.Then(_ =>
            {
                WritableStream writable = WritableSide;
                if (writable.State == WritableState.Erroring)
                {
                    throw StreamOps.AsException(writable.StoredError);
                }

                return PerformTransform(chunk);
            });
        }

        return PerformTransform(chunk);
    }

    private StreamPromise SinkAbort(object? reason)
    {
        TransformStreamDefaultController controller = ControllerObject!;
        if (controller.FinishPromise is not null)
        {
            return controller.FinishPromise;
        }

        ReadableStream readable = ReadableSide;
        StreamPromise finish = controller.FinishPromise = StreamPromise.Create();
        StreamPromise cancelPromise = controller.CancelAlgorithm!(reason);
        controller.ClearAlgorithms();
        cancelPromise.UponFulfillment(_ =>
        {
            if (readable.State == ReadableState.Errored)
            {
                finish.Reject(readable.StoredError);
            }
            else
            {
                ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)readable.Controller!, reason);
                finish.Resolve(null);
            }
        });
        cancelPromise.UponRejection(r =>
        {
            ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)readable.Controller!, r);
            finish.Reject(r);
        });
        return finish;
    }

    private StreamPromise SinkClose()
    {
        TransformStreamDefaultController controller = ControllerObject!;
        if (controller.FinishPromise is not null)
        {
            return controller.FinishPromise;
        }

        ReadableStream readable = ReadableSide;
        StreamPromise finish = controller.FinishPromise = StreamPromise.Create();
        StreamPromise flushPromise = controller.FlushAlgorithm!();
        controller.ClearAlgorithms();
        flushPromise.UponFulfillment(_ =>
        {
            if (readable.State == ReadableState.Errored)
            {
                finish.Reject(readable.StoredError);
            }
            else
            {
                ReadableStreamDefaultController.Close((ReadableStreamDefaultController)readable.Controller!);
                finish.Resolve(null);
            }
        });
        flushPromise.UponRejection(r =>
        {
            ReadableStreamDefaultController.ErrorController((ReadableStreamDefaultController)readable.Controller!, r);
            finish.Reject(r);
        });
        return finish;
    }

    private StreamPromise SourcePull()
    {
        StreamPromise change = BackpressureChangePromise!;
        SetBackpressure(false);
        return change;
    }

    private StreamPromise SourceCancel(object? reason)
    {
        TransformStreamDefaultController controller = ControllerObject!;
        if (controller.FinishPromise is not null)
        {
            return controller.FinishPromise;
        }

        WritableStream writable = WritableSide;
        StreamPromise finish = controller.FinishPromise = StreamPromise.Create();
        StreamPromise cancelPromise = controller.CancelAlgorithm!(reason);
        controller.ClearAlgorithms();
        cancelPromise.UponFulfillment(_ =>
        {
            if (writable.State == WritableState.Errored)
            {
                finish.Reject(writable.StoredError);
            }
            else
            {
                WritableStreamDefaultController.ErrorIfNeeded(writable.Controller, reason);
                UnblockWrite();
                finish.Resolve(null);
            }
        });
        cancelPromise.UponRejection(r =>
        {
            WritableStreamDefaultController.ErrorIfNeeded(writable.Controller, r);
            UnblockWrite();
            finish.Reject(r);
        });
        return finish;
    }
}

/// <summary>Behaviour of <c>TransformStreamDefaultController</c> (Streams Standard §6.3).</summary>
public partial class TransformStreamDefaultController
{
    private TransformStream _stream = null!;

    internal Func<object?, StreamPromise>? TransformAlgorithm;
    internal Func<StreamPromise>? FlushAlgorithm;
    internal Func<object?, StreamPromise>? CancelAlgorithm;
    internal StreamPromise? FinishPromise;

    internal TransformStreamDefaultController(bool internalOnly)
        : this()
    {
        _ = internalOnly;
    }

    internal void SetUp(TransformStream stream, Transformer? transformer)
    {
        _stream = stream;
        stream.ControllerObject = this;
        TransformAlgorithm = chunk =>
        {
            if (transformer?.Transform is not null)
            {
                return StreamOps.PromiseCall(() => transformer.Transform(chunk, this));
            }

            try
            {
                EnqueueChunk(chunk);
            }
            catch (Exception e)
            {
                return StreamPromise.Rejected(e);
            }

            return StreamPromise.Resolved();
        };
        FlushAlgorithm = () => transformer?.Flush is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => transformer.Flush(this));
        CancelAlgorithm = reason => transformer?.Cancel is null ? StreamPromise.Resolved() : StreamOps.PromiseCall(() => transformer.Cancel(reason));
    }

    internal void ClearAlgorithms()
    {
        TransformAlgorithm = null;
        FlushAlgorithm = null;
        CancelAlgorithm = null;
    }

    /// <summary>The desired size of the readable side's queue.</summary>
    public virtual partial double? DesiredSize => ReadableStreamDefaultController.GetDesiredSize((ReadableStreamDefaultController)_stream.ReadableSide.Controller!);

    /// <summary>Enqueues a chunk on the readable side.</summary>
    public virtual partial void Enqueue(object? chunk) => Microtasks.Call(() => EnqueueChunk(chunk));

    /// <summary>Errors both sides.</summary>
    public virtual partial void Error(object? reason) => Microtasks.Call(() => _stream.ErrorStream(reason));

    /// <summary>Closes the readable side and errors the writable side.</summary>
    public virtual partial void Terminate() => Microtasks.Call(() =>
    {
        ReadableStreamDefaultController readableController = (ReadableStreamDefaultController)_stream.ReadableSide.Controller!;
        ReadableStreamDefaultController.Close(readableController);
        _stream.ErrorWritableAndUnblockWrite(StreamOps.TypeError("The transform stream was terminated"));
    });

    internal void EnqueueChunk(object? chunk)
    {
        ReadableStreamDefaultController readableController = (ReadableStreamDefaultController)_stream.ReadableSide.Controller!;
        if (!ReadableStreamDefaultController.CanCloseOrEnqueue(readableController))
        {
            throw StreamOps.TypeError("TransformStreamDefaultController.Enqueue: the readable side is not in a state that permits enqueue");
        }

        try
        {
            ReadableStreamDefaultController.Enqueue(readableController, chunk);
        }
        catch (Exception e)
        {
            _stream.ErrorWritableAndUnblockWrite(e);
            throw StreamOps.AsException(_stream.ReadableSide.StoredError);
        }

        bool backpressure = !ReadableStreamDefaultController.ShouldCallPullInternal(readableController);
        if (backpressure != _stream.Backpressure)
        {
            _stream.SetBackpressure(true);
        }
    }
}
