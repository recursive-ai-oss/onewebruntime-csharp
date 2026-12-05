namespace JsComponents;

/// <summary>A scripted walk through everything the window offers, driven from C#.</summary>
public static class Tour
{
    /// <summary>Runs the tour and returns what it saw, one line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    public static IReadOnlyList<string> Run(JsComponentsApp app)
    {
        var seen = new List<string>
        {
            "count=" + app.Card.Count,
            "step=" + app.Card.Step,
            "heading=" + app.Card.Heading,
        };
        return seen;
    }
}
