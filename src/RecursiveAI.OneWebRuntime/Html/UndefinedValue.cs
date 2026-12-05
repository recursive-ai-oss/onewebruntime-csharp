namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Script <c>undefined</c> where a C# <c>object?</c> must tell it apart from <c>null</c> (an <c>any</c> value that is cloned or stored:
/// <c>structuredClone(undefined)</c>, a message, an IndexedDB record). Everywhere else <c>any</c> arguments read <c>undefined</c> as
/// <c>null</c>, which is what members that only look at presence expect.
/// </summary>
internal sealed class UndefinedValue
{
    private UndefinedValue()
    {
    }

    /// <summary>The one value.</summary>
    internal static UndefinedValue Instance { get; } = new();
}
