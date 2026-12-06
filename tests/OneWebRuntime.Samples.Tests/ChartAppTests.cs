using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ChartApp;
using ChartApp.ChartJs;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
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





    // The tests every backend runs live in tests/Corpus/ChartCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await ChartCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task The_tour_hovers_clicks_updates_and_resizes_the_charts_the_way_a_user_and_the_page_would() => Run("The_tour_hovers_clicks_updates_and_resizes_the_charts_the_way_a_user_and_the_page_would");

    [Fact]
    public Task C_sharp_creates_a_chart_from_a_typed_configuration_gets_its_click_updates_the_data_and_destroys_it() => Run("C_sharp_creates_a_chart_from_a_typed_configuration_gets_its_click_updates_the_data_and_destroys_it");

    [Fact]
    public Task A_chart_with_a_device_pixel_ratio_of_two_draws_twice_the_pixels_into_the_same_css_size() => Run("A_chart_with_a_device_pixel_ratio_of_two_draws_twice_the_pixels_into_the_same_css_size");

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
}
