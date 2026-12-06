using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using D3App;
using D3App.D3;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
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





    // The tests every backend runs live in tests/Corpus/D3Corpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await D3Corpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task The_page_loads_the_csv_and_draws_bars_axes_and_a_line() => Run("The_page_loads_the_csv_and_draws_bars_axes_and_a_line");

    [Fact]
    public Task A_timer_replaces_the_data_and_the_join_adds_moves_and_removes_bars() => Run("A_timer_replaces_the_data_and_the_join_adds_moves_and_removes_bars");

    [Fact]
    public Task The_wheel_zooms_about_the_pointer_and_dragging_pans() => Run("The_wheel_zooms_about_the_pointer_and_dragging_pans");

    [Fact]
    public Task The_pointer_over_the_bar_chart_marks_a_bar_and_writes_the_tooltip() => Run("The_pointer_over_the_bar_chart_marks_a_bar_and_writes_the_tooltip");

    [Fact]
    public Task C_sharp_draws_with_scales_and_a_selection_and_receives_events_as_delegates() => Run("C_sharp_draws_with_scales_and_a_selection_and_receives_events_as_delegates");

    [Fact]
    public Task C_sharp_drives_the_pages_chart_factory_and_its_promise_becomes_a_task() => Run("C_sharp_drives_the_pages_chart_factory_and_its_promise_becomes_a_task");
}
