using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>
/// Permissions Policy for the one feature <c>fullscreen</c> (default allowlist <c>'self'</c>): the <c>Permissions-Policy</c> header, and a
/// frame element's <c>allow</c> and <c>allowfullscreen</c> attributes as they are when its document is made.
/// </summary>
internal static class FullscreenPolicy
{
    internal static void ApplyContainer(ScriptingContext context, Navigable navigable)
    {
        bool allowed = true;
        if (navigable.Parent is { } parent && navigable.ContainerElement is { } frame)
        {
            ScriptingContext embedder = parent.ActiveContext;
            // An opaque document is matched by the address it came from.
            string origin = context.OriginString != "null" ? context.OriginString : OriginOf(context.DocumentUrl);
            bool same = context.OriginString != "null" && context.OriginString == embedder.OriginString;
            allowed = embedder.FullscreenAllowed
                && (embedder.FullscreenHeader is not { } declared || Matches(declared, origin, embedder.OriginString))
                && (Container(frame, origin, embedder) ?? same);
        }

        context.FullscreenAllowed &= allowed;
        DocumentFeaturePolicy.Inherit(context, navigable);
    }

    // The container policy's answer for the origin, or null when the element declares nothing.
    private static bool? Container(Dom.Element frame, string origin, ScriptingContext embedder) =>
        ContainerAllows(frame.GetAttribute("allow"), "fullscreen", origin, SourceOrigin(frame, embedder), embedder.OriginString)
            ?? (frame.GetAttribute("allowfullscreen") is not null ? true : null);

    // What an allow attribute says of the feature for the origin, or null when it does not name the feature.
    internal static bool? ContainerAllows(string? allow, string feature, string origin, string sourceOrigin, string embedderOrigin)
    {
        foreach (string directive in (allow ?? string.Empty).Split(';'))
        {
            string[] words = directive.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !words[0].Equals(feature, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // With no list it is 'src': the origin of the src attribute's address, the embedder's without one.
            var list = new List<string>(words[1..]);
            if (list.Count == 0)
            {
                list.Add("'src'");
            }

            foreach (string word in list)
            {
                string item = word.ToLowerInvariant();
                if (item == "*"
                    || (item == "'self'" && origin == embedderOrigin)
                    || (item == "'src'" && origin == sourceOrigin)
                    || (item[0] != '\'' && origin == OriginOfText(word)))
                {
                    return true;
                }
            }

            return false;
        }

        return null;
    }

    internal static string SourceOrigin(Dom.Element frame, ScriptingContext embedder) =>
        frame.GetAttribute("srcdoc") is null && frame.GetAttribute("src") is { Length: > 0 } source
            && Uri.TryCreate(embedder.DocumentObject!.BaseUrl is { } based ? new Uri(based) : embedder.DocumentUrl, source, out Uri? url)
            && url.Scheme is "http" or "https"
            ? OriginOf(url)
            : embedder.OriginString;

    private static string OriginOf(Uri url) => url.IsAbsoluteUri ? Html.DocumentStorage.OriginOf(url) : "null";

    private static string? OriginOfText(string text) => Uri.TryCreate(text, UriKind.Absolute, out Uri? url) ? OriginOf(url) : null;

    internal static bool Matches(IReadOnlyList<string> allowlist, string origin, string self)
    {
        foreach (string item in allowlist)
        {
            if (item == "*" || (item == "self" && origin == self && origin != "null") || (item.StartsWith('"') && OriginOfText(item.Trim('"')) == origin))
            {
                return true;
            }
        }

        return false;
    }

    // The allowlist the headers declare for full screen, or null.
    internal static IReadOnlyList<string>? Declared(IEnumerable<KeyValuePair<string, string>> headers) =>
        DocumentFeaturePolicy.Parse(headers).GetValueOrDefault("fullscreen");
}
