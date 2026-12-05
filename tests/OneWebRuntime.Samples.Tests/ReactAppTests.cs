using ReactApp;
using ReactApp.React;
using ReactApp.ReactDom;
using System;
using System.Collections.Generic;
using System.Linq;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

using System.Text.Json.Nodes;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The React sample window, headless: React from npm renders the page, and C# renders React components through the generated proxies.</summary>
public sealed class ReactAppTests
{
    private static ReactAppHost Start()
    {
        var app = ReactAppHost.Start(headless: true);
        app.Mount();
        return app;
    }

    [Fact]
    public void C_sharp_creates_a_root_renders_a_component_with_props_receives_its_callback_updates_the_props_and_unmounts()
    {
        using var app = Start();
        Element container = app.Web.Document.GetElementById("csharp-root")!;
        var changes = new List<double>();

        Root root = ReactDomExports.CreateRoot(container);
        var props = new CounterProps { Label = "From C#", Start = 3, Step = 2, OnChange = changes.Add };
        root.Render(ReactExports.CreateElement(AppModule.Counter, props));
        app.Settle();
        Assert.Equal("From C#3+2", container.TextContent);

        // A click with the window's own input reaches React's delegated listener, then the callback prop: a C# delegate.
        app.Click(container.QuerySelector("#counter-inc")!);
        Assert.Equal([5d], changes);
        Assert.Equal("5", container.QuerySelector("#counter-value")!.TextContent);

        // New props from C#: a new label and a new start value, which the component resets to.
        props.Label = "Updated";
        props.Start = 10;
        root.Render(ReactExports.CreateElement(AppModule.Counter, props));
        app.Settle();
        Assert.Equal("Updated10+2", container.TextContent);
        app.Click(container.QuerySelector("#counter-inc")!);
        Assert.Equal([5d, 12d], changes);

        root.Unmount();
        app.Settle();
        Assert.Equal("", container.TextContent);
        Assert.Null(container.FirstChild);
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    [Fact]
    public void React_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM()
    {
        using var app = Start();
        JsonNode facts = app.Facts()!;
        string[] fromScript = [.. facts["todos"]!.AsArray().Select(t => t!["text"]!.GetValue<string>())];
        string[] fromCSharp = [.. app.Web.Document.QuerySelectorAll("#todo-list li .text").Select(e => e.TextContent!)];
        Assert.Equal(["Write the sample", "Compare with Chrome", "Drive it from C#"], fromScript);
        Assert.Equal(fromScript, fromCSharp);
        Assert.Equal("2 open of 3", facts["count"]!.GetValue<string>());
    }

    [Fact]
    public void The_tour_drives_React_with_the_windows_input_and_the_page_ends_where_a_user_would_expect()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        // Controlled input and keyed list.
        Assert.Equal("Ship it", Step(lines, "typed a todo")["input"]!["value"]!.GetValue<string>());
        JsonNode added = Step(lines, "Enter adds it");
        Assert.Equal("", added["input"]!["value"]!.GetValue<string>());
        Assert.Equal("todo-text", added["input"]!["focused"]!.GetValue<string>());
        Assert.Equal("3 open of 4", added["count"]!.GetValue<string>());
        Assert.Equal(["3", "4"], [.. Step(lines, "filtered to open")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);
        Assert.Equal(["2", "1", "3", "4"], [.. Step(lines, "moved the first down")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);

        // Form: validation, a select changed by a dispatched event, submit, reset.
        Assert.Equal(["Name needs two characters"], [.. Step(lines, "submitted invalid")["form"]!["errors"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode filled = Step(lines, "filled the form")["form"]!;
        Assert.Equal("Ada", filled["name"]!.GetValue<string>());
        Assert.Equal("writer", filled["role"]!.GetValue<string>());
        Assert.True(filled["agree"]!.GetValue<bool>());
        Assert.Equal("Welcome Ada (writer)", Step(lines, "submitted")["form"]!["result"]!.GetValue<string>());
        Assert.Equal("", Step(lines, "reset")["form"]!["name"]!.GetValue<string>());

        // Portal: rendered outside #root.
        JsonNode portal = Step(lines, "portal shown")["portal"]!;
        Assert.Equal("Rendered in a portal", portal["modal"]!.GetValue<string>());
        Assert.False(portal["inRoot"]!.GetValue<bool>());
        Assert.Null(Step(lines, "portal closed")["portal"]!["modal"]);

        // Transition with Suspense and a lazy module; error boundary; resize observer; pointer and context.
        Assert.Equal("Lazy", Step(lines, "lazy panel loaded")["lazy"]!["panel"]!.GetValue<string>());
        JsonNode caught = Step(lines, "boundary caught");
        Assert.Equal("Something broke: boomTry again", caught["boundary"]!["fallback"]!.GetValue<string>());
        Assert.Contains("caught:boom", caught["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        Assert.Equal("Calm", Step(lines, "boundary reset")["boundary"]!["calm"]!.GetValue<string>());
        Assert.Equal("200x30", Step(lines, "measured")["measure"]!.GetValue<string>());
        JsonNode last = Step(lines, "pointer and theme");
        Assert.Equal("pointer 1", last["pad"]!.GetValue<string>());
        Assert.Equal("dark", last["theme"]!["tools"]!.GetValue<string>());

        // React's development build warns through the console; nothing but the boundary's own report should be an error.
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error: Warning", StringComparison.Ordinal));
    }
}
