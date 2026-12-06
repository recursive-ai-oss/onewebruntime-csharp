using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MaterialApp;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Material Web sample window, headless: the components from npm render the page, the window's input drives them, and C# drives them through the generated proxies.</summary>
public sealed class MaterialAppTests
{
    private static MaterialAppHost Start()
    {
        var app = MaterialAppHost.Start(headless: true);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/MaterialCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await MaterialCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task C_sharp_drives_the_form_and_the_dialog_through_the_proxies_without_script_values() => Run("C_sharp_drives_the_form_and_the_dialog_through_the_proxies_without_script_values");

    [Fact]
    public Task The_tour_drives_the_components_with_real_input() => Run("The_tour_drives_the_components_with_real_input");

    [Fact]
    public Task The_roboto_faces_of_the_linked_style_sheets_are_in_document_fonts_and_the_title_uses_weight_500() => Run("The_roboto_faces_of_the_linked_style_sheets_are_in_document_fonts_and_the_title_uses_weight_500");
}
