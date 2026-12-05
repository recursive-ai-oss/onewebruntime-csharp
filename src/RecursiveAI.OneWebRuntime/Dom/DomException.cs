using System;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The .NET exception for a web platform <c>DOMException</c>: C# code throws and catches this, script sees the matching <c>DOMException</c>
/// (name, legacy code and message), and a <c>DOMException</c> thrown by script arrives in C# as this exception again.
/// </summary>
/// <remarks>
/// <see cref="Value"/> is the platform object (created on first use) and is the same object script sees, so identity holds both ways.
/// Names and codes follow the DOMException names table (Web IDL "DOMException names"). Threading: like every platform object, <see cref="Value"/>
/// belongs to the event-loop thread of its document; the exception itself can be thrown from anywhere.
/// </remarks>
public sealed class DomException : Exception
{
    private DOMException? _value;

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="name">The error name from the DOMException names table, such as <c>NotFoundError</c>; <c>Error</c> by default.</param>
    public DomException(string message, string name = "Error")
        : base(message)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
    }

    /// <summary>Creates the exception with an empty message and the name <c>Error</c>.</summary>
    public DomException()
        : this(string.Empty)
    {
    }

    /// <summary>Creates the exception, keeping the exception that caused it.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public DomException(string message, Exception innerException)
        : base(message, innerException)
    {
        Name = "Error";
    }

    internal DomException(DOMException value)
        : base(value.Message)
    {
        Name = value.Name;
        _value = value;
    }

    /// <summary>The error name, such as <c>NotFoundError</c>.</summary>
    public string Name { get; }

    /// <summary>The legacy error code for <see cref="Name"/>, or 0 when the name has none.</summary>
    public ushort Code => CodeOf(Name);

    /// <summary>The platform <c>DOMException</c> object for this exception: the one script sees. Created on first use.</summary>
    public DOMException Value => _value ??= DOMException.CreateFor(this);

    /// <summary>The legacy code of a DOMException name (the "code" column of the names table), 0 for names without one.</summary>
    /// <param name="name">The name.</param>
    public static ushort CodeOf(string name) => name switch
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
}
