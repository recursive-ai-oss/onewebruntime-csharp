using System.Threading.Tasks;
using ReactApp;
using ReactApp.React;
using ReactApp.ReactDom;
using System;
using System.Collections.Generic;
using System.Linq;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

using System.Text.Json.Nodes;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The React sample window, headless: React from npm renders the page, and C# renders React components through the generated proxies.</summary>
public sealed class ReactAppTests
{
    private static ReactAppHost Start()
    {
        var app = ReactAppHost.Start(headless: true);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/ReactCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await ReactCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task C_sharp_creates_a_root_renders_a_component_with_props_receives_its_callback_updates_the_props_and_unmounts() => Run("C_sharp_creates_a_root_renders_a_component_with_props_receives_its_callback_updates_the_props_and_unmounts");

    [Fact]
    public Task React_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM() => Run("React_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM");

    [Fact]
    public Task The_tour_drives_React_with_the_windows_input_and_the_page_ends_where_a_user_would_expect() => Run("The_tour_drives_React_with_the_windows_input_and_the_page_ends_where_a_user_would_expect");
}
