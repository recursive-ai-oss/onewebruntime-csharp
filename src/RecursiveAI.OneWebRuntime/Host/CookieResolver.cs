using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cookies;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// Puts the cookie store between the engine and the host's resolver, for one document: Fetch's "append a request <c>Cookie</c> header" before a request goes out
/// and "set cookies from the response" (RFC 6265bis §5.7, from the <c>Set-Cookie</c> headers) when the response comes back. Every request the engine makes goes
/// through this one place, and so does each hop of a redirect (the engine follows them itself, one resolver call per hop). The cookies never leave the process
/// except through the resolver the host supplied.
/// </summary>
internal sealed class CookieResolver(IResourceResolver inner, CookieJar jar, IClock clock, Func<Uri?> topLevelUrl) : IResourceResolver
{
    public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Uri url = request.Url;
        if (!jar.Enabled || url.Scheme is not ("http" or "https"))
        {
            return await inner.FetchAsync(request, cancellationToken).ConfigureAwait(false);
        }

        Uri? top = topLevelUrl();
        CookieContext context = ContextOf(request, top);
        bool include = IncludesCredentials(request, top);
        ResourceRequest outgoing = request;
        if (include)
        {
            string header = jar.GetCookieHeader(url, context, clock.UtcNow);
            if (header.Length > 0)
            {
                outgoing = WithHeader(request, "Cookie", header);
            }
        }

        ResourceResponse response = await inner.FetchAsync(outgoing, cancellationToken).ConfigureAwait(false);
        if (include)
        {
            foreach (KeyValuePair<string, string> h in response.Headers)
            {
                if (string.Equals(h.Key, "set-cookie", StringComparison.OrdinalIgnoreCase))
                {
                    jar.SetFromHeader(h.Value, url, context, clock.UtcNow);
                }
            }
        }

        return response;
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

    private static CookieContext ContextOf(ResourceRequest request, Uri? top)
    {
        Uri? initiator = null;
        if (request.InitiatorOrigin is { } origin && Uri.TryCreate(origin, UriKind.Absolute, out Uri? parsed) && (top is null || !Same(parsed, top)))
        {
            initiator = parsed;
        }

        return new CookieContext
        {
            TopLevelUrl = top,
            InitiatorUrl = initiator,
            IsTopLevelNavigation = request.Kind == ResourceKind.Document && request.Mode == "navigate",
            IsSafeMethod = request.Method is "GET" or "HEAD",
            IsHttpApi = true,
        };
    }

    private static bool Same(Uri a, Uri b) => a.Scheme == b.Scheme && a.Host == b.Host && a.Port == b.Port;

    // Fetch "HTTP network or cache fetch" step: whether credentials are included. "include" always, "omit" never, and "same-origin" when the request goes to the
    // origin that made it. A no-cors subresource (script, image) sends cookies cross-origin as well, which is how those requests have always worked. The CORS check of
    // a cross-origin response that was sent with credentials (Access-Control-Allow-Credentials) is made on the response by the engine, on top of this decision.
    internal static bool IncludesCredentials(ResourceRequest request, Uri? top)
    {
        switch (request.Credentials)
        {
            case "include":
                return true;
            case "omit":
                return false;
        }

        if (request.Mode == "no-cors" && request.Kind is ResourceKind.Script or ResourceKind.Style or ResourceKind.Image or ResourceKind.Font or ResourceKind.Other)
        {
            return true;
        }

        Uri? initiator = request.InitiatorOrigin is { } o && Uri.TryCreate(o, UriKind.Absolute, out Uri? p) ? p : top;
        return initiator is null || Same(initiator, request.Url);
    }

    private static ResourceRequest WithHeader(ResourceRequest r, string name, string value)
    {
        var headers = new List<KeyValuePair<string, string>>(r.Headers.Count + 1);
        foreach (KeyValuePair<string, string> h in r.Headers)
        {
            if (!string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                headers.Add(h);
            }
        }

        headers.Add(new KeyValuePair<string, string>(name, value));
        return new ResourceRequest(r.Url, r.Kind)
        {
            Method = r.Method, Headers = headers, Body = r.Body, BodyStream = r.BodyStream, InitiatorOrigin = r.InitiatorOrigin, Mode = r.Mode, Credentials = r.Credentials,
            Redirect = r.Redirect, Cache = r.Cache, Keepalive = r.Keepalive, Referrer = r.Referrer, Integrity = r.Integrity,
        };
    }
}
