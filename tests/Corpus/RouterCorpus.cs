using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using RouterApp;
using RouterApp.Router;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The router sample window, headless: react-router from npm runs a data router over the window's history, and C# drives the same router through its generated proxy.</summary>
public static class RouterCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("C_sharp_navigates_reads_the_location_and_params_and_hears_every_state_change_through_the_proxy", C_sharp_navigates_reads_the_location_and_params_and_hears_every_state_change_through_the_proxy),
        new("The_tour_drives_the_router_with_the_windows_input_and_the_history_and_location_follow", The_tour_drives_the_router_with_the_windows_input_and_the_history_and_location_follow),
    ];

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static string Loc(IReadOnlyList<string> lines, string label) => Step(lines, label)["loc"]!.GetValue<string>();

    private static async Task C_sharp_navigates_reads_the_location_and_params_and_hears_every_state_change_through_the_proxy(IAppDriver app)
    {
        var seen = new List<string>();
        Action unsubscribe = RouterApp.Router.AppModule.Router.Subscribe(state => seen.Add(state.Navigation.State + " " + state.Location.Pathname));

        await app.AwaitAsync(RouterApp.Router.AppModule.Router.Navigate("/users/2"));
        await app.WaitIdleAsync("window.__router.state.initialized && window.__router.state.navigation.state === 'idle'");
        // The page's own account first, so a mismatch below is known to be the proxy's read and not the navigation.
        Expect.Equal("/users/2", app.Evaluate("window.__router.state.location.pathname"));
        RouterState state = RouterApp.Router.AppModule.Router.State;
        Expect.Equal("/users/2", state.Location.Pathname);
        Expect.Equal("PUSH", state.HistoryAction);
        Expect.Equal("idle", state.Navigation.State);
        Expect.Equal("2", state.Matches[^1].Params["id"]);
        Expect.Equal("Grace", app.Document.QuerySelector("#user h3")!.TextContent);
        Expect.Contains("loading /", seen);
        Expect.Equal("idle /users/2", seen[^1]);

        // Query and fragment arrive in the location; replacing does not add an entry.
        int length = app.Facts()!["historyLength"]!.GetValue<int>();
        await app.AwaitAsync(RouterApp.Router.AppModule.Router.Navigate("/search?q=li#top", new NavigateOptions { Replace = true }));
        await app.WaitIdleAsync("window.__router.state.initialized && window.__router.state.navigation.state === 'idle'");
        Location location = RouterApp.Router.AppModule.Router.State.Location;
        Expect.Equal(("/search", "?q=li", "#top"), (location.Pathname, location.Search, location.Hash));
        Expect.Equal(length, app.Facts()!["historyLength"]!.GetValue<int>());
        Expect.Equal(["Linus"], app.Document.QuerySelectorAll("#found li").Select(e => e.TextContent!));

        // A delta moves through the history like the back button.
        await app.AwaitAsync(RouterApp.Router.AppModule.Router.Navigate(-1));
        await app.WaitIdleAsync("window.__router.state.initialized && window.__router.state.navigation.state === 'idle'");
        Expect.Equal("/", RouterApp.Router.AppModule.Router.State.Location.Pathname);
        Expect.Equal("POP", RouterApp.Router.AppModule.Router.State.HistoryAction);
    }

    private static async Task The_tour_drives_the_router_with_the_windows_input_and_the_history_and_location_follow(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);

        Expect.Equal("/users/1", Loc(lines, "user 1"));
        Expect.Equal("id=1", Step(lines, "user 1")["user"]!["param"]!.GetValue<string>());
        Expect.Equal("Name is required", Step(lines, "saved without a name")["form"]!["error"]!.GetValue<string>());
        Expect.Equal("/users/new", Loc(lines, "saved without a name"));
        Expect.Equal("/users/4", Loc(lines, "saved the user"));
        Expect.Equal("Hopper", Step(lines, "saved the user")["user"]!["name"]!.GetValue<string>());
        Expect.StartsWith("User 404", Step(lines, "no such user")["user"]!["error"]!.GetValue<string>());
        Expect.Equal("Not found", Step(lines, "not found")["view"]![0]!.GetValue<string>());
        Expect.Equal("boom", Step(lines, "loader threw")["error"]!.GetValue<string>());
        Expect.Equal("/users", Loc(lines, "redirected"));
        Expect.Equal("/search?sort=desc", Loc(lines, "sorted"));
        Expect.Equal("/search?q=a", Loc(lines, "searched"));
        Expect.Equal("About", Step(lines, "about")["title"]!.GetValue<string>());
        Expect.Equal("/search?q=a", Loc(lines, "back"));
        Expect.Equal("/about", Loc(lines, "forward"));
        Expect.Equal("/search", Loc(lines, "go back three"));
        Expect.Equal(600, Step(lines, "scrolled")["scrollY"]!.GetValue<int>());
        Expect.Equal(0, Step(lines, "left the long page")["scrollY"]!.GetValue<int>());
        Expect.Equal(600, Step(lines, "back to the long page")["scrollY"]!.GetValue<int>());

        // The router's own history entries: an index and a key, no more.
        JsonNode shape = Step(lines, "users")["historyState"]!;
        Expect.Equal("string", shape["keyType"]!.GetValue<string>());
        Expect.Equal(1, shape["idx"]!.GetValue<int>());
    }
}
