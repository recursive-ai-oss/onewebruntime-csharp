using System;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Behaviour of <c>EventSource</c> (HTML §9.2 "Server-sent events"): one long <c>GET</c> through the fetch algorithm, its body parsed as an
/// event stream, and reconnection after the stream ends or the network fails.
/// </summary>
/// <remarks>
/// <para><b>Reconnection.</b> The delay is 3000 ms until the stream sets another with <c>retry</c>; it is timed with the host's scheduler, so a
/// manual clock controls it exactly. A reconnect sends <c>Last-Event-ID</c> when an event carried an <c>id</c>. A response that is not
/// <c>200</c> with <c>text/event-stream</c>, a stream that overflows the parser's limits, or <c>close()</c> ends the source for good (readyState
/// <c>CLOSED</c>); a network error or the end of the stream reconnects after firing <c>error</c>.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
public partial class EventSource : Hosting.IPageConnection
{
    /// <summary>The reconnection time in milliseconds a new source starts with (HTML §9.2.? "reconnection time", implementation-defined).</summary>
    internal const long DefaultReconnectionTime = 3000;

    private WebContext _context = null!;
    private UrlRecord _target = null!;
    private bool _withCredentials;
    private ushort _readyState = Connecting;
    private string _lastEventId = "";
    private long _reconnectionTime = DefaultReconnectionTime;
    private long _epoch;
    private Action<object?>? _abortFetch;
    private IDisposable? _timer;
    private ushort? _suspended;
    private string _eventOrigin = "null";

    // HTML §9.2.2 constructor.
    private partial void Construct(string url, EventSourceInit? eventSourceInitDict)
    {
        _context = WebContext.Current;
        UrlRecord? baseRecord = _context.BaseUrl is null ? null : UrlParser.Parse(_context.BaseUrl.AbsoluteUri, null);
        UrlRecord? parsed = UrlParser.Parse(url, baseRecord);
        if (parsed is null)
        {
            throw new DomException("Failed to construct 'EventSource': Cannot parse url '" + (url.Length > 100 ? url[..100] : url) + "'", "SyntaxError");
        }

        _target = parsed;
        _withCredentials = eventSourceInitDict?.WithCredentials ?? false;
        _eventOrigin = parsed.SerializeOrigin();
        Connect();
        ((_context.Loop as Hosting.HtmlEventLoop)?.Owner as Hosting.ScriptingContext)?.TrackConnection(this);
    }

    bool Hosting.IPageConnection.IsOpen => _readyState != Closed;

    // HTML "unloading document cleanup steps": the stream of a document that goes away is closed, without an event.
    void Hosting.IPageConnection.Disappear() => Close();

    // A page kept for going back to holds no connection. In Chrome 156 such a page finds its stream as it left it, so the connection is
    // made again without an event, from the last event it had.
    void Hosting.IPageConnection.Suspend()
    {
        if (_readyState == Closed)
        {
            return;
        }

        _suspended = _readyState;
        _epoch++;
        Stop();
    }

    void Hosting.IPageConnection.Resume()
    {
        if (_suspended is { } was)
        {
            _suspended = null;
            Connect(resuming: was == Open);
        }
    }

    /// <summary>The resolved URL of the event stream (<c>url</c>).</summary>
    public virtual partial string Url => _target.Serialize();

    /// <summary>Whether the request carries credentials to other origins (<c>withCredentials</c>).</summary>
    public virtual partial bool WithCredentials => _withCredentials;

    /// <summary>The state: <see cref="Connecting"/>, <see cref="Open"/> or <see cref="Closed"/> (<c>readyState</c>).</summary>
    public virtual partial ushort ReadyState => _readyState;

    /// <summary>Stops the connection and any reconnection for good (<c>close()</c>).</summary>
    public virtual partial void Close()
    {
        _epoch++;
        _readyState = Closed;
        _suspended = null;
        Stop();
    }

    private void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        _abortFetch?.Invoke(null);
        _abortFetch = null;
    }

    // HTML §9.2.? "reestablish the connection" / initial connection: queue the fetch in a networking task.
    private void Connect(bool resuming = false)
    {
        long epoch = ++_epoch;
        _readyState = resuming ? Open : Connecting;
        _ = RunAsync(epoch, resuming);
    }

    private async Task RunAsync(long epoch, bool resuming)
    {
        FetchController? controller = null;
        try
        {
            await _context.SwitchToLoopAsync().ConfigureAwait(false);
            if (epoch != _epoch)
            {
                return;
            }

            FetchRequestData request = new()
            {
                Method = "GET",
                UrlList = [_target],
                Mode = RequestMode.Cors,
                NoPreflight = true,
                Credentials = _withCredentials ? RequestCredentials.Include : RequestCredentials.SameOrigin,
                Cache = RequestCache.NoStore,
                Redirect = RequestRedirect.Follow,
                Kind = ResourceKind.EventSource,
                Origin = _context.Origin,
            };
            request.Headers.Append("Accept", "text/event-stream");
            request.Headers.Append("Cache-Control", "no-store");
            if (_lastEventId.Length > 0)
            {
                request.Headers.Append("Last-Event-ID", _lastEventId);
            }

            controller = new FetchController();
            _abortFetch = controller.Abort;
            FetchResponseData response = await _context.OnLoop(FetchEngine.FetchAsync(_context, request, controller)).ConfigureAwait(false);
            if (epoch != _epoch)
            {
                return;
            }

            if (response.IsNetworkError)
            {
                Reestablish(epoch);
                return;
            }

            string essence = RecursiveAI.OneWebRuntime.Fetch.MimeType.Extract(response.Headers)?.Essence ?? "";
            if (response.Status != 200 || essence != "text/event-stream")
            {
                FailConnection(epoch, controller);
                return;
            }

            if (response.UrlList.Count > 0)
            {
                _eventOrigin = response.UrlList[^1].SerializeOrigin();
            }

            // HTML "announce the connection".
            _readyState = Open;
            if (!resuming)
            {
                DispatchEvent(new Event("open"));
            }

            if (epoch != _epoch)
            {
                return;
            }

            await _context.OnLoop(ReadStreamAsync(epoch, response, controller)).ConfigureAwait(false);
        }
        catch (Exception e) when (epoch == _epoch && e is ArgumentException or StreamRejectedException or OperationCanceledException or DomException)
        {
            Reestablish(epoch);
        }
        finally
        {
            if (epoch != _epoch)
            {
                controller?.Dispose();
            }
        }
    }

    private async Task ReadStreamAsync(long epoch, FetchResponseData response, FetchController controller)
    {
        EventStreamParser? parser = null;
        parser = new EventStreamParser(
            e =>
            {
                _lastEventId = e.LastEventId;
                DispatchEvent(new MessageEvent(e.Type, new MessageEventInit { Data = e.Data, Origin = _eventOrigin, LastEventId = e.LastEventId }).Trust());
                if (epoch != _epoch)
                {
                    // A handler called close(): the rest of the chunk is not dispatched.
                    parser!.Stopped = true;
                }
            },
            _lastEventId);
        if (response.Body is null)
        {
            Reestablish(epoch);
            return;
        }

        ReadableStreamDefaultReader reader = new(response.Body.Stream);
        while (true)
        {
            ReadableStreamReadResult result;
            try
            {
                result = await _context.ReadOnLoop(reader).ConfigureAwait(false);
            }
            catch (Exception e) when (e is StreamRejectedException or ArgumentException or System.IO.IOException or DomException)
            {
                if (epoch == _epoch)
                {
                    Reestablish(epoch);
                }

                return;
            }

            if (epoch != _epoch)
            {
                parser.Stopped = true;
                return;
            }

            if (result.Done == true)
            {
                parser.Finish();
                if (parser.ReconnectionTime is { } done)
                {
                    _reconnectionTime = done;
                }

                Reestablish(epoch);
                return;
            }

            ReadOnlyMemory<byte> chunk = result.Value switch
            {
                Memory<byte> m => m,
                byte[] a => a,
                ReadOnlyMemory<byte> rm => rm,
                ByteView v => v.Memory,
                _ => default,
            };
            long generation = _epoch;
            parser.Feed(chunk.Span);
            if (generation != _epoch)
            {
                // An event handler called close().
                parser.Stopped = true;
                return;
            }

            if (parser.ReconnectionTime is { } retry)
            {
                _reconnectionTime = retry;
            }

            if (parser.Overflowed)
            {
                FailConnection(epoch, controller);
                return;
            }
        }
    }

    // HTML "fail the connection": readyState CLOSED, then error; no reconnection.
    private void FailConnection(long epoch, FetchController? controller)
    {
        if (epoch != _epoch)
        {
            return;
        }

        _epoch++;
        _readyState = Closed;
        controller?.Abort(null);
        _abortFetch = null;
        DispatchEvent(new Event("error"));
    }

    // HTML "reestablish the connection": CONNECTING, error, wait the reconnection time, connect again.
    private void Reestablish(long epoch)
    {
        if (epoch != _epoch || _readyState == Closed)
        {
            return;
        }

        _abortFetch?.Invoke(null);
        _abortFetch = null;
        _readyState = Connecting;
        DispatchEvent(new Event("error"));
        if (epoch != _epoch || _readyState != Connecting)
        {
            return;
        }

        IScheduler? scheduler = _context.Scheduler;
        if (scheduler is null)
        {
            return;
        }

        _timer?.Dispose();
        long wait = _reconnectionTime;
        _timer = scheduler.Schedule(TimeSpan.FromMilliseconds(wait), () =>
            _context.QueueTask(TaskSource.Networking, () =>
            {
                if (epoch == _epoch && _readyState == Connecting)
                {
                    Connect();
                }
            }));
    }
}
