using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Media;

// A media resource read by byte ranges as the player asks for it: a seekable stream over a bounded cache of segments, each fetched by one
// range request. Reads block the calling (decoding) thread until the bytes are there, except on the thread named by NoWaitThread, which gets
// an IOException instead: the event loop must never wait. Disposing cancels the requests and wakes every reader.
internal sealed class RangeStream : Stream
{
    internal const int SegmentSize = 2 * 1024 * 1024;

    // 32 MiB per resource.
    internal const int MaxSegments = 16;
    private const int AheadSegments = 4;
    private const int ReadAheadRequests = 2;
    private const int Attempts = 3;

    private sealed class Segment
    {
        public byte[] Data = [];
        public int Filled;
        public bool Fetching;
        public bool Failed;
        public long Used;
    }

    // Opens the body of bytes first to last (inclusive) of the resource, having checked that the response is that range.
    internal delegate Task<ResourceResponse> OpenRange(long first, long last, CancellationToken token);

    private readonly object _gate = new();
    private readonly Dictionary<long, Segment> _segments = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly OpenRange _open;
    private readonly Action<Action> _onLoop;
    private readonly long _length;
    private long _position;
    private long _wanted;
    private long _clock;
    private int _inFlight;
    private long _received;
    private bool _disposed;
    private int _ahead;

    // first is the response to the request for the first segment, which the stream takes over.
    internal RangeStream(long length, OpenRange open, Action<Action> onLoop, ResourceResponse first)
    {
        _length = length;
        _open = open;
        _onLoop = onLoop;
        Segment segment = Add(0);
        segment.Fetching = true;
        _inFlight = 1;
        _ = Task.Run(() => FillAsync(0, segment, first));
    }

    internal int NoWaitThread { get; set; }

    // A read on NoWaitThread found its bytes missing.
    internal bool Missed { get; private set; }

    internal bool Fetching
    {
        get
        {
            lock (_gate)
            {
                return _inFlight > 0;
            }
        }
    }

    internal long Received => Interlocked.Read(ref _received);

    // How far beyond the last read to fetch. A resource that fits the cache is fetched whole.
    internal void ReadAhead(bool eager)
    {
        lock (_gate)
        {
            _ahead = !eager ? 0 : SegmentCount <= MaxSegments ? MaxSegments : AheadSegments;
            Ahead();
        }
    }

    // The byte ranges held, in order, neighbours joined.
    internal List<(long Start, long End)> Held()
    {
        lock (_gate)
        {
            var held = new List<(long, long)>();
            var indexes = new List<long>(_segments.Keys);
            indexes.Sort();
            foreach (long index in indexes)
            {
                int filled = _segments[index].Filled;
                if (filled == 0)
                {
                    continue;
                }

                long start = index * SegmentSize;
                if (held.Count > 0 && held[^1].Item2 == start)
                {
                    held[^1] = (held[^1].Item1, start + filled);
                }
                else
                {
                    held.Add((start, start + filled));
                }
            }

            return held;
        }
    }

    private long SegmentCount => (_length + SegmentSize - 1) / SegmentSize;

    private int SizeOf(long index) => (int)Math.Min(SegmentSize, _length - (index * SegmentSize));

    public override bool CanRead => !_disposed;

    public override bool CanSeek => !_disposed;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => _length + offset };
        ArgumentOutOfRangeException.ThrowIfNegative(target, nameof(offset));
        return _position = target;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        while (buffer.Length > total && _position < _length)
        {
            long index = _position / SegmentSize;
            int at = (int)(_position % SegmentSize);
            lock (_gate)
            {
                int attempts = 0;
                int reached = -1;
                Segment? segment;
                while (true)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _wanted = index;
                    if (!_segments.TryGetValue(index, out segment) || (segment.Failed && segment.Filled <= at))
                    {
                        // A server may answer with less than was asked for: only requests that bring nothing count.
                        int filled = segment?.Filled ?? 0;
                        attempts = filled > reached ? 1 : attempts + 1;
                        reached = filled;
                        if (attempts > Attempts)
                        {
                            throw new IOException("The media could not be fetched.");
                        }

                        segment = Start(index);
                    }

                    if (segment.Filled > at)
                    {
                        break;
                    }

                    if (Environment.CurrentManagedThreadId == NoWaitThread)
                    {
                        Missed = true;
                        throw new IOException("The media has not arrived yet.");
                    }

                    Monitor.Wait(_gate);
                }

                segment.Used = ++_clock;
                int take = Math.Min(segment.Filled - at, buffer.Length - total);
                segment.Data.AsSpan(at, take).CopyTo(buffer[total..]);
                total += take;
                _position += take;
                Ahead();
            }
        }

        return total;
    }

    // Under the gate.
    private void Ahead()
    {
        long last = Math.Min(SegmentCount - 1, _wanted + _ahead);
        for (long index = _wanted + 1; index <= last && _inFlight < ReadAheadRequests && !_disposed; index++)
        {
            if (!_segments.ContainsKey(index))
            {
                Start(index);
            }
        }
    }

    // Under the gate.
    private Segment Add(long index)
    {
        if (!_segments.TryGetValue(index, out Segment? segment))
        {
            // Make room: the segment used longest ago goes.
            while (_segments.Count >= MaxSegments)
            {
                long oldest = -1;
                long used = long.MaxValue;
                foreach ((long key, Segment candidate) in _segments)
                {
                    if (!candidate.Fetching && candidate.Used < used)
                    {
                        (oldest, used) = (key, candidate.Used);
                    }
                }

                if (oldest < 0)
                {
                    break;
                }

                _segments.Remove(oldest);
            }

            _segments[index] = segment = new Segment { Data = new byte[SizeOf(index)], Used = ++_clock };
        }

        return segment;
    }

    // Under the gate. The request itself is made on the event loop, where the resolver is called.
    private Segment Start(long index)
    {
        Segment segment = Add(index);
        if (segment.Fetching)
        {
            return segment;
        }

        segment.Fetching = true;
        segment.Failed = false;
        _inFlight++;
        long first = (index * SegmentSize) + segment.Filled;
        long last = (index * SegmentSize) + segment.Data.Length - 1;
        CancellationToken token = _stop.Token;
        _onLoop(() =>
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            Task<ResourceResponse> response;
            try
            {
                response = _open(first, last, token);
            }
#pragma warning disable CA1031 // Whatever the host's resolver throws fails the segment.
            catch (Exception e)
#pragma warning restore CA1031
            {
                response = Task.FromException<ResourceResponse>(e);
            }

            _ = Task.Run(async () =>
            {
                ResourceResponse? opened = null;
                try
                {
                    opened = await response.ConfigureAwait(false);
                }
#pragma warning disable CA1031
                catch (Exception)
#pragma warning restore CA1031
                {
                }

                await FillAsync(index, segment, opened).ConfigureAwait(false);
            });
        });
        return segment;
    }

    private async Task FillAsync(long index, Segment segment, ResourceResponse? response)
    {
        bool whole = false;
        try
        {
            if (response is not null)
            {
                using (response)
                {
                    byte[] chunk = new byte[64 * 1024];
                    int read;
                    CancellationToken token = _stop.Token;
                    while (segment.Filled < segment.Data.Length && (read = await response.Body.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
                    {
                        lock (_gate)
                        {
                            int take = Math.Min(read, segment.Data.Length - segment.Filled);
                            chunk.AsSpan(0, take).CopyTo(segment.Data.AsSpan(segment.Filled));
                            segment.Filled += take;
                            Interlocked.Add(ref _received, take);
                            Monitor.PulseAll(_gate);
                        }
                    }
                }

                whole = segment.Filled == segment.Data.Length;
            }
        }
#pragma warning disable CA1031 // A response that breaks off fails the segment; the next read asks for the rest.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        lock (_gate)
        {
            segment.Fetching = false;
            segment.Failed = !whole;
            _inFlight--;
            if (whole && index >= _wanted)
            {
                Ahead();
            }

            Monitor.PulseAll(_gate);
        }
    }

    protected override void Dispose(bool disposing)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                _stop.Cancel();
                _segments.Clear();
                Monitor.PulseAll(_gate);
            }
        }

        base.Dispose(disposing);
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
