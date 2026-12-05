using ReactApp;
using ReactApp.React;
using ReactApp.ReactDom;
using System.Collections.Generic;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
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
}
