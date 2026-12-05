using OnePlatform;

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
    public static IReadOnlyList<string> Run(EditorAppHost app, Action<string>? sink = null, string? captureDirectory = null)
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
                app.Capture().SavePng(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }

        Note("mounted");

        // A click puts the caret in the text and focuses the editor.
        app.ClickAt(At.Line3X, At.Line3Y);
        app.WaitIdle();
        Note("caret click");

        // A line typed at the end of the line: Enter, then characters.
        app.Press(Key.End);
        app.Press(Key.Enter);
        app.Type("const answer = 42;");
        app.WaitIdle();
        Note("typed");

        // Shift and the arrow keys select backwards from the caret.
        for (int i = 0; i < 3; i++) { app.Press(Key.ArrowLeft, Key.LeftShift); }
        app.WaitIdle();
        Note("selected");

        app.Press(Key.Z, Key.LeftControl);
        app.WaitIdle();
        Note("undo");
        app.Press(Key.Y, Key.LeftControl);
        app.WaitIdle();
        Note("redo");

        // Completion: on a new line, a word start opens the list and Enter picks.
        app.Press(Key.Enter);
        app.Type("fun");
        app.Pump(() => app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("window.__facts().main.completion")) == "active", 3000);
        app.WaitIdle();
        Note("completion open");
        app.Press(Key.Enter);
        app.WaitIdle();
        Note("completion picked");

        // The search panel: open it, type what to find, and go to the match.
        app.Press(Key.F, Key.LeftControl);
        app.WaitIdle();
        Note("search open");
        app.Type("item7");
        app.Press(Key.Enter);
        // The find scrolls the match into view: wait for that state, not for a time.
        app.Pump(() => ScrollTop(app) > 0, 10_000);
        app.WaitIdle();
        Note("search found");
        app.Press(Key.Escape);
        app.WaitIdle();
        Note("search closed");

        // Far down by the wheel.
        double before = ScrollTop(app);
        app.Wheel(At.WheelX, At.WheelY, 40);
        app.Pump(() => ScrollTop(app) > before, 10_000);
        app.WaitIdle();
        Note("scrolled");

        app.ClickAt(At.ScrolledX, At.ScrolledY);
        app.WaitIdle();
        Note("caret placed");
        return seen;
    }

    private static double ScrollTop(EditorAppHost app) =>
        double.Parse(app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("window.__facts().main.scrollTop")), System.Globalization.CultureInfo.InvariantCulture);
}
