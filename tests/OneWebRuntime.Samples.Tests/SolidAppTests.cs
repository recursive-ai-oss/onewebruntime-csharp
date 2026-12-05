using SolidApp;
using SolidApp.Solid;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Solid sample window, headless: a Solid 2 application from npm renders the page, and C# renders Solid components and owns a signal through the generated proxies.</summary>
public sealed class SolidAppTests
{
    private static SolidAppHost Start()
    {
        var app = SolidAppHost.Start(headless: true);
        app.Mount();
        return app;
    }

    [Fact]
    public void C_sharp_renders_a_component_with_props_receives_its_callback_and_disposes()
    {
        using var app = Start();
        Element container = app.Web.Document.GetElementById("csharp-root")!;
        var changes = new List<double>();
        var props = new CounterProps { Label = "From C#", Start = 3, Step = 2, OnChange = changes.Add };
        // Module exports are read outside script, where the module can be loaded on first use (the render callback below runs inside script).
        var counter = AppModule.Counter;

        Action dispose = SolidWebExports.Render(() => SolidWebExports.CreateComponent(counter, props), container);
        app.Settle();
        Assert.Equal("From C#3+2", container.TextContent);

        // A click with the window's own input reaches Solid's delegated listener, then the callback prop: a C# delegate.
        app.Click(container.QuerySelector("#counter-inc")!);
        Assert.Equal([5d], changes);
        Assert.Equal("5", container.QuerySelector("#counter-value")!.TextContent);

        // The component is gone with its DOM once C# disposes the root.
        dispose();
        app.Settle();
        Assert.Null(container.FirstChild);

        // New props are a new render: the start value comes from C# again.
        props.Label = "Again";
        props.Start = 10;
        dispose = SolidWebExports.Render(() => SolidWebExports.CreateComponent(counter, props), container);
        app.Settle();
        Assert.Equal("Again10+2", container.TextContent);
        dispose();
    }

    [Fact]
    public void C_sharp_owns_a_signal_the_component_follows()
    {
        using var app = Start();
        Element container = app.Web.Document.GetElementById("csharp-root")!;
        var readout = AppModule.Readout;
        (Func<double> count, Setter<double> setCount) = SolidExports.CreateSignal.Invoke<double>(1);
        Assert.Equal(1, count());

        Action dispose = SolidWebExports.Render(() => SolidWebExports.CreateComponent(readout, new ReadoutProps { Source = count }), container);
        app.Settle();
        Assert.Equal("1", container.QuerySelector("#readout")!.TextContent);

        // A write from C# updates the DOM when the batch flushes, as a write from script does.
        setCount.Invoke<double>(42);
        app.Settle();
        Assert.Equal("42", container.QuerySelector("#readout")!.TextContent);
        Assert.Equal(42, count());
        setCount.Invoke<double>(prev => prev + 1);
        app.Settle();
        Assert.Equal("43", container.QuerySelector("#readout")!.TextContent);
        dispose();
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    [Fact]
    public void Solid_renders_the_page_from_fetched_data_and_C_sharp_reads_the_same_DOM()
    {
        using var app = Start();
        JsonNode facts = app.Facts()!;
        string[] fromScript = [.. facts["todos"]!.AsArray().Select(t => t!["text"]!.GetValue<string>())];
        string[] fromCSharp = [.. app.Web.Document.QuerySelectorAll("#todo-list li .text").Select(e => e.TextContent!)];
        Assert.Equal(["Write the sample", "Compare with Chrome", "Drive it from C#"], fromScript);
        Assert.Equal(fromScript, fromCSharp);
        Assert.Equal("2 open of 3", facts["count"]!.GetValue<string>());
        Assert.Equal(["Signals", "Memos", "Effects"], [.. facts["remote"]!["items"]!.AsArray().Select(e => e!.GetValue<string>())]);
    }

    [Fact]
    public void The_tour_drives_Solid_with_the_windows_input_and_the_page_ends_where_a_user_would_expect()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        // Controlled input and the keyed list.
        Assert.Equal("Ship it", Step(lines, "typed a todo")["input"]!["value"]!.GetValue<string>());
        JsonNode added = Step(lines, "Enter adds it");
        Assert.Equal("", added["input"]!["value"]!.GetValue<string>());
        Assert.Equal("todo-text", added["input"]!["focused"]!.GetValue<string>());
        Assert.Equal("3 open of 4", added["count"]!.GetValue<string>());
        Assert.Equal(["3", "4"], [.. Step(lines, "filtered to open")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);
        Assert.Equal(["2", "1", "3", "4"], [.. Step(lines, "moved the first down")["todos"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())]);

        // The form: validation from the values the handler holds, a select changed by an event, a textarea, submit, reset.
        Assert.Equal(["Name needs two characters", "Please agree"], [.. Step(lines, "submitted invalid")["form"]!["errors"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode filled = Step(lines, "filled the form")["form"]!;
        Assert.Equal("Ada", filled["name"]!.GetValue<string>());
        Assert.Equal("writer", filled["role"]!.GetValue<string>());
        Assert.True(filled["agree"]!.GetValue<bool>());
        Assert.Equal("Welcome Ada (writer)", Step(lines, "submitted")["form"]!["result"]!.GetValue<string>());
        Assert.Equal("", Step(lines, "reset")["form"]!["name"]!.GetValue<string>());
        Assert.Equal("Hi", Step(lines, "typed a bio")["form"]!["bio"]!.GetValue<string>());

        // Portal: rendered outside #root.
        JsonNode portal = Step(lines, "portal shown")["portal"]!;
        Assert.Equal("Rendered in a portal", portal["modal"]!.GetValue<string>());
        Assert.False(portal["inRoot"]!.GetValue<bool>());
        Assert.Null(Step(lines, "portal closed")["portal"]!["modal"]);

        // Switch, the non-keyed list, the resource behind Loading.
        Assert.Equal("Second view", Step(lines, "second view")["tab"]!["view"]!.GetValue<string>());
        Assert.Equal(["0:gamma", "1:beta", "2:alpha", "3:tag4"], [.. Step(lines, "tags changed")["tab"]!["tags"]!.AsArray().Select(e => e!.GetValue<string>())]);
        JsonNode remote = Step(lines, "remote page 2")["remote"]!;
        Assert.Equal(["Stores", "Boundaries"], [.. remote["items"]!.AsArray().Select(e => e!.GetValue<string>())]);
        Assert.False(remote["fallback"]!.GetValue<bool>());

        // Error boundary, context, pointer events.
        JsonNode caught = Step(lines, "boundary caught");
        Assert.Equal("Something broke: boomTry again", caught["boundary"]!["fallback"]!.GetValue<string>());
        Assert.Contains("caught:boom", caught["events"]!.AsArray().Select(e => e!.GetValue<string>()));
        Assert.Equal("Calm", Step(lines, "boundary reset")["boundary"]!["calm"]!.GetValue<string>());
        JsonNode last = Step(lines, "pointer and theme");
        Assert.Equal("pointer 1", last["pad"]!.GetValue<string>());
        Assert.Equal("dark", last["theme"]!["tools"]!.GetValue<string>());

        // Solid's development build reports misuse through the console; the page must not have triggered any of it.
        Assert.DoesNotContain(app.Log, l => l.StartsWith("console.error", StringComparison.Ordinal) || l.Contains("REACTIVE", StringComparison.Ordinal));
    }
}
