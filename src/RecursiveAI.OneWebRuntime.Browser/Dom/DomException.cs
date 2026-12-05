using System;
using System.Runtime.InteropServices.JavaScript;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// A <c>DOMException</c> (WebIDL §3.14.1 simple exceptions of the DOM) thrown by the page, as a .NET exception. <see cref="Name"/> is the
/// exception's name (<c>HierarchyRequestError</c>, <c>NotFoundError</c>, ...) and <see cref="Code"/> its legacy code. The same name and
/// members exist on the engine's exception of this name, so code that catches it does not depend on the backend.
/// </summary>
public sealed class DomException : Exception
{
    private const string Marker = "owr-dom:";

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="name">The DOMException name.</param>
    public DomException(string message, string name = "Error")
        : base(message)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
    }

    /// <summary>Creates the exception with no message.</summary>
    public DomException()
        : this(string.Empty)
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public DomException(string message, Exception innerException)
        : base(message, innerException)
    {
        Name = "Error";
    }

    /// <summary>The exception's name, such as <c>NotFoundError</c>.</summary>
    public string Name { get; }

    /// <summary>The legacy code of the name (0 for a name that has none).</summary>
    public ushort Code { get; private set; }

    // The bridge turns a DOMException of the page into an error whose message is owr-dom:<name>:<code>:<message>.
    internal static DomException? TryParse(JSException error)
    {
        string text = error.Message;
        int at = text.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }
        string[] parts = text[(at + Marker.Length)..].Split(':', 3);
        if (parts.Length != 3)
        {
            return null;
        }
        _ = ushort.TryParse(parts[1], out ushort code);
        return new DomException(parts[2], parts[0], error) { Code = code };
    }

    private DomException(string message, string name, Exception inner)
        : base(message, inner)
    {
        Name = name;
    }
}
