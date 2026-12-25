using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Media;

// A media resource of unknown length, a live stream as a rule, read front to back as the player asks for it. Nothing is read ahead: at most
// one chunk of the body is held, so a player that stops reading stops the transfer. Reads block the calling (decoding) thread until bytes are
// there, except on the thread named by NoWaitThread, which gets an IOException instead: the event loop must never wait. Disposing cancels the
// request, closes the response and wakes the reader.
internal sealed class LiveStream : Stream
{
    private const int ChunkSize = 64 * 1024;

    private readonly object _gate = new();
    private readonly ResourceResponse _response;
    private readonly CancellationTokenSource _stop;
    private readonly CancellationToken _stopped;
    private readonly byte[] _chunk = new byte[ChunkSize];
    private Task<int>? _pending;
    private int _at;
    private int _end;
    private long _received;
    private volatile bool _ended;
    private volatile bool _disposed;

    // stop is the source of the token the request was made with; the stream takes over it and the response.
    internal LiveStream(ResourceResponse response, CancellationTokenSource stop)
    {
        _response = response;
        _stop = stop;
        _stopped = stop.Token;
    }

    internal int NoWaitThread { get; set; }

    // True once the body has come to its end, or has broken off.
    internal bool Ended => _ended;

    // A read is waiting for the network.
    internal bool Waiting => Volatile.Read(ref _pending) is { IsCompleted: false };

    // Disposed: by the element, or by the player.
    internal bool Closed => _disposed;

    internal long Received => Interlocked.Read(ref _received);

    public override bool CanRead => !_disposed;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    // Returns what has arrived, without waiting to fill the buffer.
    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_at == _end)
            {
                if (_ended)
                {
                    return 0;
                }

                Task<int> pending = _pending ??= Fetch();
                if (!pending.IsCompleted)
                {
                    if (Environment.CurrentManagedThreadId == NoWaitThread)
                    {
                        throw new IOException("The media has not arrived yet.");
                    }

                    try
                    {
                        pending.Wait(_stopped);
                    }
                    catch (OperationCanceledException)
                    {
                        throw new ObjectDisposedException(nameof(LiveStream));
                    }
                    catch (AggregateException)
                    {
                    }
                }

                _pending = null;
                if (!pending.IsCompletedSuccessfully)
                {
                    // Disposing breaks the read off too.
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _ended = true;
                    throw new IOException("The media stream broke off.", pending.Exception?.InnerException);
                }

                (_at, _end) = (0, pending.Result);
                if (_end == 0)
                {
                    _ended = true;
                    return 0;
                }

                Interlocked.Add(ref _received, _end);
            }

            int take = Math.Min(_end - _at, buffer.Length);
            _chunk.AsSpan(_at, take).CopyTo(buffer);
            _at += take;
            return take;
        }
    }

    // Away from the reader's thread, so that a body that answers synchronously cannot block the loop.
    private Task<int> Fetch() => Task.Run(async () => await _response.Body.ReadAsync(_chunk, _stopped).ConfigureAwait(false));

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;

            // Not under the gate, which a waiting reader holds; cancelling is what wakes it.
            try
            {
                _stop.Cancel();
            }
            catch (AggregateException)
            {
                // A callback of the host's threw.
            }

            _response.Dispose();
        }

        base.Dispose(disposing);
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
