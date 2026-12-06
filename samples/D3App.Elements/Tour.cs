using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace D3App;

/// <summary>A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>The viewport position of the middle of an element, which must have a box.</summary>
    /// <param name="element">The element.</param>
    public static (double X, double Y) Centre(Element element)
    {
        RecursiveAI.OneWebRuntime.Geometry.DOMRect r = element.GetBoundingClientRect();
        return (r.X + (r.Width / 2), r.Y + (r.Height / 2));
    }

    /// <summary>Runs the page until its own chart (<c>window.__bars</c>) has finished its transitions.</summary>
    /// <param name="app">A mounted app.</param>
    public static async Task SettledAsync(IAppDriver app)
    {
        app.RunScript("window.__settledFlag = false; window.__bars.settled().then(() => { window.__settledFlag = true; });");
        await app.PumpAsync(() => app.Evaluate("String(window.__settledFlag)") == "true").ConfigureAwait(true);
    }

    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at the steps the Chrome trace takes pixel snapshots at.</param>
    public static async Task<IReadOnlyList<string>> RunAsync(IAppDriver app, Action<string>? sink = null, string? captureDirectory = null)
    {
        var seen = new List<string>();
        async Task Note(string step, bool settle = true)
        {
            if (settle)
            {
                await app.SettleAsync();
            }

            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (captureDirectory is not null && step is "mounted" or "transition end" or "panned by drag")
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }
        Document doc = app.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);

        await SettledAsync(app);
        await Note("mounted");

        // The page's timer replaces the data once; the bars animate to it.
        await app.PumpAsync(() => app.Evaluate("String(window.__ticks >= 1)") == "true");
        await SettledAsync(app);
        await Note("timer tick");

        // The page's own code joins new data (the third dataset has bars the chart has not seen and drops some it has).
        app.RunScript("window.__timer.stop(); window.__bars.update(window.__datasets[2]);");
        await Note("data update", settle: false);   // before the first animation frame, as the Chrome trace reads it in the same task
        await SettledAsync(app);
        await Note("transition end");

        // d3-zoom: the wheel zooms about the pointer; dragging pans.
        Element zoom = El("#zoom-chart");
        (double zx, double zy) = Centre(zoom);
        await app.WheelAsync(zx, zy, -192 / 48.0);
        await app.PumpAsync(() => app.Evaluate("String(window.__zoom.events().includes('end'))") == "true");
        await Note("zoomed by wheel");
        await app.DragAsync(zx, zy, zx - 50, zy);
        await app.PumpAsync(() => app.Evaluate("String(window.__zoom.events().filter(e => e === 'end').length >= 2)") == "true");
        await Note("panned by drag");

        // The pointer over a bar: the chart marks it and writes the tooltip.
        (double bx, double by) = Centre(El("#bar-chart rect.bar:nth-child(3)"));
        await app.MoveToAsync(bx, by);
        await Note("hovered");
        return seen;
    }
}
