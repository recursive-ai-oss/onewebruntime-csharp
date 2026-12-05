using System.Text.Json.Nodes;
using OnePlatform;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace JsComponents;

/// <summary>A scripted walk through everything the window offers, driven from C# through the generated proxies and the DOM.</summary>
public static class Tour
{
    /// <summary>
    /// What C# sees of the two elements and the page, shaped like <c>window.__facts()</c> (js/facts.js) so a test can compare the two languages'
    /// views of the same tree member by member.
    /// </summary>
    /// <param name="app">A mounted app.</param>
    public static JsonObject Describe(JsComponentsApp app)
    {
        var card = app.Card;
        var tabs = app.Tabs;
        ShadowRoot? cardShadow = card.ShadowRoot;
        ShadowRoot? tabShadow = tabs.ShadowRoot;
        var light = new JsonArray();
        for (uint i = 0; i < card.Children.Length; i++)
        {
            Element c = card.Children[i]!;
            light.Add((JsonNode?)JsonValue.Create(c.LocalName + (c.Id.Length > 0 ? "#" + c.Id : "") + (c.Slot.Length > 0 ? "[slot=" + c.Slot + "]" : "")));
        }
        var selected = new JsonArray();
        foreach (Element tab in All(tabs.QuerySelectorAll, "[role=\"tab\"]"))
        {
            selected.Add((JsonNode?)JsonValue.Create(tab.GetAttribute("aria-selected")));
        }
        var hidden = new JsonArray();
        foreach (Element panel in All(tabs.QuerySelectorAll, "[role=\"tabpanel\"]"))
        {
            hidden.Add((JsonNode?)JsonValue.Create(panel.HasAttribute("hidden")));
        }
        JsonNode? slots = null;
        if (tabShadow is not null)
        {
            var list = new JsonArray();
            foreach (Element s in All(tabShadow.QuerySelectorAll, "slot"))
            {
                var slot = (HTMLSlotElement)s;
                list.Add((JsonNode?)JsonValue.Create(slot.Name + ":" + slot.AssignedNodes().Count));
            }
            slots = list;
        }
        JsonNode? greeting = null;
        if (app.Web.Document.GetElementById("greeting") is { } g && g.ShadowRoot is { } gs)
        {
            greeting = new JsonObject
            {
                ["who"] = gs.QuerySelector(".who")?.TextContent,
                ["count"] = gs.QuerySelector(".count")?.TextContent,
            };
        }
        return new JsonObject
        {
            ["card"] = new JsonObject
            {
                ["count"] = card.Count,
                ["step"] = card.Step,
                ["heading"] = card.Heading,
                ["theme"] = card.Theme.ToString().ToLowerInvariant(),
                ["countAttribute"] = card.GetAttribute("count"),
                ["value"] = cardShadow?.QuerySelector(".value")?.TextContent,
                ["headingText"] = cardShadow?.QuerySelector("header")?.TextContent?.Trim(),
                ["light"] = light,
            },
            ["tabs"] = new JsonObject
            {
                ["selected"] = tabs.SelectedTabIndex,
                ["activeTab"] = ActiveTabId(tabs),
                ["selectedAttributes"] = selected,
                ["hidden"] = hidden,
                ["shadow"] = slots,
            },
            ["greeting"] = greeting,
            ["status"] = app.Web.Document.GetElementById("status")!.TextContent,
            ["name"] = ((HTMLInputElement)app.Web.Document.GetElementById("name")!).Value,
        };
    }

    private static string? ActiveTabId(TabContainer.TabContainerElement tabs)
    {
        // activeTab is typed as the package declares it; the element itself is the platform object behind the script value.
        var value = tabs.ActiveTab;
        return RecursiveAI.OneWebRuntime.Hosting.WebRealm.TryUnwrap<Element>(value, out Element? e) ? e.Id : null;
    }

    private static IEnumerable<Element> All(Func<string, NodeList> query, string selector)
    {
        NodeList list = query(selector);
        for (uint i = 0; i < list.Length; i++)
        {
            yield return (Element)list[i]!;
        }
    }

    /// <summary>Runs the tour of the two npm elements and returns what it saw, one line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    public static IReadOnlyList<string> Run(JsComponentsApp app)
    {
        var seen = new List<string>();
        void Note(string step) => seen.Add(step + ": " + Describe(app).ToJsonString());
        Document doc = app.Web.Document;
        Note("mounted");

        // Properties, set from C# on the Lit element; its update runs before the awaited task completes.
        app.Card.Count = 5;
        app.Await(JsComponentsApp.Updated(app.Card));
        Note("count set from C#");

        // The window's own input: a click on the button inside the Lit element's shadow root.
        app.Click((Element)app.Card.ShadowRoot!.QuerySelector("#inc")!);
        Note("clicked +step");
        seen.Add("increment(10) returned " + app.Card.Increment(10));

        // The vanilla element: a click on its second tab, then the keyboard.
        app.Click(doc.GetElementById("tab-two")!);
        Note("clicked second tab");
        app.Press(Key.ArrowRight);
        Note("ArrowRight");

        // Typing into the page's text field: the markup binds it to state, and the state to the card's heading property.
        app.Click(doc.GetElementById("name")!);
        app.Type("Ada");
        app.Await(JsComponentsApp.Updated(app.Card));
        Note("typed");

        // Slots: fill the named one from C#, then read back what the shadow tree's slots hold.
        Element title = doc.CreateElement("span", null);
        title.Slot = "title";
        title.TextContent = "From C#";
        app.Card.AppendChild(title);
        app.Await(JsComponentsApp.Updated(app.Card));
        Note("title slot filled");

        // Walk and edit the tab container's light DOM: a fourth tab and its panel.
        Element tab = doc.CreateElement("button", null);
        tab.Id = "tab-four";
        tab.SetAttribute("type", "button");
        tab.SetAttribute("role", "tab");
        tab.SetAttribute("tabindex", "-1");
        tab.TextContent = "Extra";
        Element panel = doc.CreateElement("div", null);
        panel.SetAttribute("role", "tabpanel");
        panel.SetAttribute("aria-labelledby", "tab-four");
        panel.SetAttribute("hidden", "");
        panel.TextContent = "Fourth panel";
        app.Tabs.InsertBefore(tab, app.Tabs.QuerySelector("[role=tabpanel]"));
        app.Tabs.AppendChild(panel);
        app.Settle();
        app.Tabs.SelectTab(3, new TabContainer.TabContainerElementSelectTabOptions { Focus = false });
        Note("light DOM edited");
        return seen;
    }

    /// <summary>Uses a OneUI component from script as a custom element and returns what it saw, one line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    public static IReadOnlyList<string> RunGreeting(JsComponentsApp app)
    {
        var seen = new List<string>();
        void Note(string step) => seen.Add(step + ": " + Describe(app).ToJsonString());
        // Script makes the element, the attribute reaches the component, and a click reaches its handler.
        app.Web.RunScript("const g = document.createElement('owr-greeting'); g.id = 'greeting'; g.setAttribute('name', 'script'); document.getElementById('stage').append(g);", "tour.js");
        app.Settle();
        Note("greeting made by script");
        app.Click((Element)app.Web.Document.GetElementById("greeting")!.ShadowRoot!.QuerySelector(".wave")!);
        Note("greeting clicked");
        return seen;
    }
}
