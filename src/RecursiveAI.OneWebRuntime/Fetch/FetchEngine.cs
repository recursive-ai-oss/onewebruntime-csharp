using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>
/// The Fetch Standard's "fetch" algorithm (§4) as far as an application's documents need it. Schemes: <c>about:blank</c>, <c>data:</c> and
/// <c>blob:</c> are answered here; everything else goes to the host's <see cref="IResourceResolver"/>, which owns the network, the
/// cookies and the cache. The engine follows redirects itself (so <c>redirect</c> modes and the redirect count behave as specified
/// whatever the resolver does), sets the response tainting and filters the response to the type the tainting calls for.
/// </summary>
/// <remarks>
/// <para><b>CORS.</b> The app tier does not enforce CORS: a request to another origin is passed to the resolver, which decides whether
/// it may proceed. The engine still records the tainting, so a cross-origin <c>cors</c> request yields a <c>cors</c> response with the
/// CORS-filtered header list, a <c>no-cors</c> one an <c>opaque</c> response, and <c>same-origin</c> mode rejects cross-origin URLs.</para>
/// <para><b>Threading.</b> <see cref="FetchAsync"/> must be called on the event-loop thread; it returns on the loop thread, inside a
/// networking task, whatever thread the resolver completed on.</para>
/// </remarks>
internal static class FetchEngine
{
    /// <summary>The most redirects followed (Fetch "HTTP-redirect fetch" step 5).</summary>
    internal const int MaxRedirects = 20;

    /// <summary>The most bytes buffered to check integrity metadata, so a hostile response cannot exhaust memory.</summary>
    internal const long MaxIntegrityBytes = 256L * 1024 * 1024;

    /// <summary>Runs the fetch and returns the response (a network-error response on failure; never throws for network failures).</summary>
    /// <param name="context">The settings object: resolver, blob URLs and origin.</param>
    /// <param name="request">The request; its <see cref="FetchRequestData.UrlList"/> grows as redirects are followed.</param>
    /// <param name="controller">Cancels the fetch and errors the body stream.</param>
    internal static async Task<FetchResponseData> FetchAsync(WebContext context, FetchRequestData request, FetchController controller)
    {
        try
        {
            FetchResponseData response = await context.OnLoop(MainFetchAsync(context, request, controller)).ConfigureAwait(false);
            return response;
        }
        catch (OperationCanceledException) when (controller.IsAborted)
        {
            return FetchResponseData.NetworkError("The operation was aborted.");
        }
        catch (ResourceResolverException e)
        {
            return FetchResponseData.NetworkError(e.Message);
        }
        catch (IOException e)
        {
            return FetchResponseData.NetworkError(e.Message);
        }
    }

    private static async Task<FetchResponseData> MainFetchAsync(WebContext context, FetchRequestData request, FetchController controller)
    {
        request.Tainting = "basic";
        request.RedirectTainted = false;
        while (true)
        {
            controller.Token.ThrowIfCancellationRequested();
            UrlRecord current = request.Url;
            request.PolicyReported = false;

            // Fetch §4.1 "main fetch", step 12: the request's response tainting and the mode checks.
            bool sameOrigin = request.Origin != "null" && current.SerializeOrigin() == request.Origin;
            // A blob URL has the origin of the one who made it, an opaque one too, which its address cannot say; the store gives a URL only to
            // that origin.
            if (sameOrigin || current.Scheme == "data" || request.Mode == RequestMode.Navigate
                || (current.Scheme == "blob" && context.BlobUrls.Resolve(current.Serialize()) is not null))
            {
                // Basic tainting already.
            }
            else if (request.Mode == RequestMode.SameOrigin)
            {
                return FetchResponseData.NetworkError("The request mode is same-origin but the URL is cross-origin.");
            }
            else if (request.Mode == RequestMode.NoCors)
            {
                if (request.Redirect != RequestRedirect.Follow)
                {
                    return FetchResponseData.NetworkError("The request mode is no-cors, so the redirect mode must be follow.");
                }

                request.Tainting = "opaque";
            }
            else if (current.Scheme is not ("http" or "https"))
            {
                return FetchResponseData.NetworkError("The URL scheme \"" + current.Scheme + "\" is not supported for a cors request.");
            }
            else
            {
                request.Tainting = "cors";
            }

            bool corsCheck = request.Tainting == "cors" && current.Scheme is "http" or "https";
            if (corsCheck && await context.OnLoop(PreflightAsync(context, request, controller)).ConfigureAwait(false) is { } refused)
            {
                return FetchResponseData.NetworkError("Blocked by CORS policy: the preflight for " + current.Serialize() + " failed. " + refused);
            }

            FetchResponseData response = await context.OnLoop(SchemeFetchAsync(context, request, controller)).ConfigureAwait(false);
            if (response.IsNetworkError)
            {
                return response;
            }

            if (corsCheck && Cors.Check(response.Headers.Items, request.SerializedOrigin, request.Credentials == RequestCredentials.Include) is { } denied)
            {
                _ = response.Body?.Stream.Cancel(null).ContinueWith(static _ => { }, TaskScheduler.Default);
                return FetchResponseData.NetworkError("Blocked by CORS policy: " + current.Serialize() + ". " + denied);
            }

            // Fetch §4.4 "HTTP-redirect fetch" for the statuses the host's resolver handed back unfollowed.
            if (HeaderRules.IsRedirectStatus(response.Status) && !IsEngineScheme(current.Scheme))
            {
                string? location = response.Headers.Get("location");
                if (location is not null)
                {
                    UrlRecord? target = UrlParser.Parse(HeaderValueParser.DecodeIfUtf8(location), current);
                    if (target is null)
                    {
                        response.Body?.Stream.Cancel(null).ContinueWith(static _ => { }, TaskScheduler.Default);
                        return FetchResponseData.NetworkError("The Location header is not a valid URL.");
                    }

                    switch (request.Redirect)
                    {
                        case RequestRedirect.Error:
                            return FetchResponseData.NetworkError("The server redirected the request and the redirect mode is error.");
                        case RequestRedirect.Manual:
                            return new FetchResponseData { Type = ResponseType.Opaqueredirect, Status = 0, UrlList = response.UrlList };
                    }

                    if (request.RedirectCount >= MaxRedirects)
                    {
                        return FetchResponseData.NetworkError("Too many redirects.");
                    }

                    request.RedirectCount++;
                    if (request.Mode == RequestMode.Cors && target.IncludesCredentials && request.Origin != target.SerializeOrigin())
                    {
                        return FetchResponseData.NetworkError("The redirect target includes credentials and is cross-origin.");
                    }

                    if (response.Status != 303 && request.Body is { Bytes: null })
                    {
                        return FetchResponseData.NetworkError("The request body is a stream and cannot be sent again after a redirect.");
                    }

                    if ((response.Status is 301 or 302 && request.Method == "POST") || (response.Status == 303 && request.Method is not ("GET" or "HEAD")))
                    {
                        request.Method = "GET";
                        request.Body = null;
                        foreach (string name in new[] { "content-encoding", "content-language", "content-location", "content-type" })
                        {
                            request.Headers.Delete(name);
                        }
                    }

                    if (current.SerializeOrigin() != target.SerializeOrigin())
                    {
                        request.Headers.Delete("authorization");
                    }

                    request.ReferrerPolicy = Referrers.Header(response.Headers.Get("referrer-policy")) ?? request.ReferrerPolicy;
                    if (current.SerializeOrigin() != request.Origin && target.SerializeOrigin() != current.SerializeOrigin())
                    {
                        request.RedirectTainted = true;
                    }

                    if (response.Body is not null)
                    {
                        // The redirect response's body is not needed; release the connection.
                        _ = response.Body.Stream.Cancel(null).ContinueWith(static _ => { }, TaskScheduler.Default);
                    }

                    request.UrlList.Add(target);
                    continue;
                }
            }

            return await context.OnLoop(FinishAsync(request, response)).ConfigureAwait(false);
        }
    }

    private static bool IsEngineScheme(string scheme) => scheme is "about" or "data" or "blob";

    // Fetch §4.1 "main fetch" step 13-21: the filtered response, then the integrity check.
    private static async Task<FetchResponseData> FinishAsync(FetchRequestData request, FetchResponseData response)
    {
        FetchResponseData filtered = request.Tainting switch
        {
            "opaque" => new FetchResponseData { Type = ResponseType.Opaque, Status = 0, Body = null, UrlList = [] },
            "cors" => FilterCors(response, request.Credentials == RequestCredentials.Include),
            _ => FilterBasic(response),
        };
        if (response.Body is not null && filtered.Type == ResponseType.Opaque)
        {
            _ = response.Body.Stream.Cancel(null).ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        if (request.Integrity.Length > 0 && filtered.Type != ResponseType.Opaque)
        {
            byte[] bytes;
            try
            {
                bytes = filtered.Body is null ? [] : await WebContext.Current.OnLoop(ReadBoundedAsync(filtered.Body)).ConfigureAwait(false);
            }
            catch (Exception e) when (e is ArgumentException or StreamRejectedException or IOException)
            {
                return FetchResponseData.NetworkError("The response body could not be read to check its integrity: " + e.Message);
            }

            if (!SubresourceIntegrity.Matches(request.Integrity, bytes))
            {
                return FetchResponseData.NetworkError("The response does not match the integrity metadata.");
            }

            filtered.Body = new FetchBody(bytes);
        }

        return filtered;
    }

    private static async Task<byte[]> ReadBoundedAsync(FetchBody body)
    {
        byte[] bytes = await WebContext.Current.OnLoop(body.ReadAllAsync()).ConfigureAwait(false);
        if (bytes.LongLength > MaxIntegrityBytes)
        {
            throw WebErrors.RangeError("The body is too large to check its integrity");
        }

        return bytes;
    }

    private static FetchResponseData FilterBasic(FetchResponseData response)
    {
        FetchResponseData result = response.Copy();
        result.Type = ResponseType.Basic;
        result.Headers = new HeaderList();
        foreach (KeyValuePair<string, string> h in response.Headers.Items)
        {
            if (!HeaderRules.IsForbiddenResponseHeaderName(h.Key))
            {
                result.Headers.Append(h.Key, h.Value);
            }
        }

        return result;
    }

    // Fetch "CORS filtered response": only CORS-safelisted names and those Access-Control-Expose-Headers lists survive.
    private static FetchResponseData FilterCors(FetchResponseData response, bool withCredentials)
    {
        List<string> exposed = response.Headers.GetDecodeAndSplit("access-control-expose-headers") ?? [];
        FetchResponseData result = response.Copy();
        result.Type = ResponseType.Cors;
        result.Headers = new HeaderList();
        foreach (KeyValuePair<string, string> h in response.Headers.Items)
        {
            if (HeaderRules.IsForbiddenResponseHeaderName(h.Key))
            {
                continue;
            }

            if (HeaderRules.IsCorsSafelistedResponseHeaderName(h.Key) || exposed.Exists(x => string.Equals(x, h.Key, StringComparison.OrdinalIgnoreCase)) || (!withCredentials && exposed.Contains("*")))
            {
                result.Headers.Append(h.Key, h.Value);
            }
        }

        return result;
    }

    // Fetch §4.2 "scheme fetch".
    private static async Task<FetchResponseData> SchemeFetchAsync(WebContext context, FetchRequestData request, FetchController controller)
    {
        UrlRecord url = request.Url;
        if (url.Scheme is not ("http" or "https") && (context.Loop as Hosting.HtmlEventLoop)?.Owner is Hosting.ScriptingContext document
            && Uri.TryCreate(url.Serialize(), UriKind.Absolute, out Uri? local) && !document.Csp.AllowsUrl(RecursiveAI.OneWebRuntime.Csp.Destinations.Connect, local))
        {
            return FetchResponseData.NetworkError("Content Security Policy does not allow the " + url.Scheme + ": URL.");
        }

        switch (url.Scheme)
        {
            case "about":
                if (url.OpaquePath == "blank")
                {
                    FetchResponseData blank = new() { Type = ResponseType.Default, Status = 200, StatusText = "OK", UrlList = [.. request.UrlList], Body = new FetchBody([]) };
                    blank.Headers.Append("Content-Type", "text/html;charset=utf-8");
                    return blank;
                }

                return FetchResponseData.NetworkError("The about: URL is not supported.");
            case "blob":
                return BlobFetch(context, request);
            case "data":
                if (context.Seams?.DataUrlFetched is { } told && Uri.TryCreate(url.Serialize(), UriKind.Absolute, out Uri? fetched))
                {
                    told(new ResourceRequest(fetched, ResourceKind.Fetch) { Method = request.Method });
                }

                return DataFetch(request);
            default:
                return await context.OnLoop(HttpFetchAsync(context, request, controller)).ConfigureAwait(false);
        }
    }

    // Fetch §4.2 scheme fetch, "blob": GET only; the response carries the blob's size and type.
    private static FetchResponseData BlobFetch(WebContext context, FetchRequestData request)
    {
        if (request.Method != "GET")
        {
            return FetchResponseData.NetworkError("A blob: URL can only be fetched with GET.");
        }

        Blob? blob = context.BlobUrls.Resolve(request.Url.Serialize());
        if (blob is null)
        {
            return FetchResponseData.NetworkError("The blob: URL does not name a blob (it was never created or was revoked).");
        }

        byte[] bytes = blob.Bytes_.ToArray();
        FetchResponseData response = new() { Type = ResponseType.Default, Status = 200, StatusText = "OK", UrlList = [.. request.UrlList], Body = new FetchBody(bytes) };
        response.Headers.Append("Content-Length", bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (blob.Type.Length > 0)
        {
            response.Headers.Append("Content-Type", blob.Type);
        }

        return response;
    }

    private static FetchResponseData DataFetch(FetchRequestData request)
    {
        DataUrl.Result? result = DataUrl.Process(request.Url);
        if (result is null)
        {
            return FetchResponseData.NetworkError("The data: URL is not valid.");
        }

        FetchResponseData response = new() { Type = ResponseType.Default, Status = 200, StatusText = "OK", UrlList = [.. request.UrlList], Body = new FetchBody(result.Body) };
        response.Headers.Append("Content-Type", result.MimeType);
        return response;
    }

    // Fetch "CORS-preflight fetch": asks before a request a form could not have made. Null when it may be sent.
    private static async Task<string?> PreflightAsync(WebContext context, FetchRequestData request, FetchController controller)
    {
        List<string> names = Cors.UnsafeRequestHeaderNames(request.Headers.Items);
        bool safeMethod = HeaderRules.IsCorsSafelistedMethod(request.Method);
        if (request.NoPreflight || (!request.UseCorsPreflight && safeMethod && names.Count == 0))
        {
            return null;
        }

        PreflightCache cache = context.Seams?.Preflights ?? new PreflightCache();
        string origin = request.SerializedOrigin;
        string url = request.Url.Serialize(excludeFragment: true);
        bool include = request.Credentials == RequestCredentials.Include;
        DateTimeOffset now = context.Clock.UtcNow;
        bool methodNeeded = !safeMethod || request.UseCorsPreflight;
        if (request.Cache is not (RequestCache.NoStore or RequestCache.Reload)
            && (!methodNeeded || cache.Allows(origin, url, include, header: false, request.Method, now))
            && names.TrueForAll(n => cache.Allows(origin, url, include, header: true, n, now)))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return "The URL cannot be sent.";
        }

        var headers = new List<KeyValuePair<string, string>>
        {
            new("Accept", "*/*"),
            new("Access-Control-Request-Method", request.Method),
            new("Origin", origin),
        };
        if (names.Count > 0)
        {
            headers.Add(new("Access-Control-Request-Headers", string.Join(',', names)));
        }

        var preflight = new ResourceRequest(uri, request.Kind)
        {
            Keepalive = request.Keepalive,
            Destination = string.Empty,
            Method = "OPTIONS",
            Headers = headers,
            InitiatorOrigin = origin == "null" ? null : origin,
            Mode = "cors",
            Credentials = "omit",
            Redirect = "manual",
            Referrer = ComputeReferrer(context, request),
            // The policies judge a preflight as they judge the request it asks about (CSP: a path is not matched after a redirect).
            Redirected = request.RedirectCount > 0,
        };
        using ResourceResponse response = await context.Resolver.FetchAsync(preflight, controller.Token).ConfigureAwait(false);
        request.PolicyReported = true;
        if (Cors.Check(response.Headers, origin, include) is { } refused)
        {
            return refused;
        }

        if (response.Status is < 200 or > 299)
        {
            return "The preflight was answered with status " + response.Status + ".";
        }

        string[] methods = Tokens(response, "Access-Control-Allow-Methods");
        string[] allowed = Tokens(response, "Access-Control-Allow-Headers");
        if (!safeMethod && Array.IndexOf(methods, request.Method) < 0 && (include || Array.IndexOf(methods, "*") < 0))
        {
            return "The method " + request.Method + " is not allowed by Access-Control-Allow-Methods.";
        }

        foreach (string name in names)
        {
            if (!Array.Exists(allowed, a => a.Equals(name, StringComparison.OrdinalIgnoreCase))
                && (include || name == "authorization" || Array.IndexOf(allowed, "*") < 0))
            {
                return "The request header " + name + " is not allowed by Access-Control-Allow-Headers.";
            }
        }

        string? age = Cors.Header(response.Headers, "Access-Control-Max-Age");
        int seconds = age is not null && int.TryParse(age, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int given) ? given : 5;
        DateTimeOffset until = now.AddSeconds(Math.Min(seconds, PreflightCache.MaxAgeSeconds));
        foreach (string method in methods.Length == 0 && request.UseCorsPreflight ? [request.Method] : methods)
        {
            cache.Add(origin, url, include, header: false, method, until);
        }

        foreach (string name in allowed)
        {
            cache.Add(origin, url, include, header: true, name.ToLowerInvariant(), until);
        }

        return null;

        static string[] Tokens(ResourceResponse response, string name) =>
            (Cors.Header(response.Headers, name) ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    // Fetch §4.5 "HTTP fetch" + "HTTP network fetch": one request through the resolver. Redirects come back unfollowed.
    private static async Task<FetchResponseData> HttpFetchAsync(WebContext context, FetchRequestData request, FetchController controller)
    {
        Uri uri;
        try
        {
            uri = new Uri(request.Url.Serialize(excludeFragment: true), UriKind.Absolute);
        }
        catch (UriFormatException)
        {
            return FetchResponseData.NetworkError("The URL cannot be sent: " + request.Url.Serialize());
        }

        List<KeyValuePair<string, string>> headers = [.. request.Headers.Items];
        if (!request.Headers.Contains("accept"))
        {
            headers.Add(new KeyValuePair<string, string>("Accept", "*/*"));
        }

        // Fetch "append a request Origin header": an opaque origin is sent as "null".
        string origin = request.SerializedOrigin;
        if (request.Tainting == "cors" || request.Method is not ("GET" or "HEAD"))
        {
            // Without CORS the referrer policy can hide who sent the request.
            bool hidden = request.Tainting != "cors" && Referrers.HidesOrigin(origin, uri, EffectivePolicy(context, request));
            headers.Add(new KeyValuePair<string, string>("Origin", hidden ? "null" : origin));
        }

        Stream? bodyStream = null;
        ReadOnlyMemory<byte> bodyBytes = default;
        if (request.Body is { } body && request.Method is not ("GET" or "HEAD"))
        {
            if (body.Bytes is not null)
            {
                bodyBytes = body.Bytes;
            }
            else
            {
                bodyStream = StreamAdapters.ToStream(body.Stream);
            }
        }

        // One record over all the redirects the engine follows for the request.
        bool follows = request.Redirect == RequestRedirect.Follow;
        if (request.Timing is not { Done: false })
        {
            request.Timing = new Timing.FetchRecord { FollowsRedirects = follows };
        }

        ResourceRequest resourceRequest = new(uri, request.Kind)
        {
            TimingRecord = request.Timing,
            InitiatorType = request.InitiatorType,
            Method = request.Method,
            Headers = headers,
            Body = bodyBytes,
            BodyStream = bodyStream,
            InitiatorOrigin = origin == "null" ? null : origin,
            Mode = request.Mode.ToIdlString(),
            // Cookies of the same origin only while the response is basic: not after a redirect has left the origin.
            Credentials = request.Credentials == RequestCredentials.SameOrigin && request.Tainting != "basic" ? "omit" : request.Credentials.ToIdlString(),
            // The engine follows redirects itself so the redirect modes and the count are the specification's.
            Redirect = "manual",
            Cache = request.Cache.ToIdlString(),
            Keepalive = request.Keepalive,
            Referrer = ComputeReferrer(context, request),
            Integrity = "",
            Redirected = request.RedirectCount > 0,
            PolicyReported = request.PolicyReported,
        };

        ResourceResponse resolved;
        try
        {
            resolved = await context.Resolver.FetchAsync(resourceRequest, controller.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException and not ResourceResolverException and not OutOfMemoryException)
        {
            bodyStream?.Dispose();
            if (!controller.Synchronous)
            {
                await context.SwitchToLoopAsync().ConfigureAwait(false);
            }

            return FetchResponseData.NetworkError("The resolver failed: " + e.Message);
        }
        catch
        {
            bodyStream?.Dispose();
            if (!controller.Synchronous)
            {
                await context.SwitchToLoopAsync().ConfigureAwait(false);
            }

            throw;
        }

        // Back on the event loop in a networking task: from here on streams and platform objects are made.
        if (!controller.Synchronous)
        {
            await context.SwitchToLoopAsync().ConfigureAwait(false);
        }

        controller.Token.ThrowIfCancellationRequested();
        if (resolved.Status is < 100 or > 599)
        {
            resolved.Dispose();
            return FetchResponseData.NetworkError("The resolver returned the invalid status " + resolved.Status + ".");
        }

        FetchResponseData response = new() { Type = ResponseType.Default, Status = resolved.Status, StatusText = resolved.StatusText, UrlList = [.. request.UrlList] };
        foreach (KeyValuePair<string, string> h in resolved.Headers)
        {
            if (HeaderRules.IsToken(h.Key) && HeaderRules.IsByteString(h.Value))
            {
                response.Headers.Append(h.Key, HeaderRules.Normalize(h.Value));
            }
        }

        if (resolved.FinalUrl is not null)
        {
            // A resolver that followed redirects itself reports where the body came from.
            UrlRecord? final = UrlParser.Parse(resolved.FinalUrl.AbsoluteUri, null);
            if (final is not null && final.Serialize(excludeFragment: true) != request.Url.Serialize(excludeFragment: true))
            {
                response.UrlList.Add(final);
            }
        }

        if (request.Method is "HEAD" or "CONNECT" || HeaderRules.IsNullBodyStatus(resolved.Status))
        {
            resolved.Dispose();
        }
        else if (request.Keepalive && context.IsLeft)
        {
            // The page is gone: the answer's status and headers still steer redirects, its body has no reader.
            resolved.Dispose();
        }
        else if (controller.Synchronous)
        {
            // A synchronous request has no event loop to deliver chunks: read the body to the end here.
            using (resolved)
            {
                using MemoryStream all = new();
                byte[] buffer = new byte[16 * 1024];
                int read;
                while ((read = resolved.Body.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (all.Length + read > FetchBody.MaxConsumedBytes)
                    {
                        return FetchResponseData.NetworkError("The response is too large.");
                    }

                    all.Write(buffer, 0, read);
                }

                response.Body = new FetchBody(all.ToArray());
            }
        }
        else
        {
            ReadableStream stream = StreamAdapters.FromStream(resolved.Body);
            controller.Track(stream, resolved);
            response.Body = new FetchBody(stream);
        }

        return response;
    }

    /// <summary>
    /// The referrer URL the host is told about (Referrer Policy "strict-origin-when-cross-origin", the default): the document URL without
    /// credentials or fragment for a same-origin request, its origin for a cross-origin one, none when the request downgrades from
    /// https to http or the request asks for none.
    /// </summary>
    internal static Uri? ComputeReferrer(WebContext context, FetchRequestData request)
    {
        Uri? source = request.Referrer switch
        {
            "no-referrer" => null,
            "client" => context.BaseUrl,
            string other => Uri.TryCreate(other, UriKind.Absolute, out Uri? parsed) ? parsed : null,
        };
        return Uri.TryCreate(request.Url.Serialize(excludeFragment: true), UriKind.Absolute, out Uri? target)
            ? Referrers.Determine(source, target, EffectivePolicy(context, request))
            : null;
    }

    private static string EffectivePolicy(WebContext context, FetchRequestData request) =>
        request.ReferrerPolicy.Length > 0 ? request.ReferrerPolicy : context.ReferrerPolicy;
}

/// <summary>The Fetch "data: URL processor" (§3.? and the URL Standard's data: URL processing).</summary>
internal static class DataUrl
{
    /// <summary>The bytes and the serialized MIME type of a data: URL.</summary>
    internal sealed record Result(byte[] Body, string MimeType);

    /// <summary>Largest body decoded from a data: URL, a bound on untrusted input.</summary>
    internal const int MaxBytes = 256 * 1024 * 1024;

    /// <summary>The body of a <c>data:</c> URL, for the loads that read bytes directly (Fetch "scheme fetch": the host never sees one); null when it is not valid.</summary>
    internal static byte[]? Read(Uri url) => RecursiveAI.OneWebRuntime.Url.URL.ParseRecord(url.OriginalString) is { } record ? Process(record)?.Body : null;

    /// <summary>Processes a <c>data:</c> URL; null when it is not valid (no comma, bad base64).</summary>
    internal static Result? Process(UrlRecord url)
    {
        string input = url.Serialize(excludeFragment: true);
        if (!input.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int comma = input.IndexOf(',', 5);
        if (comma < 0)
        {
            return null;
        }

        string mimeInput = input[5..comma];
        string encoded = input[(comma + 1)..];
        if (encoded.Length > MaxBytes)
        {
            return null;
        }

        byte[] body = PercentEncoding.Decode(encoded);
        bool base64 = false;
        string stripped = mimeInput.Trim(' ', '\t', '\n', '\r', '\f');
        if (stripped.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            string head = stripped[..^7];
            // The marker is ";" + optional spaces + "base64": drop trailing spaces before it.
            mimeInput = head.TrimEnd(' ');
            base64 = true;
        }
        else
        {
            mimeInput = stripped;
        }

        if (base64)
        {
            string latin = HeaderRules.IsomorphicDecode(body);
            byte[]? decoded = Base64.ForgivingDecode(latin);
            if (decoded is null)
            {
                return null;
            }

            body = decoded;
        }

        if (mimeInput.StartsWith(';'))
        {
            mimeInput = "text/plain" + mimeInput;
        }

        MimeType? mime = MimeType.Parse(mimeInput);
        // Observed in Chrome: parameter values of a data: URL's media type come back lowercased (charset=US-ASCII reads as
        // charset=us-ascii), and the fallback type is serialized the same way. The Fetch Standard keeps the case.
        string type = mime is null ? "text/plain;charset=us-ascii" : mime.ToString().ToLowerInvariant();
        return new Result(body, type);
    }
}
