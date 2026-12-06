using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ChartApp;
using ChartApp.ChartJs;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The Chart.js sample window, headless: charts from npm drawn on canvases, and a chart made from C# through the generated proxies.</summary>
public static class ChartCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("The_tour_hovers_clicks_updates_and_resizes_the_charts_the_way_a_user_and_the_page_would", The_tour_hovers_clicks_updates_and_resizes_the_charts_the_way_a_user_and_the_page_would),
        new("C_sharp_creates_a_chart_from_a_typed_configuration_gets_its_click_updates_the_data_and_destroys_it", C_sharp_creates_a_chart_from_a_typed_configuration_gets_its_click_updates_the_data_and_destroys_it),
        new("A_chart_with_a_device_pixel_ratio_of_two_draws_twice_the_pixels_into_the_same_css_size", A_chart_with_a_device_pixel_ratio_of_two_draws_twice_the_pixels_into_the_same_css_size),
    ];

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static JsonNode ChartFacts(IReadOnlyList<string> lines, string label, string id) => Step(lines, label)["charts"]![id]!;

    private static string[] Strings(JsonNode node) => [.. node.AsArray().Select(n => n!.GetValue<string>())];

    private static async Task The_tour_hovers_clicks_updates_and_resizes_the_charts_the_way_a_user_and_the_page_would(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);

        // Mounted: four charts, the plugin's marker, the scales Chart.js chose, a pixel inside solid colour (bars, slices, legend boxes).
        Expect.Equal(["line", "bar", "doughnut", "scatter"], [.. Step(lines, "mounted")["charts"]!.AsObject().Select(p => p.Key)]);
        JsonNode line = ChartFacts(lines, "mounted", "line");
        Expect.Equal("#ff00ff", line["badge"]!.GetValue<string>());
        Expect.Equal(2, line["scales"]!["y"]!["min"]!.GetValue<double>());
        Expect.Equal(20, line["scales"]!["y"]!["max"]!.GetValue<double>());
        Expect.Equal(["#2563eb", "#dc2626"], line["probes"]!.AsArray().Select(p => p!["pixel"]!.GetValue<string>()));
        Expect.Equal("#dc2626", ChartFacts(lines, "mounted", "bar")["probes"]![0]!["pixel"]!.GetValue<string>());
        Expect.Equal([330d, 230d], [.. line["canvas"]!.AsArray().Select(n => n!.GetValue<double>())]);

        // Hover: the tooltip lists both datasets at the category under the pointer and fades in; moving away takes it back.
        JsonNode hovered = ChartFacts(lines, "hover line", "line");
        Expect.Equal(["Feb"], Strings(hovered["tooltip"]!["title"]!));
        Expect.Equal(["Sales: 19", "Costs: 11"], hovered["tooltip"]!["body"]!.AsArray().Select(b => b![0]!.GetValue<string>()));
        Expect.True(hovered["tooltip"]!["shown"]!.GetValue<bool>());
        Expect.Equal(2, hovered["active"]!.AsArray().Count);
        Expect.Empty(ChartFacts(lines, "hover away", "line")["active"]!.AsArray());
        Expect.False(ChartFacts(lines, "hover away", "line")["tooltip"]!["shown"]!.GetValue<bool>());

        // A legend click hides the dataset and the scale follows what is left; the chart's own onClick is not called for it.
        JsonNode legend = ChartFacts(lines, "legend click", "line");
        Expect.Equal([false, true], legend["visible"]!.AsArray().Select(v => v!.GetValue<bool>()));
        Expect.Equal(3, legend["scales"]!["y"]!["min"]!.GetValue<double>());
        Expect.Equal(11, legend["scales"]!["y"]!["max"]!.GetValue<double>());

        // Data from a timer, then from C#: the bar chart grew by one bar, the scale by its largest value.
        Expect.Equal(3, Step(lines, "timer update")["ticks"]!.GetValue<int>());
        Expect.Equal(34, ChartFacts(lines, "timer update", "bar")["data"]![0]![1]!.GetValue<double>());
        Expect.Equal(35, ChartFacts(lines, "timer update", "bar")["scales"]!["y"]!["max"]!.GetValue<double>());
        Expect.Equal([12d, 34d, 3d, 5d, 8d], [.. ChartFacts(lines, "C# update", "bar")["data"]![0]!.AsArray().Select(v => v!.GetValue<double>())]);

        // The container shrank to 250 px: the canvas and the chart area followed it through the resize observer.
        JsonNode resized = ChartFacts(lines, "resized", "line");
        Expect.Equal(250, resized["canvas"]![0]!.GetValue<double>());
        Expect.Equal("250px", resized["style"]![0]!.GetValue<string>());
        Expect.True(resized["area"]![2]!.GetValue<double>() < 250);
        Expect.Equal("#ff00ff", resized["badge"]!.GetValue<string>());

        // A point of the scatter chart.
        JsonNode scatter = ChartFacts(lines, "hover scatter", "scatter");
        Expect.Equal(["Samples: (0, 10)"], scatter["tooltip"]!["body"]!.AsArray().Select(b => b![0]!.GetValue<string>()));
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    private static async Task C_sharp_creates_a_chart_from_a_typed_configuration_gets_its_click_updates_the_data_and_destroys_it(IAppDriver app)
    {
        using var csharp = await CSharpChart.CreateAsync(app);

        // The chart is drawn: a bar's colour is where the configuration put it, and the scales cover the data.
        Expect.Equal(["Mon", "Tue", "Wed"], csharp.Chart.Data.Labels);
        Expect.Equal(3, csharp.Chart.Scales["y"].Max);
        (double x, double y) = csharp.BarCentre(0);
        Expect.Equal("#16a34a", csharp.Pixel(50, 150));

        // A click on a bar reaches the C# delegate with the typed active elements.
        await app.ClickAtAsync(x, y);
        await app.WaitIdleAsync();
        Expect.Equal(["0:0 of 3"], csharp.Clicks);

        // New data through the proxy: Chart.js animates to it after update().
        csharp.Chart.Data.Datasets[0].Data = [5, 6, 7];
        csharp.Chart.Update();
        await app.WaitIdleAsync();
        Expect.Equal([5d, 6d, 7d], csharp.Chart.Data.Datasets[0].Data);
        Expect.Equal(7, csharp.Chart.Scales["y"].Max);

        csharp.Chart.Destroy();
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    private static async Task A_chart_with_a_device_pixel_ratio_of_two_draws_twice_the_pixels_into_the_same_css_size(IAppDriver app)
    {
        var canvas = (RecursiveAI.OneWebRuntime.Html.HTMLCanvasElement)app.Document.CreateElement("canvas");
        app.Document.GetElementById("csharp-box")!.AppendChild(canvas);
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
        await app.WaitIdleAsync();
        Expect.Equal((660u, 460u), (canvas.Width, canvas.Height));
        Expect.Equal("330px", canvas.Style.GetPropertyValue("width"));
        Expect.Equal(2, chart.CurrentDevicePixelRatio);
        chart.Destroy();
    }
}
