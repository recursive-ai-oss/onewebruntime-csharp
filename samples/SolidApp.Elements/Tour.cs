using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace SolidApp;

/// <summary>A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at the steps the Chrome trace takes pixel snapshots at.</param>
    public static async Task<IReadOnlyList<string>> RunAsync(IAppDriver app, Action<string>? sink = null, string? captureDirectory = null)
    {
        var seen = new List<string>();
        void Note(string step)
        {
            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (captureDirectory is not null && step is "mounted" or "filled the form" or "portal shown" or "pointer and theme")
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture(Path.Combine(captureDirectory, (step == "pointer and theme" ? "final" : step.Replace(' ', '-')) + ".png"));
            }
        }
        Document doc = app.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        Note("mounted");

        // A controlled text field: typing goes through Solid's input event, state, and back into the field's value.
        await app.ClickAsync(El("#todo-text"));
        await app.TypeAsync("Ship it");
        Note("typed a todo");
        await app.PressAsync("Enter");
        Note("Enter adds it");

        // A keyed list: toggling a row, filtering, reordering.
        await app.ClickAsync(El("#todo-list li:nth-child(2) input"));
        Note("toggled the second");
        await app.ClickAsync(El("#filter-open"));
        Note("filtered to open");
        await app.ClickAsync(El("#filter-all"));
        await app.ClickAsync(El("#todo-list li:nth-child(1) .down"));
        Note("moved the first down");

        // A controlled form with validation.
        await app.ClickAsync(El("#f-name"));
        await app.TypeAsync("A");
        await app.ClickAsync(El("#signup-submit"));
        Note("submitted invalid");
        await app.ClickAsync(El("#f-name"));
        await app.TypeAsync("da");
        await app.ClickAsync(El("#f-agree"));
        app.RunScript("(() => { const s = document.getElementById('f-role'); s.value = 'writer'; s.dispatchEvent(new Event('change', { bubbles: true })); })()");
        await app.SettleAsync();
        Note("filled the form");
        await app.ClickAsync(El("#signup-submit"));
        Note("submitted");
        await app.ClickAsync(El("#signup-reset"));
        Note("reset");

        // A portal.
        await app.ClickAsync(El("#portal-toggle"));
        Note("portal shown");
        await app.ClickAsync(El("#modal-close"));
        Note("portal closed");

        // A textarea and a Switch; a non-keyed list.
        await app.ClickAsync(El("#f-bio"));
        await app.TypeAsync("Hi");
        Note("typed a bio");
        await app.ClickAsync(El("#tab-b"));
        Note("second view");
        await app.ClickAsync(El("#tags-reverse"));
        await app.ClickAsync(El("#tags-add"));
        Note("tags changed");

        // A Loading boundary over an async memo that fetches: the next page replaces the list once it arrives.
        await app.ClickAsync(El("#remote-next"));
        await app.PumpAsync(() => doc.QuerySelector("#remote-list li")?.TextContent == "Stores");
        await app.SettleAsync();
        Note("remote page 2");

        // An error boundary.
        await app.ClickAsync(El("#arm"));
        Note("boundary caught");
        await app.ClickAsync(El("#boundary-reset"));
        Note("boundary reset");

        // Pointer events and context.
        await app.ClickAsync(El("#pad"));
        await app.ClickAsync(El("#theme-toggle"));
        Note("pointer and theme");
        return seen;
    }
}
