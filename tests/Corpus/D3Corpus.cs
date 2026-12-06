using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using System;
using System.Collections.Generic;
using System.Linq;
using D3App;
using D3App.D3;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The d3 sample window, headless: a page of d3 code draws the charts, and C# draws with d3 through the typed proxies generated from d3's declarations.</summary>
public static class D3Corpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("The_page_loads_the_csv_and_draws_bars_axes_and_a_line", The_page_loads_the_csv_and_draws_bars_axes_and_a_line),
        new("A_timer_replaces_the_data_and_the_join_adds_moves_and_removes_bars", A_timer_replaces_the_data_and_the_join_adds_moves_and_removes_bars),
        new("The_wheel_zooms_about_the_pointer_and_dragging_pans", The_wheel_zooms_about_the_pointer_and_dragging_pans),
        new("The_pointer_over_the_bar_chart_marks_a_bar_and_writes_the_tooltip", The_pointer_over_the_bar_chart_marks_a_bar_and_writes_the_tooltip),
        new("C_sharp_draws_with_scales_and_a_selection_and_receives_events_as_delegates", C_sharp_draws_with_scales_and_a_selection_and_receives_events_as_delegates),
        new("C_sharp_drives_the_pages_chart_factory_and_its_promise_becomes_a_task", C_sharp_drives_the_pages_chart_factory_and_its_promise_becomes_a_task),
    ];

    private static Datum Row(string month, double value) => new() { Month = month, Value = value };

    private static async Task The_page_loads_the_csv_and_draws_bars_axes_and_a_line(IAppDriver app)
    {
        var facts = app.Facts()!;
        Expect.Equal("Friday, March 15, 2024", (string?)facts["stamp"]);
        Expect.Equal(6, facts["bars"]!.AsArray().Count);
        Expect.Equal(["Jan", "Feb", "Mar", "Apr", "May", "Jun"], facts["barXTicks"]!.AsArray().Select(t => (string?)t!["text"]).ToArray());
        Expect.Equal(["0", "100", "200", "300", "400"], facts["barYTicks"]!.AsArray().Select(t => (string?)t!["text"]).ToArray());
        Expect.Equal("Jan 01 to Dec 31 (1.00x)", (string?)facts["zoomLabel"]);
        // getBBox: the plot area of the clip rectangle is exactly its attributes.
        Expect.Equal([44.0, 16.0, 580.0, 176.0], facts["metrics"]!["clip"]!.AsArray().Select(v => (double)v!).ToArray());
    }

    private static async Task A_timer_replaces_the_data_and_the_join_adds_moves_and_removes_bars(IAppDriver app)
    {
        await app.PumpAsync(() => app.Evaluate("String(window.__ticks >= 1)") == "true");
        await D3App.Tour.SettledAsync(app);
        Expect.Equal(5, app.Facts()!["bars"]!.AsArray().Count);
        app.RunScript("window.__timer.stop(); window.__bars.update(window.__datasets[2]);");
        await D3App.Tour.SettledAsync(app);
        var months = app.Facts()!["barXTicks"]!.AsArray().Select(t => (string?)t!["text"]).ToArray();
        Expect.Equal(["Feb", "Mar", "Apr", "May", "Jun", "Jul"], months);
    }

    private static async Task The_wheel_zooms_about_the_pointer_and_dragging_pans(IAppDriver app)
    {
        (double x, double y) = D3App.Tour.Centre(app.Document.QuerySelector("#zoom-chart")!);
        await app.WheelAsync(x, y, -192 / 48.0);
        await app.PumpAsync(() => app.Evaluate("String(window.__zoom.events().includes('end'))") == "true");
        var zoom = app.Facts()!["zoom"]!;
        Expect.Equal(1.3, (double)zoom["k"]!, 2);
        await app.DragAsync(x, y, x - 50, y);
        await app.PumpAsync(() => app.Evaluate("String(window.__zoom.events().filter(e => e === 'end').length >= 2)") == "true");
        var panned = app.Facts()!["zoom"]!;
        Expect.True((double)panned["x"]! < (double)zoom["x"]! - 20);
        Expect.Equal(["start:wheel", "end", "start:mousedown", "end"], app.Facts()!["zoomEvents"]!.AsArray().Select(v => (string?)v).ToArray());
    }

    private static async Task The_pointer_over_the_bar_chart_marks_a_bar_and_writes_the_tooltip(IAppDriver app)
    {
        (double x, double y) = D3App.Tour.Centre(app.Document.QuerySelector("#bar-chart rect.bar:nth-child(3)")!);
        await app.MoveToAsync(x, y);
        var facts = app.Facts()!;
        Expect.Equal("Mar: 168", (string?)facts["tip"]);
        Expect.Equal([false, false, true, false, false, false], facts["bars"]!.AsArray().Select(b => (bool)b!["hot"]!).ToArray());
    }

    private static async Task C_sharp_draws_with_scales_and_a_selection_and_receives_events_as_delegates(IAppDriver app)
    {
        Element container = app.Document.GetElementById("csharp-root")!;
        var clicked = new List<string>();
        CsharpChart chart = CsharpChart.Draw(container, [Row("a", 10), Row("b", 40), Row("c", 20)], clicked.Add);

        // The scales are d3's, called from C#.
        Expect.Equal(18.75, chart.X.Invoke("a") ?? -1, 6);
        Expect.Equal(75.0, chart.X.Bandwidth(), 6);
        Expect.Equal(120.0, chart.Y.Invoke(0), 6);
        Expect.Equal(0.0, chart.Y.Invoke(40), 6);

        // The elements are the web platform's: SVG elements with their own interfaces, laid out by the SVG DOM.
        Element[] bars = container.QuerySelectorAll("rect.c-bar").Cast<Element>().ToArray();
        Expect.Equal(3, bars.Length);
        var rect = Expect.IsType<RecursiveAI.OneWebRuntime.Svg.SVGRectElement>(bars[1]);
        Expect.Equal(120.0, rect.Height.BaseVal.Value, 6);
        Expect.Equal(chart.X.Invoke("b")!.Value, double.Parse(rect.GetAttribute("x")!, System.Globalization.CultureInfo.InvariantCulture), 6);

        // A click on a bar reaches the delegate with the datum the join bound to it.
        bars[1].DispatchEvent(new MouseEvent("click", new MouseEventInit { Bubbles = true }));
        Expect.Equal(["b"], clicked);

        // Joining new data by position: the third bar leaves, then two enter.
        chart.Update([Row("b", 20), Row("c", 20)]);
        Element[] fewer = container.QuerySelectorAll("rect.c-bar").Cast<Element>().ToArray();
        Expect.Equal([bars[0], bars[1]], fewer);
        chart.Update([Row("b", 20), Row("c", 20), Row("d", 40), Row("e", 5)]);
        Element[] more = container.QuerySelectorAll("rect.c-bar").Cast<Element>().ToArray();
        Expect.Equal(4, more.Length);
        Expect.Same(bars[0], more[0]);
        more[3].DispatchEvent(new MouseEvent("click", new MouseEventInit { Bubbles = true }));
        Expect.Equal(["b", "e"], clicked);
    }

    private static async Task C_sharp_drives_the_pages_chart_factory_and_its_promise_becomes_a_task(IAppDriver app)
    {
        Element container = app.Document.GetElementById("csharp-root")!;
        BarChart chart = AppModule.CreateBarChart(container, [Row("x", 5), Row("y", 9)]);
        await app.AwaitAsync(chart.Settled());
        Expect.Equal(2u, container.QuerySelectorAll("rect.bar").Length);
        chart.Update([Row("x", 5), Row("y", 9), Row("z", 1)], 0);
        await app.AwaitAsync(chart.Settled());
        Expect.Equal(3u, container.QuerySelectorAll("rect.bar").Length);
        Expect.Equal("Friday, March 15, 2024", AppModule.Stamp("2024-03-15"));
    }
}
