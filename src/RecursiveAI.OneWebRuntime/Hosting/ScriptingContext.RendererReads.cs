using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Timing;

namespace RecursiveAI.OneWebRuntime.Hosting;

// The style sheets, fonts and pictures a renderer reads for a document while it builds and paints: synchronous steps, held to the document's
// policies like the document's own loads, before the first request and at every redirect.
public sealed partial class ScriptingContext
{
    private const int MaxRendererRedirects = 20;

    internal byte[]? ReadForRenderer(Uri address, ResourceKind kind, IResourceResolver resolver) => ReadForRenderer(address, kind, resolver, asFont: false);

    // asFont: what a first read under another name showed to be a font.
    private byte[]? ReadForRenderer(Uri address, ResourceKind kind, IResourceResolver resolver, bool asFont)
    {
        // Fonts are read the way sheets are.
        bool font = kind == ResourceKind.Style && (asFont || Path.GetExtension(address.AbsolutePath).ToUpperInvariant() is ".WOFF2" or ".WOFF" or ".TTF" or ".OTF" or ".TTC");
        ResourceKind asked = font ? ResourceKind.Font : kind;
        // The document itself asks for its pictures and sheets too, and reports them; fonts only the renderer asks for.
        LoadDecision Check(ResourceKind what, Uri url) =>
            CheckLoad(new LoadCheck(what, url) { ByAddress = true, Report = what == ResourceKind.Font && font, RedirectedFrom = url == address ? null : address });
        LoadDecision decision = Check(asked, address);
        if (decision.Url is not { } target)
        {
            return null;
        }

        // What arrives must be allowed as what it is, whatever it was named.
        bool Judged(byte[] body, Uri url) => kind != ResourceKind.Style || IsFont(body) == font || Check(font ? ResourceKind.Style : ResourceKind.Font, url).Allowed;

        // A blob URL is in the document's store, not the host's, and the store gives it only to the origin that made it.
        if (target.Scheme == "blob")
        {
            return Environment.BlobUrls.Resolve(target.AbsoluteUri)?.Bytes_.ToArray() is { } stored && Judged(stored, address)
                ? stored
                : null;
        }

        // A sheet the document fetches itself (an @import, or a link without one of its own) is not asked for a second time. The document
        // knows it by the address before any upgrade.
        if (kind == ResourceKind.Style && Dom is { } dom && dom.Styles.TryGetSheet(address.GetLeftPart(UriPartial.Query), out string? held))
        {
            return held is null ? null : [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(held)];
        }

        if (target.Scheme == "data")
        {
            return DataUrl.Read(target) is { } data && Judged(data, address) ? data : null;
        }

        // Fonts are CORS requests (CSS Fonts 4 §4.3): another origin's must say this one may have them.
        string origin = OriginString;
        bool crossOrigin = false;
        Uri requested = address;
        // Resource Timing has an entry for what the renderer alone asks for too, with each redirect it went through.
        var timing = new FetchRecord { ByHost = true };
        try
        {
            for (int redirects = 0; ; redirects++)
            {
                bool cross = target.Scheme is "http" or "https" && Cors.OriginOf(target) != origin;
                crossOrigin |= cross;
                var request = new ResourceRequest(target, asked)
                {
                    Mode = font ? "cors" : "no-cors",
                    Credentials = font ? "same-origin" : "include",
                    Redirect = "manual",
                    InitiatorOrigin = DocumentUrl.Scheme is "http" or "https" ? DocumentUrl.GetLeftPart(UriPartial.Authority) : null,
                    Referrer = decision.Referrer,
                    Headers = font && crossOrigin ? [new("Origin", origin)] : [],
                    InitiatorType = font || kind == ResourceKind.Style ? "css" : "img",
                };
                timing.Begin(request, Environment.Clock.MonotonicMilliseconds);
                using ResourceResponse response = resolver.FetchAsync(request, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                timing.Respond(response, Environment.Clock.MonotonicMilliseconds);
                bool redirect = response.Status is 301 or 302 or 303 or 307 or 308;
                string? location = redirect ? Cors.Header(response.Headers, "Location") : null;
                if (font && crossOrigin && Cors.Check(response.Headers, origin, withCredentials: false) is not null)
                {
                    return null;
                }

                if (location is not null)
                {
                    if (redirects >= MaxRendererRedirects || !Uri.TryCreate(target, location, out Uri? next) || next.Scheme is not ("http" or "https"))
                    {
                        return null;
                    }

                    // A redirect from one other origin to another hides which origin asks.
                    if (cross && Cors.OriginOf(next) != Cors.OriginOf(target))
                    {
                        origin = "null";
                    }

                    timing.Redirected();
                    requested = next;
                    decision = Check(asked, next);
                    if (decision.Url is not { } allowed)
                    {
                        return null;
                    }

                    target = allowed;
                    continue;
                }

                // A resolver that followed redirects by itself says where it ended.
                if (response.FinalUrl is { } final && final != target)
                {
                    if (!Check(asked, final).Allowed)
                    {
                        return null;
                    }

                    if (final.Scheme is "http" or "https" && Cors.OriginOf(final) != origin)
                    {
                        crossOrigin = true;
                        if (font && Cors.Check(response.Headers, origin, withCredentials: false) is not null)
                        {
                            return null;
                        }
                    }
                }

                using var buffer = new MemoryStream();
                response.Body.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                // A font of another origin that nothing in its address gave away: it was asked for without CORS, so it is asked for again.
                if (!font && crossOrigin && kind == ResourceKind.Style && IsFont(bytes))
                {
                    return ReadForRenderer(address, kind, resolver, asFont: true);
                }

                // An error response has its entry too.
                ReportRendererRead(timing, bytes.Length);
                if (response.Status >= 400)
                {
                    return null;
                }

                if (!Judged(bytes, requested))
                {
                    return null;
                }

                // The renderer knows neither a sheet's response charset nor who refers to it, so it is given a sheet as UTF-8.
                if (kind != ResourceKind.Style || IsFont(bytes))
                {
                    return bytes;
                }

                string text = DecodeStyleSheet(address, bytes, DocumentDecoding.ContentTypeOf(response.Headers));
                return [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(text)];
            }
        }
        catch (ResourceResolverException)
        {
            return null;
        }
    }

    private static bool IsFont(byte[] body) => body.Length >= 4
        && (body.AsSpan(0, 4).SequenceEqual("wOF2"u8) || body.AsSpan(0, 4).SequenceEqual("wOFF"u8) || body.AsSpan(0, 4).SequenceEqual("OTTO"u8)
            || body.AsSpan(0, 4).SequenceEqual("ttcf"u8) || body.AsSpan(0, 4).SequenceEqual("\0\u0001\0\0"u8));
}
