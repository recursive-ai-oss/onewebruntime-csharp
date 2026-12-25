using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>A Fetch "request" (§2.2.5): the data a <see cref="Request"/> object wraps and the engine's fetch algorithm works on.</summary>
internal sealed class FetchRequestData
{
    // "basic", "cors" or "opaque" (Fetch "response tainting"), and the "redirect-tainted origin" flag, while the request is being fetched.
    internal string Tainting { get; set; } = "basic";

    internal bool RedirectTainted { get; set; }

    internal Timing.FetchRecord? Timing { get; set; }

    internal string? InitiatorType { get; set; }

    // XHR's use-CORS-preflight flag: listeners on the upload object.
    internal bool UseCorsPreflight { get; set; }

    // An EventSource request: its headers are all the engine's own, and it is never preflighted.
    internal bool NoPreflight { get; set; }

    // Set for one hop once its preflight has passed the policies, so that the request after it is not reported a second time.
    internal bool PolicyReported { get; set; }

    internal string SerializedOrigin => RedirectTainted ? "null" : Origin;

    /// <summary>The method, normalized. Default <c>GET</c>.</summary>
    internal string Method { get; set; } = "GET";

    /// <summary>The URL list; the last entry is the current URL. Never empty.</summary>
    internal List<UrlRecord> UrlList { get; set; } = [];

    /// <summary>The current URL.</summary>
    internal UrlRecord Url => UrlList[^1];

    /// <summary>The header list.</summary>
    internal HeaderList Headers { get; set; } = new();

    /// <summary>The body, or null.</summary>
    internal FetchBody? Body { get; set; }

    /// <summary>The mode. A request starts as <c>no-cors</c> (Fetch "request"); the <c>Request</c> constructor and XHR set <c>cors</c>.</summary>
    internal RequestMode Mode { get; set; } = RequestMode.NoCors;

    /// <summary>The credentials mode.</summary>
    internal RequestCredentials Credentials { get; set; } = RequestCredentials.SameOrigin;

    /// <summary>The cache mode. Recorded and passed to the resolver; the engine keeps no HTTP cache.</summary>
    internal RequestCache Cache { get; set; } = RequestCache.Default;

    /// <summary>The redirect mode.</summary>
    internal RequestRedirect Redirect { get; set; } = RequestRedirect.Follow;

    /// <summary>The referrer: <c>no-referrer</c>, <c>client</c> or a URL.</summary>
    internal string Referrer { get; set; } = "client";

    // Empty for the document's.
    internal string ReferrerPolicy { get; set; } = string.Empty;

    /// <summary>The integrity metadata.</summary>
    internal string Integrity { get; set; } = "";

    /// <summary>The keepalive flag.</summary>
    internal bool Keepalive { get; set; }

    /// <summary>The duplex: set to <c>half</c> for a request with a stream body.</summary>
    internal RequestDuplex? Duplex { get; set; }

    /// <summary>The destination.</summary>
    internal RequestDestination Destination { get; set; } = RequestDestination.Empty;

    /// <summary>What the request is for, as the resolver sees it.</summary>
    internal ResourceKind Kind { get; set; } = ResourceKind.Fetch;

    /// <summary>The serialized origin of the client that made the request (<c>null</c> when opaque).</summary>
    internal string Origin { get; set; } = "null";

    /// <summary>How many redirects were followed.</summary>
    internal int RedirectCount { get; set; }

    /// <summary>A copy sharing the body object (Fetch "clone a request" before the body is cloned).</summary>
    internal FetchRequestData Copy() => new()
    {
        Method = Method,
        UrlList = [.. UrlList],
        Headers = Headers.Clone(),
        Body = Body,
        Mode = Mode,
        Credentials = Credentials,
        Cache = Cache,
        Redirect = Redirect,
        Referrer = Referrer,
            ReferrerPolicy = ReferrerPolicy,
        Integrity = Integrity,
        Keepalive = Keepalive,
        Duplex = Duplex,
        Destination = Destination,
        Kind = Kind,
        Origin = Origin,
            UseCorsPreflight = UseCorsPreflight,
            NoPreflight = NoPreflight,
        RedirectCount = RedirectCount,
    };
}

/// <summary>A Fetch "response" (§2.2.6): what <see cref="Response"/> wraps and the engine produces.</summary>
internal sealed class FetchResponseData
{
    /// <summary>The type.</summary>
    internal ResponseType Type { get; set; } = ResponseType.Default;

    /// <summary>The URL list; empty for a response that was never fetched and for an opaque one.</summary>
    internal List<UrlRecord> UrlList { get; set; } = [];

    /// <summary>The status; 0 for a network error, an opaque response and an opaque-redirect one.</summary>
    internal int Status { get; set; } = 200;

    /// <summary>The status message.</summary>
    internal string StatusText { get; set; } = "";

    /// <summary>The header list.</summary>
    internal HeaderList Headers { get; set; } = new();

    /// <summary>The body, or null.</summary>
    internal FetchBody? Body { get; set; }

    /// <summary>Why the request failed, for a network error.</summary>
    internal string? ErrorMessage { get; set; }

    /// <summary>True for a network error.</summary>
    internal bool IsNetworkError => Type == ResponseType.Error;

    /// <summary>A network error with a reason for the message of the <c>TypeError</c> script sees.</summary>
    internal static FetchResponseData NetworkError(string message) => new() { Type = ResponseType.Error, Status = 0, ErrorMessage = message };

    /// <summary>A copy sharing the body object.</summary>
    internal FetchResponseData Copy() => new()
    {
        Type = Type,
        UrlList = [.. UrlList],
        Status = Status,
        StatusText = StatusText,
        Headers = Headers.Clone(),
        Body = Body,
        ErrorMessage = ErrorMessage,
    };
}

/// <summary>
/// Fetch "fetch controller" (§4.? "abort the fetch"): cancels the resolver call and errors the response body stream the engine made, so
/// a read in progress rejects with the abort reason.
/// </summary>
internal sealed class FetchController : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<ReadableStream> _bodies = [];
    private readonly List<IDisposable> _resources = [];
    private bool _disposed;

    /// <summary>The token the resolver call and body reads observe.</summary>
    internal CancellationToken Token => _cts.Token;

    /// <summary>True for a synchronous <c>XMLHttpRequest</c>: the fetch runs without hopping to the event loop and its body is read to the end before it returns.</summary>
    internal bool Synchronous { get; init; }

    /// <summary>True once <see cref="Abort"/> ran.</summary>
    internal bool IsAborted { get; private set; }

    /// <summary>The reason given to <see cref="Abort"/>.</summary>
    internal object? Reason { get; private set; }

    /// <summary>Cancels the fetch with a reason (an exception or any script value). Event-loop thread.</summary>
    internal void Abort(object? reason)
    {
        if (IsAborted)
        {
            return;
        }

        IsAborted = true;
        Reason = reason;
        try
        {
            if (!_disposed)
            {
                _cts.Cancel();
            }
        }
        catch (AggregateException)
        {
            // A cancellation callback threw; the fetch is cancelled regardless.
        }

        foreach (ReadableStream body in _bodies)
        {
            ErrorBody(body);
        }

        foreach (IDisposable resource in _resources)
        {
            resource.Dispose();
        }
    }

    /// <summary>Remembers a network-backed body stream so an abort errors it; errors it at once when the fetch was already aborted.</summary>
    internal void Track(ReadableStream body, IDisposable? resource)
    {
        _bodies.Add(body);
        if (resource is not null)
        {
            _resources.Add(resource);
        }

        if (IsAborted)
        {
            ErrorBody(body);
            resource?.Dispose();
        }
    }

    private void ErrorBody(ReadableStream body)
    {
        if (body.State == ReadableState.Readable && body.Controller is ReadableByteStreamController controller)
        {
            controller.Error(Reason ?? new Dom.DomException("The operation was aborted.", "AbortError"));
        }
    }

    /// <summary>Releases the cancellation source. Safe to call once the fetch can no longer be aborted.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _cts.Dispose();
        }
    }
}
