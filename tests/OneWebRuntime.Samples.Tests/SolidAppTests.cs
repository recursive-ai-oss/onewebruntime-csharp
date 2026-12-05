using System.Threading.Tasks;
using SolidApp;
using SolidApp.Solid;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Solid sample window, headless: a Solid 2 application from npm renders the page, and C# renders Solid components and owns a signal through the generated proxies.</summary>
public sealed class SolidAppTests
{
    private static SolidAppHost Start()
    {
        var app = SolidAppHost.Start(headless: true);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/SolidCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await SolidCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task C_sharp_renders_a_component_with_props_receives_its_callback_and_disposes() => Run("C_sharp_renders_a_component_with_props_receives_its_callback_and_disposes");

    [Fact]
    public Task C_sharp_owns_a_signal_the_component_follows() => Run("C_sharp_owns_a_signal_the_component_follows");

    [Fact]
    public Task Solid_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM() => Run("Solid_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM");

    [Fact]
    public Task The_tour_drives_Solid_with_the_windows_input_and_the_page_ends_where_a_user_would_expect() => Run("The_tour_drives_Solid_with_the_windows_input_and_the_page_ends_where_a_user_would_expect");
}
