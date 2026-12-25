using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>A text resource fetched through the resolver.</summary>
/// <param name="Url">The final URL after redirects.</param>
/// <param name="MimeEssence">The lower-cased <c>type/subtype</c> of the <c>Content-Type</c> header, or empty when there was none.</param>
/// <param name="Text">The body decoded as UTF-8 without a byte order mark.</param>
public sealed record FetchedText(Uri Url, string MimeEssence, string Text)
{
    // From a cross-origin no-cors request: usable, not readable by script.
    internal bool Opaque { get; init; }

    // A style sheet's encoding: what the sheets it imports fall back to.
    internal string? Encoding { get; init; }

    internal IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];
}

/// <summary>Fetching script-like resources through <see cref="IResourceResolver"/> with the checks scripts and modules share.</summary>
public static class ScriptFetcher
{
    /// <summary>The most bytes of one script or module body accepted; a bound on untrusted input.</summary>
    public const int MaxBodyBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Fetches <paramref name="request"/> and returns its body as text (Fetch "fetch", then the script fetch checks): the status must be
    /// 2xx, the body at most <see cref="MaxBodyBytes"/>, and, when the request names integrity metadata, the bytes must match it.
    /// </summary>
    /// <param name="resolver">The host's resolver.</param>
    /// <param name="request">The request; <see cref="ResourceRequest.Integrity"/> carries the metadata.</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    /// <exception cref="ResourceResolverException">Network error, a status outside 2xx, a body over the limit, an integrity mismatch, or a script
    /// served as audio, an image, video or CSV.</exception>
    public static ValueTask<FetchedText> FetchTextAsync(IResourceResolver resolver, ResourceRequest request, CancellationToken cancellationToken) =>
        FetchTextAsync(resolver, request, null, cancellationToken);

    // With a fallback encoding the body is read as a classic script is (HTML "fetch a classic script"): byte order mark, the response's
    // charset, then the fallback. Without one it is UTF-8, as modules and workers are.
    internal static async ValueTask<FetchedText> FetchTextAsync(IResourceResolver resolver, ResourceRequest request, string? fallbackEncoding, CancellationToken cancellationToken, bool styleSheet = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Url.Scheme == "data")
        {
            // Fetch "scheme fetch": a data: URL carries its own body and never reaches the network, so it never reaches the resolver either.
            Url.UrlRecord? record = Url.URL.ParseRecord(request.Url.OriginalString);
            Fetch.DataUrl.Result? data = record is null ? null : Fetch.DataUrl.Process(record);
            if (data is null)
            {
                throw new ResourceResolverException("The data: URL is not valid: " + request.Url);
            }
            if (data.Body.Length > MaxBodyBytes)
            {
                throw new ResourceResolverException("The response for " + request.Url + " is larger than " + MaxBodyBytes + " bytes.");
            }
            if (request.Integrity.Length > 0 && !SubresourceIntegrity.Matches(request.Integrity, data.Body))
            {
                throw new ResourceResolverException("The response for " + request.Url + " does not match its integrity metadata.");
            }
            ReadOnlySpan<byte> body = data.Body;
            if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF)
            {
                body = body[3..];
            }
            int semi = data.MimeType.IndexOf(';', StringComparison.Ordinal);
            string dataEssence = (semi < 0 ? data.MimeType : data.MimeType[..semi]).Trim().ToLowerInvariant();
            CheckScriptType(request, dataEssence);
            if (styleSheet)
            {
                Html.DocumentDecoding.Result sheet = Html.DocumentDecoding.DecodeStyleSheet(data.Body, data.MimeType, fallbackEncoding);
                return new FetchedText(request.Url, dataEssence, sheet.Text) { Encoding = sheet.Encoding };
            }
            return new FetchedText(request.Url, dataEssence, new UTF8Encoding(false, false).GetString(body));
        }
        using ResourceResponse response = await resolver.FetchAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.Status is < 200 or > 299)
        {
            throw new ResourceResolverException("The request for " + request.Url + " failed with status " + response.Status + ".");
        }
        string essence = MimeEssence(response.Headers);
        CheckScriptType(request, essence);
        // Fetch "should response to request be blocked due to nosniff?": a style sheet has to be text/css, and a classic script (the other
        // text read with a fallback encoding) a script type.
        if (IsNoSniff(response.Headers) && (styleSheet ? essence != "text/css" : fallbackEncoding is not null && !IsJavaScriptMimeType(essence)))
        {
            throw new ResourceResolverException((styleSheet ? "The style sheet at " : "The script at ") + request.Url + " is served with nosniff and the MIME type \"" + essence
                + (styleSheet ? "\", which is not text/css." : "\", which is not a script type."));
        }
        // Read into a rented buffer: the bytes are only needed until they are text, and a page's scripts and sheets run to megabytes.
        // Nothing made from them refers to the buffer.
        long expected = response.Body.CanSeek ? response.Body.Length - response.Body.Position : 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(expected + 1, 16 * 1024, MaxBodyBytes + 1L));
        // A read that was given up on (the document went away) may still be writing: the pool gets no buffer from a read that did not end.
        bool reading = false;
        try
        {
            int length = 0;
            int read;
            // One byte of room beyond the limit, so that a body over it is seen.
            while (true)
            {
                reading = true;
                read = await response.Body.ReadAsync(buffer.AsMemory(length, Math.Min(buffer.Length, MaxBodyBytes + 1) - length), cancellationToken).ConfigureAwait(false);
                reading = false;
                if (read <= 0)
                {
                    break;
                }

                length += read;
                if (length > MaxBodyBytes)
                {
                    throw new ResourceResolverException("The response for " + request.Url + " is larger than " + MaxBodyBytes + " bytes.");
                }
                if (length == buffer.Length)
                {
                    byte[] larger = ArrayPool<byte>.Shared.Rent((int)Math.Min(length * 2L, MaxBodyBytes + 1L));
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
            }
            ReadOnlySpan<byte> bytes = buffer.AsSpan(0, length);
            if (request.Integrity.Length > 0 && !SubresourceIntegrity.Matches(request.Integrity, bytes))
            {
                throw new ResourceResolverException("The response for " + request.Url + " does not match its integrity metadata.");
            }
            if (fallbackEncoding is null && !styleSheet && length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                bytes = bytes[3..];
            }
            if (styleSheet)
            {
                Html.DocumentDecoding.Result sheet = Html.DocumentDecoding.DecodeStyleSheet(buffer.AsMemory(0, length), Html.DocumentDecoding.ContentTypeOf(response.Headers), fallbackEncoding);
                return new FetchedText(response.FinalUrl ?? request.Url, MimeEssence(response.Headers), sheet.Text) { Opaque = response.Opaque, Encoding = sheet.Encoding, Headers = response.Headers };
            }

            string text = fallbackEncoding is null
                ? new UTF8Encoding(false, false).GetString(bytes)
                : Html.DocumentDecoding.DecodeText(buffer.AsMemory(0, length), response.Headers, fallbackEncoding);
            return new FetchedText(response.FinalUrl ?? request.Url, essence, text) { Opaque = response.Opaque, Headers = response.Headers };
        }
        finally
        {
            if (!reading)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    // Fetch "should response to request be blocked due to its MIME type?": a tracking pixel named by a script element is not run.
    private static void CheckScriptType(ResourceRequest request, string essence)
    {
        if (request.Kind is ResourceKind.Script or ResourceKind.Worker
            && (essence.StartsWith("audio/", StringComparison.Ordinal) || essence.StartsWith("image/", StringComparison.Ordinal)
                || essence.StartsWith("video/", StringComparison.Ordinal) || essence == "text/csv"))
        {
            throw new ResourceResolverException("The script at " + request.Url + " is served with the MIME type \"" + essence + "\" and is not run.");
        }
    }

    // Fetch "determine nosniff": the first value of the X-Content-Type-Options list.
    private static bool IsNoSniff(IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        foreach (KeyValuePair<string, string> h in headers)
        {
            if (string.Equals(h.Key, "x-content-type-options", StringComparison.OrdinalIgnoreCase))
            {
                return h.Value.Split(',')[0].Trim().Equals("nosniff", StringComparison.OrdinalIgnoreCase);
            }
        }
        return false;
    }

    /// <summary>The lower-cased MIME essence of the <c>Content-Type</c> among <paramref name="headers"/>, or empty.</summary>
    /// <param name="headers">Response headers.</param>
    public static string MimeEssence(IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        foreach (KeyValuePair<string, string> h in headers)
        {
            if (string.Equals(h.Key, "content-type", StringComparison.OrdinalIgnoreCase))
            {
                int semi = h.Value.IndexOf(';', StringComparison.Ordinal);
                return (semi < 0 ? h.Value : h.Value[..semi]).Trim().ToLowerInvariant();
            }
        }
        return "";
    }

    /// <summary>HTML "JavaScript MIME type" (MIME Sniffing): the essences a classic or module script may be served as.</summary>
    /// <param name="essence">A lower-case <c>type/subtype</c>.</param>
    public static bool IsJavaScriptMimeType(string essence)
    {
        ArgumentNullException.ThrowIfNull(essence);
        return essence is "application/ecmascript" or "application/javascript" or "application/x-ecmascript" or "application/x-javascript"
            or "text/ecmascript" or "text/javascript" or "text/javascript1.0" or "text/javascript1.1" or "text/javascript1.2"
            or "text/javascript1.3" or "text/javascript1.4" or "text/javascript1.5" or "text/jscript" or "text/livescript"
            or "text/x-ecmascript" or "text/x-javascript";
    }

    /// <summary>HTML "JSON MIME type": <c>application/json</c>, <c>text/json</c> or any <c>+json</c> subtype.</summary>
    /// <param name="essence">A lower-case <c>type/subtype</c>.</param>
    public static bool IsJsonMimeType(string essence)
    {
        ArgumentNullException.ThrowIfNull(essence);
        return essence is "application/json" or "text/json" || (essence.EndsWith("+json", StringComparison.Ordinal) && essence.Contains('/', StringComparison.Ordinal));
    }
}

/// <summary>Subresource Integrity (W3C SRI §3.3): matching bytes against <c>integrity</c> metadata.</summary>
public static class SubresourceIntegrity
{
    /// <summary>
    /// Whether <paramref name="body"/> matches <paramref name="metadata"/>: among the tokens whose algorithm is <c>sha256</c>,
    /// <c>sha384</c> or <c>sha512</c>, only those of the strongest algorithm count, and one of them must equal the body's digest.
    /// Metadata with no valid token always matches.
    /// </summary>
    /// <param name="metadata">Whitespace-separated <c>algorithm-base64</c> tokens, each with optional <c>?options</c>.</param>
    /// <param name="body">The response bytes.</param>
    public static bool Matches(string metadata, ReadOnlySpan<byte> body)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var tokens = new List<(int Strength, string Hash)>();
        int strongest = 0;
        foreach (string token in metadata.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries))
        {
            int dash = token.IndexOf('-', StringComparison.Ordinal);
            if (dash <= 0)
            {
                continue;
            }
            int strength = token[..dash].ToLowerInvariant() switch { "sha256" => 1, "sha384" => 2, "sha512" => 3, _ => 0 };
            if (strength == 0)
            {
                continue;
            }
            string hash = token[(dash + 1)..];
            int q = hash.IndexOf('?', StringComparison.Ordinal);
            if (q >= 0)
            {
                hash = hash[..q];
            }
            tokens.Add((strength, hash));
            strongest = Math.Max(strongest, strength);
        }
        if (tokens.Count == 0)
        {
            return true;
        }
        string digest = Convert.ToBase64String(strongest switch
        {
            1 => SHA256.HashData(body),
            2 => SHA384.HashData(body),
            _ => SHA512.HashData(body),
        });
        foreach ((int strength, string hash) in tokens)
        {
            // base64url spellings are accepted too.
            if (strength == strongest && (hash == digest || hash.Replace('-', '+').Replace('_', '/') == digest))
            {
                return true;
            }
        }
        return false;
    }
}
