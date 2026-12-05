using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Resolves URLs for the HTML members that need them (URL attributes, the document base URL) with the URL Standard's parser.</summary>
internal static class UrlResolution
{
    /// <summary>The URL Standard's "URL parser" with a base: the serialized URL, or null when either fails to parse.</summary>
    public static string? Resolve(string input, string baseUrl) => UrlObject.TryCreate(input, baseUrl)?.Href;
}
