using System;
using System.Globalization;
using System.Threading;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Cookies;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

// The Origin interface (HTML §7.1.1).
public partial class Origin
{
    private static long s_opaque;

    // A tuple origin serialized, or "null#..." for an opaque one, which is the same only as itself.
    private string _key = string.Empty;

    private partial void Construct() => _key = NewOpaqueKey();

    private static string NewOpaqueKey() => "null#origin" + Interlocked.Increment(ref s_opaque).ToString(CultureInfo.InvariantCulture);

    public virtual partial bool Opaque => _key.StartsWith("null", StringComparison.Ordinal);

    /// <summary><c>Origin.from(value)</c>: the origin of an origin, a URL or a link, a window script may access, a message the engine delivered, or a URL string.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> in script: the value has no origin to give.</exception>
    public static partial Origin From(object? value)
    {
        string? key = value switch
        {
            Origin origin => origin._key,
            string text => OfUrl(text),
            URL url => OfUrl(url.Href),
            HTMLAnchorElement a when a.HasAttribute("href") => OfUrl(a.Href),
            HTMLAreaElement area when area.HasAttribute("href") => OfUrl(area.Href),
            Window window => OfWindow(window),
            // A window arrives from script as the global object it is, not as its C# object.
            JsValue script when ScriptingContext.Current?.Realm.Js.GetInterface(WindowJs.Brand) is { } windows && windows.TryGetTarget(script, out Window? window) => OfWindow(window),
            // SVG and MathML links.
            Element { LocalName: "a" } link when (link.GetAttribute("href") ?? link.GetAttributeNS("http://www.w3.org/1999/xlink", "href")) is { } href => OfUrl(href, link.BaseURI),
            MessageEvent message => message.SenderOriginKey,
            _ => null,
        };
        if (key is null)
        {
            throw new ArgumentException("Failed to execute 'from' on 'Origin': the value has no origin.");
        }

        return new Origin { _key = key };
    }

    // Null when the string is no URL. Every parse of a URL without a tuple origin makes a new opaque one.
    private static string? OfUrl(string text, string? baseUrl = null)
    {
        if (UrlParser.Parse(text, baseUrl is null ? null : UrlParser.Parse(baseUrl, null)) is not { } url)
        {
            return null;
        }

        string origin = url.SerializeOrigin();
        return origin == "null" ? NewOpaqueKey() : origin;
    }

    private static string? OfWindow(Window window) =>
        ScriptingContext.Current is { } asking && !OriginAccess.SameOrigin(asking, window.Scripting) ? null : window.Scripting.StorageKey;

    public virtual partial bool IsSameOrigin(Origin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return _key == other._key;
    }

    public virtual partial bool IsSameSite(Origin other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return _key == other._key || (!Opaque && !other.Opaque && SiteOf(_key) == SiteOf(other._key));
    }

    // The scheme and the registrable domain, or the host where it has none.
    private static string SiteOf(string origin)
    {
        var url = new Uri(origin);
        string host = url.IdnHost;
        string? registrable = url.HostNameType == UriHostNameType.Dns ? PublicSuffixList.GetRegistrableDomain(host) : null;
        return url.Scheme + "://" + (registrable ?? host);
    }
}
