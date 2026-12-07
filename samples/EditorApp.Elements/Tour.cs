using RecursiveAI.OneWebRuntime.Corpus;

namespace EditorApp;

/// <summary>
/// A scripted editing session with the window's own input; every observation is the page's <c>__facts()</c>. The Chrome trace in
/// <c>testdata/oracle/codemirror</c> takes the same steps at the same points.
/// </summary>
public static class Tour
{
    /// <summary>Where the steps point, in viewport CSS pixels: found with <c>EditorApp --headless --geometry</c> (the page's <c>__geometry()</c>).</summary>
    internal static class At
    {
        /// <summary>A point in the text of the third line of the document (before any scrolling).</summary>
        public const double Line3X = 200, Line3Y = 70;

        /// <summary>A point in the text of the document after the page has scrolled far down.</summary>
        public const double ScrolledX = 160, ScrolledY = 150;

        /// <summary>Over the main editor, where the wheel turns.</summary>
        public const double WheelX = 300, WheelY = 150;
    }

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
            if (captureDirectory is not null && step is "mounted" or "typed" or "search found")
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }

        Note("mounted");

        // The editor's "Mod" key is Command where the page reports an Apple platform and Control elsewhere, and redo is then
        // Shift+Command+Z rather than Control+Y, so the keys a user presses depend on what navigator.platform says.
        bool apple = app.Evaluate("navigator.platform").StartsWith("Mac", StringComparison.Ordinal);
        string mod = apple ? "Meta" : "Control";

        // A click puts the caret in the text and focuses the editor.
        await app.ClickAtAsync(At.Line3X, At.Line3Y);
        await app.WaitIdleAsync();
        Note("caret click");

        // A line typed at the end of the line: Enter, then characters.
        await app.PressAsync("End");
        await app.PressAsync("Enter");
        await app.TypeAsync("const answer = 42;");
        await app.WaitIdleAsync();
        Note("typed");

        // Shift and the arrow keys select backwards from the caret.
        for (int i = 0; i < 3; i++) { await app.PressAsync("ArrowLeft", "Shift"); }
        await app.WaitIdleAsync();
        Note("selected");

        // The editor's history groups the typing into one event when the keys arrive close together in time. On a slow machine the gaps can be
        // longer than its grouping delay and the typing is then several events, so undo until the typed line is gone and redo as many times:
        // one press each where the keys came fast, which is what the page's own trace sees.
        int linesBefore = LineCount(app) - 1;
        int undone = 0;
        do
        {
            await app.PressAsync("z", mod);
            await app.WaitIdleAsync();
            undone++;
        }
        while (LineCount(app) > linesBefore && undone < 40);
        Note("undo");
        for (int i = 0; i < undone; i++)
        {
            if (apple) { await app.PressAsync("z", mod, "Shift"); } else { await app.PressAsync("y", mod); }
            await app.WaitIdleAsync();
        }
        Note("redo");

        // Completion: on a new line, a word start opens the list and Enter picks.
        await app.PressAsync("Enter");
        await app.TypeAsync("fun");
        await app.PumpAsync(() => app.Evaluate("window.__facts().main.completion") == "active", 3000);
        await app.WaitIdleAsync();
        Note("completion open");
        await app.PressAsync("Enter");
        await app.WaitIdleAsync();
        Note("completion picked");

        // The search panel: open it, type what to find, and go to the match.
        await app.PressAsync("f", mod);
        await app.WaitIdleAsync();
        Note("search open");
        await app.TypeAsync("item7");
        await app.PressAsync("Enter");
        // The find scrolls the match into view: wait for that state, not for a time.
        await app.PumpAsync(() => ScrollTop(app) > 0, 10_000);
        await app.WaitIdleAsync();
        Note("search found");
        await app.PressAsync("Escape");
        await app.WaitIdleAsync();
        Note("search closed");

        // Far down by the wheel.
        double before = ScrollTop(app);
        await app.WheelAsync(At.WheelX, At.WheelY, 40);
        await app.PumpAsync(() => ScrollTop(app) > before, 10_000);
        await app.WaitIdleAsync();
        Note("scrolled");

        await app.ClickAtAsync(At.ScrolledX, At.ScrolledY);
        await app.WaitIdleAsync();
        Note("caret placed");
        return seen;
    }

    private static int LineCount(IAppDriver app) => app.Facts()!.AsObject()["main"]!.AsObject()["lines"]!.GetValue<int>();

    private static double ScrollTop(IAppDriver app) =>
        double.Parse(app.Evaluate("window.__facts().main.scrollTop"), System.Globalization.CultureInfo.InvariantCulture);
}
