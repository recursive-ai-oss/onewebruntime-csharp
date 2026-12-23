using System;
using System.Diagnostics.CodeAnalysis;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Resolves URLs for the HTML members that need them (URL attributes, the document base URL) with the URL Standard's parser.</summary>
internal static class UrlResolution
{
    /// <summary>The URL Standard's "URL parser" with a base: the serialized URL, or null when either fails to parse.</summary>
    public static string? Resolve(string input, string baseUrl, WebEncoding? encoding = null) => UrlObject.TryCreate(input, baseUrl, encoding)?.Href;

    /// <summary>The same as a <see cref="Uri"/>, for a caller that otherwise resolves with <see cref="Uri"/> itself.</summary>
    public static bool TryResolve(Uri baseUrl, string input, WebEncoding? encoding, [NotNullWhen(true)] out Uri? url) =>
        encoding is null
            ? Uri.TryCreate(baseUrl, input, out url)
            : Uri.TryCreate(Resolve(input, baseUrl.AbsoluteUri, encoding), UriKind.Absolute, out url);
}
