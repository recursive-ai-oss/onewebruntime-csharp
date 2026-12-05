using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using SolidApp;
using SolidApp.Solid;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The Solid sample window, headless: a Solid 2 application from npm renders the page, and C# renders Solid components and owns a signal through the generated proxies.</summary>
public static class SolidCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("C_sharp_renders_a_component_with_props_receives_its_callback_and_disposes", C_sharp_renders_a_component_with_props_receives_its_callback_and_disposes),
        new("C_sharp_owns_a_signal_the_component_follows", C_sharp_owns_a_signal_the_component_follows),
        new("Solid_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM", Solid_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM),
        new("The_tour_drives_Solid_with_the_windows_input_and_the_page_ends_where_a_user_would_expect", The_tour_drives_Solid_with_the_windows_input_and_the_page_ends_where_a_user_would_expect),
    ];

    private static async Task C_sharp_renders_a_component_with_props_receives_its_callback_and_disposes(IAppDriver app)
    {
        Element container = app.Document.GetElementById("csharp-root")!;
        var changes = new List<double>();
        var props = new CounterProps { Label = "From C#", Start = 3, Step = 2, OnChange = changes.Add };

        Action dispose = SolidWebExports.Render(() => SolidWebExports.CreateComponent(AppModule.Counter, props), container);
        await app.SettleAsync();
        Expect.Equal("From C#3+2", container.TextContent);

        // A click with the window's own input reaches Solid's delegated listener, then the callback prop: a C# delegate.
        await app.ClickAsync(container.QuerySelector("#counter-inc")!);
        Expect.Equal([5d], changes);
        Expect.Equal("5", container.QuerySelector("#counter-value")!.TextContent);

        // The component is gone with its DOM once C# disposes the root.
        dispose();
        await app.SettleAsync();
        Expect.Null(container.FirstChild);

        // New props are a new render: the start value comes from C# again.
        props.Label = "Again";
        props.Start = 10;
        dispose = SolidWebExports.Render(() => SolidWebExports.CreateComponent(AppModule.Counter, props), container);
        await app.SettleAsync();
        Expect.Equal("Again10+2", container.TextContent);
        dispose();
    }

    private static async Task C_sharp_owns_a_signal_the_component_follows(IAppDriver app)
    {
        Element container = app.Document.GetElementById("csharp-root")!;
        (Func<double> count, Setter<double> setCount) = SolidExports.CreateSignal.Invoke<double>(1);
        Expect.Equal(1, count());

        Action dispose = SolidWebExports.Render(() => SolidWebExports.CreateComponent(AppModule.Readout, new ReadoutProps { Source = count }), container);
        await app.SettleAsync();
        Expect.Equal("1", container.QuerySelector("#readout")!.TextContent);

        // A write from C# updates the DOM when the batch flushes, as a write from script does.
        setCount.Invoke<double>(42);
        await app.SettleAsync();
        Expect.Equal("42", container.QuerySelector("#readout")!.TextContent);
        Expect.Equal(42, count());
        setCount.Invoke<double>(prev => prev + 1);
        await app.SettleAsync();
        Expect.Equal("43", container.QuerySelector("#readout")!.TextContent);
        dispose();
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static async Task Solid_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM(IAppDriver app)
    {
        JsonNode facts = app.Facts()!;
        string[] fromScript = [.. facts["todos"]!.AsArray().Select(t => t!["text"]!.GetValue<string>())];
        string[] fromCSharp = [.. app.Document.QuerySelectorAll("#todo-list li .text").Select(e => e.TextContent!)];
        Expect.Equal(["Write the sample", "Compare with Chrome", "Drive it from C#"], fromScript);
        Expect.Equal(fromScript, fromCSharp);
        Expect.Equal("2 open of 3", facts["count"]!.GetValue<string>());
        Expect.Equal(["Signals", "Memos", "Effects"], [.. facts["remote"]!["items"]!.AsArray().Select(e => e!.GetValue<string>())]);
    }

    private static async Task The_tour_drives_Solid_with_the_windows_input_and_the_page_ends_where_a_user_would_expect(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);

        // Controlled input and the keyed list.
        Expect.Equal("Ship it", Step(lines, "typed a todo")["input"]!["value"]!.GetValue<string>());
        JsonNode added = Step(lines, "Enter adds it");
        Expect.Equal("", added["input"]!["value"]!.GetValue<string>());
        Expect.Equal("todo-text", added["input"]!["focused"]!.GetValue<string>());
        Expect.Equal("3 open of 4", added["count"]!.GetValue<string>());
        Expect.Equal(["3", "4"], [.. Step(lines, "filtered to open")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);
        Expect.Equal(["2", "1", "3", "4"], [.. Step(lines, "moved the first down")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);

        // The form: validation from the values the handler holds, a select changed by an event, a textarea, submit, reset.
        Expect.Equal(["Name needs two characters", "Please agree"], [.. Step(lines, "submitted invalid")["form"]!["errors"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode filled = Step(lines, "filled the form")["form"]!;
        Expect.Equal("Ada", filled["name"]!.GetValue<string>());
        Expect.Equal("writer", filled["role"]!.GetValue<string>());
        Expect.True(filled["agree"]!.GetValue<bool>());
        Expect.Equal("Welcome Ada (writer)", Step(lines, "submitted")["form"]!["result"]!.GetValue<string>());
        Expect.Equal("", Step(lines, "reset")["form"]!["name"]!.GetValue<string>());
        Expect.Equal("Hi", Step(lines, "typed a bio")["form"]!["bio"]!.GetValue<string>());

        // Portal: rendered outside #root.
        JsonNode portal = Step(lines, "portal shown")["portal"]!;
        Expect.Equal("Rendered in a portal", portal["modal"]!.GetValue<string>());
        Expect.False(portal["inRoot"]!.GetValue<bool>());
        Expect.Null(Step(lines, "portal closed")["portal"]!["modal"]);

        // Switch, the non-keyed list, the resource behind Loading.
        Expect.Equal("Second view", Step(lines, "second view")["tab"]!["view"]!.GetValue<string>());
        Expect.Equal(["0:gamma", "1:beta", "2:alpha", "3:tag4"], [.. Step(lines, "tags changed")["tab"]!["tags"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode remote = Step(lines, "remote page 2")["remote"]!;
        Expect.Equal(["Stores", "Boundaries"], [.. remote["items"]!.AsArray().Select(e => e!.GetValue<string>())]);
        Expect.False(remote["fallback"]!.GetValue<bool>());

        // Error boundary, context, pointer events.
        JsonNode caught = Step(lines, "boundary caught");
        Expect.Equal("Something broke: boomTry again", caught["boundary"]!["fallback"]!.GetValue<string>());
        Expect.Contains("caught:boom", caught["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        Expect.Equal("Calm", Step(lines, "boundary reset")["boundary"]!["calm"]!.GetValue<string>());
        JsonNode last = Step(lines, "pointer and theme");
        Expect.Equal("pointer 1", last["pad"]!.GetValue<string>());
        Expect.Equal("dark", last["theme"]!["tools"]!.GetValue<string>());

        // Solid's development build reports misuse through the console; the page must not have triggered any of it.
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal) || l.Contains("REACTIVE", StringComparison.Ordinal));
    }
}
