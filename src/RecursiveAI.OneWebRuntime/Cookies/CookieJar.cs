using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Cookies;

/// <summary>Whether cookies of a cross-site context are stored and sent when they are not partitioned.</summary>
public enum ThirdPartyCookiePolicy
{
    /// <summary>
    /// Unpartitioned cookies are neither stored nor sent when the request's site differs from the top-level document's site, as in browsers that block
    /// third-party cookies.
    /// Partitioned cookies (the <c>Partitioned</c> attribute) still work, keyed by the top-level site. This is the default.
    /// </summary>
    Block,

    /// <summary>Unpartitioned cookies follow the <c>SameSite</c> rules only. A host that embeds trusted cross-site content can choose this.</summary>
    Allow,
}

/// <summary>Limits and policy of a <see cref="CookieJar"/>.</summary>
public sealed class CookieJarOptions
{
    /// <summary>What happens to unpartitioned cookies in a cross-site context. Default <see cref="ThirdPartyCookiePolicy.Block"/>.</summary>
    public ThirdPartyCookiePolicy ThirdParty { get; init; } = ThirdPartyCookiePolicy.Block;

    /// <summary>The most cookies kept for one domain; the least recently used go first. Default 180.</summary>
    public int MaxCookiesPerDomain { get; init; } = 180;

    /// <summary>The most cookies kept in all; the least recently used go first. Default 3000.</summary>
    public int MaxCookies { get; init; } = 3000;
}

/// <summary>
/// The cookie store (RFC 6265bis §5): parses <c>Set-Cookie</c> strings, decides which cookies a request or <c>document.cookie</c> may see, and evicts. One
/// jar belongs to a <see cref="Host.WebHost"/> and is shared by every page of that host. Cookies are partitioned by top-level site when they carry the
/// <c>Partitioned</c> attribute, and unpartitioned cookies of a cross-site context are blocked by default (<see cref="ThirdPartyCookiePolicy"/>).
/// </summary>
/// <remarks>
/// Thread-safe: one jar may be shared by pages running on their own threads and by the host. It needs no document: an HTTP client asks for the header of a URL
/// with <see cref="GetCookieHeader"/> and stores each <c>Set-Cookie</c> with <see cref="SetFromHeader"/>, or does both for a <see cref="ResourceRequest"/> with
/// <see cref="AttachCookies"/> and <see cref="StoreCookies"/>. Times are passed in, so the jar follows the host's clock.
/// </remarks>
public sealed class CookieJar
{
    private const int MaxNameValueBytes = 4096;
    private const int MaxAttributeValueBytes = 1024;
    private static readonly TimeSpan s_maxLifetime = TimeSpan.FromDays(400);

    private readonly object _gate = new();
    private readonly Dictionary<string, List<Cookie>> _byDomain = new(StringComparer.Ordinal);
    private readonly CookieJarOptions _options;
    private int _count;
    private long _sequence;

    /// <summary>Creates an empty jar.</summary>
    /// <param name="options">Limits and policy; the defaults when <see langword="null"/>.</param>
    public CookieJar(CookieJarOptions? options = null)
    {
        _options = options ?? new CookieJarOptions();
        if (_options.MaxCookies < 1 || _options.MaxCookiesPerDomain < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The cookie limits must be at least 1.");
        }
    }

    /// <summary>
    /// When false the jar stores nothing and sends nothing, and <c>document.cookie</c> and <c>navigator.cookieEnabled</c> report cookies as off. Default
    /// <see langword="true"/>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The policy for unpartitioned cookies in a cross-site context.</summary>
    public ThirdPartyCookiePolicy ThirdParty => _options.ThirdParty;

    /// <summary>Raised after the contents change (a cookie was stored, replaced, removed or evicted). Raised on the thread that made the change, outside the jar's lock.</summary>
    public event EventHandler? Changed;

    // What the last operation stored or removed, one entry per cookie (a cookie that only replaced another is one "stored").
    // Raised like Changed: on the changing thread, outside the lock.
    internal event Action<IReadOnlyList<CookieChange>>? CookiesChanged;

    private void Raise(List<CookieChange> changes)
    {
        CookiesChanged?.Invoke(changes);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The number of cookies in the jar, expired ones included until they are next noticed.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    // ---- sites ----

    /// <summary>
    /// The site of a URL as cookies see it: the scheme and the registrable domain (<c>https://example.co.uk</c> for <c>https://www.example.co.uk/</c>), or the
    /// scheme and host when the host is an IP address, a public suffix or has no suffix (schemeful same-site, RFC 6265bis §5.2 and the URL Standard's "same site").
    /// </summary>
    /// <param name="url">An absolute URL.</param>
    public static string SiteOf(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        string host = HostOf(url);
        string? registrable = IsIpHost(url) ? null : PublicSuffixList.GetRegistrableDomain(host);
        // A WebSocket belongs to the same site as the HTTP scheme it is opened over.
        string scheme = url.Scheme switch { "ws" => "http", "wss" => "https", _ => url.Scheme };
        return scheme + "://" + (registrable ?? host);
    }

    internal static string HostOf(Uri url)
    {
        string host = url.IdnHost.ToLowerInvariant();
        if (host.Length > 1 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        return host.TrimEnd('.');
    }

    private static bool IsIpHost(Uri url) => url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;

    // RFC 6265bis §5.1.3 domain-match.
    internal static bool DomainMatches(string host, string domain, bool hostIsIp) =>
        host == domain || (!hostIsIp && host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal) && host[host.Length - domain.Length - 1] == '.');

    // RFC 6265bis §5.1.4 path-match.
    internal static bool PathMatches(string requestPath, string cookiePath)
    {
        if (requestPath == cookiePath)
        {
            return true;
        }

        return requestPath.StartsWith(cookiePath, StringComparison.Ordinal) && (cookiePath.EndsWith('/') || requestPath[cookiePath.Length] == '/');
    }

    // RFC 6265bis §5.1.4 default-path.
    internal static string DefaultPath(Uri url)
    {
        string path = url.AbsolutePath;
        if (path.Length == 0 || path[0] != '/')
        {
            return "/";
        }

        int last = path.LastIndexOf('/');
        return last == 0 ? "/" : path[..last];
    }

    // A secure transport, or a loopback host, which current browsers treat as potentially trustworthy for Secure cookies.
    internal static bool IsSecureUrl(Uri url)
    {
        if (url.Scheme is "https" or "wss")
        {
            return true;
        }

        if (url.Scheme is not ("http" or "ws"))
        {
            return false;
        }

        string host = HostOf(url);
        return host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host == "127.0.0.1" || host == "::1";
    }

    private static bool IsNetworkUrl(Uri url) => url.Scheme is "http" or "https" or "ws" or "wss";

    // ---- the cookie date and the Set-Cookie string ----

    private sealed class Parsed
    {
        public string Name = "";
        public string Value = "";
        public DateTimeOffset? Expires;
        public bool HasExpires;
        public long? MaxAgeSeconds;
        public string? Domain;
        public string? Path;
        public bool Secure;
        public bool HttpOnly;
        public CookieSameSite SameSite;
        public bool Partitioned;
    }

    private static bool IsWsp(char c) => c is ' ' or '\t';

    private static string TrimWsp(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsWsp(s[start]))
        {
            start++;
        }

        while (end > start && IsWsp(s[end - 1]))
        {
            end--;
        }

        return s[start..end];
    }

    private static Parsed? ParseSetCookie(string setCookie)
    {
        // RFC 6265bis §5.6: a control character other than tab ignores the whole string.
        foreach (char c in setCookie)
        {
            if (c <= 0x08 || (c >= 0x0A && c <= 0x1F) || c == 0x7F)
            {
                return null;
            }
        }

        int semicolon = setCookie.IndexOf(';', StringComparison.Ordinal);
        string nameValue = semicolon < 0 ? setCookie : setCookie[..semicolon];
        string unparsed = semicolon < 0 ? "" : setCookie[semicolon..];
        var cookie = new Parsed();
        int eq = nameValue.IndexOf('=', StringComparison.Ordinal);
        if (eq < 0)
        {
            // Step 3: without "=", the name is empty and the whole pair is the value.
            cookie.Value = TrimWsp(nameValue);
        }
        else
        {
            cookie.Name = TrimWsp(nameValue[..eq]);
            cookie.Value = TrimWsp(nameValue[(eq + 1)..]);
        }

        if (cookie.Name.Length == 0 && cookie.Value.Length == 0)
        {
            return null;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(cookie.Name) + System.Text.Encoding.UTF8.GetByteCount(cookie.Value) > MaxNameValueBytes)
        {
            return null;
        }

        // Step 3 (name empty): a value that looks like a prefixed name is ignored, so a nameless cookie cannot pose as a __Host- one.
        if (cookie.Name.Length == 0 && (cookie.Value.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase) || cookie.Value.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase) || cookie.Value.StartsWith("__Http-", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        int pos = 0;
        while (pos < unparsed.Length)
        {
            pos++; // the ";"
            int next = unparsed.IndexOf(';', pos);
            string av = next < 0 ? unparsed[pos..] : unparsed[pos..next];
            pos = next < 0 ? unparsed.Length : next;
            int e = av.IndexOf('=', StringComparison.Ordinal);
            string attrName = TrimWsp(e < 0 ? av : av[..e]);
            string attrValue = e < 0 ? "" : TrimWsp(av[(e + 1)..]);
            if (System.Text.Encoding.UTF8.GetByteCount(attrValue) > MaxAttributeValueBytes)
            {
                continue;
            }

            switch (attrName.ToLowerInvariant())
            {
                case "expires":
                    if (CookieDate.TryParse(attrValue, out DateTimeOffset date))
                    {
                        cookie.Expires = date;
                        cookie.HasExpires = true;
                    }

                    break;
                case "max-age":
                    if (attrValue.Length > 0 && (char.IsAsciiDigit(attrValue[0]) || attrValue[0] == '-') && IsDigits(attrValue.AsSpan(attrValue[0] == '-' ? 1 : 0)))
                    {
                        cookie.MaxAgeSeconds = long.TryParse(attrValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long seconds)
                            ? seconds
                            : (attrValue[0] == '-' ? long.MinValue : long.MaxValue);
                    }

                    break;
                case "domain":
                    if (attrValue.Length > 0)
                    {
                        cookie.Domain = attrValue[0] == '.' ? attrValue[1..] : attrValue;
                    }

                    break;
                case "path":
                    cookie.Path = attrValue.Length > 0 && attrValue[0] == '/' ? attrValue : null;
                    break;
                case "secure":
                    cookie.Secure = true;
                    break;
                case "httponly":
                    cookie.HttpOnly = true;
                    break;
                case "samesite":
                    cookie.SameSite = attrValue.ToLowerInvariant() switch
                    {
                        "strict" => CookieSameSite.Strict,
                        "lax" => CookieSameSite.Lax,
                        "none" => CookieSameSite.None,
                        _ => CookieSameSite.Unspecified,
                    };
                    break;
                case "partitioned":
                    cookie.Partitioned = true;
                    break;
            }
        }

        return cookie;
    }

    private static bool IsDigits(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty)
        {
            return false;
        }

        foreach (char c in s)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    // ---- storing ----

    /// <summary>
    /// Stores the cookie a <c>Set-Cookie</c> string describes, if the storage model (RFC 6265bis §5.7) allows it for this URL and context. A string that is
    /// not acceptable is ignored; the return value says whether the jar changed.
    /// </summary>
    /// <param name="setCookie">The header value, or the string given to <c>document.cookie</c>.</param>
    /// <param name="url">The URL of the response (or the document) the cookie came from.</param>
    /// <param name="context">Where the request came from.</param>
    /// <param name="now">The current time.</param>
    /// <returns>True when a cookie was stored, replaced or removed.</returns>
    public bool SetFromHeader(string setCookie, Uri url, CookieContext context, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(setCookie);
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(context);
        if (!Enabled || !IsNetworkUrl(url))
        {
            return false;
        }

        Parsed? p = ParseSetCookie(setCookie);
        if (p is null)
        {
            return false;
        }

        string host = HostOf(url);
        bool isIp = IsIpHost(url);
        bool secureUrl = IsSecureUrl(url);

        // §5.7 steps 9-11: the domain attribute and the public suffix check.
        string domain;
        bool hostOnly;
        string? attr = p.Domain is null ? null : NormalizeDomain(p.Domain);
        if (attr is not null && attr.Length > 0)
        {
            if (!isIp && PublicSuffixList.IsPublicSuffix(attr))
            {
                if (attr != host)
                {
                    return false;
                }

                domain = host;
                hostOnly = true;
            }
            else if (DomainMatches(host, attr, isIp))
            {
                domain = attr;
                hostOnly = false;
            }
            else
            {
                return false;
            }
        }
        else
        {
            domain = host;
            hostOnly = true;
        }

        string path = p.Path ?? DefaultPath(url);

        // §5.7 step 14-15 and §4.1.3: Secure over a secure transport only, and the cookie name prefixes.
        if (p.Secure && !secureUrl)
        {
            return false;
        }

        if (p.Name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase) && !(p.Secure && secureUrl))
        {
            return false;
        }

        if (p.Name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase) && !(p.Secure && secureUrl && hostOnly && path == "/"))
        {
            return false;
        }

        // __Http- and __Host-Http- (draft-ietf-httpbis-layered-cookies): only a response header may set them, as Secure and HttpOnly.
        bool hostHttp = p.Name.StartsWith("__Host-Http-", StringComparison.OrdinalIgnoreCase);
        if ((hostHttp || p.Name.StartsWith("__Http-", StringComparison.OrdinalIgnoreCase)) && !(p.Secure && secureUrl && p.HttpOnly && context.IsHttpApi && (!hostHttp || (hostOnly && path == "/"))))
        {
            return false;
        }

        // SameSite=None needs Secure, and so does Partitioned (CHIPS §2.1).
        if ((p.SameSite == CookieSameSite.None || p.Partitioned) && !p.Secure)
        {
            return false;
        }

        // §5.7 step 17: HttpOnly cannot be set through a non-HTTP API.
        if (p.HttpOnly && !context.IsHttpApi)
        {
            return false;
        }

        (bool sameSiteRequest, bool thirdParty, string partitionSite) = Classify(url, context);

        // §5.7 step 16: a SameSite cookie (Lax when unspecified) from a cross-site request or document is only taken from a top-level navigation.
        if (!sameSiteRequest && p.SameSite != CookieSameSite.None && !context.IsTopLevelNavigation)
        {
            return false;
        }

        if (thirdParty && !p.Partitioned && _options.ThirdParty == ThirdPartyCookiePolicy.Block)
        {
            return false;
        }

        // §5.7 step 12-13: the expiry time. Max-Age wins over Expires; a lifetime is capped at 400 days.
        DateTimeOffset? expires = null;
        bool expired = false;
        if (p.MaxAgeSeconds is { } maxAge)
        {
            if (maxAge <= 0)
            {
                expired = true;
            }
            else
            {
                expires = now + TimeSpan.FromSeconds(Math.Min(maxAge, (long)s_maxLifetime.TotalSeconds));
            }
        }
        else if (p.HasExpires)
        {
            if (p.Expires <= now)
            {
                expired = true;
            }
            else
            {
                expires = p.Expires > now + s_maxLifetime ? now + s_maxLifetime : p.Expires;
            }
        }

        string? partition = p.Partitioned ? partitionSite : null;
        bool changed;
        var changes = new List<CookieChange>();
        lock (_gate)
        {
            Cookie? existing = Find(domain, p.Name, path, partition);

            // §5.7 step 20 "leave secure cookies alone": an insecure origin cannot replace or shadow a Secure cookie.
            if (!secureUrl && ShadowsSecureCookie(host, isIp, p.Name, path, now))
            {
                return false;
            }

            // §5.7 step 21: a non-HTTP API cannot overwrite an HttpOnly cookie.
            if (existing is { HttpOnly: true } && !existing.IsExpiredAt(now) && !context.IsHttpApi)
            {
                return false;
            }

            if (expired)
            {
                if (existing is null)
                {
                    return false;
                }

                Remove(existing);
                changes.Add(new CookieChange(existing, Deleted: true));
                changed = true;
            }
            else
            {
                var stored = new Cookie(p.Name, p.Value, domain)
                {
                    HostOnly = hostOnly, Path = path, Expires = expires, Secure = p.Secure, HttpOnly = p.HttpOnly, SameSite = p.SameSite, PartitionKey = partition,
                    Created = existing?.Created ?? now, LastAccessed = now,
                    Sequence = existing?.Sequence ?? 0,
                };
                if (existing is not null)
                {
                    Remove(existing);
                }

                Insert(stored);
                // Writing a cookie as it already is changes nothing a listener could see.
                if (existing is null || !SameAs(existing, stored))
                {
                    changes.Add(new CookieChange(stored, Deleted: false));
                }

                Evict(domain, now, changes);
                changed = true;
            }
        }

        if (changed)
        {
            Raise(changes);
        }

        return changed;
    }

    internal static string? NormalizeDomain(string domain)
    {
        string lower = domain.ToLowerInvariant().TrimEnd('.');
        foreach (char c in lower)
        {
            if (c > 0x7F)
            {
                try
                {
                    return new IdnMapping().GetAscii(lower);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }

        return lower;
    }

    // Whether the request is same-site, whether its site differs from the top-level document's (a third-party context), and the top-level site
    // that partitioned cookies are keyed by.
    private static (bool SameSite, bool ThirdParty, string PartitionSite) Classify(Uri url, CookieContext context)
    {
        string urlSite = SiteOf(url);
        if (context.TopLevelUrl is null)
        {
            // No top-level document (a request the host made): the request is first-party.
            return (true, false, urlSite);
        }

        string top = SiteOf(context.TopLevelUrl);
        bool sameSite = urlSite == top && (context.InitiatorUrl is null || SiteOf(context.InitiatorUrl) == top);
        // A top-level navigation makes its own URL the new top-level site, so what it loads is first-party; whether it is same-site with the page it left
        // still decides which SameSite cookies go along.
        return context.IsTopLevelNavigation ? (sameSite, false, urlSite) : (sameSite, urlSite != top, top);
    }

    private static bool SameAs(Cookie a, Cookie b) =>
        a.Value == b.Value && a.HostOnly == b.HostOnly && a.Expires == b.Expires && a.Secure == b.Secure && a.HttpOnly == b.HttpOnly && a.SameSite == b.SameSite;

    private bool ShadowsSecureCookie(string host, bool hostIsIp, string name, string path, DateTimeOffset now)
    {
        foreach (List<Cookie> bucket in _byDomain.Values)
        {
            foreach (Cookie c in bucket)
            {
                if (c.Secure && c.Name == name && !c.IsExpiredAt(now)
                    && (DomainMatches(host, c.Domain, hostIsIp) || DomainMatches(c.Domain, host, false))
                    && (PathMatches(path, c.Path) || PathMatches(c.Path, path)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private Cookie? Find(string domain, string name, string path, string? partition)
    {
        if (_byDomain.TryGetValue(domain, out List<Cookie>? bucket))
        {
            foreach (Cookie c in bucket)
            {
                if (c.Name == name && c.Path == path && c.PartitionKey == partition)
                {
                    return c;
                }
            }
        }

        return null;
    }

    private void Insert(Cookie c)
    {
        if (c.Sequence == 0)
        {
            c.Sequence = ++_sequence;
        }

        if (!_byDomain.TryGetValue(c.Domain, out List<Cookie>? bucket))
        {
            _byDomain[c.Domain] = bucket = [];
        }

        bucket.Add(c);
        _count++;
    }

    private void Remove(Cookie c)
    {
        if (_byDomain.TryGetValue(c.Domain, out List<Cookie>? bucket) && bucket.Remove(c))
        {
            _count--;
            if (bucket.Count == 0)
            {
                _byDomain.Remove(c.Domain);
            }
        }
    }

    // §5.7 step 23-24 (eviction): expired cookies go first, then the least recently used, per domain and then overall.
    private void Evict(string domain, DateTimeOffset now, List<CookieChange> changes)
    {
        if (_byDomain.TryGetValue(domain, out List<Cookie>? bucket) && bucket.Count > _options.MaxCookiesPerDomain)
        {
            bucket.RemoveAll(c => c.IsExpiredAt(now));
            _count = RecountAll();
            while (_byDomain.TryGetValue(domain, out bucket) && bucket.Count > _options.MaxCookiesPerDomain)
            {
                Cookie evicted = LeastRecentlyUsed(bucket);
                Remove(evicted);
                changes.Add(new CookieChange(evicted, Deleted: true));
            }
        }

        if (_count > _options.MaxCookies)
        {
            foreach (List<Cookie> b in _byDomain.Values)
            {
                b.RemoveAll(c => c.IsExpiredAt(now));
            }

            _count = RecountAll();
            while (_count > _options.MaxCookies)
            {
                Cookie? oldest = null;
                foreach (List<Cookie> b in _byDomain.Values)
                {
                    Cookie candidate = LeastRecentlyUsed(b);
                    if (oldest is null || candidate.LastAccessed < oldest.LastAccessed)
                    {
                        oldest = candidate;
                    }
                }

                Remove(oldest!);
                changes.Add(new CookieChange(oldest!, Deleted: true));
            }
        }
    }

    private int RecountAll()
    {
        int n = 0;
        List<string>? empty = null;
        foreach (KeyValuePair<string, List<Cookie>> kv in _byDomain)
        {
            n += kv.Value.Count;
            if (kv.Value.Count == 0)
            {
                (empty ??= []).Add(kv.Key);
            }
        }

        if (empty is not null)
        {
            foreach (string d in empty)
            {
                _byDomain.Remove(d);
            }
        }

        return n;
    }

    private static Cookie LeastRecentlyUsed(List<Cookie> bucket)
    {
        Cookie best = bucket[0];
        foreach (Cookie c in bucket)
        {
            if (c.LastAccessed < best.LastAccessed || (c.LastAccessed == best.LastAccessed && c.Created < best.Created))
            {
                best = c;
            }
        }

        return best;
    }

    /// <summary>
    /// Adds or replaces a cookie directly, as a host does for a login it handled in C# or for a client that sets cookies with every attribute. The caller is
    /// trusted: the storage model's rules are not applied, so a <c>Secure</c> cookie for an insecure host or an <c>HttpOnly</c> one is accepted. The cookie
    /// replaces the one with the same name, domain, path and partition, and an expired cookie removes it.
    /// </summary>
    /// <param name="cookie">The cookie. <see cref="Cookie.Created"/> and <see cref="Cookie.LastAccessed"/> are set to <paramref name="now"/> when they are unset.</param>
    /// <param name="now">The current time.</param>
    /// <exception cref="ArgumentException">
    /// The domain is not a lower-case ASCII host without a leading dot, the path does not start with <c>/</c>, or the name or value holds a character that
    /// would change the meaning of a <c>Cookie</c> header (a control character, <c>;</c>, or <c>=</c> in the name).
    /// </exception>
    public void Add(Cookie cookie, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        if (!cookie.IsWellFormed())
        {
            throw new ArgumentException("The cookie's name, value, domain or path is not valid.", nameof(cookie));
        }

        bool changed = false;
        var changes = new List<CookieChange>();
        lock (_gate)
        {
            Cookie? existing = Find(cookie.Domain, cookie.Name, cookie.Path, cookie.PartitionKey);
            if (existing is not null)
            {
                Remove(existing);
                changed = true;
            }

            if (!cookie.IsExpiredAt(now))
            {
                Cookie stored = cookie.With(cookie.Created == default ? existing?.Created ?? now : cookie.Created, cookie.LastAccessed == default ? now : cookie.LastAccessed);
                stored.Sequence = existing?.Sequence ?? 0;
                Insert(stored);
                changes.Add(new CookieChange(stored, Deleted: false));
                Evict(cookie.Domain, now, changes);
                changed = true;
            }
            else if (existing is not null)
            {
                changes.Add(new CookieChange(existing, Deleted: true));
            }
        }

        if (changed)
        {
            Raise(changes);
        }
    }

    // ---- requests ----

    /// <summary>
    /// Whether a request carries cookies and its response may set them (Fetch's credentials decision): <c>include</c> and navigations yes, <c>omit</c> no,
    /// <c>same-origin</c> when the request goes to the origin that made it, and a <c>no-cors</c> subresource (a script or an image) also cross-origin.
    /// </summary>
    /// <param name="request">The request.</param>
    public static bool IncludesCredentials(ResourceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        switch (request.Credentials)
        {
            case "include":
                return true;
            case "omit":
                return false;
        }

        if (request.Mode == "navigate"
            || (request.Mode == "no-cors" && request.Kind is ResourceKind.Script or ResourceKind.Style or ResourceKind.Image or ResourceKind.Font or ResourceKind.Other))
        {
            return true;
        }

        Uri? initiator = request.InitiatorOrigin is { } o && Uri.TryCreate(o, UriKind.Absolute, out Uri? parsed) ? parsed : request.TopLevelUrl;
        return initiator is null || (initiator.Scheme == request.Url.Scheme && initiator.IdnHost == request.Url.IdnHost && initiator.Port == request.Url.Port);
    }

    /// <summary>
    /// The request with the <c>Cookie</c> header the jar gives it, or the request itself when it carries no cookies. A host whose resolver does the cookie
    /// handling calls this for every hop before sending and <see cref="StoreCookies"/> for every response.
    /// </summary>
    /// <param name="request">The request, with <see cref="ResourceRequest.TopLevelUrl"/> set when a page made it.</param>
    /// <param name="now">The current time.</param>
    public ResourceRequest AttachCookies(ResourceRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enabled || !IncludesCredentials(request))
        {
            return request;
        }

        string header = GetCookieHeader(request.Url, CookieContext.ForRequest(request), now);
        if (header.Length == 0)
        {
            return request;
        }

        var headers = new List<KeyValuePair<string, string>>(request.Headers.Count + 1);
        foreach (KeyValuePair<string, string> h in request.Headers)
        {
            if (!string.Equals(h.Key, "Cookie", StringComparison.OrdinalIgnoreCase))
            {
                headers.Add(h);
            }
        }

        headers.Add(new KeyValuePair<string, string>("Cookie", header));
        return request.Copy(headers: headers);
    }

    /// <summary>
    /// Stores the cookies of a response's <c>Set-Cookie</c> headers, one header per entry of <see cref="ResourceResponse.Headers"/>, for the URL the response
    /// came from, if the request includes credentials.
    /// </summary>
    /// <param name="request">The request that was sent.</param>
    /// <param name="response">Its response.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The number of headers that changed the jar.</returns>
    public int StoreCookies(ResourceRequest request, ResourceResponse response, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        if (!Enabled || !IncludesCredentials(request))
        {
            return 0;
        }

        int stored = 0;
        CookieContext? context = null;
        foreach (KeyValuePair<string, string> h in response.Headers)
        {
            if (string.Equals(h.Key, "Set-Cookie", StringComparison.OrdinalIgnoreCase)
                && SetFromHeader(h.Value, response.FinalUrl ?? request.Url, context ??= CookieContext.ForRequest(request), now))
            {
                stored++;
            }
        }

        return stored;
    }

    // ---- reading ----

    /// <summary>
    /// The value of the <c>Cookie</c> header (or of <c>document.cookie</c>) for a URL: the cookies the retrieval model (RFC 6265bis §5.8) selects, longest path first,
    /// then oldest first, as <c>name=value</c> pairs joined by <c>"; "</c>. Empty when there are none. Marks the cookies used.
    /// </summary>
    /// <param name="url">The request URL, or the document's URL.</param>
    /// <param name="context">Where the request came from.</param>
    /// <param name="now">The current time.</param>
    public string GetCookieHeader(Uri url, CookieContext context, DateTimeOffset now)
    {
        List<Cookie> chosen = Select(url, context, now, touch: true);
        if (chosen.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (Cookie c in chosen)
        {
            if (sb.Length > 0)
            {
                sb.Append("; ");
            }

            if (c.Name.Length > 0)
            {
                sb.Append(c.Name).Append('=');
            }

            sb.Append(c.Value);
        }

        return sb.ToString();
    }

    /// <summary>The cookies a request for <paramref name="url"/> would carry, in the order of the header. Does not mark them used.</summary>
    /// <param name="url">The request URL.</param>
    /// <param name="context">Where the request came from.</param>
    /// <param name="now">The current time.</param>
    public IReadOnlyList<Cookie> GetCookies(Uri url, CookieContext context, DateTimeOffset now) => Select(url, context, now, touch: false);

    // The cookies script at this address sees, their access time updated (RFC 6265bis §5.8 for a "non-HTTP" API).
    internal IReadOnlyList<Cookie> ReadForScript(Uri url, CookieContext context, DateTimeOffset now) => Select(url, context, now, touch: true);

    // Whether script at this address is told of a change to the cookie (Cookie Store, "observable changes").
    internal bool ScriptSees(Cookie c, Uri url, CookieContext context)
    {
        if (!Enabled || !IsNetworkUrl(url))
        {
            return false;
        }

        string host = HostOf(url);
        (bool sameSiteRequest, bool thirdParty, string partitionSite) = Classify(url, context);
        return (sameSiteRequest || c.SameSite == CookieSameSite.None)
            && (c.HostOnly ? host == c.Domain : DomainMatches(host, c.Domain, IsIpHost(url)))
            && PathMatches(url.AbsolutePath.Length == 0 ? "/" : url.AbsolutePath, c.Path)
            && (!c.Secure || IsSecureUrl(url)) && !c.HttpOnly && !PartitionExcludes(c, thirdParty, partitionSite);
    }

    // Whether Cookie Store's "set a cookie" must fail here, where a Set-Cookie string would be ignored without a word: a SameSite cookie
    // from a cross-site context, an unpartitioned one where third-party cookies are blocked, or a write over an HttpOnly cookie.
    internal bool RefusesScriptWrite(string name, string? domain, string path, bool partitioned, bool sameSiteNone, Uri url, CookieContext context, DateTimeOffset now)
    {
        // An address with no cookies of its own, such as about:srcdoc, stores nothing and reports nothing.
        if (!Enabled || !IsNetworkUrl(url))
        {
            return false;
        }

        (bool sameSiteRequest, bool thirdParty, string partitionSite) = Classify(url, context);
        if ((!sameSiteRequest && !sameSiteNone) || (thirdParty && !partitioned && _options.ThirdParty == ThirdPartyCookiePolicy.Block))
        {
            return true;
        }

        lock (_gate)
        {
            return Find(domain ?? HostOf(url), name, path, partitioned ? partitionSite : null) is { HttpOnly: true } c && !c.IsExpiredAt(now);
        }
    }

    private bool PartitionExcludes(Cookie c, bool thirdParty, string partitionSite) =>
        c.PartitionKey is not null ? c.PartitionKey != partitionSite : thirdParty && _options.ThirdParty == ThirdPartyCookiePolicy.Block;

    private List<Cookie> Select(Uri url, CookieContext context, DateTimeOffset now, bool touch)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(context);
        var result = new List<Cookie>();
        if (!Enabled || !IsNetworkUrl(url))
        {
            return result;
        }

        string host = HostOf(url);
        bool isIp = IsIpHost(url);
        bool secureUrl = IsSecureUrl(url);
        string path = url.AbsolutePath.Length == 0 ? "/" : url.AbsolutePath;
        (bool sameSiteRequest, bool thirdParty, string partitionSite) = Classify(url, context);
        bool lax = context.IsTopLevelNavigation && context.IsSafeMethod;
        bool expiredSeen = false;
        lock (_gate)
        {
            // Every suffix of the host is a possible cookie domain; a host-only cookie only matches the host itself.
            string candidate = host;
            while (true)
            {
                if (_byDomain.TryGetValue(candidate, out List<Cookie>? bucket))
                {
                    foreach (Cookie c in bucket)
                    {
                        if (c.IsExpiredAt(now))
                        {
                            expiredSeen = true;
                            continue;
                        }

                        if ((c.HostOnly && candidate != host) || !PathMatches(path, c.Path) || (c.Secure && !secureUrl))
                        {
                            continue;
                        }

                        if (c.HttpOnly && !context.IsHttpApi)
                        {
                            continue;
                        }

                        if (PartitionExcludes(c, thirdParty, partitionSite))
                        {
                            continue;
                        }

                        if (!sameSiteRequest)
                        {
                            // §5.8.3, SameSite (Lax when unspecified): cross-site requests and documents get None cookies, and a safe top-level
                            // navigation the Lax ones too.
                            bool allowed = c.SameSite == CookieSameSite.None || (c.SameSite != CookieSameSite.Strict && lax);
                            if (!allowed)
                            {
                                continue;
                            }
                        }

                        result.Add(c);
                    }
                }

                if (isIp)
                {
                    break;
                }

                int dot = candidate.IndexOf('.', StringComparison.Ordinal);
                if (dot < 0)
                {
                    break;
                }

                candidate = candidate[(dot + 1)..];
            }

            if (expiredSeen)
            {
                foreach (List<Cookie> b in _byDomain.Values)
                {
                    b.RemoveAll(c => c.IsExpiredAt(now));
                }

                _count = RecountAll();
            }

            // §5.8 step 2: longer paths first, then earlier creation times.
            result.Sort(static (a, b) =>
            {
                int byPath = b.Path.Length.CompareTo(a.Path.Length);
                if (byPath != 0)
                {
                    return byPath;
                }

                int byCreation = a.Created.CompareTo(b.Created);
                return byCreation != 0 ? byCreation : a.Sequence.CompareTo(b.Sequence);
            });

            if (touch)
            {
                for (int i = 0; i < result.Count; i++)
                {
                    Cookie c = result[i];
                    Cookie updated = c.With(c.Created, now);
                    if (_byDomain.TryGetValue(c.Domain, out List<Cookie>? bucket))
                    {
                        int at = bucket.IndexOf(c);
                        if (at >= 0)
                        {
                            bucket[at] = updated;
                            result[i] = updated;
                        }
                    }
                }
            }
        }

        return result;
    }

    // ---- C# access ----

    /// <summary>A snapshot of every unexpired cookie, in no particular order. For a host that shows or saves them; HttpOnly cookies are included.</summary>
    /// <param name="now">The current time.</param>
    public IReadOnlyList<Cookie> GetAllCookies(DateTimeOffset now)
    {
        var all = new List<Cookie>();
        lock (_gate)
        {
            foreach (List<Cookie> bucket in _byDomain.Values)
            {
                foreach (Cookie c in bucket)
                {
                    if (!c.IsExpiredAt(now))
                    {
                        all.Add(c);
                    }
                }
            }
        }

        return all;
    }

    /// <summary>Removes the cookie with this name, domain, path and partition.</summary>
    /// <param name="name">The cookie name.</param>
    /// <param name="domain">The cookie's <see cref="Cookie.Domain"/>.</param>
    /// <param name="path">The cookie's <see cref="Cookie.Path"/>.</param>
    /// <param name="partitionKey">The cookie's <see cref="Cookie.PartitionKey"/>, or <see langword="null"/>.</param>
    /// <returns>True when a cookie was removed.</returns>
    public bool Remove(string name, string domain, string path = "/", string? partitionKey = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(path);
        Cookie? removed;
        lock (_gate)
        {
            removed = Find(domain, name, path, partitionKey);
            if (removed is not null)
            {
                Remove(removed);
            }
        }

        if (removed is not null)
        {
            Raise([new CookieChange(removed, Deleted: true)]);
        }

        return removed is not null;
    }

    /// <summary>Removes the cookies <paramref name="match"/> selects, for a host that deletes by name and URL, by partition or by any other attribute.</summary>
    /// <param name="match">Returns true for a cookie to remove. Called while the jar is locked, so it should only look at the cookie.</param>
    /// <returns>The number removed.</returns>
    public int RemoveWhere(Predicate<Cookie> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        var chosen = new List<Cookie>();
        lock (_gate)
        {
            foreach (List<Cookie> bucket in _byDomain.Values)
            {
                foreach (Cookie c in bucket)
                {
                    if (match(c))
                    {
                        chosen.Add(c);
                    }
                }
            }

            foreach (Cookie c in chosen)
            {
                Remove(c);
            }
        }

        if (chosen.Count > 0)
        {
            Raise(chosen.ConvertAll(c => new CookieChange(c, Deleted: true)));
        }

        return chosen.Count;
    }

    /// <summary>Removes every cookie.</summary>
    /// <returns>The number removed.</returns>
    public int Clear()
    {
        var changes = new List<CookieChange>();
        lock (_gate)
        {
            foreach (List<Cookie> bucket in _byDomain.Values)
            {
                changes.AddRange(bucket.ConvertAll(c => new CookieChange(c, Deleted: true)));
            }

            _byDomain.Clear();
            _count = 0;
        }

        if (changes.Count > 0)
        {
            Raise(changes);
        }

        return changes.Count;
    }

    /// <summary>Removes every cookie whose domain is <paramref name="domain"/> or a subdomain of it.</summary>
    /// <param name="domain">A host name, lower-case ASCII.</param>
    /// <returns>The number removed.</returns>
    public int ClearDomain(string domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        var changes = new List<CookieChange>();
        lock (_gate)
        {
            foreach (string key in new List<string>(_byDomain.Keys))
            {
                if (key == domain || key.EndsWith("." + domain, StringComparison.Ordinal))
                {
                    changes.AddRange(_byDomain[key].ConvertAll(c => new CookieChange(c, Deleted: true)));
                    _byDomain.Remove(key);
                }
            }

            _count -= changes.Count;
        }

        if (changes.Count > 0)
        {
            Raise(changes);
        }

        return changes.Count;
    }
}

// A cookie that was stored, or one that was removed or evicted.
internal readonly record struct CookieChange(Cookie Cookie, bool Deleted);
