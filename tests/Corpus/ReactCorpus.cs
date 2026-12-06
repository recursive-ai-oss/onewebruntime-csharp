using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using ReactApp;
using ReactApp.React;
using ReactApp.ReactDom;
using System;
using System.Collections.Generic;
using System.Linq;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

using System.Text.Json.Nodes;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The React sample window, headless: React from npm renders the page, and C# renders React components through the generated proxies.</summary>
public static class ReactCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("C_sharp_creates_a_root_renders_a_component_with_props_receives_its_callback_updates_the_props_and_unmounts", C_sharp_creates_a_root_renders_a_component_with_props_receives_its_callback_updates_the_props_and_unmounts),
        new("React_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM", React_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM),
        new("The_tour_drives_React_with_the_windows_input_and_the_page_ends_where_a_user_would_expect", The_tour_drives_React_with_the_windows_input_and_the_page_ends_where_a_user_would_expect, AllowedPageError: "Error: boom"),
    ];

    private static async Task C_sharp_creates_a_root_renders_a_component_with_props_receives_its_callback_updates_the_props_and_unmounts(IAppDriver app)
    {
        Element container = app.Document.GetElementById("csharp-root")!;
        var changes = new List<double>();

        Root root = ReactDomExports.CreateRoot(container);
        var props = new CounterProps { Label = "From C#", Start = 3, Step = 2, OnChange = changes.Add };
        root.Render(ReactExports.CreateElement(AppModule.Counter, props));
        await app.SettleAsync();
        Expect.Equal("From C#3+2", container.TextContent);

        // A click with the window's own input reaches React's delegated listener, then the callback prop: a C# delegate.
        await app.ClickAsync(container.QuerySelector("#counter-inc")!);
        Expect.Equal([5d], changes);
        Expect.Equal("5", container.QuerySelector("#counter-value")!.TextContent);

        // New props from C#: a new label and a new start value, which the component resets to.
        props.Label = "Updated";
        props.Start = 10;
        root.Render(ReactExports.CreateElement(AppModule.Counter, props));
        await app.SettleAsync();
        Expect.Equal("Updated10+2", container.TextContent);
        await app.ClickAsync(container.QuerySelector("#counter-inc")!);
        Expect.Equal([5d, 12d], changes);

        root.Unmount();
        await app.SettleAsync();
        Expect.Equal("", container.TextContent);
        Expect.Null(container.FirstChild);
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static async Task React_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM(IAppDriver app)
    {
        JsonNode facts = app.Facts()!;
        string[] fromScript = [.. facts["todos"]!.AsArray().Select(t => t!["text"]!.GetValue<string>())];
        string[] fromCSharp = [.. app.Document.QuerySelectorAll("#todo-list li .text").Select(e => e.TextContent!)];
        Expect.Equal(["Write the sample", "Compare with Chrome", "Drive it from C#"], fromScript);
        Expect.Equal(fromScript, fromCSharp);
        Expect.Equal("2 open of 3", facts["count"]!.GetValue<string>());
    }

    private static async Task The_tour_drives_React_with_the_windows_input_and_the_page_ends_where_a_user_would_expect(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);

        // Controlled input and keyed list.
        Expect.Equal("Ship it", Step(lines, "typed a todo")["input"]!["value"]!.GetValue<string>());
        JsonNode added = Step(lines, "Enter adds it");
        Expect.Equal("", added["input"]!["value"]!.GetValue<string>());
        Expect.Equal("todo-text", added["input"]!["focused"]!.GetValue<string>());
        Expect.Equal("3 open of 4", added["count"]!.GetValue<string>());
        Expect.Equal(["3", "4"], [.. Step(lines, "filtered to open")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);
        Expect.Equal(["2", "1", "3", "4"], [.. Step(lines, "moved the first down")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);

        // Form: validation, a select changed by a dispatched event, submit, reset.
        Expect.Equal(["Name needs two characters"], [.. Step(lines, "submitted invalid")["form"]!["errors"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode filled = Step(lines, "filled the form")["form"]!;
        Expect.Equal("Ada", filled["name"]!.GetValue<string>());
        Expect.Equal("writer", filled["role"]!.GetValue<string>());
        Expect.True(filled["agree"]!.GetValue<bool>());
        Expect.Equal("Welcome Ada (writer)", Step(lines, "submitted")["form"]!["result"]!.GetValue<string>());
        Expect.Equal("", Step(lines, "reset")["form"]!["name"]!.GetValue<string>());

        // Portal: rendered outside #root.
        JsonNode portal = Step(lines, "portal shown")["portal"]!;
        Expect.Equal("Rendered in a portal", portal["modal"]!.GetValue<string>());
        Expect.False(portal["inRoot"]!.GetValue<bool>());
        Expect.Null(Step(lines, "portal closed")["portal"]!["modal"]);

        // Transition with Suspense and a lazy module; error boundary; resize observer; pointer and context.
        Expect.Equal("Lazy", Step(lines, "lazy panel loaded")["lazy"]!["panel"]!.GetValue<string>());
        JsonNode caught = Step(lines, "boundary caught");
        Expect.Equal("Something broke: boomTry again", caught["boundary"]!["fallback"]!.GetValue<string>());
        Expect.Contains("caught:boom", caught["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        Expect.Equal("Calm", Step(lines, "boundary reset")["boundary"]!["calm"]!.GetValue<string>());
        Expect.Equal("200x30", Step(lines, "measured")["measure"]!.GetValue<string>());
        JsonNode last = Step(lines, "pointer and theme");
        Expect.Equal("pointer 1", last["pad"]!.GetValue<string>());
        Expect.Equal("dark", last["theme"]!["tools"]!.GetValue<string>());

        // React's development build warns through the console; nothing but the boundary's own report should be an error.
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error: Warning", StringComparison.Ordinal));
    }
}
