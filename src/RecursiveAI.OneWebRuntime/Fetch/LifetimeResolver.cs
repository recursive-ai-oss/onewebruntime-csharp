using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Fetch;

// Between one environment and the host's resolver. The host is called with that environment as ScriptingContext.Current, wherever the
// load was started from: a script of another document, a shared microtask checkpoint, a rendering step. And when the environment goes
// away, what it is still waiting for is cancelled and let go of, whether or not the host observes the cancellation (HTML "abort a
// document"). Requests that may outlive it (keepalive, the script of a shared worker, which others may have joined) and navigations
// are not cancelled.
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The source has no timer or wait handle to release, and the document may go away at any time.")]
internal sealed class LifetimeResolver(IResourceResolver inner, ScriptingContext owner) : IResourceResolver
{
    // Never disposed: a request may be made, and refused, after the end.
    private readonly CancellationTokenSource _gone = new();
    private int _pending;

    // True while an answer or a part of a body is being waited for. An event stream does not count: it is let go and made again.
    internal bool HasPending => Volatile.Read(ref _pending) > 0;

    internal void End()
    {
        try
        {
            _gone.Cancel();
        }
        catch (AggregateException)
        {
            // A callback of the host's threw; the rest have run.
        }
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken)
    {
        using IDisposable current = owner.MakeCurrent();
        return inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken)
    {
        using IDisposable current = owner.MakeCurrent();
        return inner.ConnectWebSocketAsync(handshake, protocols, cancellationToken);
    }

    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        // A worker's own script is asked for through its creator, on the worker's thread: the creator is not at work there.
        if (request.Destination is "worker" or "sharedworker" || ReferenceEquals(ScriptingContext.Current, owner))
        {
            return Answer(request, cancellationToken);
        }

        using IDisposable current = owner.MakeCurrent();
        return Answer(request, cancellationToken);
    }

    private ValueTask<ResourceResponse> Answer(ResourceRequest request, CancellationToken cancellationToken)
    {
        if (request.Mode == "navigate" || request.Destination == "sharedworker")
        {
            return inner.FetchAsync(request, cancellationToken);
        }

        // Sent whatever happens to the environment; a body its page is reading is let go of like any other.
        if (request.Keepalive)
        {
            ValueTask<ResourceResponse> sent = inner.FetchAsync(request, cancellationToken);
            return sent.IsCompletedSuccessfully ? new(Wrap(sent.Result, null, 0)) : new(WrapAsync(sent));
        }

        if (_gone.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<ResourceResponse>(_gone.Token);
        }

        CancellationTokenSource? linked = cancellationToken.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _gone.Token) : null;
        ValueTask<ResourceResponse> answer = inner.FetchAsync(request, linked?.Token ?? _gone.Token);
        // An answer that is already there is passed on at once, so a resolver that answers synchronously keeps doing so.
        return answer.IsCompletedSuccessfully ? new(Wrap(answer.Result, linked, Counts(request))) : new(AwaitAsync(answer.AsTask(), linked, Counts(request)));
    }

    private async Task<ResourceResponse> WrapAsync(ValueTask<ResourceResponse> sent) => Wrap(await sent.ConfigureAwait(false), null, 0);

    private static int Counts(ResourceRequest request) => request.Kind == ResourceKind.EventSource ? 0 : 1;

    private async Task<ResourceResponse> AwaitAsync(Task<ResourceResponse> answer, CancellationTokenSource? linked, int counts)
    {
        Interlocked.Add(ref _pending, counts);
        try
        {
            return Wrap(await answer.WaitAsync(_gone.Token).ConfigureAwait(false), linked, counts);
        }
        catch (OperationCanceledException) when (_gone.IsCancellationRequested)
        {
            // A response that still arrives is closed.
            _ = answer.ContinueWith(
                static task =>
                {
                    if (task.IsCompletedSuccessfully)
                    {
                        task.Result.Dispose();
                    }
                    else
                    {
                        _ = task.Exception;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
        finally
        {
            Interlocked.Add(ref _pending, -counts);
        }
    }

    private ResourceResponse Wrap(ResourceResponse response, CancellationTokenSource? linked, int counts) => new(response.Status, new Body(this, response.Body, linked, counts))
    {
        StatusText = response.StatusText,
        FinalUrl = response.FinalUrl,
        Headers = response.Headers,
        Timing = response.Timing,
        Opaque = response.Opaque,
    };

    // The host's body. It is closed when the environment ends, also while nothing is reading it; one that the page drops unread is left to
    // the collector, as the registration holds it weakly.
    private sealed class Body : Stream
    {
        private readonly LifetimeResolver _owner;
        private readonly Stream _inner;
        private readonly CancellationTokenSource? _linked;
        private readonly CancellationTokenRegistration _end;
        private readonly int _counts;

        internal Body(LifetimeResolver owner, Stream inner, CancellationTokenSource? linked, int counts)
        {
            _counts = counts;
            _owner = owner;
            _inner = inner;
            _linked = linked;
            if (inner != Null)
            {
                _end = owner._gone.Token.UnsafeRegister(
                    static state =>
                    {
                        if (((WeakReference<Stream>)state!).TryGetTarget(out Stream? stream))
                        {
                            stream.Dispose();
                        }
                    },
                    new WeakReference<Stream>(inner));
            }
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => _inner.CanSeek;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) => Ended(_inner.Read(buffer, offset, count), count);

        public override int Read(Span<byte> buffer) => Ended(_inner.Read(buffer), buffer.Length);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_owner._gone.IsCancellationRequested)
            {
                return ValueTask.FromCanceled<int>(_owner._gone.Token);
            }

            ValueTask<int> read = _inner.ReadAsync(buffer, cancellationToken);
            return read.IsCompletedSuccessfully ? new(Ended(read.Result, buffer.Length)) : new(AwaitAsync(read.AsTask(), buffer.Length));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private async Task<int> AwaitAsync(Task<int> read, int asked)
        {
            Interlocked.Add(ref _owner._pending, _counts);
            try
            {
                return Ended(await read.WaitAsync(_owner._gone.Token).ConfigureAwait(false), asked);
            }
            finally
            {
                Interlocked.Add(ref _owner._pending, -_counts);
            }
        }

        // At the end of the body nothing is left to cancel.
        private int Ended(int read, int asked)
        {
            if (read == 0 && asked > 0)
            {
                _end.Unregister();
                _linked?.Dispose();
            }

            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _end.Unregister();
                _linked?.Dispose();
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
