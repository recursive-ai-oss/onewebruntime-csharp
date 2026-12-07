using System;

namespace RecursiveAI.OneWebRuntime.Cookies;

/// <summary>The <c>SameSite</c> attribute of a cookie (RFC 6265bis §5.5.7).</summary>
public enum CookieSameSite
{
    /// <summary>No <c>SameSite</c> attribute was given. The cookie is treated as <see cref="Lax"/> (the default of current browsers).</summary>
    Unspecified,

    /// <summary><c>SameSite=None</c>: sent on cross-site requests, which requires <c>Secure</c>.</summary>
    None,

    /// <summary><c>SameSite=Lax</c>: sent on same-site requests and on cross-site top-level navigations that use a safe method.</summary>
    Lax,

    /// <summary><c>SameSite=Strict</c>: sent on same-site requests only.</summary>
    Strict,
}

/// <summary>
/// One cookie as the cookie store keeps it (RFC 6265bis §5.5 "cookie"). Immutable; the store replaces it when a cookie of the same name, domain, path and
/// partition arrives.
/// </summary>
public sealed class Cookie
{
    /// <summary>Creates a cookie to seed into a <see cref="CookieJar"/> from C#.</summary>
    /// <param name="name">The cookie name; may be empty (a cookie set from a string without <c>=</c> has an empty name).</param>
    /// <param name="value">The value.</param>
    /// <param name="domain">The host the cookie belongs to, lower-case ASCII, without a leading dot.</param>
    public Cookie(string name, string value, string domain)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(domain);
        Name = name;
        Value = value;
        Domain = domain;
    }

    /// <summary>The cookie name; empty for a nameless cookie.</summary>
    public string Name { get; }

    /// <summary>The cookie value.</summary>
    public string Value { get; }

    /// <summary>The host the cookie is for. With <see cref="HostOnly"/> only that exact host receives it, otherwise it and its subdomains.</summary>
    public string Domain { get; }

    /// <summary>True when the cookie had no <c>Domain</c> attribute and is sent to exactly <see cref="Domain"/>. Default <see langword="true"/>.</summary>
    public bool HostOnly { get; init; } = true;

    /// <summary>The path the cookie applies to. Default <c>/</c>.</summary>
    public string Path { get; init; } = "/";

    /// <summary>When the cookie expires, or <see langword="null"/> for a session cookie (kept for the lifetime of the jar).</summary>
    public DateTimeOffset? Expires { get; init; }

    /// <summary>True when the cookie is only sent over a secure scheme.</summary>
    public bool Secure { get; init; }

    /// <summary>True when the cookie is hidden from <c>document.cookie</c>.</summary>
    public bool HttpOnly { get; init; }

    /// <summary>The <c>SameSite</c> attribute.</summary>
    public CookieSameSite SameSite { get; init; }

    /// <summary>
    /// The top-level site a partitioned cookie (the <c>Partitioned</c> attribute, CHIPS) belongs to, as <see cref="CookieJar.SiteOf(Uri)"/> writes it, or
    /// <see langword="null"/> for an unpartitioned cookie.
    /// </summary>
    public string? PartitionKey { get; init; }

    /// <summary>When the cookie was first stored. A replacement keeps the creation time of the cookie it replaces.</summary>
    public DateTimeOffset Created { get; init; }

    /// <summary>When the cookie was last sent or read.</summary>
    public DateTimeOffset LastAccessed { get; init; }

    /// <summary>True when the cookie has expired at <paramref name="now"/>.</summary>
    /// <param name="now">The time to test against.</param>
    public bool IsExpiredAt(DateTimeOffset now) => Expires is { } e && e <= now;

    internal Cookie With(DateTimeOffset created, DateTimeOffset lastAccessed) => new(Name, Value, Domain)
    {
        HostOnly = HostOnly, Path = Path, Expires = Expires, Secure = Secure, HttpOnly = HttpOnly, SameSite = SameSite, PartitionKey = PartitionKey,
        Created = created, LastAccessed = lastAccessed,
    };
}

/// <summary>What the cookie store needs to know about the request or document a cookie is read or set for (RFC 6265bis §5.2 and §5.8).</summary>
public sealed class CookieContext
{
    /// <summary>The URL of the top-level document the request belongs to (the "site for cookies"). <see langword="null"/> when there is none, as in a request outside any page.</summary>
    public Uri? TopLevelUrl { get; init; }

    /// <summary>The URL of the document or worker that started the request, when it differs from the top-level document. <see langword="null"/> means the top-level document itself.</summary>
    public Uri? InitiatorUrl { get; init; }

    /// <summary>True for a top-level navigation (a request for a document in the top-level browsing context): <c>Lax</c> cookies are sent when the method is also safe.</summary>
    public bool IsTopLevelNavigation { get; init; }

    /// <summary>True when the request method is safe (<c>GET</c> or <c>HEAD</c>).</summary>
    public bool IsSafeMethod { get; init; } = true;

    /// <summary>True for a request made through an HTTP API (Fetch, XHR, navigation); false for <c>document.cookie</c>, which cannot read or write <c>HttpOnly</c> cookies.</summary>
    public bool IsHttpApi { get; init; } = true;
}
