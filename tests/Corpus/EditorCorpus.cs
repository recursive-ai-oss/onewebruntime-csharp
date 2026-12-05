using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using EditorApp;
using EditorApp.CodeMirror;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The CodeMirror sample window, headless: editors from npm edited with the window's own input, and an editor made from C# through the generated proxies.</summary>
public static class EditorCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("The_tour_types_selects_undoes_searches_completes_scrolls_and_clicks_the_way_a_user_would", The_tour_types_selects_undoes_searches_completes_scrolls_and_clicks_the_way_a_user_would),
        new("The_read_only_editor_takes_focus_but_not_typing", The_read_only_editor_takes_focus_but_not_typing),
        new("An_editor_made_from_C_sharp_dispatches_transactions_and_reports_updates_to_a_delegate", An_editor_made_from_C_sharp_dispatches_transactions_and_reports_updates_to_a_delegate),
    ];

    private static JsonNode MainFacts(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!["main"]!;

    private static int[] Pair(JsonNode node) => [.. node.AsArray().Select(n => n!.GetValue<int>())];

    private static async Task The_tour_types_selects_undoes_searches_completes_scrolls_and_clicks_the_way_a_user_would(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);

        // Mounted: 2,000 lines, the first screenful drawn, a gutter, nothing focused.
        JsonNode mounted = MainFacts(lines, "mounted");
        Expect.Equal(2000, mounted["lines"]!.GetValue<int>());
        Expect.Equal(1, Pair(mounted["visible"]!)[0]);
        Expect.False(mounted["focused"]!.GetValue<bool>());
        Expect.Equal("function item1(a, b) {", mounted["headLine"]!.GetValue<string>());

        // A click puts the caret in the third line.
        JsonNode click = MainFacts(lines, "caret click");
        Expect.True(click["focused"]!.GetValue<bool>());
        Expect.StartsWith("  // line 3", click["headLine"]!.GetValue<string>());

        // The line typed key by key: a new line (auto-indented), then the characters the browser inserts into the editor's DOM and CodeMirror reads back.
        JsonNode typed = MainFacts(lines, "typed");
        Expect.Equal(2001, typed["lines"]!.GetValue<int>());
        Expect.Equal("  const answer = 42;", typed["headLine"]!.GetValue<string>());

        // Shift and the arrows select backwards; undo takes the whole typing back (one history event), redo puts it back.
        JsonNode selected = MainFacts(lines, "selected");
        int[] range = Pair(selected["selection"]![0]!);
        Expect.Equal(3, range[0] - range[1]);
        Expect.Equal(2000, MainFacts(lines, "undo")["lines"]!.GetValue<int>());
        Expect.Equal(2001, MainFacts(lines, "redo")["lines"]!.GetValue<int>());

        // The search panel opens focused (its field takes the typing), finds the text and selects it.
        Expect.True(MainFacts(lines, "search open")["panel"]!.GetValue<bool>());
        JsonNode found = MainFacts(lines, "search found");
        Expect.Equal("item7", found["selected"]!.GetValue<string>());
        Expect.False(MainFacts(lines, "search closed")["panel"]!.GetValue<bool>());

        // Typing a word start opens the completion list; Enter takes the first entry.
        JsonNode open = MainFacts(lines, "completion open");
        Expect.Equal("active", open["completion"]!.GetValue<string>());
        Expect.Contains("function", open["options"]!.AsArray().Select(n => n!.GetValue<string>()));
        Expect.Null(MainFacts(lines, "completion picked")["completion"]);

        // Closing the panel keeps the editor where the find scrolled it; the wheel then scrolls 40 notches of 48 px.
        int kept = MainFacts(lines, "search closed")["scrollTop"]!.GetValue<int>();
        Expect.True(kept > 1000);
        JsonNode scrolled = MainFacts(lines, "scrolled");
        Expect.Equal(kept + 1920, scrolled["scrollTop"]!.GetValue<int>());
        Expect.True(Pair(scrolled["visible"]!)[0] > Pair(MainFacts(lines, "search closed")["visible"]!)[0]);
        Expect.Equal(Pair(scrolled["visible"]!)[0], Pair(MainFacts(lines, "caret placed")["visible"]!)[0]);
        Expect.Matches(@"(item\d+|total = a \+ b \* \d+)", MainFacts(lines, "caret placed")["headLine"]!.GetValue<string>());
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    private static async Task The_read_only_editor_takes_focus_but_not_typing(IAppDriver app)
    {
        string before = app.Document.GetElementById("readonly-editor")!.TextContent!;
        await app.ClickAtAsync(100, 390);
        await app.TypeAsync("zzz");
        Expect.Equal(before, app.Document.GetElementById("readonly-editor")!.TextContent);
        Expect.Equal(53, JsonNode.Parse(app.Evaluate("JSON.stringify(window.__facts().readOnly.length)"))!.GetValue<int>());
    }

    private static async Task An_editor_made_from_C_sharp_dispatches_transactions_and_reports_updates_to_a_delegate(IAppDriver app)
    {
        using var editor = await CSharpEditor.CreateAsync(app);
        Expect.Equal("first line\nsecond line", editor.Text);
        Expect.Equal(2, editor.View.State.Doc.Lines);

        await editor.InsertAsync(5, "!");
        Expect.Equal("first! line\nsecond line", editor.Text);
        await editor.SelectAsync(0, 5);
        Expect.Equal((0d, 5d), (editor.View.State.Selection.Main.From, editor.View.State.Selection.Main.To));

        // The update listener is a C# delegate CodeMirror calls with its ViewUpdate: one entry for each dispatch.
        Expect.Contains("doc length=23", editor.Updates);
        Expect.Contains("selection length=23", editor.Updates);

        // Typing into it with the window's input reaches the same state the C# code reads.
        await app.ClickAtAsync(200, 470);
        await app.TypeAsync("ab");
        Expect.Contains("ab", editor.Text);
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }
}
