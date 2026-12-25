using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Timing;

// What the engine saw of one request, over all its redirects, in the host clock's monotonic milliseconds. It is filled from whatever thread
// the resolver and the body answer on, and read only after Done.
internal sealed class FetchRecord
{
    private int _done;
    private List<(Uri Url, string? Allows)>? _hops;

    /// <summary>The engine follows the redirects of this request, so a 3xx answer is a step on the way and no entry of its own.</summary>
    internal bool FollowsRedirects { get; init; }

    /// <summary>Reported by the host: its offsets count from the start it gave, not from a call of the engine.</summary>
    internal bool ByHost { get; init; }

    internal bool Done => Volatile.Read(ref _done) != 0;

    /// <summary>The response failed the CORS check: the load is a network error, and its entry says nothing of the response.</summary>
    internal bool Refused { get; private set; }

    internal Uri? Name { get; private set; }

    internal Uri? Url { get; private set; }

    internal string InitiatorType { get; private set; } = "other";

    internal string? InitiatorOrigin { get; private set; }

    internal string Mode { get; private set; } = "cors";

    internal double Start { get; private set; }

    internal double HopStart { get; private set; }

    internal double ResponseAt { get; private set; }

    internal double End { get; private set; }

    internal int Redirects => _hops?.Count ?? 0;

    internal IReadOnlyList<(Uri Url, string? Allows)> Hops => (IReadOnlyList<(Uri, string?)>?)_hops ?? [];

    internal int Status { get; private set; }

    internal IReadOnlyList<KeyValuePair<string, string>> Headers { get; private set; } = [];

    internal ResourceTiming? Host { get; private set; }

    internal long BytesRead { get; private set; }

    internal void Begin(ResourceRequest request, double now)
    {
        if (Name is null)
        {
            Name = request.Url;
            Start = now;
            InitiatorType = request.InitiatorType ?? InitiatorOf(request.Kind);
            Mode = request.Mode;
            InitiatorOrigin = request.InitiatorOrigin;
        }

        Url = request.Url;
        HopStart = now;
    }

    internal void Respond(ResourceResponse response, double now)
    {
        Status = response.Status;
        Headers = response.Headers;
        Host = response.Timing;
        ResponseAt = now;
        // A host that had begun before it was asked moves the whole fetch back; redirects after the first find their place behind it.
        if (Redirects == 0 && Mode != "navigate" && !ByHost && Host?.Start is { } early && early < TimeSpan.Zero)
        {
            Start = HopStart + early.TotalMilliseconds;
        }
        if (response.FinalUrl is { } final)
        {
            Url = final;
        }
    }

    internal void Refuse() => Refused = true;

    internal void Redirected() => (_hops ??= []).Add((Url!, Header(Headers, "Timing-Allow-Origin")));

    /// <summary>The body has ended. True the first time.</summary>
    internal bool Finish(double now, long bytes)
    {
        if (Interlocked.Exchange(ref _done, 1) != 0)
        {
            return false;
        }

        End = now;
        BytesRead = bytes;
        return true;
    }

    internal static string? Header(IReadOnlyList<KeyValuePair<string, string>> headers, string name)
    {
        string? value = null;
        foreach (KeyValuePair<string, string> h in headers)
        {
            if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = value is null ? h.Value : value + ", " + h.Value;
            }
        }

        return value;
    }

    // Resource Timing "initiator type", for the loads whose caller says nothing more exact.
    private static string InitiatorOf(ResourceKind kind) => kind switch
    {
        ResourceKind.Script => "script",
        ResourceKind.Style => "link",
        ResourceKind.Image => "img",
        ResourceKind.Font => "css",
        ResourceKind.Media => "video",
        ResourceKind.Fetch => "fetch",
        ResourceKind.Xhr => "xmlhttprequest",
        _ => "other",
    };
}

// Watches the requests that pass to the resolver below and reports each when its body has ended.
internal sealed class TimingResolver(IResourceResolver inner, IClock clock, Action<FetchRecord> finished, Action<Uri>? asked = null) : IResourceResolver
{
    internal IResourceResolver Inner => inner;

    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Resource Timing reports HTTP(S) requests; a navigation is timed by whoever navigates, and a preflight is part of its request.
        if (request.Url.Scheme is not ("http" or "https") || request.Mode == "websocket" || (request.Mode == "navigate" && request.TimingRecord is null)
            || (request.Method == "OPTIONS" && FetchRecord.Header(request.Headers, "Access-Control-Request-Method") is not null)
            // A shared worker belongs to no one document.
            || request.Destination == "sharedworker")
        {
            return inner.FetchAsync(request, cancellationToken);
        }

        return TimedAsync(request, cancellationToken);
    }

    private async ValueTask<ResourceResponse> TimedAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        FetchRecord record = request.TimingRecord is { Done: false } given ? given : new FetchRecord();
        record.Begin(request, clock.MonotonicMilliseconds);
        asked?.Invoke(record.Name!);
        ResourceResponse response = await inner.FetchAsync(request, cancellationToken).ConfigureAwait(false);
        record.Respond(response, clock.MonotonicMilliseconds);
        if (record.FollowsRedirects && request.Redirect == "manual" && response.Status is 301 or 302 or 303 or 307 or 308
            && FetchRecord.Header(response.Headers, "Location") is not null)
        {
            record.Redirected();
            return response;
        }

        // Marked before the body can end: whoever refuses the response does so only after this returns.
        if (request.Mode == "cors" && FailsCors(request, response))
        {
            record.Refuse();
        }

        var body = new TimedStream(response.Body, record, clock, finished);
        // A body that is all there already has arrived, whether or not anyone goes on to read it.
        if (response.Body.CanSeek)
        {
            body.Complete(response.Body.Length - response.Body.Position);
        }

        return new ResourceResponse(response.Status, body)
        {
            StatusText = response.StatusText,
            FinalUrl = response.FinalUrl,
            Headers = response.Headers,
            Timing = response.Timing,
            Opaque = response.Opaque,
        };
    }

    // The same question the caller will ask (Fetch "CORS check"), for a response from another origin than the one the request names.
    private static bool FailsCors(ResourceRequest request, ResourceResponse response)
    {
        string? sent = FetchRecord.Header(request.Headers, "Origin") ?? request.InitiatorOrigin;
        Uri url = response.FinalUrl ?? request.Url;
        return sent is not null && url.Scheme is "http" or "https" && Fetch.Cors.OriginOf(url) != sent
            && Fetch.Cors.Check(response.Headers, sent, request.Credentials == "include") is not null;
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken) =>
        inner.ConnectWebSocketAsync(handshake, protocols, cancellationToken);

    internal sealed class TimedStream(Stream body, FetchRecord record, IClock clock, Action<FetchRecord> finished) : Stream
    {
        private long _bytes;

        public override bool CanRead => body.CanRead;

        public override bool CanSeek => false;

        // The host's body knows its own length, though the count made here cannot seek.
        internal bool OfKnownLength => body.CanSeek;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        internal void Complete(long bytes)
        {
            if (record.Finish(clock.MonotonicMilliseconds, bytes))
            {
                finished(record);
            }
        }

        private int Count(int read, int asked)
        {
            _bytes += read;
            if (read == 0 && asked > 0)
            {
                Complete(_bytes);
            }

            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(body.Read(buffer, offset, count), count);

        public override int Read(Span<byte> buffer) => Count(body.Read(buffer), buffer.Length);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Complete(_bytes);
                body.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            Complete(_bytes);
            await body.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

// The times of one request as a page sees them: milliseconds since the time origin, in order, with what Timing-Allow-Origin keeps from it at 0.
internal sealed class FetchTimes
{
    internal static readonly FetchTimes None = new();

    internal double StartTime, RedirectStart, RedirectEnd, FetchStart, DomainLookupStart, DomainLookupEnd, ConnectStart, SecureConnectionStart,
        ConnectEnd, RequestStart, ResponseStart, ResponseEnd;

    internal ulong TransferSize, EncodedBodySize, DecodedBodySize;
    internal ushort Status, RedirectCount;
    internal string Protocol = "", ContentType = "", ContentEncoding = "";

    // document: the request was a navigation, whose own response is of the document's origin and only redirects can hide.
    internal static FetchTimes Of(FetchRecord record, WebContext context, string origin, bool document)
    {
        ResourceTiming? host = record.Host;
        var t = new FetchTimes();
        // Fetch "TAO check" for every response on the way. Once a request has left its document's origin, coming back does not make the
        // answer its own again; and when another origin has sent it on to a third ("redirect-taint"), the origin it asks for is "null".
        bool left = false;
        bool tainted = false;
        bool redirectsAllow = !record.Refused;
        for (int i = 0; i < record.Hops.Count; i++)
        {
            (Uri url, string? allows) = record.Hops[i];
            string hopOrigin = WebContext.OriginOf(url);
            left |= hopOrigin != origin;
            // A navigation's redirects are judged one by one against the origin of the document that arrived.
            redirectsAllow &= (document ? hopOrigin == origin && origin != "null" : !left) || Allows(tainted ? "null" : origin, allows);
            Uri next = i + 1 < record.Hops.Count ? record.Hops[i + 1].Url : record.Url!;
            tainted |= !document && hopOrigin != origin && WebContext.OriginOf(next) != hopOrigin;
        }

        left |= WebContext.OriginOf(record.Url!) != origin;
        bool allowed = document || (redirectsAllow && (!left || Allows(tainted ? "null" : origin, FetchRecord.Header(record.Headers, "Timing-Allow-Origin"))));
        // What the response says of itself is for a same-origin one and one that passed the CORS check.
        bool readable = document || (!record.Refused && (!left || record.Mode == "cors"));

        double last = context.RelativeToOrigin(record.Start);
        double Next(double at) => last = Math.Max(last, at);
        double hop = record.HopStart;
        double Since(TimeSpan offset) => context.RelativeToOrigin(hop + offset.TotalMilliseconds);
        double At(TimeSpan? offset, double otherwise) => Next(offset is { } o ? Since(o) : otherwise);
        // When the host began on this hop: with the call, or before it.
        double began = !document && !record.ByHost && host?.Start is { } ahead && ahead < TimeSpan.Zero ? Since(ahead) : context.RelativeToOrigin(hop);

        t.StartTime = last;
        int redirects = record.Redirects + (host?.RedirectCount ?? 0);
        if (record.Redirects > 0 || host?.RedirectStart is not null)
        {
            double start = record.Redirects > 0 ? last : At(host!.RedirectStart, last);
            double end = At(host?.RedirectEnd, began);
            if (redirectsAllow)
            {
                (t.RedirectStart, t.RedirectEnd, t.RedirectCount) = (start, end, (ushort)Math.Min(redirects, ushort.MaxValue));
            }

            t.FetchStart = redirectsAllow ? end : t.StartTime;
        }
        else
        {
            t.FetchStart = Next(began);
            t.StartTime = t.FetchStart;
        }

        bool secure = record.Url!.Scheme == "https";
        double dnsStart = At(host?.DomainLookupStart, last);
        double dnsEnd = At(host?.DomainLookupEnd, last);
        double connectStart = At(host?.ConnectStart, last);
        double secureStart = secure ? At(host?.SecureConnectionStart, last) : 0;
        double connectEnd = At(host?.ConnectEnd, last);
        double requestStart = At(host?.RequestStart, last);
        // A response the host reports as complete before the call did not start arriving after that.
        double arrived = context.RelativeToOrigin(record.ResponseAt);
        double responseStart = At(host?.ResponseStart, host?.ResponseEnd is { } ended ? Math.Min(arrived, Since(ended)) : arrived);
        t.ResponseEnd = At(host?.ResponseEnd, context.RelativeToOrigin(record.End));
        if (readable)
        {
            t.Status = (ushort)record.Status;
            string type = FetchRecord.Header(record.Headers, "Content-Type") ?? "";
            int semicolon = type.IndexOf(';', StringComparison.Ordinal);
            t.ContentType = (semicolon < 0 ? type : type[..semicolon]).Trim().ToLowerInvariant();
            t.ContentEncoding = FetchRecord.Header(record.Headers, "Content-Encoding") ?? "";
        }

        if (!allowed)
        {
            return t;
        }

        (t.DomainLookupStart, t.DomainLookupEnd, t.ConnectStart, t.SecureConnectionStart, t.ConnectEnd, t.RequestStart, t.ResponseStart) =
            (dnsStart, dnsEnd, connectStart, secureStart, connectEnd, requestStart, responseStart);
        t.Protocol = host?.NextHopProtocol ?? "";
        long decoded = host?.DecodedBodySize ?? record.BytesRead;
        long encoded = host?.EncodedBodySize
            ?? (long.TryParse(FetchRecord.Header(record.Headers, "Content-Length"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long length) ? length : decoded);
        t.DecodedBodySize = (ulong)Math.Max(0, decoded);
        t.EncodedBodySize = (ulong)Math.Max(0, encoded);
        // Resource Timing: transferSize is the encoded body plus 300 bytes for the headers, unless the host counted them.
        t.TransferSize = host?.TransferSize is { } transfer ? (ulong)Math.Max(0, transfer) : t.EncodedBodySize + 300;
        return t;
    }

    // Whether a Timing-Allow-Origin header names this origin.
    private static bool Allows(string origin, string? header)
    {
        if (header is null)
        {
            return false;
        }

        foreach (string value in header.Split(',', StringSplitOptions.TrimEntries))
        {
            if (value == "*" || value == origin)
            {
                return true;
            }
        }

        return false;
    }
}
