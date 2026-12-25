using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>Behaviour of <c>CloseEvent</c> (WebSockets Standard §7).</summary>
public partial class CloseEvent
{
    private bool _wasClean;
    private ushort _code;
    private string _reason = "";

    private partial void Construct(string type, CloseEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _wasClean = eventInitDict?.WasClean ?? false;
        _code = eventInitDict?.Code ?? 0;
        _reason = eventInitDict?.Reason ?? "";
    }

    /// <summary>Whether the connection closed with a completed closing handshake (<c>wasClean</c>).</summary>
    public virtual partial bool WasClean => _wasClean;

    /// <summary>The status code the peer sent, or 1005 or 1006 as the standard assigns (<c>code</c>).</summary>
    public virtual partial ushort Code => _code;

    /// <summary>The reason the peer sent (<c>reason</c>).</summary>
    public virtual partial string Reason => _reason;
}

/// <summary>
/// Behaviour of <c>WebSocket</c> (WebSockets Standard §3). The resolver opens the connection (<see cref="IResourceResolver.ConnectWebSocketAsync(ResourceRequest, IReadOnlyList{string}, CancellationToken)"/>)
/// and hands back an <see cref="IWebSocketChannel"/>; the object sends and receives through it and raises the events in the order the
/// standard gives, each from a networking task of the event loop. Nothing blocks the loop thread.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> <c>open</c> fires once; <c>message</c> events follow in arrival order; a connection that fails or drops fires
/// <c>error</c> then <c>close</c> with code 1006 and <c>wasClean</c> false; a closing handshake fires <c>close</c> with the peer's code.
/// Messages queued by <c>send()</c> go out before the close frame of a later <c>close()</c>.</para>
/// <para><b>Limits.</b> Extensions are never negotiated (<c>extensions</c> is empty). Close code 1005 passed to a channel means "no status";
/// a channel that cannot send an empty close frame sends 1000.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The source has no timer or wait handle to release, and the document may go away at any time.")]
public partial class WebSocket : Hosting.IPageConnection
{
    private ushort _readyState = Connecting;
    private string _url = "";
    private string _origin = "null";
    private string _protocol = "";
    private ulong _bufferedAmount;
    private BinaryType _binaryType = BinaryType.Blob;
    private IWebSocketChannel? _channel;
    private WebContext _context = null!;
    private readonly Queue<Outgoing> _outgoing = new();
    private bool _pumping;
    private bool _failRequested;
    private bool _closedEventSent;

    // Teardown when the document goes away. _left ends this object's own waits at once, so that nothing under way holds the document;
    // _io ends the channel's once what was queued has gone out. _gate settles who owns a channel that arrives as the document leaves,
    // which may be on another thread.
    private readonly CancellationTokenSource _left = new();
    private const int GoingAway = 1001;
    private static readonly TimeSpan s_closeLimit = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource _io = new();
    private readonly Lock _gate = new();
    private IWebSocketChannel? _held;
    private bool _gone;
    private Task? _sending;
    private readonly CancellationTokenSource _connect = new();
    private ushort _closeCode;
    private string _closeReason = "";
    private bool _suspended;
    private IScheduler _timers = null!;

    private readonly record struct Outgoing(WebSocketMessage? Message, ulong Size, ushort CloseCode, string CloseReason);

    // WebSockets §3.1 constructor.
    private partial void Construct(string url, Union<string, IReadOnlyList<string>>? protocols)
    {
        _context = WebContext.Current;
        UrlRecord? baseRecord = _context.BaseUrl is null ? null : UrlParser.Parse(_context.BaseUrl.AbsoluteUri, null);
        UrlRecord? parsed = UrlParser.Parse(url, baseRecord);
        if (parsed is null)
        {
            throw new DomException("Failed to construct 'WebSocket': The URL '" + Shorten(url) + "' is invalid.", "SyntaxError");
        }

        if (parsed.Scheme == "http")
        {
            parsed.Scheme = "ws";
        }
        else if (parsed.Scheme == "https")
        {
            parsed.Scheme = "wss";
        }

        if (parsed.Scheme is not ("ws" or "wss"))
        {
            throw new DomException("Failed to construct 'WebSocket': The URL's scheme must be either 'http', 'https', 'ws', or 'wss'. '" + parsed.Scheme + "' is not allowed.", "SyntaxError");
        }

        if (parsed.Fragment is not null)
        {
            throw new DomException("Failed to construct 'WebSocket': The URL contains a fragment identifier ('#" + Shorten(parsed.Fragment) + "'). Fragment identifiers are not allowed in WebSocket URLs.", "SyntaxError");
        }

        List<string> subprotocols = [];
        if (protocols is { } p)
        {
            if (p.Is1)
            {
                subprotocols.Add(p.As1());
            }
            else
            {
                subprotocols.AddRange(p.As2());
            }
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string sub in subprotocols)
        {
            if (!HeaderRules.IsToken(sub))
            {
                throw new DomException("Failed to construct 'WebSocket': The subprotocol '" + Shorten(sub) + "' is invalid.", "SyntaxError");
            }

            if (!seen.Add(sub))
            {
                throw new DomException("Failed to construct 'WebSocket': The subprotocol '" + Shorten(sub) + "' is duplicated.", "SyntaxError");
            }
        }

        _url = parsed.Serialize();
        _origin = _context.Origin;
        Uri target = new(parsed.Serialize(excludeFragment: true), UriKind.Absolute);
        if ((_context.Loop as Hosting.HtmlEventLoop)?.Owner is Hosting.ScriptingContext scripting)
        {
            _timers = scripting.Host.Scheduler ?? new SystemScheduler(scripting.Host.Clock);
            scripting.TrackConnection(this);
        }
        _ = RunAsync(target, subprotocols);
    }

    /// <summary>The URL the socket connects to, with <c>http</c> and <c>https</c> turned into <c>ws</c> and <c>wss</c> (<c>url</c>).</summary>
    public virtual partial string Url => _url;

    /// <summary>The state: <see cref="Connecting"/>, <see cref="Open"/>, <see cref="Closing"/> or <see cref="Closed"/> (<c>readyState</c>).</summary>
    public virtual partial ushort ReadyState => _readyState;

    /// <summary>The bytes passed to <c>send()</c> that the connection has not yet taken (<c>bufferedAmount</c>); it keeps growing after the socket closed.</summary>
    public virtual partial ulong BufferedAmount => _bufferedAmount;

    /// <summary>Always empty: no extensions are negotiated (<c>extensions</c>).</summary>
    public virtual partial string Extensions => "";

    /// <summary>The subprotocol the server chose, or empty (<c>protocol</c>).</summary>
    public virtual partial string Protocol => _protocol;

    /// <summary>Whether binary messages arrive as a <see cref="Blob"/> (default) or as <see cref="Memory{T}"/> of byte (<c>binaryType</c>).</summary>
    public virtual partial BinaryType BinaryType
    {
        get => _binaryType;
        set => _binaryType = value;
    }

    /// <summary>
    /// Starts the closing handshake (WebSockets §3.1 <c>close()</c>). <paramref name="code"/>, when given, must be 1000 or 3000 to 4999
    /// (<c>InvalidAccessError</c>); <paramref name="reason"/> must be at most 123 UTF-8 bytes (<c>SyntaxError</c>). A socket still connecting fails.
    /// </summary>
    public virtual partial void Close(ushort? code, string? reason)
    {
        if (code is { } c && c != 1000 && (c < 3000 || c > 4999))
        {
            throw new DomException("Failed to execute 'close' on 'WebSocket': The code must be either 1000, or between 3000 and 4999. " + c + " is neither.", "InvalidAccessError");
        }

        string text = Scrub(reason ?? "");
        if (new UTF8Encoding(false).GetByteCount(text) > 123)
        {
            throw new DomException("Failed to execute 'close' on 'WebSocket': The message must not be greater than 123 bytes.", "SyntaxError");
        }

        if (_readyState is Closing or Closed)
        {
            return;
        }

        if (_readyState == Connecting)
        {
            // WebSockets "fail the WebSocket connection" before the handshake finished.
            _readyState = Closing;
            _failRequested = true;
            _connect.Cancel();
            return;
        }

        _readyState = Closing;
        (_closeCode, _closeReason) = (code ?? 1005, text);
        _outgoing.Enqueue(new Outgoing(null, 0, code ?? 1005, text));
        Pump();
    }

    /// <summary>Sends a message (WebSockets §3.1 <c>send()</c>): a string as a text message, a byte buffer or <see cref="Blob"/> as a binary one.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> while the socket is connecting.</exception>
    public virtual partial void Send(object data)
    {
        data ??= "null"; // Web IDL: null converts to the USVString member of the union.
        if (_readyState == Connecting)
        {
            throw new DomException("Failed to execute 'send' on 'WebSocket': Still in CONNECTING state.", "InvalidStateError");
        }

        ArgumentNullException.ThrowIfNull(data);
        WebSocketMessage message = data switch
        {
            string s => new WebSocketMessage(true, new UTF8Encoding(false).GetBytes(Scrub(s))),
            Blob blob => new WebSocketMessage(false, blob.Bytes_.ToArray()),
            _ => new WebSocketMessage(false, BufferSources.ToMemory(data, "WebSocket.Send").ToArray()),
        };
        ulong size = (ulong)message.Data.Length;
        checked
        {
            _bufferedAmount += size;
        }

        if (_readyState != Open)
        {
            // WebSockets §3.1 send(): after the connection closed the data is counted and dropped.
            return;
        }

        _outgoing.Enqueue(new Outgoing(message, size, 0, ""));
        Pump();
    }

    // ---- connection ------------------------------------------------------------------------------------------------------------

    private async Task RunAsync(Uri target, IReadOnlyList<string> subprotocols)
    {
        IWebSocketChannel channel;
        try
        {
            await _context.SwitchToLoopAsync().ConfigureAwait(false);
            if (_failRequested)
            {
                FailConnection();
                return;
            }

            Task<IWebSocketChannel> connecting;
            // A host that awaits without ConfigureAwait(false) must not be resumed on this loop: it takes nothing once the document is gone,
            // and the connection would never be handed over to be closed.
            SynchronizationContext? loop = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                connecting = _context.Resolver.ConnectWebSocketAsync(target, subprotocols, _context.Origin == "null" ? null : _context.Origin, _connect.Token).AsTask();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(loop);
            }

            try
            {
                channel = await connecting.WaitAsync(_left.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_left.IsCancellationRequested)
            {
                // The document left during the handshake: a connection that still arrives is closed.
                _ = AbandonAsync(connecting, _timers);
                return;
            }
        }
        catch (Exception e) when (e is ResourceResolverException or OperationCanceledException or InvalidOperationException or System.IO.IOException)
        {
            await _context.SwitchToLoopAsync().ConfigureAwait(false);
            FailConnection();
            return;
        }

        bool arrivedLate;
        lock (_gate)
        {
            arrivedLate = _gone;
            _held = arrivedLate ? null : channel;
        }

        if (arrivedLate)
        {
            await FinishAsync(channel, null, [new Outgoing(null, 0, GoingAway, "")], _timers).ConfigureAwait(false);
            return;
        }

        await _context.SwitchToLoopAsync().ConfigureAwait(false);
        if (_readyState != Connecting)
        {
            // close() ran while the handshake was in flight: the connection is dropped and the socket reports a failure.
            await channel.DisposeAsync().ConfigureAwait(false);
            await _context.SwitchToLoopAsync().ConfigureAwait(false);
            FailConnection();
            return;
        }

        _channel = channel;
        string selected = channel.Protocol;
        _protocol = selected;
        _readyState = Open;
        DispatchEvent(new Event("open"));
        await _context.OnLoop(ReceiveLoopAsync(channel)).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(IWebSocketChannel channel)
    {
        while (true)
        {
            WebSocketMessage? message;
            try
            {
                message = await channel.ReceiveAsync(_io.Token).AsTask().WaitAsync(_left.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_left.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is ResourceResolverException or OperationCanceledException or InvalidOperationException or System.IO.IOException or ObjectDisposedException)
            {
                await _context.SwitchToLoopAsync().ConfigureAwait(false);
                ConnectionClosed(null, "", false);
                await channel.DisposeAsync().ConfigureAwait(false);
                return;
            }

            if (_gone)
            {
                return;
            }

            await _context.SwitchToLoopAsync().ConfigureAwait(false);
            if (message is not { } m)
            {
                ushort? code = channel.CloseCode;
                ConnectionClosed(code ?? 1005, channel.CloseReason, true);
                await channel.DisposeAsync().ConfigureAwait(false);
                return;
            }

            if (_readyState != Open)
            {
                continue;
            }

            // WebSockets "When a WebSocket message has been received": text as a string, binary per binaryType.
            object data = m.IsText
                ? new UTF8Encoding(false, false).GetString(m.Data.Span)
                : _binaryType == BinaryType.Blob
                    ? new Blob(new BlobBytes(m.Data.ToArray(), 0, m.Data.Length), "")
                    : (Memory<byte>)m.Data.ToArray();
            DispatchEvent(new MessageEvent("message", new MessageEventInit { Data = data, Origin = Origin() }).Trust());
        }
    }

    // The sender runs one message at a time so the order of send() calls is the order on the wire, and bufferedAmount falls as each is taken.
    private void Pump()
    {
        if (_pumping || _channel is null)
        {
            return;
        }

        _pumping = true;
        _ = PumpAsync(_channel);
    }

    private async Task PumpAsync(IWebSocketChannel channel)
    {
        while (true)
        {
            Outgoing item;
            if (!_outgoing.TryDequeue(out item))
            {
                _pumping = false;
                return;
            }

            try
            {
                _sending = Transmit(channel, item, _io.Token);
                await _sending.WaitAsync(_left.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_left.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is ResourceResolverException or OperationCanceledException or InvalidOperationException or System.IO.IOException or ObjectDisposedException)
            {
                await _context.SwitchToLoopAsync().ConfigureAwait(false);
                _outgoing.Clear();
                _pumping = false;
                return;
            }

            await _context.SwitchToLoopAsync().ConfigureAwait(false);
            _bufferedAmount -= Math.Min(_bufferedAmount, item.Size);
        }
    }

    private static Task Transmit(IWebSocketChannel channel, Outgoing item, CancellationToken cancellationToken) => item.Message is { } message
        ? channel.SendAsync(message, cancellationToken).AsTask()
        : channel.CloseAsync(item.CloseCode, item.CloseReason, cancellationToken).AsTask();

    bool Hosting.IPageConnection.IsOpen => _readyState != Closed;

    // WebSockets "make disappear": no events at the page.
    void Hosting.IPageConnection.Disappear()
    {
        _suspended = false;
        if (LetGo())
        {
            _readyState = Closed;
            _closedEventSent = true;
        }
    }

    // A page kept for going back to holds no connection. As Chrome 156 does, the socket looks as it was left until the page is shown again,
    // and then reports how it ended.
    void Hosting.IPageConnection.Suspend()
    {
        if (_readyState != Closed)
        {
            _suspended = LetGo();
        }
    }

    void Hosting.IPageConnection.Resume()
    {
        if (!_suspended)
        {
            return;
        }

        _suspended = false;
        // A close() the page made itself is reported as it asked; anything else as a dropped connection.
        bool asked = _readyState == Closing && !_failRequested;
        _context.QueueTask(TaskSource.Networking, () => ConnectionClosed(asked ? _closeCode : (ushort)1006, asked ? _closeReason : "", asked));
    }

    // Ends the connection: one that never opened is dropped, an open one gets what send() had queued and then a close with 1001, unless
    // close() already started the closing handshake. False when that was done before.
    private bool LetGo()
    {
        IWebSocketChannel? channel;
        lock (_gate)
        {
            if (_gone)
            {
                return false;
            }

            _gone = true;
            (channel, _held) = (_held, null);
        }

        // First: what waits below must see that it was let go, not that the connection failed.
        _left.Cancel();
        if (channel is null)
        {
            _connect.Cancel();
            return true;
        }

        _channel = null;
        List<Outgoing> rest = [.. _outgoing];
        _outgoing.Clear();
        if (_readyState == Open)
        {
            rest.Add(new Outgoing(null, 0, GoingAway, ""));
        }

        // As for connecting: the host's continuations must not wait on a loop that has ended or is held.
        SynchronizationContext? loop = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            // Nothing below refers to this object, so the document can be collected while a slow server is still being written to.
            _ = EndAsync(channel, _sending, rest, _io, _timers);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(loop);
        }

        return true;
    }

    private static async Task EndAsync(IWebSocketChannel channel, Task? sending, List<Outgoing> rest, CancellationTokenSource io, IScheduler timers)
    {
        await FinishAsync(channel, sending, rest, timers).ConfigureAwait(false);
        await io.CancelAsync().ConfigureAwait(false);
    }

    private static async Task AbandonAsync(Task<IWebSocketChannel> connecting, IScheduler timers)
    {
        IWebSocketChannel channel;
        try
        {
            channel = await connecting.ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return;
        }

        await FinishAsync(channel, null, [new Outgoing(null, 0, GoingAway, "")], timers).ConfigureAwait(false);
    }

    // Sends what is left and disposes of the channel. A peer that stops reading is given up on after the limit.
    private static async Task FinishAsync(IWebSocketChannel channel, Task? sending, List<Outgoing> rest, IScheduler timers)
    {
        // Not disposed: the timer may fire as it is being cancelled.
        CancellationTokenSource limit = new();
        Task sent = SendRestAsync(channel, sending, rest, limit.Token);
        using (sent.IsCompleted ? null : timers.Schedule(s_closeLimit, limit.Cancel))
        {
            await sent.ConfigureAwait(false);
        }

        try
        {
            await channel.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Nobody is left to tell.
        }
    }

    private static async Task SendRestAsync(IWebSocketChannel channel, Task? sending, List<Outgoing> rest, CancellationToken limit)
    {
        try
        {
            if (sending is not null)
            {
                await sending.WaitAsync(limit).ConfigureAwait(false);
            }

            foreach (Outgoing item in rest)
            {
                await Transmit(channel, item, limit).WaitAsync(limit).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The connection is already broken or too slow; disposing of it is what is left.
        }
    }

    // WebSockets "fail the WebSocket connection": the socket never opened or dropped; error, then close with 1006.
    private void FailConnection()
    {
        if (_closedEventSent)
        {
            return;
        }

        ConnectionClosed(1006, "", false);
    }

    // WebSockets "the WebSocket connection is closed": readyState CLOSED; error when it was not clean; then close.
    private void ConnectionClosed(ushort? code, string reason, bool clean)
    {
        if (_closedEventSent)
        {
            return;
        }

        _closedEventSent = true;
        _readyState = Closed;
        _outgoing.Clear();
        if (!clean)
        {
            DispatchEvent(new Event("error"));
        }

        DispatchEvent(new CloseEvent("close", new CloseEventInit { WasClean = clean, Code = code ?? 1006, Reason = reason }));
    }

    private string Origin() => _urlOrigin ??= UrlParser.Parse(_url, null)?.SerializeOrigin() ?? "null";

    private string? _urlOrigin;

    private static string Scrub(string s) => PercentEncoding.ScrubSurrogates(s);

    private static string Shorten(string s) => s.Length > 100 ? s[..100] + "..." : s;
}
