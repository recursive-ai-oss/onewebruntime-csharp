using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RecursiveAI.OneEcma;
using SvelteApp;
using SvelteApp.Svelte;
using Xunit;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>
/// The Svelte sample window, headless: components compiled from <c>.svelte</c> files during the build run the page, and C# mounts a Svelte
/// component through the typed proxies generated from Svelte's own declarations.
/// </summary>
public sealed class SvelteAppTests
{
    private static SvelteAppHost Start()
    {
        var app = SvelteAppHost.Start(headless: true);
        app.Mount();
        return app;
    }

    [Fact]
    public void C_sharp_mounts_a_component_with_props_receives_its_callback_changes_a_prop_and_unmounts()
    {
        using var app = Start();
        Element container = app.Web.Document.GetElementById("csharp-root")!;
        var changes = new List<double>();

        // Reactive props: a $state object made by the app's own rune module, which C# keeps and assigns to.
        CounterProps props = AppModule.CreateCounterProps(new CounterProps { Label = "From C#", Start = 3, Step = 2, Onchange = changes.Add });
        JsValue mounted = SvelteExports.Mount(AppModule.Counter, new MountOptions<CounterProps, JsValue> { Target = container, Props = props });
        app.Settle();
        Assert.Equal("From C# 3 +2", container.TextContent);

        // A click with the window's own input reaches Svelte's delegated listener, then the callback prop: a C# delegate.
        app.Click(container.QuerySelector("#counter-inc")!);
        Assert.Equal([5d], changes);
        Assert.Equal("5", container.QuerySelector("#counter-value")!.TextContent);

        // A prop changed from C# reaches the mounted component without mounting again.
        props.Label = "Updated";
        props.Start = 10;
        app.Settle();
        Assert.Equal("Updated 10 +2", container.TextContent);
        app.Click(container.QuerySelector("#counter-inc")!);
        Assert.Equal([5d, 12d], changes);

        app.Await(SvelteExports.Unmount(mounted));
        app.Settle();
        Assert.Equal("", container.TextContent);
        Assert.Null(container.FirstChild);
    }

    [Fact]
    public void The_custom_element_made_from_a_svelte_file_is_a_typed_proxy_with_properties_events_and_methods()
    {
        using var app = Start();
        SvelteApp.SvelteComponents.CounterElement element = app.Shell.Counter.Proxy!;
        Assert.Same(app.Web.Document.GetElementById("ce"), element);
        // The markup's attributes arrive as typed properties.
        Assert.Equal("Clicks", element.Label);
        Assert.Equal(2, element.Step);
        element.Count = 4;
        app.Settle();
        Assert.Equal("4", element.ShadowRoot!.QuerySelector("output")!.TextContent);
        app.Click((Element)element.ShadowRoot!.QuerySelector("button")!);
        Assert.Equal(6, element.Count);
        // The event comes back as a C# event handler on the markup's element.
        Assert.Contains("count-change 6", app.Shell.Log);
        Assert.Equal("count: 6", app.Web.Document.GetElementById("status")!.TextContent);
        element.Reset();
        app.Settle();
        Assert.Equal(0, element.Count);
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    [Fact]
    public void The_page_renders_from_fetched_data_and_C_sharp_reads_the_same_DOM()
    {
        using var app = Start();
        JsonNode facts = app.Facts()!;
        string[] fromScript = [.. facts["todos"]!.AsArray().Select(t => t!["text"]!.GetValue<string>())];
        string[] fromCSharp = [.. app.Web.Document.QuerySelectorAll("#todo-list li .text").Select(e => e.TextContent!)];
        Assert.Equal(["Write the sample", "Compare with Chrome", "Drive it from C#"], fromScript);
        Assert.Equal(fromScript, fromCSharp);
        Assert.Equal("2 open of 3", facts["count"]!.GetValue<string>());
        // The component's scoped styles were injected into the document by the compiled code.
        Assert.Contains(app.Web.Document.QuerySelectorAll("style"), s => s.TextContent!.Contains("svelte-", StringComparison.Ordinal));
    }

    [Fact]
    public void The_tour_drives_the_application_with_the_windows_input_and_the_page_ends_where_a_user_would_expect()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        // bind:value on a text input and a keyed list.
        Assert.Equal("Ship it", Step(lines, "typed a todo")["input"]!["value"]!.GetValue<string>());
        JsonNode added = Step(lines, "Enter adds it");
        Assert.Equal("", added["input"]!["value"]!.GetValue<string>());
        Assert.Equal("todo-text", added["input"]!["focused"]!.GetValue<string>());
        Assert.Equal("3 open of 4", added["count"]!.GetValue<string>());
        Assert.Equal(["3", "4"], [.. Step(lines, "filtered to open")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);
        Assert.Equal(["2", "1", "3", "4"], [.. Step(lines, "moved the first down")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);

        // Form: bind:value on input, select and textarea, bind:checked, bind:group; validation; submit; reset.
        Assert.Equal(["Name needs two characters"], [.. Step(lines, "submitted invalid")["form"]!["errors"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode filled = Step(lines, "filled the form")["form"]!;
        Assert.Equal("Ada", filled["name"]!.GetValue<string>());
        Assert.Equal("writer", filled["role"]!.GetValue<string>());
        Assert.Equal("writer", filled["roleOptionSelected"]!.GetValue<string>());
        Assert.True(filled["agree"]!.GetValue<bool>());
        Assert.Equal(["regular"], [.. filled["level"]!.AsArray().Select(l => l!.GetValue<string>())]);
        Assert.Equal("Welcome Ada (writer, regular)", Step(lines, "submitted")["form"]!["result"]!.GetValue<string>());
        Assert.Equal("", Step(lines, "reset")["form"]!["name"]!.GetValue<string>());

        // A transition with snippets and context; {#await}; the error boundary; an action with a ResizeObserver.
        JsonNode panel = Step(lines, "panel shown")["panel"]!;
        Assert.True(panel["present"]!.GetValue<bool>());
        Assert.Equal("Panel", panel["title"]!.GetValue<string>());
        Assert.Equal("Fades in and out (light)", panel["body"]!.GetValue<string>());
        Assert.False(Step(lines, "panel hidden")["panel"]!["present"]!.GetValue<bool>());
        Assert.Equal("Looked up: Compare with Chrome", Step(lines, "lookup resolved")["lookup"]!["result"]!.GetValue<string>());
        JsonNode caught = Step(lines, "boundary caught");
        Assert.Equal("Something broke: boomTry again", caught["boundary"]!["fallback"]!.GetValue<string>());
        Assert.Contains("caught:boom", caught["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        Assert.Equal("Calm", Step(lines, "boundary reset")["boundary"]!["calm"]!.GetValue<string>());
        Assert.Equal("200x30", Step(lines, "measured")["measure"]!.GetValue<string>());

        // The custom element, <svelte:window>, pointer events and context.
        JsonNode element = Step(lines, "custom element clicked")["element"]!;
        Assert.Equal("2", element["count"]!.GetValue<string>());
        Assert.Equal("2", element["attr"]!.GetValue<string>());
        Assert.Contains("window:Escape", Step(lines, "escape")["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        JsonNode last = Step(lines, "pointer and theme");
        Assert.Equal("pointer 1", last["pad"]!.GetValue<string>());
        Assert.Equal("dark", last["theme"]!["tools"]!.GetValue<string>());

        // Nothing the page ran should have logged an error.
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal));
    }
}
