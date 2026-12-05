using System;
using System.Globalization;
using System.Text;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>HTMLHyperlinkElementUtils (HTML §4.6.3) over <c>a</c> and <c>area</c>.</summary>
internal static class Hyperlink
{
    // "reinitialize url" and "update href": the element's url is its href parsed against the document base, when it parses.
    private static UrlResolution.Parts? Url(Element e)
    {
        var href = e.GetAttribute("href");
        return href is null ? null : UrlResolution.Split(UrlResolution.Resolve(href, e.NodeDocument.BaseUrl));
    }

    private static string Pick(Element e, Func<UrlResolution.Parts, string> part) => Url(e) is { } p ? part(p) : string.Empty;

    public static string Href(Element e)
    {
        var href = e.GetAttribute("href");
        if (href is null)
        {
            return string.Empty;
        }
        return UrlResolution.Resolve(href, e.NodeDocument.BaseUrl) ?? href;
    }

    public static string Origin(Element e) => Pick(e, static p => p.Origin);

    public static string Protocol(Element e) => Url(e) is { } p ? p.Protocol : ":";

    public static string Username(Element e) => Pick(e, static p => p.Username);

    public static string Password(Element e) => Pick(e, static p => p.Password);

    public static string Host(Element e) => Pick(e, static p => p.Host);

    public static string Hostname(Element e) => Pick(e, static p => p.Hostname);

    public static string Port(Element e) => Pick(e, static p => p.Port);

    public static string Pathname(Element e) => Pick(e, static p => p.Pathname);

    public static string Search(Element e) => Pick(e, static p => p.Search);

    public static string Hash(Element e) => Pick(e, static p => p.Hash);

    private static void Rebuild(Element e, Func<UrlResolution.Parts, string> build)
    {
        if (Url(e) is not { } p || p.Opaque && false)
        {
            return;
        }
        var text = build(p);
        var resolved = UrlResolution.Resolve(text, e.NodeDocument.BaseUrl);
        if (resolved is not null)
        {
            e.SetAttribute("href", resolved);
        }
    }

    private static string Assemble(UrlResolution.Parts p, string? protocol = null, string? user = null, string? pass = null, string? host = null, string? port = null, string? path = null, string? search = null, string? hash = null)
    {
        var sb = new StringBuilder();
        sb.Append(protocol ?? p.Protocol);
        if (p.Opaque)
        {
            return sb.Append(path ?? p.Pathname).Append(search ?? p.Search).Append(hash ?? p.Hash).ToString();
        }
        sb.Append("//");
        string u = user ?? p.Username, pw = pass ?? p.Password;
        if (u.Length > 0 || pw.Length > 0)
        {
            sb.Append(u);
            if (pw.Length > 0)
            {
                sb.Append(':').Append(pw);
            }
            sb.Append('@');
        }
        string h = host ?? p.Hostname;
        string po = port ?? p.Port;
        sb.Append(h);
        if (po.Length > 0)
        {
            sb.Append(':').Append(po);
        }
        return sb.Append(path ?? p.Pathname).Append(search ?? p.Search).Append(hash ?? p.Hash).ToString();
    }

    public static void SetProtocol(Element e, string v)
    {
        int c = v.IndexOf(':', StringComparison.Ordinal);
        string scheme = (c < 0 ? v : v.Substring(0, c)).ToLowerInvariant();
        if (scheme.Length == 0 || !char.IsAsciiLetter(scheme[0]))
        {
            return;
        }
        Rebuild(e, p => Assemble(p, protocol: scheme + ":"));
    }

    public static void SetUsername(Element e, string v) => Rebuild(e, p => p.Opaque || p.Host.Length == 0 ? Assemble(p) : Assemble(p, user: Uri.EscapeDataString(v)));

    public static void SetPassword(Element e, string v) => Rebuild(e, p => p.Opaque || p.Host.Length == 0 ? Assemble(p) : Assemble(p, pass: Uri.EscapeDataString(v)));

    public static void SetHost(Element e, string v)
    {
        int colon = v.LastIndexOf(':');
        bool hasPort = colon > 0 && !v.EndsWith(']') && v.AsSpan(colon + 1).IndexOfAnyExceptInRange('0', '9') < 0;
        Rebuild(e, p => p.Opaque ? Assemble(p) : Assemble(p, host: hasPort ? v.Substring(0, colon) : v, port: hasPort ? v.Substring(colon + 1) : null));
    }

    public static void SetHostname(Element e, string v) => Rebuild(e, p => p.Opaque ? Assemble(p) : Assemble(p, host: v));

    public static void SetPort(Element e, string v)
    {
        var digits = new StringBuilder();
        foreach (char c in v)
        {
            if (!char.IsAsciiDigit(c))
            {
                break;
            }
            digits.Append(c);
        }
        Rebuild(e, p => p.Opaque || p.Host.Length == 0 ? Assemble(p) : Assemble(p, port: v.Length == 0 ? string.Empty : digits.ToString()));
    }

    public static void SetPathname(Element e, string v) => Rebuild(e, p => p.Opaque ? Assemble(p) : Assemble(p, path: (v.StartsWith('/') ? v : "/" + v).Replace("?", "%3F", StringComparison.Ordinal).Replace("#", "%23", StringComparison.Ordinal)));

    public static void SetSearch(Element e, string v) => Rebuild(e, p => Assemble(p, search: v.Length == 0 ? string.Empty : "?" + (v.StartsWith('?') ? v.Substring(1) : v).Replace("#", "%23", StringComparison.Ordinal)));

    public static void SetHash(Element e, string v) => Rebuild(e, p => Assemble(p, hash: v.Length == 0 ? string.Empty : "#" + (v.StartsWith('#') ? v.Substring(1) : v)));
}

public partial class HTMLAnchorElement
{
    /// <summary>Implements <c>text</c>: the element's text content.</summary>
    protected virtual partial string TextCore
    {
        get => TextContent ?? string.Empty;
        set => TextContent = value;
    }

    /// <summary>Implements <c>origin</c>.</summary>
    public virtual partial string Origin => Hyperlink.Origin(this);

    /// <summary>Implements <c>protocol</c>.</summary>
    protected virtual partial string ProtocolCore { get => Hyperlink.Protocol(this); set => Hyperlink.SetProtocol(this, value); }

    /// <summary>Implements <c>username</c>.</summary>
    protected virtual partial string UsernameCore { get => Hyperlink.Username(this); set => Hyperlink.SetUsername(this, value); }

    /// <summary>Implements <c>password</c>.</summary>
    protected virtual partial string PasswordCore { get => Hyperlink.Password(this); set => Hyperlink.SetPassword(this, value); }

    /// <summary>Implements <c>host</c>.</summary>
    protected virtual partial string HostCore { get => Hyperlink.Host(this); set => Hyperlink.SetHost(this, value); }

    /// <summary>Implements <c>hostname</c>.</summary>
    protected virtual partial string HostnameCore { get => Hyperlink.Hostname(this); set => Hyperlink.SetHostname(this, value); }

    /// <summary>Implements <c>port</c>.</summary>
    protected virtual partial string PortCore { get => Hyperlink.Port(this); set => Hyperlink.SetPort(this, value); }

    /// <summary>Implements <c>pathname</c>.</summary>
    protected virtual partial string PathnameCore { get => Hyperlink.Pathname(this); set => Hyperlink.SetPathname(this, value); }

    /// <summary>Implements <c>search</c>.</summary>
    protected virtual partial string SearchCore { get => Hyperlink.Search(this); set => Hyperlink.SetSearch(this, value); }

    /// <summary>Implements <c>hash</c>.</summary>
    protected virtual partial string HashCore { get => Hyperlink.Hash(this); set => Hyperlink.SetHash(this, value); }

    /// <summary>Implements <c>href</c>: the resolved URL when it parses, else the attribute as written.</summary>
    protected virtual partial string HrefCore { get => Hyperlink.Href(this); set => SetAttribute("href", value); }
}

public partial class HTMLAreaElement
{
    /// <summary>Implements <c>origin</c>.</summary>
    public virtual partial string Origin => Hyperlink.Origin(this);

    /// <summary>Implements <c>protocol</c>.</summary>
    protected virtual partial string ProtocolCore { get => Hyperlink.Protocol(this); set => Hyperlink.SetProtocol(this, value); }

    /// <summary>Implements <c>username</c>.</summary>
    protected virtual partial string UsernameCore { get => Hyperlink.Username(this); set => Hyperlink.SetUsername(this, value); }

    /// <summary>Implements <c>password</c>.</summary>
    protected virtual partial string PasswordCore { get => Hyperlink.Password(this); set => Hyperlink.SetPassword(this, value); }

    /// <summary>Implements <c>host</c>.</summary>
    protected virtual partial string HostCore { get => Hyperlink.Host(this); set => Hyperlink.SetHost(this, value); }

    /// <summary>Implements <c>hostname</c>.</summary>
    protected virtual partial string HostnameCore { get => Hyperlink.Hostname(this); set => Hyperlink.SetHostname(this, value); }

    /// <summary>Implements <c>port</c>.</summary>
    protected virtual partial string PortCore { get => Hyperlink.Port(this); set => Hyperlink.SetPort(this, value); }

    /// <summary>Implements <c>pathname</c>.</summary>
    protected virtual partial string PathnameCore { get => Hyperlink.Pathname(this); set => Hyperlink.SetPathname(this, value); }

    /// <summary>Implements <c>search</c>.</summary>
    protected virtual partial string SearchCore { get => Hyperlink.Search(this); set => Hyperlink.SetSearch(this, value); }

    /// <summary>Implements <c>hash</c>.</summary>
    protected virtual partial string HashCore { get => Hyperlink.Hash(this); set => Hyperlink.SetHash(this, value); }

    /// <summary>Implements <c>href</c>.</summary>
    protected virtual partial string HrefCore { get => Hyperlink.Href(this); set => SetAttribute("href", value); }
}
