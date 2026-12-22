using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Streams;

/// <summary>
/// Conversions between web <see cref="ReadableStream"/>s and <see cref="System.IO.Stream"/>s, for the resolver seam: a response body from
/// the host becomes a <see cref="ReadableStream"/> and a request body going to the host reads from one.
/// </summary>
public static class StreamAdapters
{
    /// <summary>
    /// Wraps a <see cref="Stream"/> as a byte <see cref="ReadableStream"/> (so default and BYOB readers both work). The source is read in
    /// chunks of at most <paramref name="chunkSize"/> bytes as the consumer pulls, and is disposed when the stream ends, errors or is
    /// cancelled. Threading: create and consume on the event-loop thread; reads from the source may run anywhere and their results are
    /// delivered back as event-loop tasks.
    /// </summary>
    /// <param name="source">A readable stream.</param>
    /// <param name="chunkSize">The size of the chunks and of the auto-allocated buffers; 65536 by default, at least 1.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="chunkSize"/> is less than 1.</exception>
    public static ReadableStream FromStream(Stream source, int chunkSize = 65536)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, 1);
        ReadableStream? stream = null;
        stream = ReadableStream.CreateByte(
            static () => null,
            () => PullFromSource(stream!, source, chunkSize),
            reason =>
            {
                source.Dispose();
                return StreamPromise.Resolved();
            },
            chunkSize);
        return stream;
    }

    private static StreamPromise PullFromSource(ReadableStream stream, Stream source, int chunkSize)
    {
        ReadableByteStreamController controller = (ReadableByteStreamController)stream.Controller!;
        ReadableStreamBYOBRequest? byob = controller.ByobRequest;
        byte[] buffer;
        int offset;
        int length;
        if (byob is not null)
        {
            ByteView view = ByteView.From(byob.View, "StreamAdapters.FromStream");
            buffer = view.Buffer;
            offset = view.ByteOffset;
            length = view.ByteLength;
        }
        else
        {
            buffer = new byte[chunkSize];
            offset = 0;
            length = chunkSize;
        }

        StreamPromise promise = StreamPromise.Create();
        WebContext context = WebContext.Current;
        Task<int> read;
        try
        {
            read = source.ReadAsync(buffer.AsMemory(offset, length)).AsTask();
        }
        catch (Exception e)
        {
            promise.Reject(e);
            return promise;
        }

        context.BeginExternal();
        read.ContinueWith(
            t => context.QueueTaskEnding(TaskSource.Networking, () =>
            {
                try
                {
                    if (t.IsFaulted || t.IsCanceled)
                    {
                        source.Dispose();
                        promise.Reject(t.Exception?.InnerException ?? new OperationCanceledException());
                        return;
                    }

                    int n = t.Result;
                    if (n == 0)
                    {
                        source.Dispose();
                        if (stream.State == ReadableState.Readable)
                        {
                            ReadableByteStreamController.Close(controller);
                            if (byob is not null && controller.ByobRequest is not null)
                            {
                                ReadableByteStreamController.Respond(controller, 0);
                            }
                        }
                    }
                    else if (byob is not null)
                    {
                        ReadableByteStreamController.Respond(controller, n);
                    }
                    else
                    {
                        ReadableByteStreamController.Enqueue(controller, new ByteView(buffer, 0, n));
                    }

                    promise.Resolve(null);
                }
                catch (Exception e)
                {
                    promise.Reject(e);
                }
            }),
            // A read that has already finished queues its task here and now, without a turn through the thread pool.
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return promise;
    }

    /// <summary>
    /// Wraps a <see cref="ReadableStream"/> as a read-only <see cref="Stream"/> (asynchronous reads only; the synchronous
    /// <see cref="Stream.Read(byte[], int, int)"/> throws <see cref="NotSupportedException"/> because blocking the event-loop thread
    /// would deadlock). Each chunk must be bytes (a <see cref="Memory{T}"/>, byte array or byte view); anything else faults the read with
    /// <see cref="InvalidDataException"/>. The stream is locked while the wrapper lives; disposing it releases the lock and, when
    /// <paramref name="cancelOnDispose"/> is true and the stream has not finished, cancels the stream.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentException">The stream is already locked (a TypeError).</exception>
    public static Stream ToStream(ReadableStream source, bool cancelOnDispose = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ReadableStreamReader(source, cancelOnDispose);
    }

    private sealed class ReadableStreamReader : Stream
    {
        private readonly ReadableStreamDefaultReader _reader;
        private readonly bool _cancelOnDispose;
        private readonly WebContext _context = WebContext.Current;
        private ReadOnlyMemory<byte> _pending;
        private bool _done;

        internal ReadableStreamReader(ReadableStream source, bool cancelOnDispose)
        {
            _reader = new ReadableStreamDefaultReader(source);
            _cancelOnDispose = cancelOnDispose;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Callers resume on pool threads (Stream.CopyToAsync awaits with ConfigureAwait(false)), but the reader and the stream behind
            // it are loop-thread objects, so enter the loop before touching them.
            await _context.SwitchToLoopAsync().ConfigureAwait(false);
            while (_pending.IsEmpty)
            {
                if (_done)
                {
                    return 0;
                }

                // Stream state belongs to the loop thread: a task that completes under the loop's synchronization context resumes its
                // awaiter on a pool thread, so every read comes back to the loop before the next one touches the stream.
                ReadableStreamReadResult result = await new WebContext.LoopTask<ReadableStreamReadResult>(_context, _reader.Read().WaitAsync(cancellationToken)).ConfigureAwait(false);
                if (result.Done == true)
                {
                    _done = true;
                    return 0;
                }

                _pending = result.Value switch
                {
                    Memory<byte> m => m,
                    byte[] a => a,
                    ReadOnlyMemory<byte> rm => rm,
                    ByteView v => v.Memory,
                    _ => throw new InvalidDataException("The stream produced a chunk that is not bytes."),
                };
            }

            int n = Math.Min(buffer.Length, _pending.Length);
            _pending[..n].CopyTo(buffer);
            _pending = _pending[n..];
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("Read the stream with ReadAsync: a synchronous read would block the event-loop thread.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    if (_cancelOnDispose && !_done)
                    {
                        _ = _reader.Cancel();
                    }

                    _reader.ReleaseLock();
                }
                catch (ArgumentException)
                {
                    // The stream finished or was already released: nothing is left to undo.
                }
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>Behaviour of <c>CountQueuingStrategy</c> (Streams Standard §7.1).</summary>
public partial class CountQueuingStrategy
{
    private double _highWaterMark;
    private static readonly Function s_size = static _ => 1.0;

    private partial void Construct(QueuingStrategyInit init) => _highWaterMark = init.HighWaterMark;

    /// <summary>The high water mark.</summary>
    public virtual partial double HighWaterMark => _highWaterMark;

    /// <summary>A function that returns 1 for every chunk.</summary>
    public virtual partial Function Size => s_size;
}

/// <summary>Behaviour of <c>ByteLengthQueuingStrategy</c> (Streams Standard §7.2).</summary>
public partial class ByteLengthQueuingStrategy
{
    private double _highWaterMark;
    private static readonly Function s_size = static args =>
    {
        object? chunk = args.Count > 0 ? args[0] : null;
        return chunk switch
        {
            ByteView v => (double)v.ByteLength,
            byte[] a => (double)a.Length,
            Memory<byte> m => (double)m.Length,
            ReadOnlyMemory<byte> rm => (double)rm.Length,
            _ => null,
        };
    };

    private partial void Construct(QueuingStrategyInit init) => _highWaterMark = init.HighWaterMark;

    /// <summary>The high water mark.</summary>
    public virtual partial double HighWaterMark => _highWaterMark;

    /// <summary>A function that returns the chunk's byte length.</summary>
    public virtual partial Function Size => s_size;
}
