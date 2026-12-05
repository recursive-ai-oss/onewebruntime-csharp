using System;
using System.Collections.Generic;
using System.Linq;
using D3App;
using D3App.D3;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using Xunit;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The d3 sample window, headless: a page of d3 code draws the charts, and C# draws with d3 through the typed proxies generated from d3's declarations.</summary>
public sealed class D3AppTests
{
    private static D3AppHost Start()
    {
        var app = D3AppHost.Start(headless: true);
        app.Mount();
        app.Settled();
        return app;
    }

    private static Datum Row(string month, double value) => new() { Month = month, Value = value };

    [Fact]
    public void The_page_loads_the_csv_and_draws_bars_axes_and_a_line()
    {
        using var app = Start();
        var facts = app.Facts()!;
        Assert.Equal("Friday, March 15, 2024", (string?)facts["stamp"]);
        Assert.Equal(6, facts["bars"]!.AsArray().Count);
        Assert.Equal(["Jan", "Feb", "Mar", "Apr", "May", "Jun"], facts["barXTicks"]!.AsArray().Select(t => (string?)t!["text"]).ToArray());
        Assert.Equal(["0", "100", "200", "300", "400"], facts["barYTicks"]!.AsArray().Select(t => (string?)t!["text"]).ToArray());
        Assert.Equal("Jan 01 to Dec 31 (1.00x)", (string?)facts["zoomLabel"]);
        // getBBox: the plot area of the clip rectangle is exactly its attributes.
        Assert.Equal([44.0, 16.0, 580.0, 176.0], facts["metrics"]!["clip"]!.AsArray().Select(v => (double)v!).ToArray());
    }

    [Fact]
    public void A_timer_replaces_the_data_and_the_join_adds_moves_and_removes_bars()
    {
        using var app = Start();
        app.Pump(() => app.Evaluate("String(window.__ticks >= 1)") == "true");
        app.Settled();
        Assert.Equal(5, app.Facts()!["bars"]!.AsArray().Count);
        app.Run("window.__timer.stop(); window.__bars.update(window.__datasets[2]);");
        app.Settled();
        var months = app.Facts()!["barXTicks"]!.AsArray().Select(t => (string?)t!["text"]).ToArray();
        Assert.Equal(["Feb", "Mar", "Apr", "May", "Jun", "Jul"], months);
    }

    [Fact]
    public void The_wheel_zooms_about_the_pointer_and_dragging_pans()
    {
        using var app = Start();
        (double x, double y) = D3AppHost.Centre(app.Web.Document.QuerySelector("#zoom-chart")!);
        app.Wheel(x, y, -192);
        app.Pump(() => app.Evaluate("String(window.__zoom.events().includes('end'))") == "true");
        var zoom = app.Facts()!["zoom"]!;
        Assert.Equal(1.3, (double)zoom["k"]!, 2);
        app.Drag(x, y, x - 50, y);
        app.Pump(() => app.Evaluate("String(window.__zoom.events().filter(e => e === 'end').length >= 2)") == "true");
        var panned = app.Facts()!["zoom"]!;
        Assert.True((double)panned["x"]! < (double)zoom["x"]! - 20);
        Assert.Equal(["start:wheel", "end", "start:mousedown", "end"], app.Facts()!["zoomEvents"]!.AsArray().Select(v => (string?)v).ToArray());
    }

    [Fact]
    public void The_pointer_over_the_bar_chart_marks_a_bar_and_writes_the_tooltip()
    {
        using var app = Start();
        (double x, double y) = D3AppHost.Centre(app.Web.Document.QuerySelector("#bar-chart rect.bar:nth-child(3)")!);
        app.Move(x, y);
        var facts = app.Facts()!;
        Assert.Equal("Mar: 168", (string?)facts["tip"]);
        Assert.Equal([false, false, true, false, false, false], facts["bars"]!.AsArray().Select(b => (bool)b!["hot"]!).ToArray());
    }

    [Fact]
    public void C_sharp_draws_with_scales_and_a_selection_and_receives_events_as_delegates()
    {
        using var app = Start();
        Element container = app.Web.Document.GetElementById("csharp-root")!;
        var clicked = new List<string>();
        CsharpChart chart = CsharpChart.Draw(container, [Row("a", 10), Row("b", 40), Row("c", 20)], clicked.Add);

        // The scales are d3's, called from C#.
        Assert.Equal(18.75, chart.X.Invoke("a") ?? -1, 6);
        Assert.Equal(75.0, chart.X.Bandwidth(), 6);
        Assert.Equal(120.0, chart.Y.Invoke(0), 6);
        Assert.Equal(0.0, chart.Y.Invoke(40), 6);

        // The elements are the web platform's: SVG elements with their own interfaces, laid out by the SVG DOM.
        Element[] bars = container.QuerySelectorAll("rect.c-bar").Cast<Element>().ToArray();
        Assert.Equal(3, bars.Length);
        var rect = Assert.IsType<RecursiveAI.OneWebRuntime.Svg.SVGRectElement>(bars[1]);
        Assert.Equal(120.0, rect.Height.BaseVal.Value, 6);
        Assert.Equal(chart.X.Invoke("b")!.Value, double.Parse(rect.GetAttribute("x")!, System.Globalization.CultureInfo.InvariantCulture), 6);

        // A click on a bar reaches the delegate with the datum the join bound to it.
        bars[1].DispatchEvent(new MouseEvent("click", new MouseEventInit { Bubbles = true }));
        Assert.Equal(["b"], clicked);

        // Joining new data by position: the third bar leaves, then two enter.
        chart.Update([Row("b", 20), Row("c", 20)]);
        Element[] fewer = container.QuerySelectorAll("rect.c-bar").Cast<Element>().ToArray();
        Assert.Equal([bars[0], bars[1]], fewer);
        chart.Update([Row("b", 20), Row("c", 20), Row("d", 40), Row("e", 5)]);
        Element[] more = container.QuerySelectorAll("rect.c-bar").Cast<Element>().ToArray();
        Assert.Equal(4, more.Length);
        Assert.Same(bars[0], more[0]);
        more[3].DispatchEvent(new MouseEvent("click", new MouseEventInit { Bubbles = true }));
        Assert.Equal(["b", "e"], clicked);
    }

    [Fact]
    public void C_sharp_drives_the_pages_chart_factory_and_its_promise_becomes_a_task()
    {
        using var app = Start();
        Element container = app.Web.Document.GetElementById("csharp-root")!;
        BarChart chart = AppModule.CreateBarChart(container, [Row("x", 5), Row("y", 9)]);
        app.Await(chart.Settled());
        Assert.Equal(2u, container.QuerySelectorAll("rect.bar").Length);
        chart.Update([Row("x", 5), Row("y", 9), Row("z", 1)], 0);
        app.Await(chart.Settled());
        Assert.Equal(3u, container.QuerySelectorAll("rect.bar").Length);
        Assert.Equal("Friday, March 15, 2024", AppModule.Stamp("2024-03-15"));
    }
}
