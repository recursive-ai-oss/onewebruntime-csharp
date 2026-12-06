using System.Threading.Tasks;
using RouterApp;
using RouterApp.Router;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The router sample window, headless: react-router from npm runs a data router over the window's history, and C# drives the same router through its generated proxy.</summary>
public sealed class RouterAppTests
{
    private static RouterAppHost Start()
    {
        var app = RouterAppHost.Start(headless: true);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/RouterCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await RouterCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task C_sharp_navigates_reads_the_location_and_params_and_hears_every_state_change_through_the_proxy() => Run("C_sharp_navigates_reads_the_location_and_params_and_hears_every_state_change_through_the_proxy");

    [Fact]
    public Task The_tour_drives_the_router_with_the_windows_input_and_the_history_and_location_follow() => Run("The_tour_drives_the_router_with_the_windows_input_and_the_history_and_location_follow");
}
