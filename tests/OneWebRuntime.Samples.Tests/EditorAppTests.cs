using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using EditorApp;
using EditorApp.CodeMirror;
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

    private static JsonNode MainFacts(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!["main"]!;

    private static int[] Pair(JsonNode node) => [.. node.AsArray().Select(n => n!.GetValue<int>())];

    [Fact]
    public void The_tour_types_selects_undoes_searches_completes_scrolls_and_clicks_the_way_a_user_would()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        // Mounted: 2,000 lines, the first screenful drawn, a gutter, nothing focused.
        JsonNode mounted = MainFacts(lines, "mounted");
        Assert.Equal(2000, mounted["lines"]!.GetValue<int>());
        Assert.Equal(1, Pair(mounted["visible"]!)[0]);
        Assert.False(mounted["focused"]!.GetValue<bool>());
        Assert.Equal("function item1(a, b) {", mounted["headLine"]!.GetValue<string>());

        // A click puts the caret in the third line.
        JsonNode click = MainFacts(lines, "caret click");
        Assert.True(click["focused"]!.GetValue<bool>());
        Assert.StartsWith("  // line 3", click["headLine"]!.GetValue<string>());

        // The line typed key by key: a new line (auto-indented), then the characters the browser inserts into the editor's DOM and CodeMirror reads back.
        JsonNode typed = MainFacts(lines, "typed");
        Assert.Equal(2001, typed["lines"]!.GetValue<int>());
        Assert.Equal("  const answer = 42;", typed["headLine"]!.GetValue<string>());

        // Shift and the arrows select backwards; undo takes the whole typing back (one history event), redo puts it back.
        JsonNode selected = MainFacts(lines, "selected");
        int[] range = Pair(selected["selection"]![0]!);
        Assert.Equal(3, range[0] - range[1]);
        Assert.Equal(2000, MainFacts(lines, "undo")["lines"]!.GetValue<int>());
        Assert.Equal(2001, MainFacts(lines, "redo")["lines"]!.GetValue<int>());

        // The search panel opens focused (its field takes the typing), finds the text and selects it.
        Assert.True(MainFacts(lines, "search open")["panel"]!.GetValue<bool>());
        JsonNode found = MainFacts(lines, "search found");
        Assert.Equal("item7", found["selected"]!.GetValue<string>());
        Assert.False(MainFacts(lines, "search closed")["panel"]!.GetValue<bool>());

        // Typing a word start opens the completion list; Enter takes the first entry.
        JsonNode open = MainFacts(lines, "completion open");
        Assert.Equal("active", open["completion"]!.GetValue<string>());
        Assert.Contains("function", open["options"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Null(MainFacts(lines, "completion picked")["completion"]);

        // Closing the panel keeps the editor where the find scrolled it; the wheel then scrolls 40 notches of 48 px.
        int kept = MainFacts(lines, "search closed")["scrollTop"]!.GetValue<int>();
        Assert.True(kept > 1000);
        JsonNode scrolled = MainFacts(lines, "scrolled");
        Assert.Equal(kept + 1920, scrolled["scrollTop"]!.GetValue<int>());
        Assert.True(Pair(scrolled["visible"]!)[0] > Pair(MainFacts(lines, "search closed")["visible"]!)[0]);
        Assert.Equal(Pair(scrolled["visible"]!)[0], Pair(MainFacts(lines, "caret placed")["visible"]!)[0]);
        Assert.Matches(@"(item\d+|total = a \+ b \* \d+)", MainFacts(lines, "caret placed")["headLine"]!.GetValue<string>());
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }

    [Fact]
    public void The_read_only_editor_takes_focus_but_not_typing()
    {
        using var app = Start();
        string before = app.Web.Document.GetElementById("readonly-editor")!.TextContent!;
        app.ClickAt(100, 390);
        app.Type("zzz");
        Assert.Equal(before, app.Web.Document.GetElementById("readonly-editor")!.TextContent);
        Assert.Equal(53, JsonNode.Parse(app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("JSON.stringify(window.__facts().readOnly.length)")))!.GetValue<int>());
    }

    [Fact]
    public void An_editor_made_from_C_sharp_dispatches_transactions_and_reports_updates_to_a_delegate()
    {
        using var app = Start();
        using var editor = new CSharpEditor(app);
        Assert.Equal("first line\nsecond line", editor.Text);
        Assert.Equal(2, editor.View.State.Doc.Lines);

        editor.Insert(5, "!");
        Assert.Equal("first! line\nsecond line", editor.Text);
        editor.Select(0, 5);
        Assert.Equal((0d, 5d), (editor.View.State.Selection.Main.From, editor.View.State.Selection.Main.To));

        // The update listener is a C# delegate CodeMirror calls with its ViewUpdate: one entry for each dispatch.
        Assert.Contains("doc length=23", editor.Updates);
        Assert.Contains("selection length=23", editor.Updates);

        // Typing into it with the window's input reaches the same state the C# code reads.
        app.ClickAt(200, 470);
        app.Type("ab");
        Assert.Contains("ab", editor.Text);
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }
}
