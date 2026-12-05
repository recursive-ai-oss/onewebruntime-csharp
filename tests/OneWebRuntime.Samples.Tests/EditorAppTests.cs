using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using EditorApp;
using EditorApp.CodeMirror;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The CodeMirror sample window, headless: editors from npm edited with the window's own input, and an editor made from C# through the generated proxies.</summary>
public sealed class EditorAppTests
{
    private static EditorAppHost Start()
    {
        var app = EditorAppHost.Start(headless: true);
        app.Mount();
        return app;
    }





    // The tests every backend runs live in tests/Corpus/EditorCorpus.cs; each gets a freshly mounted window here and a freshly loaded page in the browser.
    private static async Task Run(string name)
    {
        using var app = Start();
        await EditorCorpus.Cases.Single(c => c.Name == name).Run(app.Driver);
    }

    [Fact]
    public Task The_tour_types_selects_undoes_searches_completes_scrolls_and_clicks_the_way_a_user_would() => Run("The_tour_types_selects_undoes_searches_completes_scrolls_and_clicks_the_way_a_user_would");

    [Fact]
    public Task The_read_only_editor_takes_focus_but_not_typing() => Run("The_read_only_editor_takes_focus_but_not_typing");

    [Fact]
    public Task An_editor_made_from_C_sharp_dispatches_transactions_and_reports_updates_to_a_delegate() => Run("An_editor_made_from_C_sharp_dispatches_transactions_and_reports_updates_to_a_delegate");
}
