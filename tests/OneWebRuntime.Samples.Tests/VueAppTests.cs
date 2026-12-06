using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using VueApp;
using VueApp.Vue;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Vue sample window, headless: Vue's full browser build from npm renders the page, and C# creates Vue applications through the generated proxies.</summary>
public sealed class VueAppTests
{
    private static VueAppHost Start(bool production = false)
    {
        var app = VueAppHost.Start(headless: true, production: production);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/VueCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await VueCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task C_sharp_creates_an_app_with_props_mounts_it_updates_a_ref_receives_an_emit_and_unmounts() => Run("C_sharp_creates_an_app_with_props_mounts_it_updates_a_ref_receives_an_emit_and_unmounts");

    [Fact]
    public Task Vue_renders_the_page_and_C_sharp_reads_the_same_DOM() => Run("Vue_renders_the_page_and_C_sharp_reads_the_same_DOM");

    [Fact]
    public Task The_tour_drives_every_directive_with_real_input() => Run("The_tour_drives_every_directive_with_real_input");

    [Fact]
    public Task The_bundler_build_runs_with_its_environment_flags_folded_at_build_time() => Run("The_bundler_build_runs_with_its_environment_flags_folded_at_build_time");

    [Fact]
    public void The_development_build_warns_through_the_console_and_the_production_build_does_not()
    {
        using (var dev = Start())
        {
            dev.Click(dev.Web.Document.QuerySelector("#toggle-strict")!);
            Assert.Contains(dev.Log, l => l.StartsWith("console.warn: [Vue warn]: Missing required prop: \"label\"", StringComparison.Ordinal));
        }
        using var prod = Start(production: true);
        prod.Click(prod.Web.Document.QuerySelector("#toggle-strict")!);
        Assert.DoesNotContain(prod.Log, l => l.Contains("Vue warn", StringComparison.Ordinal) || l.Contains("development build", StringComparison.Ordinal));
        Assert.Equal("Vue 3.5.47", prod.Facts()!["heading"]!.GetValue<string>());
    }
}
