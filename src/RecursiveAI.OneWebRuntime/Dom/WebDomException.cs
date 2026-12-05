using System;
using OneHtmlDomException = RecursiveAI.OneHtml.Mutation.DomException;
using OneHtmlDomExceptionKind = RecursiveAI.OneHtml.Mutation.DomExceptionKind;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// A DOM exception as the platform reports it (WebIDL "DOMException", DOM Standard §3.3 and the Web IDL error names table): a name,
/// the legacy numeric code that goes with the name and a message. The DOM behaviour in this namespace throws it for every failure the
/// DOM Standard names, and abort signals carry one as their default reason.
/// </summary>
/// <remarks>Threading: immutable; any thread.</remarks>
internal sealed class WebDomException : Exception
{
    /// <summary>Creates an exception with the DOM name <paramref name="name"/>.</summary>
    public WebDomException(string message, string name, Exception? inner = null)
        : base(message, inner)
    {
        Name = name;
        Code = CodeOf(name);
    }

    /// <summary>The exception name, such as <c>HierarchyRequestError</c> (<c>DOMException.name</c>).</summary>
    public string Name { get; }

    /// <summary>The legacy code (<c>DOMException.code</c>): the Web IDL table's value for the name, or 0 for names without one.</summary>
    public int Code { get; }

    /// <summary>The legacy code of a DOM exception name, 0 when the name has none (Web IDL, "Error names" table).</summary>
    public static int CodeOf(string name) => name switch
    {
        "IndexSizeError" => 1,
        "HierarchyRequestError" => 3,
        "WrongDocumentError" => 4,
        "InvalidCharacterError" => 5,
        "NoModificationAllowedError" => 7,
        "NotFoundError" => 8,
        "NotSupportedError" => 9,
        "InUseAttributeError" => 10,
        "InvalidStateError" => 11,
        "SyntaxError" => 12,
        "InvalidModificationError" => 13,
        "NamespaceError" => 14,
        "InvalidAccessError" => 15,
        "TypeMismatchError" => 17,
        "SecurityError" => 18,
        "NetworkError" => 19,
        "AbortError" => 20,
        "URLMismatchError" => 21,
        "QuotaExceededError" => 22,
        "TimeoutError" => 23,
        "InvalidNodeTypeError" => 24,
        "DataCloneError" => 25,
        _ => 0,
    };

    /// <summary>
    /// Translates an exception of the mutable layer. A kind that is a DOM name keeps it; a <c>TypeError</c> kind becomes a .NET
    /// <see cref="ArgumentException"/> (the platform's TypeError, which the script bindings map to a script <c>TypeError</c>); the
    /// layer's two non-DOM kinds (a stale handle, a limit) become <see cref="InvalidOperationException"/>s carrying the original.
    /// </summary>
    public static Exception Translate(OneHtmlDomException e) => e.Kind switch
    {
        OneHtmlDomExceptionKind.TypeError => new ArgumentException(e.Message, e),
        OneHtmlDomExceptionKind.StaleNode or OneHtmlDomExceptionKind.LimitExceeded => new InvalidOperationException(e.Message, e),
        _ => new WebDomException(e.Message, e.Name, e),
    };
}
