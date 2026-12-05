using RouterApp;
using RouterApp.Router;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The router sample window, headless: react-router from npm runs a data router over the window's history, and C# drives the same router through its generated proxy.</summary>
public sealed class RouterAppTests
{
    private static RouterAppHost Start()
    {
        var app = RouterAppHost.Start(headless: true);
        app.Mount();
        return app;
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static string Loc(IReadOnlyList<string> lines, string label) => Step(lines, label)["loc"]!.GetValue<string>();

    [Fact]
    public void C_sharp_navigates_reads_the_location_and_params_and_hears_every_state_change_through_the_proxy()
    {
        using var app = Start();
        var seen = new List<string>();
        app.RouterChanged += state => seen.Add(state.Navigation.State + " " + state.Location.Pathname);

        app.Await(RouterAppHost.Router.Navigate("/users/2"));
        app.WaitIdle();
        RouterState state = RouterAppHost.Router.State;
        Assert.Equal("/users/2", state.Location.Pathname);
        Assert.Equal("PUSH", state.HistoryAction);
        Assert.Equal("idle", state.Navigation.State);
        Assert.Equal("2", state.Matches[^1].Params["id"]);
        Assert.Equal("Grace", app.Web.Document.QuerySelector("#user h3")!.TextContent);
        Assert.Contains("loading /", seen);
        Assert.Equal("idle /users/2", seen[^1]);

        // Query and fragment arrive in the location; replacing does not add an entry.
        int length = app.Facts()!["historyLength"]!.GetValue<int>();
        app.Await(RouterAppHost.Router.Navigate("/search?q=li#top", new NavigateOptions { Replace = true }));
        app.WaitIdle();
        Location location = RouterAppHost.Router.State.Location;
        Assert.Equal(("/search", "?q=li", "#top"), (location.Pathname, location.Search, location.Hash));
        Assert.Equal(length, app.Facts()!["historyLength"]!.GetValue<int>());
        Assert.Equal(["Linus"], app.Web.Document.QuerySelectorAll("#found li").Select(e => e.TextContent!));

        // A delta moves through the history like the back button.
        app.Await(RouterAppHost.Router.Navigate(-1));
        app.WaitIdle();
        Assert.Equal("/", RouterAppHost.Router.State.Location.Pathname);
        Assert.Equal("POP", RouterAppHost.Router.State.HistoryAction);
    }

    [Fact]
    public void The_tour_drives_the_router_with_the_windows_input_and_the_history_and_location_follow()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        Assert.Equal("/users/1", Loc(lines, "user 1"));
        Assert.Equal("id=1", Step(lines, "user 1")["user"]!["param"]!.GetValue<string>());
        Assert.Equal("Name is required", Step(lines, "saved without a name")["form"]!["error"]!.GetValue<string>());
        Assert.Equal("/users/new", Loc(lines, "saved without a name"));
        Assert.Equal("/users/4", Loc(lines, "saved the user"));
        Assert.Equal("Hopper", Step(lines, "saved the user")["user"]!["name"]!.GetValue<string>());
        Assert.StartsWith("User 404", Step(lines, "no such user")["user"]!["error"]!.GetValue<string>());
        Assert.Equal("Not found", Step(lines, "not found")["view"]![0]!.GetValue<string>());
        Assert.Equal("boom", Step(lines, "loader threw")["error"]!.GetValue<string>());
        Assert.Equal("/users", Loc(lines, "redirected"));
        Assert.Equal("/search?sort=desc", Loc(lines, "sorted"));
        Assert.Equal("/search?q=a", Loc(lines, "searched"));
        Assert.Equal("About", Step(lines, "about")["title"]!.GetValue<string>());
        Assert.Equal("/search?q=a", Loc(lines, "back"));
        Assert.Equal("/about", Loc(lines, "forward"));
        Assert.Equal("/search", Loc(lines, "go back three"));
        Assert.Equal(600, Step(lines, "scrolled")["scrollY"]!.GetValue<int>());
        Assert.Equal(0, Step(lines, "left the long page")["scrollY"]!.GetValue<int>());
        Assert.Equal(600, Step(lines, "back to the long page")["scrollY"]!.GetValue<int>());

        // The router's own history entries: an index and a key, no more.
        JsonNode shape = Step(lines, "users")["historyState"]!;
        Assert.Equal("string", shape["keyType"]!.GetValue<string>());
        Assert.Equal(1, shape["idx"]!.GetValue<int>());
    }
}
