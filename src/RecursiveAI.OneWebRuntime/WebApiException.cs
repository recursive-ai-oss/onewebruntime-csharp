using System;

namespace RecursiveAI.OneWebRuntime;

/// <summary>The kinds of error a web API's algorithm can raise, as the specifications name them.</summary>
internal enum WebErrorKind
{
    /// <summary>A script <c>TypeError</c>.</summary>
    TypeError,

    /// <summary>A script <c>RangeError</c>.</summary>
    RangeError,

    /// <summary>A script <c>SyntaxError</c> (a body that is not valid JSON, for example).</summary>
    SyntaxError,

    /// <summary>A <c>DOMException</c>; <see cref="WebApiException.Name"/> carries the exception name.</summary>
    DomException,
}

/// <summary>
/// Thrown by the behaviour code of web APIs for the errors a specification's algorithm raises. The bindings turn it into the script error
/// (or DOMException) of the same name; C# callers see it as an ordinary exception.
/// </summary>
internal sealed class WebApiException : Exception
{
    internal WebApiException(WebErrorKind kind, string message, string? name = null)
        : base(message)
    {
        Kind = kind;
        Name = name ?? (kind == WebErrorKind.TypeError ? "TypeError" : kind == WebErrorKind.RangeError ? "RangeError" : kind == WebErrorKind.SyntaxError ? "SyntaxError" : "Error");
    }

    /// <summary>The error kind.</summary>
    internal WebErrorKind Kind { get; }

    /// <summary>The error name: TypeError, RangeError, or the DOMException name such as InvalidCharacterError.</summary>
    internal string Name { get; }
}
