using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cookies;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// Stands between the engine and the host's resolver, for one document. It names the top-level document on every request and, when the engine handles cookies
/// (<see cref="CookieHandling.Engine"/>), attaches them before a request goes out and stores the response's (RFC 6265bis, Fetch "HTTP network or cache
/// fetch"). <c>fetch()</c> and XMLHttpRequest follow redirects above this, one call per hop; for the other subresources the hops are followed here, because a
/// resolver that follows them would carry one URL's cookies to the next and hide what the hops set.
/// </summary>
internal sealed class CookieResolver(IResourceResolver inner, CookieJar jar, CookieHandling handling, IClock clock, Func<Uri?> topLevelUrl, Func<Uri, bool, string?>? refuses = null, Func<Uri, Uri>? upgrade = null) : IResourceResolver
{
    private const int MaxRedirects = 20;

    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Url.Scheme is not ("http" or "https"))
        {
            return inner.FetchAsync(request, cancellationToken);
        }

        if (request.TopLevelUrl is null && topLevelUrl() is { } top)
        {
            request = request.Copy(topLevelUrl: top);
        }

        return handling == CookieHandling.Resolver || !jar.Enabled ? inner.FetchAsync(request, cancellationToken) : FetchWithCookiesAsync(request, cancellationToken);
    }

    private async ValueTask<ResourceResponse> FetchWithCookiesAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        bool follow = request.Redirect == "follow";
        ResourceRequest hop = follow ? request.Copy(redirect: "manual") : request;
        for (int redirects = 0; ; redirects++)
        {
            if (refuses?.Invoke(hop.Url, redirects > 0) is { } refusal)
            {
                throw new ResourceResolverException(refusal + ": " + hop.Url.GetLeftPart(UriPartial.Path) + " may not be requested.");
            }

            ResourceResponse response = await inner.FetchAsync(jar.AttachCookies(hop, clock.UtcNow), cancellationToken).ConfigureAwait(false);
            jar.StoreCookies(hop, response, clock.UtcNow);
            if (!follow)
            {
                return response;
            }

            if (response.Status is not (301 or 302 or 303 or 307 or 308) || Header(response, "Location") is not { } location)
            {
                return response.FinalUrl is null && redirects > 0
                    ? new ResourceResponse(response.Status, response.Body) { StatusText = response.StatusText, FinalUrl = hop.Url, Headers = response.Headers, Timing = response.Timing }
                    : response;
            }

            response.Dispose();
            if (redirects >= MaxRedirects || !Uri.TryCreate(hop.Url, location, out Uri? target) || target.Scheme is not ("http" or "https"))
            {
                throw new ResourceResolverException("The redirect from " + hop.Url + " cannot be followed.");
            }

            target = upgrade?.Invoke(target) ?? target;
            hop = Redirected(hop, target, response.Status, Fetch.Referrers.Header(Header(response, "Referrer-Policy")));
        }
    }

    // Fetch "HTTP-redirect fetch": the method rewrite of 301, 302 and 303, and no Authorization header across origins.
    private static ResourceRequest Redirected(ResourceRequest r, Uri target, int status, string? policy)
    {
        bool toGet = (status is 301 or 302 && r.Method == "POST") || (status == 303 && r.Method is not ("GET" or "HEAD"));
        if (!toGet && r.BodyStream is not null)
        {
            throw new ResourceResolverException("A streamed request body cannot be sent again after a redirect.");
        }

        bool crossOrigin = r.Url.Scheme != target.Scheme || r.Url.IdnHost != target.IdnHost || r.Url.Port != target.Port;
        var headers = new List<KeyValuePair<string, string>>(r.Headers.Count);
        foreach (KeyValuePair<string, string> h in r.Headers)
        {
            if (!(toGet && h.Key.StartsWith("content-", StringComparison.OrdinalIgnoreCase)) && !(crossOrigin && string.Equals(h.Key, "authorization", StringComparison.OrdinalIgnoreCase)))
            {
                // A redirect through another origin than the one that asked hides who asked (Fetch "redirect-tainted origin").
                bool tainted = crossOrigin && string.Equals(h.Key, "origin", StringComparison.OrdinalIgnoreCase) && h.Value != r.Url.GetLeftPart(UriPartial.Authority);
                headers.Add(tainted ? new(h.Key, "null") : h);
            }
        }

        return r.Copy(url: target, headers: headers, method: toGet ? "GET" : null, dropBody: toGet,
            referrer: Fetch.Referrers.Determine(r.Referrer, target, policy ?? r.ReferrerPolicy), setReferrer: true);
    }

    private static string? Header(ResourceResponse response, string name)
    {
        foreach (KeyValuePair<string, string> h in response.Headers)
        {
            if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return h.Value;
            }
        }

        return null;
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken)
    {
        var handshake = new ResourceRequest(url, ResourceKind.Other) { InitiatorOrigin = initiatorOrigin, TopLevelUrl = topLevelUrl(), Mode = "websocket", Credentials = "include" };
        if (handling == CookieHandling.Engine)
        {
            handshake = jar.AttachCookies(handshake, clock.UtcNow);
        }

        return inner.ConnectWebSocketAsync(handshake, protocols, cancellationToken);
    }
}
