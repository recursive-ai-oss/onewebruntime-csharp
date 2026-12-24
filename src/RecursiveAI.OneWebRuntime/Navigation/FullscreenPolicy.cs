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
    }

    // The container policy's answer for the origin, or null when the element declares nothing.
    private static bool? Container(Dom.Element frame, string origin, ScriptingContext embedder)
    {
        foreach (string directive in (frame.GetAttribute("allow") ?? string.Empty).Split(';'))
        {
            string[] words = directive.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !words[0].Equals("fullscreen", StringComparison.OrdinalIgnoreCase))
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
                    || (item == "'self'" && origin == embedder.OriginString)
                    || (item == "'src'" && origin == SourceOrigin(frame, embedder))
                    || (item[0] != '\'' && origin == OriginOfText(word)))
                {
                    return true;
                }
            }

            return false;
        }

        return frame.GetAttribute("allowfullscreen") is not null ? true : null;
    }

    private static string SourceOrigin(Dom.Element frame, ScriptingContext embedder) =>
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

    // The allowlist the headers declare for the feature (a structured-field dictionary; the last member of the name wins), or null.
    internal static IReadOnlyList<string>? Declared(IEnumerable<KeyValuePair<string, string>> headers)
    {
        List<string>? declared = null;
        foreach (KeyValuePair<string, string> header in headers)
        {
            if (!header.Key.Equals("Permissions-Policy", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int start = 0, depth = 0;
            bool quoted = false;
            string value = header.Value;
            for (int i = 0; i <= value.Length; i++)
            {
                char c = i < value.Length ? value[i] : ',';
                if (c == '"')
                {
                    quoted = !quoted;
                }
                else if (!quoted && c == '(')
                {
                    depth++;
                }
                else if (!quoted && c == ')')
                {
                    depth--;
                }
                else if (c == ',' && (i == value.Length || (!quoted && depth <= 0)))
                {
                    string member = value[start..i].Trim();
                    start = i + 1;
                    if (member.StartsWith("fullscreen=", StringComparison.Ordinal))
                    {
                        string list = member["fullscreen=".Length..].Split(';')[0].Trim().Trim('(', ')');
                        declared = [.. list.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
                    }
                }
            }
        }

        return declared;
    }
}
