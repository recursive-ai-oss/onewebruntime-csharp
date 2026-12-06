using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using System.Linq;
using System.Text.Json.Nodes;
using ShoelaceApp;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Shoelace and Web Awesome sample window, headless: components from npm in OneUI markup, driven with real input and from C# through the generated proxies.</summary>
public sealed class ShoelaceAppTests
{
    private static ShoelaceAppHost Start()
    {
        var app = ShoelaceAppHost.Start(headless: true);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/ShoelaceCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await ShoelaceCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task The_tour_fills_the_form_with_real_input_and_the_dialog_returns_focus() => Run("The_tour_fills_the_form_with_real_input_and_the_dialog_returns_focus");

    [Fact]
    public Task C_sharp_drives_the_form_and_the_dialog_through_the_proxies() => Run("C_sharp_drives_the_form_and_the_dialog_through_the_proxies");
}
