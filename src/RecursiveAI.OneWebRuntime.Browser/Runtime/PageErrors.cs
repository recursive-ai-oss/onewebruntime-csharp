using System;
using System.Runtime.InteropServices.JavaScript;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// Errors across the boundary. An exception the page throws arrives from the bridge as a <see cref="JSException"/> whose message carries the page's
/// error (see <c>convert</c> in the bridge); this turns it into the .NET exception the engine's backend throws for the same error: a
/// <c>DOMException</c> is a <see cref="DomException"/> (WebIDL 3.14.3, by name), a <c>TypeError</c> an <see cref="ArgumentException"/> and a
/// <c>RangeError</c> an <see cref="ArgumentOutOfRangeException"/>, the reverse of how the engine's bindings throw them into script. Any other
/// error stays a <see cref="JSException"/> whose message holds the page's stack text.
/// </summary>
internal static class PageErrors
{
    private const string Marker = "owr-err:";

    /// <summary>The key under which a mapped exception keeps the page's stack text in <see cref="Exception.Data"/>.</summary>
    internal const string PageStackKey = "page.stack";

    /// <summary>The .NET exception for a page error, or <see langword="null"/> when the error is not one the bridge described.</summary>
    internal static Exception? Map(JSException error)
    {
        if (DomException.TryParse(error) is { } dom)
        {
            return dom;
        }
        string text = error.Message;
        int at = text.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }
        int nameEnd = text.IndexOf(':', at + Marker.Length);
        if (nameEnd < 0)
        {
            return null;
        }
        string name = text[(at + Marker.Length)..nameEnd];
        int lengthEnd = text.IndexOf(':', nameEnd + 1);
        if (lengthEnd < 0 || !int.TryParse(text.AsSpan(nameEnd + 1, lengthEnd - nameEnd - 1), out int length) || length < 0 || lengthEnd + 1 + length > text.Length)
        {
            return null;
        }
        string message = text.Substring(lengthEnd + 1, length);
        string stack = text[(lengthEnd + 1 + length)..].TrimStart('\n');
        Exception mapped = name switch
        {
            "TypeError" => new ArgumentException(message, error),
            "RangeError" => new ArgumentOutOfRangeException(null, message),
            _ => new JSException(name + ": " + message + (stack.Length == 0 ? "" : "\n" + stack)),
        };
        mapped.Data[PageStackKey] = stack;
        return mapped;
    }

    /// <summary>The text a .NET exception becomes in the page: its type, message and .NET stack, inner exceptions included.</summary>
    internal static string Text(Exception e) => e.ToString();
}
