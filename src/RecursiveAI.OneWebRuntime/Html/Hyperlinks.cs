using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// HTMLHyperlinkElementUtils (HTML §4.6.3) over <c>a</c> and <c>area</c>, on the URL Standard's parser and setters: the element's "url" is its
/// <c>href</c> parsed against the document base URL, and every setter changes that URL as the corresponding <c>URL</c> setter does, then writes the
/// serialization back to <c>href</c> ("update href").
/// </summary>
internal static class Hyperlink
{
    // "Reinitialize url": null when href is absent or does not parse.
    private static UrlObject? Url(Element e)
    {
        string? href = e.GetAttribute("href");
        return href is null ? null : UrlObject.TryCreate(href, e.NodeDocument.BaseUrl, e.NodeDocument.UrlEncoding);
    }

    public static string Href(Element e)
    {
        string? href = e.GetAttribute("href");
        if (href is null)
        {
            return string.Empty;
        }

        return Url(e)?.Href ?? href;
    }

    public static string Origin(Element e) => Url(e)?.Origin ?? string.Empty;

    public static string Protocol(Element e) => Url(e)?.Protocol ?? ":";

    public static string Username(Element e) => Url(e)?.Username ?? string.Empty;

    public static string Password(Element e) => Url(e)?.Password ?? string.Empty;

    public static string Host(Element e) => Url(e)?.Host ?? string.Empty;

    public static string Hostname(Element e) => Url(e)?.Hostname ?? string.Empty;

    public static string Port(Element e) => Url(e)?.Port ?? string.Empty;

    public static string Pathname(Element e) => Url(e)?.Pathname ?? string.Empty;

    public static string Search(Element e) => Url(e)?.Search ?? string.Empty;

    public static string Hash(Element e) => Url(e)?.Hash ?? string.Empty;

    private static void Update(Element e, Action<UrlObject> change)
    {
        if (Url(e) is not { } url)
        {
            return;
        }

        change(url);
        e.SetAttribute("href", url.Href);
    }

    public static void SetProtocol(Element e, string v) => Update(e, u => u.Protocol = v);

    public static void SetUsername(Element e, string v) => Update(e, u => u.Username = v);

    public static void SetPassword(Element e, string v) => Update(e, u => u.Password = v);

    public static void SetHost(Element e, string v) => Update(e, u => u.Host = v);

    public static void SetHostname(Element e, string v) => Update(e, u => u.Hostname = v);

    public static void SetPort(Element e, string v) => Update(e, u => u.Port = v);

    public static void SetPathname(Element e, string v) => Update(e, u => u.Pathname = v);

    public static void SetSearch(Element e, string v) => Update(e, u => u.Search = v);

    public static void SetHash(Element e, string v) => Update(e, u => u.Hash = v);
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

public partial class HTMLBaseElement
{
    /// <summary>Implements <c>href</c> (HTML §4.2.3): the <c>href</c> attribute resolved against the document's fallback base URL; the document's fallback base URL when absent.</summary>
    protected virtual partial string HrefCore
    {
        get
        {
            Document document = NodeDocument;
            string fallback = document.URL;
            string? href = GetAttribute("href");
            if (href is null)
            {
                return fallback;
            }

            return UrlObject.TryCreate(href, fallback)?.Href ?? href;
        }

        set => SetAttribute("href", value);
    }
}
