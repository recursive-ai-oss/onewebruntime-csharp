using System.Runtime.InteropServices.JavaScript;

namespace RecursiveAI.OneWebRuntime;

/// <summary>A dictionary type of the web API (<c>AddEventListenerOptions</c> and the like) that can be passed to the page as a plain object.</summary>
public interface IJsDictionary
{
    /// <summary>Writes the members that are set into <paramref name="bag"/>.</summary>
    /// <param name="bag">The object being built.</param>
    void WriteTo(JsBag bag);
}

/// <summary>The page object a dictionary is written into (Web IDL §3.2.7: a dictionary is passed as an object with one property per member).</summary>
public sealed class JsBag
{
    internal JsBag() => Object = Interop.NewObject();

    internal JSObject Object { get; }

    /// <summary>Sets a member; a null value is the member being absent.</summary>
    /// <param name="name">The member's IDL name.</param>
    /// <param name="value">A value made by the runtime's argument conversion.</param>
    public void Set(string name, object? value)
    {
        if (value is not null)
        {
            Interop.Set(Object, name, value);
        }
    }
}
