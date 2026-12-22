using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>The checks of the Fetch Standard's CORS protocol (§3.2) that <c>fetch()</c> and subresource loads share.</summary>
internal static class Cors
{
    /// <summary>The serialized origin of an <c>http</c> or <c>https</c> URL.</summary>
    internal static string OriginOf(Uri url) => url.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped).ToLowerInvariant();

    /// <summary>
    /// The CORS check (Fetch "CORS check"): null when the response lets <paramref name="origin"/> read it, else why not.
    /// <paramref name="withCredentials"/> is true when the request's credentials mode is <c>include</c>.
    /// </summary>
    internal static string? Check(IEnumerable<KeyValuePair<string, string>> headers, string origin, bool withCredentials)
    {
        string? allowed = Header(headers, "Access-Control-Allow-Origin");
        if (allowed is null)
        {
            return "The response has no Access-Control-Allow-Origin header.";
        }

        if (!withCredentials && allowed == "*")
        {
            return null;
        }

        if (allowed != origin)
        {
            return "Access-Control-Allow-Origin is \"" + allowed + "\", which does not allow the origin \"" + origin + "\".";
        }

        return !withCredentials || Header(headers, "Access-Control-Allow-Credentials") == "true"
            ? null
            : "The request includes credentials and Access-Control-Allow-Credentials is not \"true\".";
    }

    // Several headers of one name are one value joined with ", " (Fetch "get a header").
    internal static string? Header(IEnumerable<KeyValuePair<string, string>> headers, string name)
    {
        string? value = null;
        foreach (KeyValuePair<string, string> h in headers)
        {
            if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                string one = h.Value.Trim(' ', '\t', '\r', '\n');
                value = value is null ? one : value + ", " + one;
            }
        }

        return value;
    }

    /// <summary>The "CORS-unsafe request-header names": the headers a preflight has to ask for, lowercase and sorted.</summary>
    internal static List<string> UnsafeRequestHeaderNames(IEnumerable<KeyValuePair<string, string>> headers)
    {
        var unsafeNames = new List<string>();
        var safe = new List<string>();
        int safeSize = 0;
        foreach (KeyValuePair<string, string> h in headers)
        {
            if (HeaderRules.IsCorsSafelistedRequestHeader(h.Key, h.Value) || IsSimpleRange(h.Key, h.Value))
            {
                safe.Add(h.Key.ToLowerInvariant());
                safeSize += h.Value.Length;
            }
            else
            {
                unsafeNames.Add(h.Key.ToLowerInvariant());
            }
        }

        if (safeSize > 1024)
        {
            unsafeNames.AddRange(safe);
        }

        return [.. unsafeNames.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    // "bytes=N-" or "bytes=N-M" with N not above M.
    private static bool IsSimpleRange(string name, string value)
    {
        if (!name.Equals("range", StringComparison.OrdinalIgnoreCase) || !value.StartsWith("bytes=", StringComparison.Ordinal) || value.Length > 128)
        {
            return false;
        }

        string[] parts = value[6..].Split('-');
        if (parts.Length != 2 || !ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ulong first))
        {
            return false;
        }

        return parts[1].Length == 0 || (ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong last) && first <= last);
    }
}

/// <summary>
/// The CORS-preflight cache (Fetch "CORS-preflight cache"): which methods and headers a URL allowed an origin, and until when. It is kept
/// with the <see cref="WebHost"/>.
/// </summary>
internal sealed class PreflightCache
{
    private const int MaxEntries = 2000;

    // The longest a server's Access-Control-Max-Age is believed, the value browsers use.
    internal const int MaxAgeSeconds = 7200;

    private readonly Dictionary<(string Origin, string Url, bool Credentials, bool Header, string Name), DateTimeOffset> _entries = [];

    internal bool Allows(string origin, string url, bool credentials, bool header, string name, DateTimeOffset now)
    {
        lock (_entries)
        {
            return (_entries.TryGetValue((origin, url, credentials, header, name), out DateTimeOffset until) && until > now)
                // A wildcard answer covers requests without credentials; Authorization is never covered by it.
                || (!credentials && !(header && name == "authorization") && _entries.TryGetValue((origin, url, credentials, header, "*"), out until) && until > now);
        }
    }

    internal void Add(string origin, string url, bool credentials, bool header, string name, DateTimeOffset until)
    {
        lock (_entries)
        {
            if (_entries.Count >= MaxEntries)
            {
                _entries.Clear();
            }

            _entries[(origin, url, credentials, header, name)] = until;
        }
    }
}

/// <summary>
/// CORS and the referrer for the loads that follow redirects by themselves: scripts, modules, style sheets, fonts, images and worker scripts. It sits
/// between a document and the resolver, asks for one hop at a time (<c>Redirect = "manual"</c>), checks every hop against the document's
/// origin and marks a cross-origin <c>no-cors</c> response opaque. <c>fetch()</c> follows its own redirects and does its own checks.
/// </summary>
internal sealed class CorsResolver(IResourceResolver inner, Func<string> origin, Func<Uri> documentUrl, Func<string> referrerPolicy) : IResourceResolver
{
    private const int MaxRedirects = 20;

    /// <summary>The resolver underneath, for an environment of another origin to wrap again.</summary>
    internal IResourceResolver Inner => inner;

    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Redirect != "follow" || request.Mode is "navigate" or "websocket" || request.Url.Scheme is not ("http" or "https")
            ? inner.FetchAsync(request, cancellationToken)
            : FollowAsync(request, origin(), cancellationToken);
    }

    private async ValueTask<ResourceResponse> FollowAsync(ResourceRequest request, string from, CancellationToken cancellationToken)
    {
        Uri url = request.Url;
        bool tainted = false;
        bool cross = false;
        // The referrer is cut down again at every hop, by the policy the last redirect may have changed.
        Uri? referrer = request.Referrer ?? documentUrl();
        string policy = request.ReferrerPolicy ?? referrerPolicy();
        for (int redirects = 0; ; redirects++)
        {
            cross |= Cors.OriginOf(url) != from;
            if (cross && request.Mode == "same-origin")
            {
                throw new ResourceResolverException("The request mode is same-origin but " + url + " is cross-origin.");
            }

            bool cors = cross && request.Mode == "cors";
            var headers = new List<KeyValuePair<string, string>>(request.Headers.Count + 1);
            foreach (KeyValuePair<string, string> h in request.Headers)
            {
                if (!string.Equals(h.Key, "Origin", StringComparison.OrdinalIgnoreCase)
                    && !(redirects > 0 && string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase) && Cors.OriginOf(url) != Cors.OriginOf(request.Url)))
                {
                    headers.Add(h);
                }
            }

            string sentOrigin = tainted ? "null" : from;
            if (cors)
            {
                headers.Add(new("Origin", sentOrigin));
            }

            ResourceRequest hop = request.Copy(url: url, headers: headers, redirect: "manual",
                credentials: cross && request.Credentials == "same-origin" ? "omit" : null, initiatorOrigin: tainted || from == "null" ? null : from, referrer: referrer = Referrers.Determine(referrer, url, policy), setReferrer: true);
            ResourceResponse response = await inner.FetchAsync(hop, cancellationToken).ConfigureAwait(false);
            bool handedOn = false;
            try
            {
                // A resolver that followed a redirect all the same: what it arrived at is judged.
                if (response.FinalUrl is { Scheme: "http" or "https" } arrived && Cors.OriginOf(arrived) != from && !cross)
                {
                    cross = true;
                    if (request.Mode != "no-cors")
                    {
                        cors = true;
                    }
                }

                if (cors && Cors.Check(response.Headers, sentOrigin, request.Credentials == "include") is { } refused)
                {
                    throw new ResourceResolverException("Blocked by CORS policy: " + url + " from origin " + from + ". " + refused);
                }

                if (response.Status is 301 or 302 or 303 or 307 or 308 && Cors.Header(response.Headers, "Location") is { } location)
                {
                    if (redirects >= MaxRedirects || !Uri.TryCreate(url, location, out Uri? target) || target.Scheme is not ("http" or "https"))
                    {
                        throw new ResourceResolverException("The redirect from " + url + " cannot be followed.");
                    }

                    if (request.Mode == "cors" && target.UserInfo.Length > 0 && Cors.OriginOf(target) != from)
                    {
                        throw new ResourceResolverException("The redirect target includes credentials and is cross-origin.");
                    }

                    // Fetch "redirect-tainted origin": another origin than the asker's sent the request on to a third.
                    tainted |= Cors.OriginOf(url) != from && Cors.OriginOf(target) != Cors.OriginOf(url);
                    policy = Referrers.Header(Cors.Header(response.Headers, "Referrer-Policy")) ?? policy;
                    url = target;
                    continue;
                }

                bool opaque = cross && request.Mode == "no-cors";
                if (opaque && request.Integrity.Length > 0)
                {
                    // Subresource Integrity: the bytes of an opaque response cannot be checked.
                    throw new ResourceResolverException("Integrity was asked for " + url + ", which needs the crossorigin attribute.");
                }

                handedOn = true;
                return new ResourceResponse(response.Status, response.Body)
                {
                    StatusText = response.StatusText,
                    FinalUrl = response.FinalUrl ?? (redirects > 0 ? url : null),
                    Headers = response.Headers,
                    Opaque = opaque,
                };
            }
            finally
            {
                if (!handedOn)
                {
                    response.Dispose();
                }
            }
        }
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
}
