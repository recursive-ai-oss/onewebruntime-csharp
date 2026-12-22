using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>History, Location, messaging and Navigator on the real event loop, driven by a manual host context and clock.</summary>
public sealed class WindowPlatformTests
{
    private sealed class Page
    {
        public Page(string url = "https://app.test/dir/index.html?q=1", IStorageResolver? storage = null, NavigatorInfo? navigator = null)
        {
            Sync = new ManualSynchronizationContext();
            Clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Navigation = new RecordingNavigation();
            Host = new WebHost
            {
                Clock = Clock,
                Scheduler = Clock,
                SynchronizationContext = Sync,
                Storage = storage ?? new InMemoryStorageResolver(),
                Navigation = Navigation,
                Navigator = navigator ?? new NavigatorInfo(),
            };
            Context = new ScriptingContext(Host, new Uri(url));
            Window = Context.WindowObject;
        }

        public ManualSynchronizationContext Sync { get; }

        public ManualClock Clock { get; }

        public RecordingNavigation Navigation { get; }

        public WebHost Host { get; }

        public ScriptingContext Context { get; }

        public Window Window { get; }

        public List<string> Log { get; } = [];

        public void Run() => Sync.RunUntilEmpty();

        /// <summary>Runs <paramref name="steps"/> as a task of the page's loop, then everything it queued.</summary>
        public void Task(Action steps)
        {
            Context.Loop.QueueTask(TaskSource.Miscellaneous, steps);
            Run();
        }

        public void Listen()
        {
            Window.PopState += e => Log.Add("popstate " + ((PopStateEvent)e).State?.ToString());
            Window.HashChange += e => Log.Add("hashchange " + ((HashChangeEvent)e).OldURL + " -> " + ((HashChangeEvent)e).NewURL);
        }
    }

    // ---- History --------------------------------------------------------------------------------------------------------

    [Fact]
    public void PushState_and_ReplaceState_change_the_URL_and_clone_the_state_without_events()
    {
        var p = new Page();
        p.Listen();
        var data = new Dictionary<string, object?> { ["n"] = 1.0 };
        p.Task(() =>
        {
            p.Window.History.PushState(data, "", "/other?x=2#frag");
            Assert.Equal("https://app.test/other?x=2#frag", p.Window.Location.Href);
            Assert.Equal(2u, p.Window.History.Length);
            object? state = p.Window.History.State;
            Assert.NotSame(data, state);
            Assert.Same(state, p.Window.History.State);
            Assert.Equal(1.0, ((Dictionary<string, object?>)state!)["n"]);
            p.Window.History.ReplaceState("r", "", "?y=3");
            Assert.Equal(2u, p.Window.History.Length);
            Assert.Equal("https://app.test/other?y=3", p.Window.Location.Href);
            Assert.Equal("r", p.Window.History.State);
        });
        Assert.Equal("https://app.test/other?y=3", p.Context.DocumentUrl.AbsoluteUri);
        Assert.Empty(p.Log);
    }

    [Fact]
    public void PushState_rejects_other_origins_and_uncloneable_state()
    {
        var p = new Page();
        p.Task(() =>
        {
            var e1 = Assert.Throws<DomException>(() => p.Window.History.PushState(null, "", "https://evil.test/"));
            Assert.Equal("SecurityError", e1.Name);
            var e2 = Assert.Throws<DomException>(() => p.Window.History.PushState(null, "", "http://app.test/"));
            Assert.Equal("SecurityError", e2.Name);
            var e3 = Assert.Throws<DomException>(() => p.Window.History.PushState((Action)(() => { }), "", null));
            Assert.Equal("DataCloneError", e3.Name);
            Assert.Equal(1u, p.Window.History.Length);
        });
    }

    [Fact]
    public void Back_and_forward_fire_popstate_in_a_traversal_task_then_hashchange_in_a_later_task()
    {
        var p = new Page("https://app.test/a");
        p.Listen();
        p.Task(() =>
        {
            p.Window.History.PushState("one", "", "/a#x");
            p.Window.History.PushState("two", "", "/a#y");
        });
        Assert.Empty(p.Log);

        p.Task(() =>
        {
            p.Window.History.Back();
            p.Log.Add("after back()");
            p.Window.QueueMicrotask(() => p.Log.Add("microtask"));
        });
        Assert.Equal(["after back()", "microtask", "popstate one", "hashchange https://app.test/a#y -> https://app.test/a#x"], p.Log);
        Assert.Equal("https://app.test/a#x", p.Window.Location.Href);
        Assert.Equal(3u, p.Window.History.Length);

        p.Log.Clear();
        p.Task(() => p.Window.History.Go(-1));
        Assert.Equal(["popstate ", "hashchange https://app.test/a#x -> https://app.test/a"], p.Log);
        Assert.Null(p.Window.History.State);

        p.Log.Clear();
        p.Task(() => p.Window.History.Forward());
        Assert.Equal(["popstate one", "hashchange https://app.test/a -> https://app.test/a#x"], p.Log);
    }

    [Fact]
    public void Traversal_between_entries_that_differ_only_in_state_fires_popstate_but_not_hashchange()
    {
        var p = new Page("https://app.test/a");
        p.Listen();
        p.Task(() => p.Window.History.PushState("s", "", "/b"));
        p.Task(() => p.Window.History.Back());
        Assert.Equal(["popstate "], p.Log);
    }

    [Fact]
    public void Traversal_past_the_ends_does_nothing_for_the_document_and_asks_the_host()
    {
        var p = new Page();
        p.Listen();
        p.Task(() => p.Window.History.Back());
        p.Task(() => p.Window.History.Forward());
        Assert.Empty(p.Log);
        Assert.Equal([-1, 1], p.Navigation.Traversals);
    }

    [Fact]
    public void History_Go_zero_asks_the_host_to_reload()
    {
        var p = new Page();
        p.Task(() => p.Window.History.Go(0));
        Assert.Equal(NavigationKind.Reload, Assert.Single(p.Navigation.Requests).Kind);
    }

    [Fact]
    public void PushState_after_back_drops_the_forward_entries()
    {
        var p = new Page("https://app.test/a");
        p.Task(() => { p.Window.History.PushState(1, "", "/b"); p.Window.History.PushState(2, "", "/c"); });
        p.Task(() => p.Window.History.Go(-2));
        p.Task(() => p.Window.History.PushState(3, "", "/d"));
        Assert.Equal(2u, p.Window.History.Length);
        Assert.Equal(3.0, p.Window.History.State);
    }

    [Fact]
    public void ScrollRestoration_belongs_to_the_active_entry()
    {
        var p = new Page();
        p.Task(() =>
        {
            Assert.Equal(ScrollRestoration.Auto, p.Window.History.ScrollRestoration);
            p.Window.History.ScrollRestoration = ScrollRestoration.Manual;
            p.Window.History.PushState(null, "", "/n");
            Assert.Equal(ScrollRestoration.Manual, p.Window.History.ScrollRestoration);
        });
    }

    // ---- Location -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Location_reports_the_URL_by_component()
    {
        var p = new Page("https://user@app.test:8443/dir/index.html?q=1#top");
        p.Task(() =>
        {
            Location l = p.Window.Location;
            Assert.Equal("https://app.test:8443", l.Origin);
            Assert.Equal("https:", l.Protocol);
            Assert.Equal("app.test:8443", l.Host);
            Assert.Equal("app.test", l.Hostname);
            Assert.Equal("8443", l.Port);
            Assert.Equal("/dir/index.html", l.Pathname);
            Assert.Equal("?q=1", l.Search);
            Assert.Equal("#top", l.Hash);
            Assert.Equal(0u, l.AncestorOrigins.Length);
        });
    }

    [Fact]
    public void Setting_the_hash_is_a_fragment_navigation_with_a_synchronous_popstate_and_a_queued_hashchange()
    {
        var p = new Page("https://app.test/a");
        p.Listen();
        p.Task(() =>
        {
            p.Window.Location.Hash = "#next";
            p.Log.Add("setter returned");
            Assert.Equal("https://app.test/a#next", p.Window.Location.Href);
            Assert.Equal(2u, p.Window.History.Length);
            p.Window.Location.Hash = "next";
            p.Log.Add("same hash is a no-op");
        });
        Assert.Equal(
            ["popstate ", "setter returned", "same hash is a no-op", "hashchange https://app.test/a -> https://app.test/a#next"],
            p.Log);
        Assert.Empty(p.Navigation.Requests);
    }

    [Fact]
    public void Assigning_the_same_URL_with_a_fragment_replaces_and_Replace_does_not_add_an_entry()
    {
        var p = new Page("https://app.test/a#f");
        p.Task(() =>
        {
            p.Window.Location.Assign("#f");
            Assert.Equal(1u, p.Window.History.Length);
            p.Window.Location.Replace("#g");
            Assert.Equal(1u, p.Window.History.Length);
            Assert.Equal("#g", p.Window.Location.Hash);
        });
        Assert.Empty(p.Navigation.Requests);
    }

    [Fact]
    public void Other_changes_go_to_the_host_and_leave_the_document_alone()
    {
        var p = new Page("https://app.test/dir/a?x=1");
        p.Task(() =>
        {
            p.Window.Location.Pathname = "/b c";
            p.Window.Location.Search = "y=2";
            p.Window.Location.Assign("../up");
            p.Window.Location.Replace("https://other.test/");
            p.Window.Location.Href = "https://app.test/dir/a?x=1";
            p.Window.Location.Reload();
            Assert.Equal("https://app.test/dir/a?x=1", p.Window.Location.Href);
        });
        Assert.Equal(
            [
                ("https://app.test/b%20c?x=1", NavigationKind.Push),
                ("https://app.test/dir/a?y=2", NavigationKind.Push),
                ("https://app.test/up", NavigationKind.Push),
                ("https://other.test/", NavigationKind.Replace),
                ("https://app.test/dir/a?x=1", NavigationKind.Replace),
                ("https://app.test/dir/a?x=1", NavigationKind.Reload),
            ],
            p.Navigation.Requests.ConvertAll(r => (r.Url.AbsoluteUri, r.Kind)));
    }

    [Fact]
    public void Setting_href_to_a_non_URL_throws_SyntaxError()
    {
        var p = new Page("https://app.test/a");
        p.Task(() => Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => p.Window.Location.Href = "http://[bad").Name));
    }

    [Fact]
    public void Relative_URLs_resolve_against_the_URL_the_History_API_set()
    {
        var p = new Page("https://app.test/a/b");
        p.Task(() =>
        {
            p.Window.History.PushState(null, "", "/x/y/z");
            p.Window.Location.Assign("w");
        });
        Assert.Equal("https://app.test/x/y/w", Assert.Single(p.Navigation.Requests).Url.AbsoluteUri);
    }

    // ---- Messaging ------------------------------------------------------------------------------------------------------

    [Fact]
    public void MessageChannel_delivers_in_order_only_once_the_port_is_started()
    {
        var p = new Page();
        MessageChannel? ch = null;
        p.Task(() => ch = new MessageChannel());
        ch!.Port2.Message += e => p.Log.Add("got " + ((MessageEvent)e).Data);
        p.Task(() =>
        {
            ch.Port1.PostMessage("a");
            ch.Port1.PostMessage("b");
        });
        Assert.Empty(p.Log);
        p.Task(() =>
        {
            ch.Port2.Start();
            p.Log.Add("started");
            p.Window.QueueMicrotask(() => p.Log.Add("microtask"));
        });
        Assert.Equal(["started", "microtask", "got a", "got b"], p.Log);
    }

    [Fact]
    public void Setting_the_message_handler_starts_the_port()
    {
        var p = new Page();
        MessageChannel? ch = null;
        p.Task(() => ch = new MessageChannel());
        p.Task(() => ch!.Port1.PostMessage(5));
        ch!.Port2.SetEventHandler("message", new Handler(e => p.Log.Add("onmessage " + ((MessageEvent)e).Data)));
        p.Run();
        Assert.Equal(["onmessage 5"], p.Log);
    }

    [Fact]
    public void The_location_protocol_setter_throws_for_no_scheme_and_navigates_only_to_http()
    {
        Page env = new("https://app.test/a");
        env.Task(() => env.Context.RunClassicScript(
            "for (const v of ['x\\u2020', '\\u0001', '', '1a']) { try { location.protocol = v; location.assign('/no-error'); } catch (e) { if (e.name !== 'SyntaxError') throw e; } }"
            + " location.protocol = 'ftp'; location.assign('/done');", "test.js"));
        // Every invalid value threw, and neither they nor "ftp" navigated.
        Assert.Equal(["https://app.test/done"], env.Navigation.Requests.Select(r => r.Url.AbsoluteUri));
        env.Navigation.Requests.Clear();
        // "data" is not special and "https" is, so the URL keeps its scheme and, being HTTP(S), is navigated to; so is the same scheme again.
        env.Task(() => env.Context.RunClassicScript("location.protocol = 'data'; location.protocol = 'https::'; location.protocol = 'http';", "test.js"));
        Assert.Equal(["https://app.test/a", "https://app.test/a", "http://app.test/a"], env.Navigation.Requests.Select(r => r.Url.AbsoluteUri));
        Assert.Equal(NavigationKind.Replace, env.Navigation.Requests[0].Kind);
    }

    private sealed class Handler(Action<Event> action) : EventListener
    {
        public void HandleEvent(Event @event) => action(@event);
    }

    [Fact]
    public void Message_tasks_interleave_with_timers_and_promises_in_spec_order()
    {
        var p = new Page();
        MessageChannel? ch = null;
        p.Task(() => ch = new MessageChannel());
        ch!.Port2.Message += e => p.Log.Add("message");
        p.Task(() =>
        {
            ch.Port2.Start();
            p.Window.SetTimeout(() => p.Log.Add("timeout"), 0);
            ch.Port1.PostMessage("x");
            p.Window.QueueMicrotask(() => p.Log.Add("microtask"));
            p.Log.Add("sync");
        });
        p.Clock.Advance(TimeSpan.FromMilliseconds(5));
        p.Run();
        Assert.Equal(["sync", "microtask", "message", "timeout"], p.Log);
    }

    [Fact]
    public void Ports_can_be_transferred_and_keep_receiving()
    {
        var p = new Page();
        MessageChannel? outer = null;
        MessageChannel? inner = null;
        p.Task(() => { outer = new MessageChannel(); inner = new MessageChannel(); });
        MessagePort? moved = null;
        outer!.Port2.Message += e =>
        {
            var m = (MessageEvent)e;
            p.Log.Add("outer " + m.Data + " ports=" + m.Ports.Count);
            moved = m.Ports[0];
            moved.Message += e2 => p.Log.Add("moved " + ((MessageEvent)e2).Data);
            moved.Start();
        };
        p.Task(() =>
        {
            outer.Port2.Start();
            // A message sent to the transferred port while it is in transit must not be lost.
            outer.Port1.PostMessage("here", new object[] { inner!.Port2 });
            inner.Port1.PostMessage("early");
        });
        Assert.Equal(["outer here ports=1", "moved early"], p.Log);
        Assert.NotSame(inner!.Port2, moved);
        p.Task(() => inner.Port1.PostMessage("late"));
        Assert.Equal("moved late", p.Log[^1]);

        // The old object is detached: transferring it again is a DataCloneError.
        p.Task(() => Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => outer.Port1.PostMessage(1, new object[] { inner.Port2 })).Name));
    }

    [Fact]
    public void Posting_a_port_to_itself_or_a_non_transferable_is_a_DataCloneError()
    {
        var p = new Page();
        p.Task(() =>
        {
            var ch = new MessageChannel();
            Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => ch.Port1.PostMessage(1, new object[] { ch.Port1 })).Name);
            Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => ch.Port1.PostMessage(1, new object[] { "no" })).Name);
            Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => ch.Port1.PostMessage(ch.Port2)).Name);
        });
    }

    [Fact]
    public void Closing_a_port_stops_delivery_to_both_ends()
    {
        var p = new Page();
        MessageChannel? ch = null;
        p.Task(() => ch = new MessageChannel());
        ch!.Port2.Message += e => p.Log.Add("got");
        ch.Port1.Message += e => p.Log.Add("got1");
        p.Task(() =>
        {
            ch.Port2.Start();
            ch.Port1.Start();
            ch.Port1.PostMessage("a");
            ch.Port1.Close();
            ch.Port2.PostMessage("b");
        });
        Assert.Equal(["got"], p.Log);
        Assert.DoesNotContain("got1", p.Log);
    }

    [Fact]
    public void Window_PostMessage_queues_a_message_event_with_the_sender_origin()
    {
        var p = new Page("https://app.test/a");
        p.Window.Message += e =>
        {
            var m = (MessageEvent)e;
            p.Log.Add("message " + m.Data + " from " + m.Origin);
        };
        p.Task(() =>
        {
            p.Window.PostMessage("hi", "/");
            p.Window.PostMessage("star", "*");
            p.Window.PostMessage("wrong", "https://other.test");
            p.Window.PostMessage("url", "https://app.test/ignored/path");
            p.Log.Add("sync");
        });
        Assert.Equal(
            ["sync", "message hi from https://app.test", "message star from https://app.test", "message url from https://app.test"],
            p.Log);
        p.Task(() => Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => p.Window.PostMessage("x", "not a url")).Name));
    }

    [Fact]
    public void Window_PostMessage_between_two_environments_checks_the_target_origin()
    {
        var storage = new InMemoryStorageResolver();
        var a = new Page("https://a.test/", storage);
        var b = new Page("https://b.test/", storage);
        b.Window.Message += e => b.Log.Add("b got " + ((MessageEvent)e).Data + " from " + ((MessageEvent)e).Origin);
        a.Task(() =>
        {
            b.Window.PostMessage("one", "https://b.test");
            b.Window.PostMessage("two", "https://a.test");
        });
        b.Run();
        Assert.Equal(["b got one from https://a.test"], b.Log);
    }

    [Fact]
    public void BroadcastChannel_reaches_other_environments_of_the_origin_and_not_the_sender()
    {
        var storage = new InMemoryStorageResolver();
        var a = new Page("https://app.test/one", storage);
        var b = new Page("https://app.test/two", storage);
        var other = new Page("https://elsewhere.test/", storage);
        BroadcastChannel? ca = null, cb = null, cb2 = null, co = null;
        a.Task(() => ca = new BroadcastChannel("news"));
        b.Task(() => { cb = new BroadcastChannel("news"); cb2 = new BroadcastChannel("sports"); });
        other.Task(() => co = new BroadcastChannel("news"));
        ca!.Message += e => a.Log.Add("a " + ((MessageEvent)e).Data);
        cb!.Message += e => b.Log.Add("b " + ((MessageEvent)e).Data + " " + ((MessageEvent)e).Origin);
        cb2!.Message += e => b.Log.Add("b-sports");
        co!.Message += e => other.Log.Add("other");
        a.Task(() => ca.PostMessage(new Dictionary<string, object?> { ["k"] = 1.0 }));
        b.Run();
        other.Run();
        Assert.Empty(a.Log);
        Assert.Single(b.Log);
        Assert.StartsWith("b System.Collections.Generic.Dictionary", b.Log[0], StringComparison.Ordinal);
        Assert.EndsWith(" https://app.test", b.Log[0], StringComparison.Ordinal);
        Assert.Empty(other.Log);

        cb.Close();
        a.Task(() => ca.PostMessage("again"));
        b.Run();
        Assert.Single(b.Log);
        a.Task(() => { ca.Close(); Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => ca.PostMessage(1)).Name); });
    }

    // ---- Navigator ------------------------------------------------------------------------------------------------------

    [Fact]
    public void Navigator_reports_host_values_and_online_changes_fire_events()
    {
        var p = new Page(navigator: new NavigatorInfo { UserAgent = "Mozilla/5.0 Test", Language = "de-DE", Languages = ["de-DE", "en"], HardwareConcurrency = 6, Platform = "TestOS", Webdriver = true });
        p.Window.Online += _ => p.Log.Add("online");
        p.Window.Offline += _ => p.Log.Add("offline");
        Navigator n = p.Window.Navigator;
        Assert.Equal("Mozilla/5.0 Test", n.UserAgent);
        Assert.Equal("5.0 Test", n.AppVersion);
        Assert.Equal("TestOS", n.Platform);
        Assert.Equal("de-DE", n.Language);
        Assert.Equal(["de-DE", "en"], n.Languages);
        Assert.Same(n.Languages, n.Languages);
        Assert.Equal(6UL, n.HardwareConcurrency);
        Assert.True(n.Webdriver);
        Assert.True(n.CookieEnabled);
        Assert.True(n.OnLine);
        p.Context.SetOnLine(false);
        p.Context.SetOnLine(false);
        p.Run();
        Assert.False(n.OnLine);
        p.Context.SetOnLine(true);
        p.Run();
        Assert.Equal(["offline", "online"], p.Log);
        Assert.Equal("https://app.test", p.Window.Origin);
        Assert.True(p.Window.IsSecureContext);
    }
}
