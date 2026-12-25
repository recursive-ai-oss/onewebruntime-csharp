using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>What a request is for. The resolver uses it to apply its policy (an app asset is served from the app, a script may be blocked) and to set <c>Accept</c>-style defaults.</summary>
public enum ResourceKind
{
    /// <summary>A document being navigated to.</summary>
    Document,
    /// <summary>A classic script or a module script.</summary>
    Script,
    /// <summary>A style sheet.</summary>
    Style,
    /// <summary>An image.</summary>
    Image,
    /// <summary>A font.</summary>
    Font,
    /// <summary>A request made by <c>fetch()</c>.</summary>
    Fetch,
    /// <summary>A request made by <c>XMLHttpRequest</c>.</summary>
    Xhr,
    /// <summary>A request made by <c>EventSource</c>.</summary>
    EventSource,
    /// <summary>A worker script.</summary>
    Worker,
    /// <summary>Anything else.</summary>
    Other,
    /// <summary>The resource of a <c>video</c> or <c>audio</c> element.</summary>
    Media,
}

/// <summary>A request the engine hands to the host. It carries the Fetch Standard's request fields the host needs to decide what to do.</summary>
/// <remarks>Implements the data of a Fetch "request" (https://fetch.spec.whatwg.org/#concept-request) that is visible outside the engine.</remarks>
public sealed class ResourceRequest
{
    /// <summary>Creates a request.</summary>
    /// <param name="url">The absolute URL.</param>
    /// <param name="kind">What the request is for.</param>
    public ResourceRequest(Uri url, ResourceKind kind)
    {
        ArgumentNullException.ThrowIfNull(url);
        Url = url;
        Kind = kind;
    }

    /// <summary>The absolute request URL.</summary>
    public Uri Url { get; }

    /// <summary>What the request is for.</summary>
    public ResourceKind Kind { get; }

    /// <summary>The HTTP method, upper-case. Default <c>GET</c>.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>Request headers in order, names as given.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>The request body when the engine holds it as bytes, or empty. Exactly one of <see cref="Body"/> and <see cref="BodyStream"/> carries a body.</summary>
    public ReadOnlyMemory<byte> Body { get; init; }

    /// <summary>
    /// The request body when it is a stream (<c>fetch()</c> with a <c>ReadableStream</c> body), read once by the resolver as it sends; <c>null</c> when the body is in
    /// <see cref="Body"/>. The engine owns the stream: the resolver reads it and need not dispose it. A resolver written before this member existed
    /// never sees it set except for stream bodies, which it would send as empty.
    /// </summary>
    public Stream? BodyStream { get; init; }

    /// <summary>The serialized origin of the initiator (<c>https://example.com</c>), or <c>null</c> for an opaque or absent one.</summary>
    public string? InitiatorOrigin { get; init; }

    /// <summary>
    /// The URL of the top-level document the request belongs to, which decides <c>SameSite</c> and partitioned cookies; <c>null</c> when no page made the request.
    /// The engine sets it on the requests of a page.
    /// </summary>
    public Uri? TopLevelUrl { get; init; }

    /// <summary>True for the document of a frame, which is not a top-level navigation whatever its <see cref="Kind"/>.</summary>
    public bool IsFrame { get; init; }

    /// <summary>
    /// The Fetch request destination: <c>document</c>, <c>iframe</c>, <c>frame</c>, <c>script</c>, <c>style</c>, <c>image</c>, <c>font</c>, <c>audio</c>,
    /// <c>video</c>, <c>track</c>, <c>worker</c>, <c>sharedworker</c>, <c>report</c> and so on, or the empty string (<c>fetch()</c>, <c>XMLHttpRequest</c>,
    /// WebSockets), which <c>Sec-Fetch-Dest</c> writes as <c>empty</c>. Unless set, it follows from <see cref="Kind"/>.
    /// </summary>
    public string Destination
    {
        get => _destination ?? Kind switch
        {
            ResourceKind.Document => IsFrame ? "iframe" : "document",
            ResourceKind.Script => "script",
            ResourceKind.Style => "style",
            ResourceKind.Image => "image",
            ResourceKind.Font => "font",
            ResourceKind.Worker => "worker",
            ResourceKind.Media => "video",
            _ => "",
        };
        init => _destination = value;
    }

    private readonly string? _destination;

    /// <summary>
    /// True for a navigation the user's act started (Fetch "user-activation", which <c>Sec-Fetch-User</c> reports): a followed link, a submitted form or a
    /// script's navigation while its document had transient activation, and a navigation the host itself started other than a history traversal.
    /// Redirects keep it.
    /// </summary>
    public bool IsUserActivated { get; init; }

    /// <summary>The Fetch request mode: <c>cors</c>, <c>no-cors</c>, <c>same-origin</c> or <c>navigate</c>.</summary>
    public string Mode { get; init; } = "cors";

    /// <summary>The Fetch credentials mode: <c>omit</c>, <c>same-origin</c> or <c>include</c>.</summary>
    public string Credentials { get; init; } = "same-origin";

    /// <summary>
    /// The redirect mode the resolver applies: <c>follow</c> (the default, which scripts, styles and other subresources use: follow redirects and report
    /// the final URL in <see cref="ResourceResponse.FinalUrl"/>) or <c>manual</c> (return a redirect response with its <c>Location</c> header unfollowed).
    /// <c>fetch()</c>, <c>XMLHttpRequest</c> and <c>EventSource</c> always send <c>manual</c> and follow redirects in the engine so the redirect modes
    /// and the redirect limit are the specification's; a resolver that follows anyway is still correct, because the final URL it reports is recorded.
    /// </summary>
    public string Redirect { get; init; } = "follow";

    /// <summary>The Fetch cache mode: <c>default</c>, <c>no-store</c>, <c>reload</c>, <c>no-cache</c>, <c>force-cache</c> or <c>only-if-cached</c>. The engine keeps no HTTP cache; the host applies it.</summary>
    public string Cache { get; init; } = "default";

    /// <summary>True when the request may outlive the document (Fetch <c>keepalive</c>).</summary>
    public bool Keepalive { get; init; }

    /// <summary>The referrer URL as the Referrer Policy resolved it, or <c>null</c> for none.</summary>
    public Uri? Referrer { get; init; }

    /// <summary>The subresource integrity metadata, empty when none.</summary>
    public string Integrity { get; init; } = "";

    // The policy of the element or navigation that asked; null for the document's.
    internal string? ReferrerPolicy { get; init; }

    // An image chosen by srcset or picture, which mixed content rules do not upgrade.
    internal bool FromImageSet { get; init; }

    // What Content Security Policy needs: the element's nonce, whether the parser inserted it, whether this is a redirect hop, and the
    // directives that govern a request whose kind does not say.
    internal string? Nonce { get; init; }

    internal bool ParserInserted { get; init; }

    internal bool Redirected { get; init; }

    // The violations of report-only policies are already reported (by the preflight that went first).
    internal bool PolicyReported { get; init; }

    internal string[]? Directives { get; init; }

    // A copy with some members replaced. The body stream is shared, not copied.
    internal ResourceRequest Copy(Uri? url = null, IReadOnlyList<KeyValuePair<string, string>>? headers = null, Uri? topLevelUrl = null, string? redirect = null, string? method = null, bool dropBody = false, string? credentials = null, string? initiatorOrigin = "", Uri? referrer = null, bool setReferrer = false, bool? redirected = null) =>
        new(url ?? Url, Kind)
        {
            Method = method ?? Method,
            Headers = headers ?? Headers,
            Body = dropBody ? default : Body,
            BodyStream = dropBody ? null : BodyStream,
            InitiatorOrigin = initiatorOrigin is { Length: 0 } ? InitiatorOrigin : initiatorOrigin,
            TopLevelUrl = topLevelUrl ?? TopLevelUrl,
            IsFrame = IsFrame,
            Mode = Mode,
            Credentials = credentials ?? Credentials,
            Redirect = redirect ?? Redirect,
            Cache = Cache,
            Keepalive = Keepalive,
            Referrer = setReferrer ? referrer : Referrer,
            ReferrerPolicy = ReferrerPolicy,
            FromImageSet = FromImageSet,
            Nonce = Nonce,
            ParserInserted = ParserInserted,
            Redirected = redirected ?? Redirected,
            PolicyReported = PolicyReported,
            Directives = Directives,
            Integrity = Integrity,
            Destination = _destination!,
            IsUserActivated = IsUserActivated,
        };
}

/// <summary>A response the host returns. The body is a stream the engine reads once.</summary>
public sealed class ResourceResponse : IDisposable
{
    /// <summary>Creates a response.</summary>
    /// <param name="status">The HTTP status code (0 is not allowed; use a network error through <see cref="ResourceResolverException"/>).</param>
    /// <param name="body">The body stream, or <c>null</c> for an empty body. The response owns it.</param>
    public ResourceResponse(int status, Stream? body = null)
    {
        Status = status;
        Body = body ?? Stream.Null;
    }

    // A cross-origin response to a no-cors request: the engine may use it and script may not read it.
    internal bool Opaque { get; init; }

    /// <summary>The HTTP status code.</summary>
    public int Status { get; }

    /// <summary>The status text; empty when unknown.</summary>
    public string StatusText { get; init; } = "";

    /// <summary>The URL the body came from after redirects; <c>null</c> means the request URL.</summary>
    public Uri? FinalUrl { get; init; }

    /// <summary>Response headers in order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>The body. Disposed with the response.</summary>
    public Stream Body { get; }

    /// <inheritdoc />
    public void Dispose() => Body.Dispose();
}

/// <summary>A network error: the request could not be completed (Fetch "network error"). The engine surfaces it as a <c>TypeError</c> to <c>fetch()</c> and as an <c>error</c> event elsewhere.</summary>
public sealed class ResourceResolverException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ResourceResolverException(string message) : base(message)
    {
    }

    /// <summary>Creates the exception with a cause.</summary>
    public ResourceResolverException(string message, Exception inner) : base(message, inner)
    {
    }

    /// <summary>Creates the exception.</summary>
    public ResourceResolverException()
    {
    }
}

/// <summary>A connected WebSocket, as the host provides it (WebSockets Standard, after the opening handshake).</summary>
public interface IWebSocketChannel : IAsyncDisposable
{
    /// <summary>The subprotocol the server selected, or empty.</summary>
    string Protocol { get; }

    /// <summary>Reads the next message. Returns <c>null</c> when the peer closed.</summary>
    ValueTask<WebSocketMessage?> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Sends one message.</summary>
    ValueTask SendAsync(WebSocketMessage message, CancellationToken cancellationToken);

    /// <summary>The status code of the close frame the peer sent, or <c>null</c> when the connection ended without one (it dropped).</summary>
    ushort? CloseCode => null;

    /// <summary>The reason of the peer's close frame; empty when there was none.</summary>
    string CloseReason => "";

    /// <summary>Starts the closing handshake with a status code and reason.</summary>
    ValueTask CloseAsync(ushort code, string reason, CancellationToken cancellationToken);
}

/// <summary>One WebSocket message.</summary>
/// <param name="IsText">True for a text message (<see cref="Data"/> is UTF-8), false for binary.</param>
/// <param name="Data">The message bytes.</param>
public readonly record struct WebSocketMessage(bool IsText, ReadOnlyMemory<byte> Data);

/// <summary>
/// The one place every network request leaves the process. Fetch, XHR, <c>EventSource</c>, scripts, style sheets, images, fonts and
/// WebSocket connections all call it; nothing else in the engine opens a socket. A host may serve app assets itself, apply a policy,
/// or deny everything.
/// </summary>
/// <remarks>Calls arrive on the event-loop thread; implementations may complete on any thread, the engine marshals back through the host's synchronization context.</remarks>
public interface IResourceResolver
{
    /// <summary>Performs a request.</summary>
    /// <exception cref="ResourceResolverException">The request cannot be completed (a network error, or the host denies it).</exception>
    ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken);

    /// <summary>Opens a WebSocket (WebSockets Standard §4.1 "establish a WebSocket connection").</summary>
    /// <exception cref="ResourceResolverException">The connection cannot be established.</exception>
    ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a WebSocket from its handshake request: the URL, the initiator, <see cref="ResourceRequest.TopLevelUrl"/> and the headers to send, which carry the
    /// page's cookies. The engine calls this one. The default drops the headers and calls the other overload; a resolver that sends cookies, or wraps one that
    /// does, implements it.
    /// </summary>
    /// <exception cref="ResourceResolverException">The connection cannot be established.</exception>
    ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handshake);
        return ConnectWebSocketAsync(handshake.Url, protocols, handshake.InitiatorOrigin, cancellationToken);
    }
}

/// <summary>The default resolver: every request is a network error. A page with no resolver cannot reach anything.</summary>
public sealed class DenyAllResolver : IResourceResolver
{
    /// <summary>The shared instance.</summary>
    public static DenyAllResolver Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromException<ResourceResponse>(new ResourceResolverException("The host does not allow requests: " + request.Url));
    }

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        ValueTask.FromException<IWebSocketChannel>(new ResourceResolverException("The host does not allow WebSocket connections: " + url));
}
