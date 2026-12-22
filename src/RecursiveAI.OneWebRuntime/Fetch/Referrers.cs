using System;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>The Referrer Policy specification: which policy a value names, and what a request says about where it comes from.</summary>
internal static class Referrers
{
    internal const string Default = "strict-origin-when-cross-origin";

    /// <summary>The policy a single token names, or null.</summary>
    internal static string? Token(string? value)
    {
        string token = value?.Trim(' ', '\t', '\r', '\n', '\f').ToLowerInvariant() ?? string.Empty;
        return token is "no-referrer" or "no-referrer-when-downgrade" or "same-origin" or "origin" or "strict-origin"
            or "origin-when-cross-origin" or Default or "unsafe-url" ? token : null;
    }

    /// <summary>The policy of a <c>Referrer-Policy</c> header: the last token it recognizes, or null.</summary>
    internal static string? Header(string? value)
    {
        string? policy = null;
        foreach (string part in value?.Split(',') ?? [])
        {
            policy = Token(part) ?? policy;
        }

        return policy;
    }

    /// <summary>The policy of a <c>meta name=referrer</c>, which also accepts the older keywords.</summary>
    internal static string? Meta(string? content) => content?.Trim(' ', '\t', '\r', '\n', '\f').ToLowerInvariant() switch
    {
        "never" => "no-referrer",
        "default" => Default,
        "always" => "unsafe-url",
        "origin-when-crossorigin" => "origin-when-cross-origin",
        _ => Token(content),
    };

    /// <summary>"Determine request's referrer": what <paramref name="source"/> is cut down to for a request to <paramref name="target"/>.</summary>
    internal static Uri? Determine(Uri? source, Uri target, string? policy)
    {
        if (source is null || !source.IsAbsoluteUri || source.Scheme is not ("http" or "https"))
        {
            return null;
        }

        policy = string.IsNullOrEmpty(policy) ? Default : policy;
        var full = new Uri(source.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped));
        var origin = new Uri(source.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + "/");
        if (full.AbsoluteUri.Length > 4096)
        {
            full = origin;
        }

        bool same = Cors.OriginOf(source) == (target.Scheme is "http" or "https" ? Cors.OriginOf(target) : null);
        bool downgrade = IsTrustworthy(source) && !IsTrustworthy(target);
        return policy switch
        {
            "no-referrer" => null,
            "origin" => origin,
            "unsafe-url" => full,
            "strict-origin" => downgrade ? null : origin,
            "same-origin" => same ? full : null,
            "origin-when-cross-origin" => same ? full : origin,
            "no-referrer-when-downgrade" => downgrade ? null : full,
            _ => same ? full : downgrade ? null : origin,
        };
    }

    /// <summary>
    /// Fetch "append a request Origin header" for a request that is not a CORS one and not <c>GET</c> or <c>HEAD</c>: whether the policy
    /// replaces the origin with <c>null</c>.
    /// </summary>
    internal static bool HidesOrigin(string origin, Uri target, string? policy) => (string.IsNullOrEmpty(policy) ? Default : policy) switch
    {
        "no-referrer" => true,
        "no-referrer-when-downgrade" or "strict-origin" or Default => origin.StartsWith("https:", StringComparison.Ordinal) && target.Scheme == "http",
        "same-origin" => origin != Cors.OriginOf(target),
        _ => false,
    };

    /// <summary>Secure Contexts "potentially trustworthy URL", for the schemes that reach the network.</summary>
    internal static bool IsTrustworthy(Uri url) =>
        url.Scheme is "https" or "wss" or "data" or "file" or "about" or "blob"
        || url.Host is "localhost" or "[::1]" || url.Host.EndsWith(".localhost", StringComparison.Ordinal)
        || (url.HostNameType == UriHostNameType.IPv4 && url.Host.StartsWith("127.", StringComparison.Ordinal));
}
