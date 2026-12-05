using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ChartApp;
using ChartApp.ChartJs;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Chart.js sample window, headless: charts from npm drawn on canvases, and a chart made from C# through the generated proxies.</summary>
public sealed class ChartAppTests
{
    private static ChartAppHost Start()
    {
        var app = ChartAppHost.Start(headless: true);
        app.Mount();
        return app;
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static JsonNode ChartFacts(IReadOnlyList<string> lines, string label, string id) => Step(lines, label)["charts"]![id]!;

    private static string[] Strings(JsonNode node) => [.. node.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    public void The_tour_hovers_clicks_updates_and_resizes_the_charts_the_way_a_user_and_the_page_would()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        // Mounted: four charts, the plugin's marker, the scales Chart.js chose, a pixel inside solid colour (bars, slices, legend boxes).
        Assert.Equal(["line", "bar", "doughnut", "scatter"], [.. Step(lines, "mounted")["charts"]!.AsObject().Select(p => p.Key)]);
        JsonNode line = ChartFacts(lines, "mounted", "line");
        Assert.Equal("#ff00ff", line["badge"]!.GetValue<string>());
        Assert.Equal(2, line["scales"]!["y"]!["min"]!.GetValue<double>());
        Assert.Equal(20, line["scales"]!["y"]!["max"]!.GetValue<double>());
        Assert.Equal(["#2563eb", "#dc2626"], line["probes"]!.AsArray().Select(p => p!["pixel"]!.GetValue<string>()));
        Assert.Equal("#dc2626", ChartFacts(lines, "mounted", "bar")["probes"]![0]!["pixel"]!.GetValue<string>());
        Assert.Equal([330d, 230d], [.. line["canvas"]!.AsArray().Select(n => n!.GetValue<double>())]);

        // Hover: the tooltip lists both datasets at the category under the pointer and fades in; moving away takes it back.
        JsonNode hovered = ChartFacts(lines, "hover line", "line");
        Assert.Equal(["Feb"], Strings(hovered["tooltip"]!["title"]!));
        Assert.Equal(["Sales: 19", "Costs: 11"], hovered["tooltip"]!["body"]!.AsArray().Select(b => b![0]!.GetValue<string>()));
        Assert.True(hovered["tooltip"]!["shown"]!.GetValue<bool>());
        Assert.Equal(2, hovered["active"]!.AsArray().Count);
        Assert.Empty(ChartFacts(lines, "hover away", "line")["active"]!.AsArray());
        Assert.False(ChartFacts(lines, "hover away", "line")["tooltip"]!["shown"]!.GetValue<bool>());

        // A legend click hides the dataset and the scale follows what is left; the chart's own onClick is not called for it.
        JsonNode legend = ChartFacts(lines, "legend click", "line");
        Assert.Equal([false, true], legend["visible"]!.AsArray().Select(v => v!.GetValue<bool>()));
        Assert.Equal(3, legend["scales"]!["y"]!["min"]!.GetValue<double>());
        Assert.Equal(11, legend["scales"]!["y"]!["max"]!.GetValue<double>());

        // Data from a timer, then from C#: the bar chart grew by one bar, the scale by its largest value.
        Assert.Equal(3, Step(lines, "timer update")["ticks"]!.GetValue<int>());
        Assert.Equal(34, ChartFacts(lines, "timer update", "bar")["data"]![0]![1]!.GetValue<double>());
        Assert.Equal(35, ChartFacts(lines, "timer update", "bar")["scales"]!["y"]!["max"]!.GetValue<double>());
        Assert.Equal([12d, 34d, 3d, 5d, 8d], [.. ChartFacts(lines, "C# update", "bar")["data"]![0]!.AsArray().Select(v => v!.GetValue<double>())]);

        // The container shrank to 250 px: the canvas and the chart area followed it through the resize observer.
        JsonNode resized = ChartFacts(lines, "resized", "line");
        Assert.Equal(250, resized["canvas"]![0]!.GetValue<double>());
        Assert.Equal("250px", resized["style"]![0]!.GetValue<string>());
        Assert.True(resized["area"]![2]!.GetValue<double>() < 250);
        Assert.Equal("#ff00ff", resized["badge"]!.GetValue<string>());

        // A point of the scatter chart.
        JsonNode scatter = ChartFacts(lines, "hover scatter", "scatter");
        Assert.Equal(["Samples: (0, 10)"], scatter["tooltip"]!["body"]!.AsArray().Select(b => b![0]!.GetValue<string>()));
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    [Fact]
    public void C_sharp_creates_a_chart_from_a_typed_configuration_gets_its_click_updates_the_data_and_destroys_it()
    {
        using var app = Start();
        using var csharp = new CSharpChart(app);

        // The chart is drawn: a bar's colour is where the configuration put it, and the scales cover the data.
        Assert.Equal(["Mon", "Tue", "Wed"], csharp.Chart.Data.Labels);
        Assert.Equal(3, csharp.Chart.Scales["y"].Max);
        (double x, double y) = csharp.BarCentre(0);
        Assert.Equal("#16a34a", csharp.Pixel(50, 150));

        // A click on a bar reaches the C# delegate with the typed active elements.
        app.ClickAt(x, y);
        app.WaitIdle();
        Assert.Equal(["0:0 of 3"], csharp.Clicks);

        // New data through the proxy: Chart.js animates to it after update().
        csharp.Chart.Data.Datasets[0].Data = [5, 6, 7];
        csharp.Chart.Update();
        app.WaitIdle();
        Assert.Equal([5d, 6d, 7d], csharp.Chart.Data.Datasets[0].Data);
        Assert.Equal(7, csharp.Chart.Scales["y"].Max);

        csharp.Chart.Destroy();
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    [Fact]
    public void The_window_paints_the_charts_canvas_bitmaps_into_a_capture()
    {
        using var app = Start();
        app.WaitIdle();
        // The window draws canvas bitmaps itself (through the runtime's image source), so a plain capture shows the charts.
        global::OneApp.CapturedFrame frame = app.Capture();
        var canvases = app.Web.Document.QuerySelectorAll("canvas");
        byte[] rgba = frame.Rgba.ToArray();
        int Px(int x, int y) => BitConverter.ToInt32(rgba, ((y * frame.Width) + x) * 4);
        for (uint i = 0; i < 2; i++)
        {
            var canvas = (RecursiveAI.OneWebRuntime.Dom.Element)canvases.Item(i)!;
            var r = canvas.GetBoundingClientRect();
            int x0 = (int)r.Left, y0 = (int)r.Top, x1 = Math.Min(frame.Width, (int)r.Right), y1 = Math.Min(frame.Height, (int)r.Bottom);
            Assert.True(x1 - x0 > 50 && y1 - y0 > 50, "the canvas is laid out inside the window");
            int background = Px(x0 + 1, y0 + 1), different = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    if (Px(x, y) != background)
                    {
                        different++;
                    }
                }
            }

            Assert.True(different > 500, "canvas " + canvas.Id + " shows its drawing: " + different + " pixels differ from its background");
        }
    }

    [Fact]
    public void A_chart_with_a_device_pixel_ratio_of_two_draws_twice_the_pixels_into_the_same_css_size()
    {
        using var app = Start();
        var canvas = (RecursiveAI.OneWebRuntime.Html.HTMLCanvasElement)app.Web.Document.CreateElement("canvas");
        app.Web.Document.GetElementById("csharp-box")!.AppendChild(canvas);
        var chart = new Chart<string, IReadOnlyList<double>, string>(canvas, new ChartConfiguration<string, IReadOnlyList<double>, string>
        {
            Type = "bar",
            Data = new ChartData<string, IReadOnlyList<double>, string>
            {
                Labels = ["a", "b"],
                Datasets = [new ChartDatasetOptions<IReadOnlyList<double>, string> { Data = [1, 2], BackgroundColor = "#16a34a" }],
            },
            Options = new ChartOptions<string> { Responsive = true, MaintainAspectRatio = false, DevicePixelRatio = 2, Animation = false },
        });
        app.WaitIdle();
        Assert.Equal((660u, 460u), (canvas.Width, canvas.Height));
        Assert.Equal("330px", canvas.Style.GetPropertyValue("width"));
        Assert.Equal(2, chart.CurrentDevicePixelRatio);
        chart.Destroy();
    }
}
