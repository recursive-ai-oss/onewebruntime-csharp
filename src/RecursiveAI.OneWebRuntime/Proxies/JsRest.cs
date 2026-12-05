namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// The arguments a C# <c>params</c> array stands for when a proxy calls a script function with a rest parameter (<c>...args</c>): the
/// host spreads the list into separate arguments instead of passing one array.
/// </summary>
public readonly struct JsRest
{
    /// <summary>Wraps the list.</summary>
    /// <param name="items">The list (an array of the rest parameter's element type), or null for none.</param>
    public JsRest(object? items)
    {
        Items = items;
    }

    /// <summary>The list as given.</summary>
    public object? Items { get; }
}
