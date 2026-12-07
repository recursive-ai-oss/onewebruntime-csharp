using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Tests.Net;

/// <summary>What the in-memory resolver saw of one request, with the body read to the end.</summary>
internal sealed class SeenRequest
{
    public required ResourceRequest Request { get; init; }

    public required byte[] Body { get; init; }

    public string BodyText => System.Text.Encoding.UTF8.GetString(Body);

    public string? Header(string name)
    {
        foreach (KeyValuePair<string, string> h in Request.Headers)
        {
            if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return h.Value;
            }
        }

        return null;
    }
}

/// <summary>A stream the test feeds chunk by chunk, so a response can be held open mid-body.</summary>
internal sealed class PipeStream : Stream
{
    private readonly Queue<byte[]> _chunks = new();
    private readonly object _gate = new();
    private TaskCompletionSource? _wait;
    private byte[] _current = [];
    private int _offset;
    private bool _completed;
    private Exception? _failure;

    public bool Disposed { get; private set; }

    public void Push(string text) => Push(System.Text.Encoding.UTF8.GetBytes(text));

    public void Push(byte[] bytes)
    {
        lock (_gate)
        {
            _chunks.Enqueue(bytes);
            _wait?.TrySetResult();
        }
    }

    public void Complete()
    {
        lock (_gate)
        {
            _completed = true;
            _wait?.TrySetResult();
        }
    }

    public void Fail(Exception e)
    {
        lock (_gate)
        {
            _failure = e;
            _wait?.TrySetResult();
        }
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
        while (true)
        {
            Task wait;
            lock (_gate)
            {
                if (_failure is not null)
                {
                    throw _failure;
                }

                if (_offset < _current.Length)
                {
                    int n = Math.Min(buffer.Length, _current.Length - _offset);
                    _current.AsMemory(_offset, n).CopyTo(buffer);
                    _offset += n;
                    return n;
                }

                if (_chunks.TryDequeue(out byte[]? next))
                {
                    _current = next;
                    _offset = 0;
                    continue;
                }

                if (_completed)
                {
                    return 0;
                }

                _wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = _wait.Task;
            }

            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        lock (_gate)
        {
            _failure ??= new ObjectDisposedException(nameof(PipeStream));
            _wait?.TrySetResult();
        }

        base.Dispose(disposing);
    }
}

/// <summary>A resolver that answers from a table of handlers and records every request, with bodies read in full.</summary>
internal sealed class MemoryResolver : IResourceResolver
{
    private readonly Dictionary<string, Func<SeenRequest, ResourceResponse>> _routes = new(StringComparer.Ordinal);

    public List<SeenRequest> Seen { get; } = [];

    private readonly Dictionary<string, TaskCompletionSource> _holds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _cancelled = [];

    /// <summary>Holds the answer for a URL until the returned source completes; a cancelled request is recorded.</summary>
    public TaskCompletionSource Hold(string url) => _holds[url] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether a held request for the URL was cancelled through its token.</summary>
    public bool Cancelled(string url) => _cancelled.Contains(url);

    public Func<Uri, IReadOnlyList<string>, IWebSocketChannel>? SocketFactory { get; set; }

    public List<(Uri Url, IReadOnlyList<string> Protocols, string? Origin)> SocketRequests { get; } = [];

    public MemoryResolver Route(string url, Func<SeenRequest, ResourceResponse> handler)
    {
        _routes[url] = handler;
        return this;
    }

    public MemoryResolver Text(string url, string body, string type = "text/plain", int status = 200, params (string, string)[] headers) =>
        Route(url, _ => Respond(status, body, type, headers));

    public MemoryResolver Redirect(string from, string to, int status = 302) =>
        Route(from, _ => new ResourceResponse(status) { Headers = [new KeyValuePair<string, string>("Location", to)], StatusText = "Found" });

    public static ResourceResponse Respond(int status, string body, string type = "text/plain", params (string Name, string Value)[] headers)
    {
        List<KeyValuePair<string, string>> list = [];
        if (type.Length > 0)
        {
            list.Add(new KeyValuePair<string, string>("Content-Type", type));
        }

        foreach ((string name, string value) in headers)
        {
            list.Add(new KeyValuePair<string, string>(name, value));
        }

        return new ResourceResponse(status, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { Headers = list, StatusText = status == 200 ? "OK" : "" };
    }

    public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        byte[] body = request.Body.ToArray();
        if (request.BodyStream is { } stream)
        {
            using MemoryStream all = new();
            await stream.CopyToAsync(all, cancellationToken).ConfigureAwait(false);
            body = all.ToArray();
        }

        SeenRequest seen = new() { Request = request, Body = body };
        lock (Seen)
        {
            Seen.Add(seen);
        }

        if (_holds.TryGetValue(request.Url.AbsoluteUri, out TaskCompletionSource? hold))
        {
            try
            {
                await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (_cancelled)
                {
                    _cancelled.Add(request.Url.AbsoluteUri);
                }

                throw;
            }
        }

        if (!_routes.TryGetValue(request.Url.AbsoluteUri, out Func<SeenRequest, ResourceResponse>? route))
        {
            throw new ResourceResolverException("no route: " + request.Url);
        }

        return route(seen);
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken)
    {
        SocketRequests.Add((url, protocols, initiatorOrigin));
        if (SocketFactory is null)
        {
            throw new ResourceResolverException("no sockets");
        }

        return ValueTask.FromResult(SocketFactory(url, protocols));
    }
}

/// <summary>A WebSocket the test drives: it feeds incoming messages and sees what was sent and how it closed.</summary>
internal sealed class MemorySocket : IWebSocketChannel
{
    private readonly System.Threading.Channels.Channel<WebSocketMessage?> _incoming = System.Threading.Channels.Channel.CreateUnbounded<WebSocketMessage?>();

    public string Protocol { get; init; } = "";

    public List<WebSocketMessage> Sent { get; } = [];

    public ushort? ClosedWith { get; private set; }

    public string ClosedReason { get; private set; } = "";

    public ushort? CloseCode { get; set; }

    public string CloseReason { get; set; } = "";

    public bool Disposed { get; private set; }

    /// <summary>Whether the socket answers the client's close frame by closing itself, as a server does.</summary>
    public bool EchoClose { get; init; } = true;

    public void Receive(string text) => _incoming.Writer.TryWrite(new WebSocketMessage(true, System.Text.Encoding.UTF8.GetBytes(text)));

    public void Receive(byte[] bytes) => _incoming.Writer.TryWrite(new WebSocketMessage(false, bytes));

    public void ServerClose(ushort? code, string reason)
    {
        CloseCode = code;
        CloseReason = reason;
        _incoming.Writer.TryWrite(null);
    }

    public async ValueTask<WebSocketMessage?> ReceiveAsync(CancellationToken cancellationToken) =>
        await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);

    public ValueTask SendAsync(WebSocketMessage message, CancellationToken cancellationToken)
    {
        lock (Sent)
        {
            Sent.Add(message);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync(ushort code, string reason, CancellationToken cancellationToken)
    {
        ClosedWith = code;
        ClosedReason = reason;
        if (EchoClose)
        {
            ServerClose(code == 1005 ? (ushort)1000 : code, reason);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The real event loop on a manual synchronization context, a manual clock and an in-memory resolver, with the settings object of an
/// origin made current: what a document with script has, without the script engine.
/// </summary>
internal sealed class NetHarness : IDisposable
{
    private readonly IDisposable _scope;

    public NetHarness(string pageUrl = "https://app.test/page/index.html", MemoryResolver? resolver = null, IResourceResolver? network = null)
    {
        Resolver = resolver ?? new MemoryResolver();
        Clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Sync = new ManualSynchronizationContext();
        Loop = new HtmlEventLoop(Sync);
        Context = new WebContext(Loop, WebContext.OriginOf(new Uri(pageUrl)))
        {
            BaseUrl = new Uri(pageUrl),
            Resolver = network ?? Resolver,
            Scheduler = Clock,
            Clock = Clock,
        };
        Loop.Environment = Context;
        Loop.ExceptionObserver = r => Reports.Add(r.ToString() ?? "");
        _scope = WebContext.Enter(Context);
    }

    public MemoryResolver Resolver { get; }

    /// <summary>Exceptions the loop reported (an event handler or task threw).</summary>
    public List<string> Reports { get; } = [];

    public ManualClock Clock { get; }

    public ManualSynchronizationContext Sync { get; }

    public HtmlEventLoop Loop { get; }

    public WebContext Context { get; }

    /// <summary>Runs the loop until nothing is queued, waiting briefly for work finishing on other threads.</summary>
    public void Pump(int settleMilliseconds = 30)
    {
        int idle = 0;
        while (idle < settleMilliseconds)
        {
            if (Sync.RunUntilEmpty() > 0)
            {
                idle = 0;
            }
            else
            {
                Thread.Sleep(1);
                idle++;
            }
        }
    }

    /// <summary>Runs the loop until the task finishes (at most 60 seconds: the limit only catches a hang, not a slow machine) and returns its result; rethrows its exception.</summary>
    public T Await<T>(Task<T> task)
    {
        Wait(task);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Runs the loop until the task finishes; rethrows its exception.</summary>
    public void Await(Task task)
    {
        Wait(task);
        task.GetAwaiter().GetResult();
    }

    /// <summary>Runs the loop until the task finishes and returns its exception.</summary>
    public Exception AwaitFault(Task task)
    {
        Wait(task);
        return task.Exception!.InnerException!;
    }

    private void Wait(Task task)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(60);
        while (!task.IsCompleted)
        {
            if (Sync.RunUntilEmpty() == 0)
            {
                Thread.Sleep(1);
            }

            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("The task did not finish.");
            }
        }

        Sync.RunUntilEmpty();
    }

    /// <summary>Runs the loop until the condition holds (at most 60 seconds: the limit only catches a hang, not a slow machine).</summary>
    public void PumpUntil(Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(60);
        while (!condition())
        {
            if (Sync.RunUntilEmpty() == 0)
            {
                Thread.Sleep(1);
            }

            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("The condition did not become true. Reports: " + string.Join(" | ", Reports));
            }
        }
    }

    public void Dispose() => _scope.Dispose();
}
