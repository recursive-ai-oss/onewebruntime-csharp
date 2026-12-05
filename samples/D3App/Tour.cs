using RecursiveAI.OneWebRuntime.Dom;

namespace D3App;

/// <summary>A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at the steps the Chrome trace takes pixel snapshots at.</param>
    public static IReadOnlyList<string> Run(D3AppHost app, Action<string>? sink = null, string? captureDirectory = null)
    {
        var seen = new List<string>();
        void Note(string step, bool settle = true)
        {
            if (settle)
            {
                app.Settle();
            }

            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (captureDirectory is not null && step is "mounted" or "transition end" or "panned by drag")
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture().SavePng(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }
        Document doc = app.Web.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);

        app.Settled();
        Note("mounted");

        // The page's timer replaces the data once; the bars animate to it.
        app.Pump(() => app.Evaluate("String(window.__ticks >= 1)") == "true");
        app.Settled();
        Note("timer tick");

        // The page's own code joins new data (the third dataset has bars the chart has not seen and drops some it has).
        app.Run("window.__timer.stop(); window.__bars.update(window.__datasets[2]);");
        Note("data update", settle: false);   // before the first animation frame, as the Chrome trace reads it in the same task
        app.Settled();
        Note("transition end");

        // d3-zoom: the wheel zooms about the pointer; dragging pans.
        Element zoom = El("#zoom-chart");
        (double zx, double zy) = D3AppHost.Centre(zoom);
        app.Wheel(zx, zy, -192);
        app.Pump(() => app.Evaluate("String(window.__zoom.events().includes('end'))") == "true");
        Note("zoomed by wheel");
        app.Drag(zx, zy, zx - 50, zy);
        app.Pump(() => app.Evaluate("String(window.__zoom.events().filter(e => e === 'end').length >= 2)") == "true");
        Note("panned by drag");

        // The pointer over a bar: the chart marks it and writes the tooltip.
        (double bx, double by) = D3AppHost.Centre(El("#bar-chart rect.bar:nth-child(3)"));
        app.Move(bx, by);
        Note("hovered");
        return seen;
    }
}
