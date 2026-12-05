using System.Text.Json.Nodes;
using JsComponents;
using RecursiveAI.OneWebRuntime.Proxies;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The sample window, headless: the elements come from the page's markup, C# drives them through their typed proxies, and script sees the same objects.</summary>
public sealed class JsComponentsTests
{
    private static JsComponentsApp Start()
    {
        var app = JsComponentsApp.Start(headless: true);
        app.Mount();
        return app;
    }

    private static JsonNode? Facts(JsComponentsApp app) =>
        JsonNode.Parse(app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("JSON.stringify(window.__facts())")));

    [Fact]
    public void The_Lit_component_renders_and_C_sharp_and_script_read_the_same_facts()
    {
        using var app = Start();
        app.Await(JsComponentsApp.Updated(app.Card));
        JsonObject fromCSharp = Tour.Describe(app);
        Assert.True(JsonNode.DeepEquals(fromCSharp, Facts(app)), fromCSharp.ToJsonString());
        Assert.Equal("Clicks", fromCSharp["card"]!["headingText"]!.GetValue<string>());
        Assert.Equal("0", fromCSharp["card"]!["value"]!.GetValue<string>());
    }

    [Fact]
    public void One_element_has_one_C_sharp_object_and_one_script_wrapper()
    {
        using var app = Start();
        var doc = app.Web.Document;
        Assert.Same(app.Card, doc.GetElementById("card"));
        Assert.Same(app.Card, doc.QuerySelector("owr-counter-card"));
        app.Web.RunScript("window.__same = (el) => el === document.getElementById('card'); window.__self = () => document.getElementById('card');");
        // C# -> script: the proxy is the wrapper script sees; script -> C#: the element it returns is the proxy.
        Assert.True(JsBridge.Invoke<bool>(app.Web.Window, "__same", [app.Card]));
        Assert.Same(app.Card, JsBridge.Invoke<RecursiveAI.OneWebRuntime.Dom.Element>(app.Web.Window, "__self", []));
    }

    [Fact]
    public void Properties_set_from_C_sharp_reach_the_component_and_its_events_come_back_as_C_sharp_events()
    {
        using var app = Start();
        app.Card.Count = 5;
        app.Await(JsComponentsApp.Updated(app.Card));
        Assert.Equal("5", Tour.Describe(app)["card"]!["value"]!.GetValue<string>());
        app.Click((RecursiveAI.OneWebRuntime.Dom.Element)app.Card.ShadowRoot!.QuerySelector("#inc")!);
        Assert.Equal(7, app.Card.Count);
        Assert.Contains("count-change 5->7", app.Shell.Log);
        Assert.Equal("count: 7", app.Web.Document.GetElementById("status")!.TextContent);
        Assert.Equal(17, app.Card.Increment(10));
    }

    [Fact]
    public void Typing_in_a_page_field_reaches_the_C_sharp_listener_and_the_component()
    {
        using var app = Start();
        app.Click(app.Web.Document.GetElementById("name")!);
        app.Type("Ada");
        app.Await(JsComponentsApp.Updated(app.Card));
        // The field is bound to state in the markup; the state flows on to the card's property.
        Assert.Equal("Ada", app.Shell.Typed);
        Assert.Equal("Ada", app.Card.Heading);
        Assert.Equal("Ada", Tour.Describe(app)["card"]!["headingText"]!.GetValue<string>());
    }

    [Fact]
    public void A_slot_filled_from_C_sharp_is_assigned_and_the_light_DOM_can_be_walked_and_edited()
    {
        using var app = Start();
        var doc = app.Web.Document;
        var title = doc.CreateElement("span", null);
        title.Slot = "title";
        title.TextContent = "From C#";
        app.Card.AppendChild(title);
        app.Await(JsComponentsApp.Updated(app.Card));
        Assert.Equal("From C#", ((RecursiveAI.OneWebRuntime.Html.HTMLSlotElement)app.Card.ShadowRoot!.QuerySelector("slot[name=title]")!).AssignedNodes()[0].TextContent);
        Assert.Equal(2u, app.Card.Children.Length);
        app.Tabs.RemoveChild(app.Tabs.QuerySelector("#tab-three")!);
        Assert.Equal(2u, app.Tabs.QuerySelectorAll("[role=tab]").Length);
    }

    [Fact]
    public void State_bound_in_markup_reaches_the_script_properties_with_their_script_values()
    {
        using var app = Start();
        app.Shell.Typed = "From state";
        app.Shell.Theme = JsComponents.OwrCards.CounterTheme.Dark;
        app.Settle();
        app.Await(JsComponentsApp.Updated(app.Card));
        // The enum member "Dark" arrives as the declaration's value "dark".
        Assert.Equal("dark", JsBridge.Get<string>(app.Card, "theme"));
        Assert.Equal(JsComponents.OwrCards.CounterTheme.Dark, app.Card.Theme);
        Assert.Equal("From state", app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate("document.getElementById('card').heading")));
        Assert.Equal(2, app.Card.Step);
    }

    [Fact]
    public void An_event_from_script_reaches_the_markups_C_sharp_handler()
    {
        using var app = Start();
        app.Web.RunScript("document.getElementById('card').increment(3);");
        app.Settle();
        Assert.Contains("count-change 0->3", app.Shell.Log);
        Assert.Equal("count: 3", app.Web.Document.GetElementById("status")!.TextContent);
    }

    [Fact]
    public void A_OneUI_component_is_a_custom_element_for_script()
    {
        using var app = Start();
        app.Web.RunScript("const g = document.createElement('owr-greeting'); g.id = 'greeting'; g.setAttribute('name', 'Ada'); document.getElementById('stage').append(g);");
        app.Settle();
        var greeting = (RecursiveAI.OneWebRuntime.OneApp.OneUiElement)app.Web.Document.GetElementById("greeting")!;
        Assert.IsType<JsComponents.Greeting>(greeting.Component);
        Assert.Equal("Hello, Ada!", greeting.ShadowRoot!.QuerySelector(".who")!.TextContent);
        // A change of the attribute reaches the component; removing the element unmounts it.
        app.Web.RunScript("document.getElementById('greeting').setAttribute('name', 'Grace');");
        app.Settle();
        Assert.Equal("Hello, Grace!", greeting.ShadowRoot!.QuerySelector(".who")!.TextContent);
        app.Web.RunScript("document.getElementById('greeting').remove();");
        app.Settle();
        Assert.Null(greeting.Component);
    }

    [Fact]
    public void The_whole_tour_runs()
    {
        using var app = Start();
        var lines = Tour.Run(app);
        Assert.Contains(Tour.RunGreeting(app), l => l.StartsWith("greeting clicked", System.StringComparison.Ordinal) && l.Contains("waved 1 times", System.StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("increment(10) returned 17", System.StringComparison.Ordinal));
    }
}
