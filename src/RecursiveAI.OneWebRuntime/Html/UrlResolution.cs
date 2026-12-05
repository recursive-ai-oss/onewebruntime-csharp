using System;
using System.Globalization;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Resolves and decomposes URLs for the HTML members that need them (URL attributes, hyperlink decomposition). It is built on the BCL
/// <see cref="Uri"/> and covers the special schemes and opaque paths well enough for reflection; the platform <c>URL</c> class is the
/// full URL Standard parser and replaces this when it is available.
/// </summary>
internal static class UrlResolution
{
    /// <summary>The URL Standard's "URL parser" with a base: the serialized URL, or null when it fails.</summary>
    public static string? Resolve(string input, string baseUrl)
    {
        var trimmed = input.Trim(' ', '\t', '\n', '\f', '\r');
        trimmed = trimmed.Replace("\t", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal);
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var abs) && HasScheme(trimmed))
        {
            return Serialize(abs, trimmed);
        }
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) || b.Scheme == "about" || b.Scheme == "data" || b.Scheme == "blob" || b.Scheme == "javascript")
        {
            return null;
        }
        if (Uri.TryCreate(b, trimmed, out var rel))
        {
            return Serialize(rel, trimmed);
        }
        return null;
    }

    private static bool HasScheme(string s)
    {
        int i = 0;
        if (s.Length == 0 || !char.IsAsciiLetter(s[0]))
        {
            return false;
        }
        while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] is '+' or '-' or '.'))
        {
            i++;
        }
        return i < s.Length && s[i] == ':';
    }

    private static string Serialize(Uri u, string original)
    {
        // An absolute URL with an opaque path (about:, data:, javascript:, mailto:) is kept as written apart from the scheme's case.
        if (u.Scheme is "about" or "data" or "javascript" or "mailto" or "blob" or "tel")
        {
            int colon = original.IndexOf(':', StringComparison.Ordinal);
            return string.Concat(original.AsSpan(0, colon).ToString().ToLowerInvariant(), original.AsSpan(colon));
        }
        return u.AbsoluteUri;
    }

    /// <summary>The parts of a hyperlink's URL (HTML §4.6.3 "HTMLHyperlinkElementUtils").</summary>
    internal readonly record struct Parts(string Protocol, string Username, string Password, string Host, string Hostname, string Port, string Pathname, string Search, string Hash, string Origin, bool Opaque);

    /// <summary>Splits a serialized URL, or returns null when it is not an absolute URL.</summary>
    public static Parts? Split(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var u))
        {
            return null;
        }
        string scheme = u.Scheme + ":";
        bool special = u.Scheme is "http" or "https" or "ws" or "wss" or "ftp" or "file";
        if (!special)
        {
            int q = url.IndexOf('?', StringComparison.Ordinal);
            int h = url.IndexOf('#', StringComparison.Ordinal);
            int end = q >= 0 ? q : h >= 0 ? h : url.Length;
            if (h >= 0 && q > h)
            {
                q = -1;
            }
            string path = url.Substring(scheme.Length, (q >= 0 ? q : h >= 0 ? h : url.Length) - scheme.Length);
            _ = end;
            string search = q >= 0 ? url.Substring(q, (h >= 0 ? h : url.Length) - q) : string.Empty;
            string hash = h >= 0 ? url.Substring(h) : string.Empty;
            return new Parts(scheme, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, path, search == "?" ? string.Empty : search, hash == "#" ? string.Empty : hash, "null", true);
        }
        string user = string.Empty, pass = string.Empty;
        if (!string.IsNullOrEmpty(u.UserInfo))
        {
            int c = u.UserInfo.IndexOf(':', StringComparison.Ordinal);
            user = c < 0 ? u.UserInfo : u.UserInfo.Substring(0, c);
            pass = c < 0 ? string.Empty : u.UserInfo.Substring(c + 1);
        }
        string port = u.IsDefaultPort ? string.Empty : u.Port.ToString(CultureInfo.InvariantCulture);
        string host = u.Host;
        if (u.HostNameType == UriHostNameType.IPv6)
        {
            host = u.Host.StartsWith('[') ? u.Host : "[" + u.Host + "]";
        }
        string hostWithPort = port.Length > 0 ? host + ":" + port : host;
        string pathname = u.AbsolutePath;
        string query = u.Query == "?" ? string.Empty : u.Query;
        string fragment = u.Fragment == "#" ? string.Empty : u.Fragment;
        string origin = u.Scheme == "file" ? "null" : u.Scheme + "://" + hostWithPort;
        return new Parts(scheme, user, pass, hostWithPort, host, port, pathname, query, fragment, origin, false);
    }
}
