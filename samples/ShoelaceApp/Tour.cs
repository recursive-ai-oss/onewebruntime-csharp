using OnePlatform;
using RecursiveAI.OneWebRuntime.Dom;

namespace ShoelaceApp;

/// <summary>
/// Drives the page with the window's own input, the way a user would, and reports <c>window.__facts()</c> after each step as <c>label: json</c>.
/// The Chrome trace (<c>testdata/oracle/shoelace/trace.json</c>) performs the same steps.
/// </summary>
public static class Tour
{
    /// <summary>Runs the tour.</summary>
    /// <param name="app">The window.</param>
    /// <param name="capture">A folder to write PNGs of the window into at the steps the Chrome trace snapshots, or null.</param>
    /// <param name="echo">Called with each line as it is produced (so a step that fails still shows the ones before it).</param>
    /// <returns>One line per step.</returns>
    public static IReadOnlyList<string> Run(ShoelaceAppHost app, string? capture = null, Action<string>? echo = null)
    {
        var lines = new List<string>();
        void Step(string label)
        {
            app.Settle();
            lines.Add(label + ": " + app.Facts()!.ToJsonString());
            echo?.Invoke(lines[^1]);
            if (capture is not null)
            {
                Directory.CreateDirectory(capture);
                app.Capture().SavePng(Path.Combine(capture, label + ".png"));
            }
        }
        Element El(string selector) => app.Web.Document.QuerySelector(selector)!;

        Step("mounted");

        // Fill the form with real input; the field's value reaches the form's data through ElementInternals.
        app.Click(El("#sl-name"));
        app.Type("Ada");
        Step("typed-name");
        app.Click(El("#sl-agree"));
        Step("checked-agree");
        app.Click(El("#sl-notify"));
        Step("switched-notify");

        // The dialog: open it with a click, wait for the open animation, Escape closes it and focus returns to the button.
        app.Click(El("#sl-open-dialog"));
        app.Pump(() => app.Shell.Log.Contains("sl-after-show sl-dialog"));
        Step("dialog-open");
        app.Press(Key.Escape);
        app.Pump(() => app.Shell.Log.Contains("sl-after-hide sl-dialog"));
        Step("dialog-closed");

        // Tabs and details.
        app.Click(El("sl-tab[panel=two]"));
        Step("tab-two");
        app.Click(El("#sl-details"));
        Step("details-toggled");
        return lines;
    }
}
