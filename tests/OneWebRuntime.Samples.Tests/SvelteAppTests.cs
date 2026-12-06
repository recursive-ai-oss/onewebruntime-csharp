using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneEcma;
using SvelteApp;
using SvelteApp.Svelte;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>
/// The Svelte sample window, headless: components compiled from <c>.svelte</c> files during the build run the page, and C# mounts a Svelte
/// component through the typed proxies generated from Svelte's own declarations.
/// </summary>
public sealed class SvelteAppTests
{
    private static SvelteAppHost Start()
    {
        var app = SvelteAppHost.Start(headless: true);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/SvelteCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await SvelteCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task C_sharp_mounts_a_component_with_props_receives_its_callback_changes_a_prop_and_unmounts() => Run("C_sharp_mounts_a_component_with_props_receives_its_callback_changes_a_prop_and_unmounts");

    [Fact]
    public Task The_custom_element_made_from_a_svelte_file_is_a_typed_proxy_with_properties_events_and_methods() => Run("The_custom_element_made_from_a_svelte_file_is_a_typed_proxy_with_properties_events_and_methods");

    [Fact]
    public Task The_page_renders_from_fetched_data_and_C_sharp_reads_the_same_DOM() => Run("The_page_renders_from_fetched_data_and_C_sharp_reads_the_same_DOM");

    [Fact]
    public Task The_tour_drives_the_application_with_the_windows_input_and_the_page_ends_where_a_user_would_expect() => Run("The_tour_drives_the_application_with_the_windows_input_and_the_page_ends_where_a_user_would_expect");
}
