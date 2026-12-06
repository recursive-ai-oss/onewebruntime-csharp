using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace ChartApp;

/// <summary>
/// A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>. The Chrome trace in
/// <c>testdata/oracle/chartjs</c> takes the same steps at the same points.
/// </summary>
public static class Tour
{
    /// <summary>Where the steps point, in viewport CSS pixels: found with <c>ChartApp --headless --geometry</c> (the page's <c>__geometry()</c>).</summary>
    internal static class At
    {
        /// <summary>A point of the line chart's first category: the tooltip lists both datasets there.</summary>
        public const double LineX = 105, LineY = 100;

        /// <summary>The line chart's first legend item ("Sales").</summary>
        public const double LegendX = 60, LegendY = 32;

        /// <summary>Nothing: below the charts.</summary>
        public const double AwayX = 700, AwayY = 1400;

        /// <summary>A point of the scatter chart.</summary>
        public const double ScatterX = 507, ScatterY = 375;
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
            if (captureDirectory is not null && step is "mounted" or "hover line" or "resized")
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }
        void Script(string code) => app.RunScript(code);

        Note("mounted");

        // Hover: Chart.js listens for mousemove on the canvas, finds the elements near the pointer and draws a tooltip that fades in.
        await app.MoveToAsync(At.LineX, At.LineY);
        await app.WaitIdleAsync();
        Note("hover line");
        await app.MoveToAsync(At.AwayX, At.AwayY);
        await app.WaitIdleAsync();
        Note("hover away");

        // A click on a legend item hides its dataset.
        await app.ClickAtAsync(At.LegendX, At.LegendY);
        await app.WaitIdleAsync();
        Note("legend click");

        // Data that changes on a timer.
        Script("window.__startTicker()");
        await app.PumpAsync(() => app.Evaluate("window.__ticks()") == "3");
        await app.WaitIdleAsync();
        Note("timer update");

        // Data that changes from C#, through the generated proxy.
        CSharpUpdate.Run(app);
        await app.WaitIdleAsync();
        Note("C# update");

        // The container shrinks: the chart follows through its resize observer.
        Script("window.__setWidth('line', 250)");
        await app.WaitIdleAsync();
        Note("resized");

        await app.MoveToAsync(At.ScatterX, At.ScatterY);
        await app.WaitIdleAsync();
        Note("hover scatter");
        return seen;
    }
}
