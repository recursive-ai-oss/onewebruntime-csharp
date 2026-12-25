using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>Behaviour of <c>XMLHttpRequestUpload</c>: an event target with no members of its own.</summary>
public partial class XMLHttpRequestUpload
{
    // XHR send(): upload listeners force a preflight, as they can watch the request body go out.
    internal bool HasListeners { get; private set; }

    internal override RecursiveAI.OneHtml.Events.ListenerToken AddCore(string type, RecursiveAI.OneHtml.Events.EventCallback callback, RecursiveAI.OneHtml.Events.ListenerOptions options, object key)
    {
        HasListeners = true;
        return base.AddCore(type, callback, options, key);
    }

    internal override void SetHandlerCore(string type, RecursiveAI.OneHtml.Events.EventCallback? handler)
    {
        HasListeners |= handler is not null;
        base.SetHandlerCore(type, handler);
    }

    internal XMLHttpRequestUpload(bool internalOnly)
        : this()
    {
        _ = internalOnly;
    }
}

/// <summary>
/// Behaviour of <c>XMLHttpRequest</c> (XMLHttpRequest Standard §4). It runs over the same fetch algorithm as <c>fetch()</c>; events
/// are dispatched from networking tasks of the event loop.
/// </summary>
/// <remarks>
/// <para><b>Synchronous requests.</b> <c>open(method, url, false)</c> is supported as the standard defines it for a window:
/// <c>send()</c> blocks the event-loop thread until the response is complete, so the host's resolver must finish without the loop
/// thread (the engine clears the synchronization context while it waits so awaits inside the resolver do not need it). A synchronous
/// request throws <c>InvalidAccessError</c> from <c>open()</c> when a timeout, <c>withCredentials</c> or a <c>responseType</c> is set, and
/// when they are set afterwards, as the standard requires of a window. No <c>loadstart</c>, <c>progress</c> or intermediate
/// <c>readystatechange</c> events fire for it.</para>
/// <para><b>Documents.</b> <c>responseType = "document"</c> parses HTML responses with OneHtml's parser; XML responses are not parsed
/// (the response is <c>null</c>).</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
public partial class XMLHttpRequest
{
    private const long ProgressChunkBytes = 1 << 16;

    private ushort _state = Unsent;
    private bool _sendFlag;
    private bool _uploadComplete;
    private bool _bodyless;
    private bool _timedOut;
    private bool _async = true;
    private bool _withCredentials;
    private uint _timeout;
    private XMLHttpRequestResponseType _responseType = XMLHttpRequestResponseType.Empty;
    private XMLHttpRequestUpload? _upload;
    private string _method = "GET";
    private UrlRecord? _url;
    private HeaderList _authorHeaders = new();
    private FetchResponseData? _response;
    private ArrayBufferWriter<byte> _received = new();
    private Action<object?>? _abortFetch;
    private MimeType? _overrideMime;
    private long _generation;
    private double _sendStartedAt;
    private IDisposable? _timer;
    private object? _responseObject;
    private bool _responseObjectReady;
    private long _bodyLength;

    // XHR §4.3 constructor: a request in the UNSENT state; all state starts at its field defaults.
    private partial void Construct() => _generation = 0;

    /// <summary>The state: <see cref="Unsent"/>, <see cref="Opened"/>, <see cref="HeadersReceived"/>, <see cref="Loading"/> or <see cref="Done"/>.</summary>
    public virtual partial ushort ReadyState => _state;

    /// <summary>Whether cross-origin requests carry credentials (<c>withCredentials</c>).</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when set after <c>send()</c> or in the <c>HEADERS_RECEIVED</c>, <c>LOADING</c> or <c>DONE</c> state; <c>InvalidAccessError</c> for a synchronous request.</exception>
    public virtual partial bool WithCredentials
    {
        get => _withCredentials;
        set
        {
            if ((_state is not (Unsent or Opened)) || _sendFlag)
            {
                throw new DomException("Failed to set the 'withCredentials' property on 'XMLHttpRequest': The value may only be set if the object's state is UNSENT or OPENED.", "InvalidStateError");
            }

            _withCredentials = value;
        }
    }

    /// <summary>The object that receives events about the request body upload (<c>upload</c>).</summary>
    public virtual partial XMLHttpRequestUpload Upload => _upload ??= new XMLHttpRequestUpload(true);

    /// <summary>The final URL of the response without its fragment, or empty (<c>responseURL</c>).</summary>
    public virtual partial string ResponseURL => _response is { UrlList.Count: > 0 } r ? r.UrlList[^1].Serialize(excludeFragment: true) : "";

    /// <summary>The HTTP status, 0 before the headers arrived and after an error (<c>status</c>).</summary>
    public virtual partial ushort Status => _state is Unsent or Opened || _response is null or { IsNetworkError: true } ? (ushort)0 : (ushort)_response.Status;

    /// <summary>The status message (<c>statusText</c>).</summary>
    public virtual partial string StatusText => _state is Unsent or Opened || _response is null or { IsNetworkError: true } ? "" : _response.StatusText;

    /// <summary>The kind of <see cref="Response"/> the request produces; empty means text (<c>responseType</c>).</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> in the <c>LOADING</c> and <c>DONE</c> states; <c>InvalidAccessError</c> for a synchronous request.</exception>
    public virtual partial XMLHttpRequestResponseType ResponseType
    {
        get => _responseType;
        set
        {
            if (_state is Loading or Done)
            {
                throw new DomException("Failed to set the 'responseType' property on 'XMLHttpRequest': The response type cannot be set if the object's state is LOADING or DONE.", "InvalidStateError");
            }

            if (!_async && _state == Opened)
            {
                throw new DomException("Failed to set the 'responseType' property on 'XMLHttpRequest': The response type cannot be changed for synchronous requests made from a document.", "InvalidAccessError");
            }

            _responseType = value;
        }
    }

    /// <summary>The time in milliseconds after which the request is cancelled with a <c>timeout</c> event; 0 for none (<c>timeout</c>).</summary>
    public virtual partial uint Timeout
    {
        get => _timeout;
        set
        {
            if (!_async && _state == Opened)
            {
                throw new DomException("Failed to set the 'timeout' property on 'XMLHttpRequest': Timeouts cannot be set for synchronous requests made from a document.", "InvalidAccessError");
            }

            _timeout = value;
            if (_sendFlag && _timer is not null)
            {
                ArmTimer();
            }
        }
    }

    /// <summary>The response in the form <see cref="ResponseType"/> names: a string for empty and <c>text</c>, <see cref="Memory{T}"/> of byte for <c>arraybuffer</c>, a <see cref="Blob"/>, a <see cref="Document"/>, or a parsed JSON value (<c>response</c>).</summary>
    public virtual partial object? Response
    {
        get
        {
            if (_responseType is XMLHttpRequestResponseType.Empty or XMLHttpRequestResponseType.Text)
            {
                return TextResponse();
            }

            if (_state != Done || _response is null or { IsNetworkError: true })
            {
                return null;
            }

            if (_responseObjectReady)
            {
                return _responseObject;
            }

            _responseObject = _responseType switch
            {
                XMLHttpRequestResponseType.Arraybuffer => (Memory<byte>)_received.WrittenSpan.ToArray(),
                XMLHttpRequestResponseType.Blob => MakeBlob(),
                XMLHttpRequestResponseType.Document => MakeDocument(),
                XMLHttpRequestResponseType.Json => MakeJson(),
                _ => null,
            };
            _responseObjectReady = true;
            return _responseObject;
        }
    }

    /// <summary>The response as text (<c>responseText</c>); an <c>InvalidStateError</c> unless <see cref="ResponseType"/> is empty or <c>text</c>.</summary>
    public virtual partial string ResponseText
    {
        get
        {
            if (_responseType is not (XMLHttpRequestResponseType.Empty or XMLHttpRequestResponseType.Text))
            {
                throw new DomException("Failed to read the 'responseText' property from 'XMLHttpRequest': The value is only accessible if the object's 'responseType' is '' or 'text' (was '" + _responseType.ToIdlString() + "').", "InvalidStateError");
            }

            return TextResponse();
        }
    }

    /// <summary>The response parsed as a document when <see cref="ResponseType"/> is empty or <c>document</c> (<c>responseXML</c>).</summary>
    public virtual partial Document? ResponseXML
    {
        get
        {
            if (_responseType is not (XMLHttpRequestResponseType.Empty or XMLHttpRequestResponseType.Document))
            {
                throw new DomException("Failed to read the 'responseXML' property from 'XMLHttpRequest': The value is only accessible if the object's 'responseType' is '' or 'document' (was '" + _responseType.ToIdlString() + "').", "InvalidStateError");
            }

            if (_state != Done || _response is null or { IsNetworkError: true })
            {
                return null;
            }

            if (_responseType == XMLHttpRequestResponseType.Empty)
            {
                // XHR §4.7.? "document response": with the default type only XML responses make a document.
                return FinalMime().IsXml ? MakeDocument() as Document : null;
            }

            if (!_responseObjectReady)
            {
                _responseObject = MakeDocument();
                _responseObjectReady = true;
            }

            return _responseObject as Document;
        }
    }

    /// <summary>Prepares a request (XHR §4.5 <c>open()</c>), asynchronous with no credentials.</summary>
    public virtual partial void Open(string method, string url) => OpenCore(method, url, true, null, null);

    /// <summary>Prepares a request (XHR §4.5 <c>open()</c>).</summary>
    /// <param name="method">An HTTP method token; <c>CONNECT</c>, <c>TRACE</c> and <c>TRACK</c> are a <c>SecurityError</c>.</param>
    /// <param name="url">Parsed against the document's base URL; a failure is a <c>SyntaxError</c>.</param>
    /// <param name="async">False for a synchronous request; see the class remarks.</param>
    /// <param name="username">Replaces the user name of the URL when not null.</param>
    /// <param name="password">Replaces the password of the URL when not null.</param>
    public virtual partial void Open(string method, string url, bool async, string? username, string? password) => OpenCore(method, url, async, username, password);

    private void OpenCore(string method, string url, bool async, string? username, string? password)
    {
        if (!HeaderRules.IsToken(method))
        {
            throw new DomException("Failed to execute 'open' on 'XMLHttpRequest': '" + Trim(method) + "' is not a valid HTTP method.", "SyntaxError");
        }

        if (HeaderRules.IsForbiddenMethod(method))
        {
            throw new DomException("Failed to execute 'open' on 'XMLHttpRequest': '" + method + "' HTTP method is unsupported.", "SecurityError");
        }

        WebContext context = WebContext.Current;
        UrlRecord? baseRecord = context.BaseUrl is null ? null : UrlParser.Parse(context.BaseUrl.AbsoluteUri, null);
        UrlRecord? parsed = UrlParser.Parse(url, baseRecord);
        if (parsed is null)
        {
            throw new DomException("Failed to execute 'open' on 'XMLHttpRequest': Invalid URL", "SyntaxError");
        }

        if (!async && (_timeout != 0 || _withCredentials || _responseType != XMLHttpRequestResponseType.Empty))
        {
            throw new DomException("Failed to execute 'open' on 'XMLHttpRequest': Synchronous requests must not set a timeout, withCredentials or a responseType.", "InvalidAccessError");
        }

        if (parsed.Host is not null && !parsed.CannotHaveUsernamePasswordPort)
        {
            if (username is not null)
            {
                parsed.Username = PercentEncoding.EncodeString(username, PercentEncodeSet.UserInfo);
            }

            if (password is not null)
            {
                parsed.Password = PercentEncoding.EncodeString(password, PercentEncodeSet.UserInfo);
            }
        }

        TerminateFetch();
        _generation++;
        _method = HeaderRules.NormalizeMethod(method);
        _url = parsed;
        _async = async;
        _authorHeaders = new HeaderList();
        _sendFlag = false;
        _timedOut = false;
        _response = FetchResponseData.NetworkError("");
        _received = new ArrayBufferWriter<byte>();
        _responseObject = null;
        _responseObjectReady = false;
        if (_state != Opened)
        {
            _state = Opened;
            FireReadyStateChange();
        }
    }

    /// <summary>Adds a request header (XHR §4.5 <c>setRequestHeader()</c>); forbidden request headers are ignored; repeated names combine with a comma.</summary>
    public virtual partial void SetRequestHeader(string name, string value)
    {
        if (_state != Opened)
        {
            throw new DomException("Failed to execute 'setRequestHeader' on 'XMLHttpRequest': The object's state must be OPENED.", "InvalidStateError");
        }

        if (_sendFlag)
        {
            throw new DomException("Failed to execute 'setRequestHeader' on 'XMLHttpRequest': The object's state must be OPENED.", "InvalidStateError");
        }

        value = HeaderRules.Normalize(value);
        if (!HeaderRules.IsToken(name) || !HeaderRules.IsByteString(value) || !HeaderRules.IsValidValue(value))
        {
            throw new DomException("Failed to execute 'setRequestHeader' on 'XMLHttpRequest': '" + Trim(name) + "' is not a valid HTTP header field name or its value is invalid.", "SyntaxError");
        }

        if (HeaderRules.IsForbiddenRequestHeader(name, value))
        {
            return;
        }

        _authorHeaders.Append(name, value);
        string combined = _authorHeaders.Get(name)!;
        _authorHeaders.Set(name, combined);
    }

    /// <summary>Sends the request (XHR §4.5 <c>send()</c>); the body may be a string, <see cref="Blob"/>, byte buffer, <see cref="FormData"/> or <see cref="URLSearchParams"/>, and is ignored for <c>GET</c> and <c>HEAD</c>.</summary>
    public virtual partial void Send(object? body)
    {
        if (_state != Opened || _sendFlag)
        {
            throw new DomException("Failed to execute 'send' on 'XMLHttpRequest': The object's state must be OPENED.", "InvalidStateError");
        }

        WebContext context = WebContext.Current;
        FetchBody? requestBody = null;
        if (_method is not ("GET" or "HEAD") && body is not null)
        {
            if (body is ReadableStream)
            {
                throw WebErrors.TypeError("Failed to execute 'send' on 'XMLHttpRequest': A ReadableStream is not a valid request body.");
            }

            requestBody = FetchBody.Extract(body, out string? contentType);
            if (contentType is not null && !_authorHeaders.Contains("content-type"))
            {
                _authorHeaders.Set("Content-Type", contentType);
            }
        }

        FetchRequestData request = new()
        {
            Method = _method,
            UrlList = [_url!],
            Headers = _authorHeaders.Clone(),
            Body = requestBody,
            Mode = RequestMode.Cors,
            Credentials = _withCredentials ? RequestCredentials.Include : RequestCredentials.SameOrigin,
            Redirect = RequestRedirect.Follow,
            Kind = Host.ResourceKind.Xhr,
            Origin = context.Origin,
            UseCorsPreflight = _upload is { HasListeners: true },
        };

        _uploadComplete = requestBody is null;
        _bodyless = _uploadComplete;
        _sendFlag = true;
        _timedOut = false;
        long generation = ++_generation;
        _bodyLength = requestBody?.Length ?? 0;
        FetchController controller = new() { Synchronous = !_async };
        _abortFetch = controller.Abort;
        _sendStartedAt = context.Clock.MonotonicMilliseconds;
        if (!_async)
        {
            SendSynchronously(context, request, controller);
            return;
        }

        FireProgress(this, "loadstart", 0, 0);
        if (!_uploadComplete)
        {
            FireProgress(Upload, "loadstart", 0, _bodyLength);
        }

        if (_state != Opened || !_sendFlag || generation != _generation)
        {
            return;
        }

        ArmTimer();
        _ = RunAsync(context, request, controller, generation);
    }

    /// <summary>Cancels the request in progress (XHR §4.5 <c>abort()</c>): fires <c>abort</c> and <c>loadend</c>; a finished request returns to <c>UNSENT</c> without events.</summary>
        public virtual partial void Abort()
    {
        TerminateFetch();
        if (_state is Opened && _sendFlag || _state is HeadersReceived or Loading)
        {
            RequestErrorSteps("abort");
        }

        if (_state == Done)
        {
            _state = Unsent;
            _response = FetchResponseData.NetworkError("");
        }
    }

    /// <summary>The value of a response header, values of repeated headers joined by a comma and a space, or null (<c>getResponseHeader()</c>).</summary>
    public virtual partial string? GetResponseHeader(string name)
    {
        if (_state is Unsent or Opened || _response is null or { IsNetworkError: true } || !HeaderRules.IsToken(name))
        {
            return null;
        }

        return HeaderRules.IsForbiddenResponseHeaderName(name) ? null : _response.Headers.Get(name);
    }

    /// <summary>All response headers as <c>name: value</c> lines ending in CRLF, names lower-cased and sorted (<c>getAllResponseHeaders()</c>).</summary>
    public virtual partial string GetAllResponseHeaders()
    {
        if (_state is Unsent or Opened || _response is null or { IsNetworkError: true })
        {
            return "";
        }

        StringBuilder sb = new();
        foreach (KeyValuePair<string, string> h in _response.Headers.SortAndCombine())
        {
            if (!HeaderRules.IsForbiddenResponseHeaderName(h.Key))
            {
                sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
            }
        }

        return sb.ToString();
    }

    /// <summary>Overrides the MIME type (and so the charset) used to interpret the response (<c>overrideMimeType()</c>).</summary>
    public virtual partial void OverrideMimeType(string mime)
    {
        if (_state is Loading or Done)
        {
            throw new DomException("Failed to execute 'overrideMimeType' on 'XMLHttpRequest': MimeType cannot be overridden when the state is LOADING or DONE.", "InvalidStateError");
        }

        _overrideMime = MimeType.Parse(mime) ?? MimeType.Parse("application/octet-stream");
    }

    // ---- the fetch ------------------------------------------------------------------------------------------------------------

    private async Task RunAsync(WebContext context, FetchRequestData request, FetchController controller, long generation)
    {
        try
        {
            await context.SwitchToLoopAsync().ConfigureAwait(false);
            FetchResponseData response = await context.OnLoop(FetchEngine.FetchAsync(context, request, controller)).ConfigureAwait(false);
            if (generation != _generation)
            {
                return;
            }

            // XHR §4.5 "process request end-of-body": a response means the request body was sent (a network error means it was not).
            if (!_uploadComplete && !response.IsNetworkError)
            {
                _uploadComplete = true;
                if (_state != Opened || !_sendFlag)
                {
                    return;
                }

                FireProgress(Upload, "progress", _bodyLength, _bodyLength);
                FireProgress(Upload, "load", _bodyLength, _bodyLength);
                FireProgress(Upload, "loadend", _bodyLength, _bodyLength);
                if (generation != _generation)
                {
                    return;
                }
            }

            _response = response;
            if (response.IsNetworkError)
            {
                HandleErrors();
                return;
            }

            _state = HeadersReceived;
            FireReadyStateChange();
            if (generation != _generation || !_sendFlag)
            {
                return;
            }

            if (response.Body is null)
            {
                HandleEndOfBody();
                return;
            }

            await context.OnLoop(ReadBodyAsync(context, response.Body, generation)).ConfigureAwait(false);
        }
        catch (Exception e) when (generation == _generation)
        {
            if (e is OperationCanceledException or ArgumentException or StreamRejectedException or DomException)
            {
                _response = FetchResponseData.NetworkError(e.Message);
                HandleErrors();
            }
            else
            {
                throw;
            }
        }
    }

    // XHR §4.5 "process response" body chunk steps.
    private async Task ReadBodyAsync(WebContext context, FetchBody body, long generation)
    {
        ReadableStreamDefaultReader reader = new(body.Stream);
        long total = ContentLength();
        while (true)
        {
            ReadableStreamReadResult result;
            try
            {
                result = await context.ReadOnLoop(reader).ConfigureAwait(false);
            }
            catch (Exception e) when (e is StreamRejectedException or ArgumentException or IOException or DomException)
            {
                if (generation == _generation && _sendFlag)
                {
                    _response = FetchResponseData.NetworkError(e.Message);
                    HandleErrors();
                }

                return;
            }

            if (generation != _generation || !_sendFlag)
            {
                return;
            }

            if (result.Done == true)
            {
                HandleEndOfBody();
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
            _received.Write(chunk.Span);
            if (_state == HeadersReceived)
            {
                _state = Loading;
                FireReadyStateChange();
                if (generation != _generation || !_sendFlag)
                {
                    return;
                }
            }

            FireProgress(this, "progress", _received.WrittenCount, total);
            if (generation != _generation || !_sendFlag)
            {
                return;
            }
        }
    }

    // XHR §4.5 "handle response end-of-body".
    private void HandleEndOfBody()
    {
        if (!_sendFlag)
        {
            return;
        }

        long transmitted = _received.WrittenCount;
        long length = ContentLength();
        DisarmTimer();
        // Observed in Chrome: no progress event fires here (the one at the body chunk is the only one; an empty body has none),
        // although the standard fires one before load.
        _state = Done;
        _sendFlag = false;
        FireReadyStateChange();
        FireProgress(this, "load", transmitted, length);
        FireProgress(this, "loadend", transmitted, length);
    }

    // XHR §4.5 "handle errors".
    private void HandleErrors()
    {
        if (!_sendFlag)
        {
            return;
        }

        if (_timedOut)
        {
            RequestErrorSteps("timeout");
        }
        else if (_response is { IsNetworkError: true })
        {
            RequestErrorSteps("error");
        }
    }

    // XHR §4.5 "request error steps".
    private void RequestErrorSteps(string eventName)
    {
        _generation++;
        DisarmTimer();
        _state = Done;
        _sendFlag = false;
        _response = FetchResponseData.NetworkError("");
        _received = new ArrayBufferWriter<byte>();
        _responseObject = null;
        _responseObjectReady = false;
        if (!_async)
        {
            // The caller of a synchronous send() throws; the events still fire first.
        }

        FireReadyStateChange();
        // Observed in Chrome: abort() also fires abort and loadend at the upload object of a request that had no body, which the
        // standard's "upload complete flag" would skip (errors and timeouts do skip it, as the standard says).
        if (!_uploadComplete || (eventName == "abort" && _bodyless))
        {
            _uploadComplete = true;
            FireProgress(Upload, eventName, 0, 0);
            FireProgress(Upload, "loadend", 0, 0);
        }

        FireProgress(this, eventName, 0, 0);
        FireProgress(this, "loadend", 0, 0);
    }

    private void SendSynchronously(WebContext context, FetchRequestData request, FetchController controller)
    {
        using (controller)
        {
            SendSynchronouslyCore(context, request, controller);
        }
    }

    private void SendSynchronouslyCore(WebContext context, FetchRequestData request, FetchController controller)
    {
        FetchResponseData response;
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        using IDisposable blocking = WebContext.EnterBlockingWait();
        try
        {
            response = FetchEngine.FetchAsync(context, request, controller).GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        _uploadComplete = true;
        _response = response;
        if (response.IsNetworkError)
        {
            string message = response.ErrorMessage ?? "";
            RequestErrorSteps("error");
            throw new DomException("Failed to execute 'send' on 'XMLHttpRequest': Failed to load '" + _url!.Serialize(excludeFragment: true) + "'." + (message.Length > 0 ? " " + message : ""), "NetworkError");
        }

        if (response.Body is { Bytes: { } bytes })
        {
            _received.Write(bytes);
        }

        HandleEndOfBody();
    }

    private void TerminateFetch()
    {
        _timer?.Dispose();
        _timer = null;
        _abortFetch?.Invoke(null);
        _abortFetch = null;
    }

    private void ArmTimer()
    {
        DisarmTimer();
        WebContext context = WebContext.Current;
        if (_timeout == 0 || context.Scheduler is null || !_async)
        {
            return;
        }

        double elapsed = context.Clock.MonotonicMilliseconds - _sendStartedAt;
        double remaining = Math.Max(0, _timeout - elapsed);
        long generation = _generation;
        _timer = context.Scheduler.Schedule(TimeSpan.FromMilliseconds(remaining), () =>
            context.QueueTask(TaskSource.Networking, () =>
            {
                if (generation != _generation || !_sendFlag)
                {
                    return;
                }

                _timedOut = true;
                _abortFetch?.Invoke(null);
                RequestErrorSteps("timeout");
            }));
    }

    private void DisarmTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    // ---- events ----------------------------------------------------------------------------------------------------------------

    private void FireReadyStateChange() => DispatchEvent(new Event("readystatechange"));

    // XHR §3.? "fire a progress event": lengthComputable is true when the total is not zero.
    private static void FireProgress(EventTarget target, string type, long loaded, long total) =>
        target.DispatchEvent(new ProgressEvent(type, new ProgressEventInit { LengthComputable = total != 0, Loaded = loaded, Total = total }));

    // ---- response conversion ---------------------------------------------------------------------------------------------------

    private long ContentLength()
    {
        string? value = _response?.Headers.Get("content-length");
        return value is not null && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : 0;
    }

    // XHR "final MIME type": the override, else the response's MIME type, else text/xml.
    private MimeType FinalMime()
    {
        if (_overrideMime is not null)
        {
            return _overrideMime;
        }

        return (_response is null ? null : MimeType.Extract(_response.Headers)) ?? MimeType.Parse("text/xml")!;
    }

    // XHR "get a final encoding": the override's or response's charset parameter, else none.
    private WebEncoding? FinalEncoding()
    {
        string? charset = _overrideMime?.GetParameter("charset") ?? (_response is null ? null : MimeType.Extract(_response.Headers)?.GetParameter("charset"));
        return charset is null ? null : WebEncoding.ForLabel(charset);
    }

    // XHR §4.7 "text response".
    private string TextResponse()
    {
        if (_response is null or { IsNetworkError: true } || _state is not (Loading or Done))
        {
            return "";
        }

        // XHR §4.7.? "response" / "responseText": the decode of the bytes received so far with the final encoding, UTF-8 by default.
        WebEncoding fallback = FinalEncoding() ?? WebEncoding.Utf8;
        ReadOnlySpan<byte> bytes = _received.WrittenSpan;
        return WebEncoding.DecodeWithSniffing(bytes, fallback);
    }

    private Blob MakeBlob()
    {
        byte[] bytes = _received.WrittenSpan.ToArray();
        string type = FinalMime().ToString();
        return new Blob(new BlobBytes(bytes, 0, bytes.Length), Blob.NormalizeType(type));
    }

    private object? MakeJson()
    {
        if (_received.WrittenCount == 0)
        {
            return null;
        }

        try
        {
            return JsonValueCodec.Parse(new UTF8Encoding(false).GetBytes(JsonValueCodec.DecodeUtf8(_received.WrittenSpan)));
        }
        catch (DomException)
        {
            return null;
        }
    }

    // XHR "document response": HTML is parsed with OneHtml's parser; XML is not supported and gives null.
    private Document? MakeDocument()
    {
        MimeType mime = FinalMime();
        if (!mime.IsHtml)
        {
            return null;
        }

        WebContext context = WebContext.Current;
        string text = WebEncoding.DecodeWithSniffing(_received.WrittenSpan, FinalEncoding() ?? WebEncoding.Utf8);
        RecursiveAI.OneHtml.Mutation.MutableDocument parsed = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse(text);
        // HTML: a response document has no browsing context, like one DOMParser made. Its nodes can be adopted into the page that asked.
        DomHost host;
        if (DomHost.Ambient is { } page)
        {
            host = page.CreateSibling(parsed);
        }
        else
        {
            host = new(parsed, context.Seams);
            host.MakeWindowless();
        }

        // XHR "document response": the document's URL is the response's.
        if (Uri.TryCreate(ResponseURL, UriKind.Absolute, out Uri? url))
        {
            host.DocumentUrl = url;
        }

        return host.DocumentObject;
    }

    private static string Trim(string s) => s.Length > 64 ? s[..64] + "..." : s;
}
