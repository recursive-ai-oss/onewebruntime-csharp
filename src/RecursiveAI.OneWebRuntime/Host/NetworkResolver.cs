using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>Options of <see cref="NetworkResolver"/>.</summary>
public sealed class NetworkResolverOptions
{
    /// <summary>
    /// Decides whether a request may leave the process: called with every request URL (and every redirect target and WebSocket URL) before it is
    /// sent; return false to refuse it as a network error. Default: allow <c>http</c>, <c>https</c>, <c>ws</c> and <c>wss</c> to any host.
    /// </summary>
    public Func<Uri, bool>? Allow { get; init; }

    /// <summary>The <c>User-Agent</c> sent when the request does not name one; <c>null</c> sends none. Default <c>null</c>.</summary>
    public string? UserAgent { get; init; }

    /// <summary>How long connecting may take before the request fails. Default 30 seconds.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The most redirects followed for a request whose <see cref="ResourceRequest.Redirect"/> is <c>follow</c>. Default 20.</summary>
    public int MaxRedirects { get; init; } = 20;

    /// <summary>The largest WebSocket message accepted, in bytes. Default 64 MiB; a larger one closes the connection.</summary>
    public int MaxWebSocketMessageBytes { get; init; } = 64 * 1024 * 1024;
}

/// <summary>
/// A resolver that reaches the real network with <see cref="HttpClient"/> and <see cref="ClientWebSocket"/>. It is the default network
/// implementation a host opts into (<c>new WebHost { Resolver = new NetworkResolver() }</c>); nothing uses it unless a host does, and the
/// engine's behaviour code never touches the network itself.
/// </summary>
/// <remarks>
/// <para>It does not keep cookies or a cache, does not apply the Fetch <c>credentials</c> or <c>cache</c> modes, and does not enforce CORS:
/// those belong to a host with a policy. Compressed responses (gzip, deflate, brotli) are decompressed. Redirects are followed only when
/// the request asks for <c>follow</c>; a <c>manual</c> request gets the redirect response with its <c>Location</c> header.</para>
/// <para>Threading: safe to call from the event-loop thread; completes on thread-pool threads.</para>
/// </remarks>
public sealed class NetworkResolver : IResourceResolver, IDisposable
{
    private readonly NetworkResolverOptions _options;
    private readonly HttpClient _client;
    private readonly HttpClient _identity;

    /// <summary>Creates a resolver.</summary>
    /// <param name="options">Policy and limits; null for the defaults.</param>
    public NetworkResolver(NetworkResolverOptions? options = null)
    {
        _options = options ?? new NetworkResolverOptions();
        _client = Client(DecompressionMethods.All);
        _identity = Client(DecompressionMethods.None);
    }

    private HttpClient Client(DecompressionMethods decompression) => new(
        new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = decompression,
            UseCookies = false,
            ConnectTimeout = _options.ConnectTimeout,
        },
        disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

    /// <inheritdoc />
    public void Dispose()
    {
        _client.Dispose();
        _identity.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string method = request.Method;
        Uri url = request.Url;
        ReadOnlyMemory<byte> body = request.Body;
        Stream? bodyStream = request.BodyStream;
        List<KeyValuePair<string, string>> headers = [.. request.Headers];
        // HttpClient adds its own codings to Accept-Encoding, so a request for the bytes as they are goes through one that adds none.
        bool identity = headers.Exists(h => h.Key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase) && h.Value == "identity");
        for (int redirects = 0; ; redirects++)
        {
            if (!IsAllowed(url) || url.Scheme is not ("http" or "https"))
            {
                throw new ResourceResolverException("The host does not allow requests to " + url);
            }

            HttpResponseMessage response;
            try
            {
                using HttpRequestMessage message = BuildMessage(method, url, headers, body, bodyStream, request.Referrer);
                response = await (identity ? _identity : _client).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new ResourceResolverException("Network error for " + url + ": " + e.Message, e);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ResourceResolverException("The request to " + url + " timed out.");
            }

            int status = (int)response.StatusCode;
            if (request.Redirect == "follow" && status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                Uri target = location.IsAbsoluteUri ? location : new Uri(url, location);
                response.Dispose();
                if (redirects >= _options.MaxRedirects)
                {
                    throw new ResourceResolverException("Too many redirects for " + request.Url);
                }

                if ((status is 301 or 302 && method == "POST") || (status == 303 && method is not ("GET" or "HEAD")))
                {
                    method = "GET";
                    body = default;
                    bodyStream = null;
                    headers.RemoveAll(h => h.Key.StartsWith("content-", StringComparison.OrdinalIgnoreCase));
                }
                else if (bodyStream is not null)
                {
                    throw new ResourceResolverException("A streamed request body cannot be sent again after a redirect.");
                }

                url = target;
                continue;
            }

            return ToResourceResponse(response, url, identity, cancellationToken);
        }
    }

    private static Stream? Decoded(Stream content, string coding) => coding.ToLowerInvariant() switch
    {
        "gzip" or "x-gzip" => new GZipStream(content, CompressionMode.Decompress),
        "br" => new BrotliStream(content, CompressionMode.Decompress),
        "deflate" => new ZLibStream(content, CompressionMode.Decompress),
        _ => null,
    };

    private bool IsAllowed(Uri url) => _options.Allow is null ? url.Scheme is "http" or "https" or "ws" or "wss" : _options.Allow(url);

    private HttpRequestMessage BuildMessage(string method, Uri url, List<KeyValuePair<string, string>> headers, ReadOnlyMemory<byte> body, Stream? bodyStream, Uri? referrer)
    {
        HttpRequestMessage message = new(new HttpMethod(method), url);
        bool hasBody = !body.IsEmpty || bodyStream is not null;
        if (hasBody || method is "POST" or "PUT" or "PATCH")
        {
            message.Content = bodyStream is not null ? new StreamContent(bodyStream) : new ReadOnlyMemoryContent(body);
        }

        foreach (KeyValuePair<string, string> h in headers)
        {
            if (!message.Headers.TryAddWithoutValidation(h.Key, h.Value) && message.Content is not null)
            {
                message.Content.Headers.Remove(h.Key);
                message.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
        }

        if (referrer is not null && !message.Headers.Contains("Referer"))
        {
            message.Headers.TryAddWithoutValidation("Referer", referrer.AbsoluteUri);
        }

        if (_options.UserAgent is { } agent && !message.Headers.Contains("User-Agent"))
        {
            message.Headers.TryAddWithoutValidation("User-Agent", agent);
        }

        return message;
    }

    private static ResourceResponse ToResourceResponse(HttpResponseMessage response, Uri url, bool identity, CancellationToken cancellationToken)
    {
        List<KeyValuePair<string, string>> headers = [];
        foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers)
        {
            foreach (string value in h.Value)
            {
                headers.Add(new KeyValuePair<string, string>(h.Key, value));
            }
        }

        foreach (KeyValuePair<string, IEnumerable<string>> h in response.Content.Headers)
        {
            foreach (string value in h.Value)
            {
                headers.Add(new KeyValuePair<string, string>(h.Key, value));
            }
        }

        Stream content;
        try
        {
            content = response.Content.ReadAsStream(cancellationToken);
        }
        catch
        {
            response.Dispose();
            throw;
        }

        // A server that codes the body all the same: it is decoded, and Content-Encoding stays to say so.
        if (identity && response.Content.Headers.ContentEncoding.LastOrDefault() is { } coding && Decoded(content, coding) is { } decoded)
        {
            content = decoded;
            headers.RemoveAll(h => h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase));
        }

        return new ResourceResponse((int)response.StatusCode, new OwnedStream(content, response, cancellationToken))
        {
            StatusText = response.ReasonPhrase ?? "",
            FinalUrl = url,
            Headers = headers,
        };
    }

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        ConnectAsync(url, protocols, initiatorOrigin, [], cancellationToken);

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handshake);
        return ConnectAsync(handshake.Url, protocols, handshake.InitiatorOrigin, handshake.Headers, cancellationToken);
    }

    private async ValueTask<IWebSocketChannel> ConnectAsync(
        Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(protocols);
        if (!IsAllowed(url) || url.Scheme is not ("ws" or "wss"))
        {
            throw new ResourceResolverException("The host does not allow WebSocket connections to " + url);
        }

        ClientWebSocket socket = new();
        try
        {
            foreach (string protocol in protocols)
            {
                socket.Options.AddSubProtocol(protocol);
            }

            if (initiatorOrigin is not null)
            {
                socket.Options.SetRequestHeader("Origin", initiatorOrigin);
            }

            if (_options.UserAgent is { } agent)
            {
                socket.Options.SetRequestHeader("User-Agent", agent);
            }

            foreach (KeyValuePair<string, string> header in headers)
            {
                socket.Options.SetRequestHeader(header.Key, header.Value);
            }

            await socket.ConnectAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (WebSocketException e)
        {
            socket.Dispose();
            throw new ResourceResolverException("WebSocket connection to " + url + " failed: " + e.Message, e);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new SocketChannel(socket, _options.MaxWebSocketMessageBytes);
    }

    // The response body together with the message that owns the connection: disposing the stream releases both, and the request's token
    // cancels a read in progress.
    private sealed class OwnedStream : Stream
    {
        private readonly Stream _inner;
        private readonly HttpResponseMessage _owner;
        private readonly CancellationTokenRegistration _registration;

        internal OwnedStream(Stream inner, HttpResponseMessage owner, CancellationToken cancellationToken)
        {
            _inner = inner;
            _owner = owner;
            _registration = cancellationToken.CanBeCanceled ? cancellationToken.Register(static s => ((OwnedStream)s!).Dispose(), this) : default;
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

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);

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
                _registration.Dispose();
                _inner.Dispose();
                _owner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class SocketChannel(ClientWebSocket socket, int maxMessageBytes) : IWebSocketChannel
    {
        public string Protocol => socket.SubProtocol ?? "";

        public ushort? CloseCode => socket.CloseStatus is { } status ? (ushort)status : null;

        public string CloseReason => socket.CloseStatusDescription ?? "";

        public async ValueTask<WebSocketMessage?> ReceiveAsync(CancellationToken cancellationToken)
        {
            ArrayBufferWriter<byte> message = new();
            byte[] buffer = new byte[16 * 1024];
            while (true)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (socket.State == WebSocketState.CloseReceived)
                    {
                        // Complete the closing handshake the peer started.
                        await socket.CloseOutputAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, CancellationToken.None).ConfigureAwait(false);
                    }

                    return null;
                }

                if (message.WrittenCount + result.Count > maxMessageBytes)
                {
                    socket.Abort();
                    throw new ResourceResolverException("A WebSocket message is larger than " + maxMessageBytes + " bytes.");
                }

                message.Write(buffer.AsSpan(0, result.Count));
                if (result.EndOfMessage)
                {
                    return new WebSocketMessage(result.MessageType == WebSocketMessageType.Text, message.WrittenMemory.ToArray());
                }
            }
        }

        public ValueTask SendAsync(WebSocketMessage message, CancellationToken cancellationToken) =>
            socket.SendAsync(message.Data, message.IsText ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, cancellationToken);

        public async ValueTask CloseAsync(ushort code, string reason, CancellationToken cancellationToken)
        {
            // 1005 means "no status": a client socket cannot send an empty close frame, so it sends a normal closure.
            WebSocketCloseStatus status = code == 1005 ? WebSocketCloseStatus.NormalClosure : (WebSocketCloseStatus)code;
            if (socket.State == WebSocketState.Open)
            {
                await socket.CloseOutputAsync(status, reason, cancellationToken).ConfigureAwait(false);
            }
        }

        public ValueTask DisposeAsync()
        {
            socket.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
