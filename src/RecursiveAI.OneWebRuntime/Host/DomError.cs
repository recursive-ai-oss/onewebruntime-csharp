using System;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// An error the storage APIs raise by its <c>DOMException</c> name (Web IDL §3.14 "DOMException names": <c>QuotaExceededError</c>,
/// <c>DataError</c>, <c>TransactionInactiveError</c> and so on). Algorithms in this assembly throw it; the layer that owns the script
/// boundary turns it into the realm's <c>DOMException</c> with the same name and message.
/// </summary>
/// <remarks>Threading: immutable; any thread.</remarks>
internal sealed class DomError : Exception
{
    /// <summary>Creates the error.</summary>
    /// <param name="name">The <c>DOMException</c> name, for example <c>"ConstraintError"</c>.</param>
    /// <param name="message">A message that says what was wrong, in plain words.</param>
    public DomError(string name, string message)
        : base(message)
    {
        Name = name;
    }

    /// <summary>The <c>DOMException</c> name.</summary>
    public string Name { get; }

    /// <inheritdoc />
    public override string ToString() => Name + ": " + Message;
}
