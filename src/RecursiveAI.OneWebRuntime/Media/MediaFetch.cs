using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Media;

// What a fetch for a media element came to: the whole resource, a stream over it that reads by ranges, or neither when it failed.
internal sealed record MediaContent(byte[]? Bytes, bool OriginClean, RangeStream? Stream = null);

// The requests of media elements and their tracks (HTML "potential-CORS request"). Redirects are followed here so that every address on the
// way counts: one of another origin makes the bytes unreadable by script, unless the element asked with CORS and every response allowed it.
internal static class MediaFetch
{
    private const int MaxRedirects = 20;

    private sealed record Source(IResourceResolver Resolver, Uri? Document, string? CrossOrigin, bool RequireSameOrigin, string? ReferrerPolicy, string Destination)
    {
        public string? Origin => Document is null ? null : WebContext.OriginOf(Document);
    }

    private sealed record Answer(ResourceResponse Response, Uri Url, bool OriginClean);

    // ranges asks for the first segment only, and makes a stream of the answer when the resource is larger than that and the server serves
    // ranges. limit bounds a whole resource, remaining what the document may still hold.
    public static async Task<MediaContent> ContentAsync(
        IResourceResolver resolver, Uri url, Uri? document, string? crossOrigin, long limit, long remaining, bool ranges,
        Action<Action>? onLoop, string? referrerPolicy, CancellationToken token, bool requireSameOrigin = false, string destination = "video")
    {
        var source = new Source(resolver, document, crossOrigin, requireSameOrigin, referrerPolicy, destination);
        var failed = new MediaContent(null, false);
        limit = Math.Min(limit, remaining);
        Answer? answer = await SendAsync(source, url, ranges ? (0, RangeStream.SegmentSize - 1) : null, null, token).ConfigureAwait(false);
        if (ranges && answer?.Response.Status == 206)
        {
            if (Range(answer.Response) is (0, long last, long total))
            {
                if (last == total - 1 && total <= RangeStream.SegmentSize)
                {
                    using (answer.Response)
                    {
                        return await WholeAsync(answer, limit, token).ConfigureAwait(false);
                    }
                }

                return new MediaContent(null, answer.OriginClean, Streamed(source, url, answer, total, onLoop!));
            }

            answer.Response.Dispose();
            answer = await SendAsync(source, url, null, null, token).ConfigureAwait(false);
        }

        if (answer is null)
        {
            return failed;
        }

        using (answer.Response)
        {
            return answer.Response.Status is < 200 or > 299 ? failed : await WholeAsync(answer, limit, token).ConfigureAwait(false);
        }
    }

    private static async Task<MediaContent> WholeAsync(Answer answer, long limit, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[64 * 1024];
        int read;
        while ((read = await answer.Response.Body.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return new MediaContent(null, false);
            }

            buffer.Write(chunk, 0, read);
        }

        return new MediaContent(buffer.ToArray(), answer.OriginClean);
    }

    // Later ranges are asked of the address that answered the first, and must come from its origin, be of the same resource and be the
    // bytes asked for.
    private static RangeStream Streamed(Source source, Uri asked, Answer first, long total, Action<Action> onLoop)
    {
        string origin = WebContext.OriginOf(first.Url);
        string? tag = Header(first.Response, "ETag");
        Uri url = first.Url;
        // Later ranges go straight to where a redirect led, and are judged as what a redirect led to.
        bool redirected = url != asked;

        async Task<ResourceResponse> Open(long from, long to, CancellationToken token)
        {
            Answer answer = await SendAsync(source, url, (from, to), origin, token, redirected).ConfigureAwait(false)
                ?? throw new IOException("The range request was refused.");
            if (answer.Response.Status != 206 || Range(answer.Response) is not (long start, _, long length) || start != from || length != total
                || (tag is not null && Header(answer.Response, "ETag") is { } now && now != tag))
            {
                answer.Response.Dispose();
                throw new IOException("The response is not the range asked for.");
            }

            return answer.Response;
        }

        return new RangeStream(total, Open, onLoop, first.Response);
    }

    // Null when the request is not allowed. finalOrigin, when set, is the only origin the request may go to.
    private static async Task<Answer?> SendAsync(Source source, Uri url, (long First, long Last)? range, string? finalOrigin, CancellationToken token,
        bool redirected = false)
    {
        string? origin = source.Origin;
        bool cors = source.CrossOrigin is not null;
        bool credentials = string.Equals(source.CrossOrigin, "use-credentials", StringComparison.OrdinalIgnoreCase);
        bool clean = true;
        for (int redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            // Only the first address may be a file: a redirect goes to the network.
            if (url.Scheme is not ("http" or "https") && (redirects > 0 || url.Scheme != "file"))
            {
                return null;
            }

            bool sameOrigin = origin is not null && origin != "null" && WebContext.OriginOf(url) == origin;
            if ((source.RequireSameOrigin && !sameOrigin) || (finalOrigin is not null && WebContext.OriginOf(url) != finalOrigin))
            {
                return null;
            }

            List<KeyValuePair<string, string>> headers = [];
            if (cors && !sameOrigin)
            {
                headers.Add(new("Origin", origin ?? "null"));
            }

            if (range is (long from, long to))
            {
                headers.Add(new("Range", string.Create(CultureInfo.InvariantCulture, $"bytes={from}-{to}")));
            }

            var request = new ResourceRequest(url, ResourceKind.Media)
            {
                Destination = source.Destination,
                Mode = cors ? "cors" : source.RequireSameOrigin ? "same-origin" : "no-cors",
                Credentials = !cors || credentials ? "include" : "same-origin",
                Redirect = "manual",
                Redirected = redirected || redirects > 0,
                InitiatorOrigin = origin,
                Referrer = Fetch.Referrers.Determine(source.Document, url, source.ReferrerPolicy),
                Headers = headers,
            };
            ResourceResponse response = await source.Resolver.FetchAsync(request, token).ConfigureAwait(false);
            bool keep = false;
            try
            {
                // A resolver that followed redirects itself says where it ended up.
                Uri final = response.FinalUrl ?? url;
                if (finalOrigin is not null && WebContext.OriginOf(final) != finalOrigin)
                {
                    return null;
                }

                if (!sameOrigin || WebContext.OriginOf(final) != origin)
                {
                    if (!cors)
                    {
                        clean = false;
                    }
                    else if (!Allows(response, origin ?? "null", credentials))
                    {
                        return null;
                    }
                }

                if (response.Status is 301 or 302 or 303 or 307 or 308 && Header(response, "Location") is { } location
                    && Uri.TryCreate(url, location, out Uri? next))
                {
                    url = next;
                    continue;
                }

                keep = true;
                return new Answer(response, final, clean);
            }
            finally
            {
                if (!keep)
                {
                    response.Dispose();
                }
            }
        }

        return null;
    }

    // "bytes first-last/total" of an unencoded response.
    private static (long First, long Last, long Total)? Range(ResourceResponse response)
    {
        if (Header(response, "Content-Encoding") is { } encoding && !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (Header(response, "Content-Range") is not { } value || !value.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] parts = value[6..].Split('-', '/');
        return parts.Length == 3
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long first)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long last)
            && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long total)
            && first <= last && last < total
            ? (first, last, total)
            : null;
    }

    private static string? Header(ResourceResponse response, string name)
    {
        foreach (KeyValuePair<string, string> header in response.Headers)
        {
            if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value;
            }
        }

        return null;
    }

    private static bool Allows(ResourceResponse response, string origin, bool credentials)
    {
        string? allowed = Header(response, "Access-Control-Allow-Origin");
        return credentials
            ? allowed == origin && Header(response, "Access-Control-Allow-Credentials") == "true"
            : allowed == "*" || allowed == origin;
    }
}
