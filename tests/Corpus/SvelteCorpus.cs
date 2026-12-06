using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneEcma;
using SvelteApp;
using SvelteApp.Svelte;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>
/// The Svelte sample window, headless: components compiled from <c>.svelte</c> files during the build run the page, and C# mounts a Svelte
/// component through the typed proxies generated from Svelte's own declarations.
/// </summary>
public static class SvelteCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("C_sharp_mounts_a_component_with_props_receives_its_callback_changes_a_prop_and_unmounts", C_sharp_mounts_a_component_with_props_receives_its_callback_changes_a_prop_and_unmounts),
        new("The_custom_element_made_from_a_svelte_file_is_a_typed_proxy_with_properties_events_and_methods", The_custom_element_made_from_a_svelte_file_is_a_typed_proxy_with_properties_events_and_methods),
        new("The_page_renders_from_fetched_data_and_C_sharp_reads_the_same_DOM", The_page_renders_from_fetched_data_and_C_sharp_reads_the_same_DOM),
        new("The_tour_drives_the_application_with_the_windows_input_and_the_page_ends_where_a_user_would_expect", The_tour_drives_the_application_with_the_windows_input_and_the_page_ends_where_a_user_would_expect),
    ];

    private static async Task C_sharp_mounts_a_component_with_props_receives_its_callback_changes_a_prop_and_unmounts(IAppDriver app)
    {
        Element container = app.Document.GetElementById("csharp-root")!;
        var changes = new List<double>();

        // Reactive props: a $state object made by the app's own rune module, which C# keeps and assigns to.
        CounterProps props = AppModule.CreateCounterProps(new CounterProps { Label = "From C#", Start = 3, Step = 2, Onchange = changes.Add });
        JsValue mounted = SvelteExports.Mount(AppModule.Counter, new MountOptions<CounterProps, JsValue> { Target = container, Props = props });
        await app.SettleAsync();
        Expect.Equal("From C# 3 +2", container.TextContent);

        // A click with the window's own input reaches Svelte's delegated listener, then the callback prop: a C# delegate.
        await app.ClickAsync(container.QuerySelector("#counter-inc")!);
        Expect.Equal([5d], changes);
        Expect.Equal("5", container.QuerySelector("#counter-value")!.TextContent);

        // A prop changed from C# reaches the mounted component without mounting again.
        props.Label = "Updated";
        props.Start = 10;
        await app.SettleAsync();
        Expect.Equal("Updated 10 +2", container.TextContent);
        await app.ClickAsync(container.QuerySelector("#counter-inc")!);
        Expect.Equal([5d, 12d], changes);

        await app.AwaitAsync(SvelteExports.Unmount(mounted));
        await app.SettleAsync();
        Expect.Equal("", container.TextContent);
        Expect.Null(container.FirstChild);
    }

    private static async Task The_custom_element_made_from_a_svelte_file_is_a_typed_proxy_with_properties_events_and_methods(IAppDriver app)
    {
        SvelteApp.SvelteComponents.CounterElement element = ((SvelteApp.Shell)app.Shell!).Counter.Proxy!;
        Expect.Same(app.Document.GetElementById("ce"), element);
        // The markup's attributes arrive as typed properties.
        Expect.Equal("Clicks", element.Label);
        Expect.Equal(2, element.Step);
        element.Count = 4;
        await app.SettleAsync();
        Expect.Equal("4", element.ShadowRoot!.QuerySelector("output")!.TextContent);
        await app.ClickAsync((Element)element.ShadowRoot!.QuerySelector("button")!);
        Expect.Equal(6, element.Count);
        // The event comes back as a C# event handler on the markup's element.
        Expect.Contains("count-change 6", ((SvelteApp.Shell)app.Shell!).Log);
        Expect.Equal("count: 6", app.Document.GetElementById("status")!.TextContent);
        element.Reset();
        await app.SettleAsync();
        Expect.Equal(0, element.Count);
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static async Task The_page_renders_from_fetched_data_and_C_sharp_reads_the_same_DOM(IAppDriver app)
    {
        JsonNode facts = app.Facts()!;
        string[] fromScript = [.. facts["todos"]!.AsArray().Select(t => t!["text"]!.GetValue<string>())];
        string[] fromCSharp = [.. app.Document.QuerySelectorAll("#todo-list li .text").Select(e => e.TextContent!)];
        Expect.Equal(["Write the sample", "Compare with Chrome", "Drive it from C#"], fromScript);
        Expect.Equal(fromScript, fromCSharp);
        Expect.Equal("2 open of 3", facts["count"]!.GetValue<string>());
        // The component's scoped styles were injected into the document by the compiled code.
        Expect.Contains(app.Document.QuerySelectorAll("style"), s => s.TextContent!.Contains("svelte-", StringComparison.Ordinal));
    }

    private static async Task The_tour_drives_the_application_with_the_windows_input_and_the_page_ends_where_a_user_would_expect(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);

        // bind:value on a text input and a keyed list.
        Expect.Equal("Ship it", Step(lines, "typed a todo")["input"]!["value"]!.GetValue<string>());
        JsonNode added = Step(lines, "Enter adds it");
        Expect.Equal("", added["input"]!["value"]!.GetValue<string>());
        Expect.Equal("todo-text", added["input"]!["focused"]!.GetValue<string>());
        Expect.Equal("3 open of 4", added["count"]!.GetValue<string>());
        Expect.Equal(["3", "4"], [.. Step(lines, "filtered to open")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);
        Expect.Equal(["2", "1", "3", "4"], [.. Step(lines, "moved the first down")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);

        // Form: bind:value on input, select and textarea, bind:checked, bind:group; validation; submit; reset.
        Expect.Equal(["Name needs two characters"], [.. Step(lines, "submitted invalid")["form"]!["errors"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode filled = Step(lines, "filled the form")["form"]!;
        Expect.Equal("Ada", filled["name"]!.GetValue<string>());
        Expect.Equal("writer", filled["role"]!.GetValue<string>());
        Expect.Equal("writer", filled["roleOptionSelected"]!.GetValue<string>());
        Expect.True(filled["agree"]!.GetValue<bool>());
        Expect.Equal(["regular"], [.. filled["level"]!.AsArray().Select(l => l!.GetValue<string>())]);
        Expect.Equal("Welcome Ada (writer, regular)", Step(lines, "submitted")["form"]!["result"]!.GetValue<string>());
        Expect.Equal("", Step(lines, "reset")["form"]!["name"]!.GetValue<string>());

        // A transition with snippets and context; {#await}; the error boundary; an action with a ResizeObserver.
        JsonNode panel = Step(lines, "panel shown")["panel"]!;
        Expect.True(panel["present"]!.GetValue<bool>());
        Expect.Equal("Panel", panel["title"]!.GetValue<string>());
        Expect.Equal("Fades in and out (light)", panel["body"]!.GetValue<string>());
        Expect.False(Step(lines, "panel hidden")["panel"]!["present"]!.GetValue<bool>());
        Expect.Equal("Looked up: Compare with Chrome", Step(lines, "lookup resolved")["lookup"]!["result"]!.GetValue<string>());
        JsonNode caught = Step(lines, "boundary caught");
        Expect.Equal("Something broke: boomTry again", caught["boundary"]!["fallback"]!.GetValue<string>());
        Expect.Contains("caught:boom", caught["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        Expect.Equal("Calm", Step(lines, "boundary reset")["boundary"]!["calm"]!.GetValue<string>());
        Expect.Equal("200x30", Step(lines, "measured")["measure"]!.GetValue<string>());

        // The custom element, <svelte:window>, pointer events and context.
        JsonNode element = Step(lines, "custom element clicked")["element"]!;
        Expect.Equal("2", element["count"]!.GetValue<string>());
        Expect.Equal("2", element["attr"]!.GetValue<string>());
        Expect.Contains("window:Escape", Step(lines, "escape")["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        JsonNode last = Step(lines, "pointer and theme");
        Expect.Equal("pointer 1", last["pad"]!.GetValue<string>());
        Expect.Equal("dark", last["theme"]!["tools"]!.GetValue<string>());

        // Nothing the page ran should have logged an error.
        Expect.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }
}
