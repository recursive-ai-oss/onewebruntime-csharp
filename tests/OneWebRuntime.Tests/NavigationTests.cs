using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Cross-document navigation of a top-level navigable (HTML §7.4): the event order, WindowProxy identity, session history across documents,
/// <c>javascript:</c> URLs, <c>beforeunload</c>, origins and the host's policy, on a manual host context and the test resolver.
/// </summary>
public sealed partial class NavigationTests
{
    private sealed class Rig(INavigationPolicy? policy = null)
    {
        public ManualSynchronizationContext Sync { get; } = new();

        public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public TestResolver Resolver { get; } = new();

        public RecordingConsole Console { get; } = new();

        public bool FreesReplacedDocuments { get; init; }

        public Navigable Navigable { get; private set; } = null!;

        public Rig Start()
        {
            var host = new WebHost
            {
                Clock = Clock,
                Scheduler = Clock,
                SynchronizationContext = Sync,
                Resolver = Resolver,
                Console = Console,
                NavigationPolicy = policy,
                ImageDecoder = new OnePixel(),
                FreesReplacedDocuments = FreesReplacedDocuments,
            };
            Navigable = Navigable.Create(host);
            return this;
        }

        public Rig Page(string path, string html, string type = "text/html", int status = 200)
        {
            Resolver.Add("https://app.test" + path, html, type, status);
            return this;
        }

        public ScriptingContext Active => Navigable.ActiveContext;

        private int _mark;

        public string[] Log => [.. Console.Messages.Skip(_mark).Select(m => m.Text)];

        public void ResetLog() => _mark = Console.Messages.Count;

        // A continuation of the fetch hops through the thread pool before it queues its task, so pumping once is not enough: pump until the
        // navigation ends, with a bound that only a hang reaches.
        public NavigationResult Run(Task<NavigationResult> task)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Sync.RunUntilEmpty();
            }
            while (!task.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(10) && Pause());
            Assert.True(task.IsCompleted, "the navigation did not finish: " + string.Join(" | ", Console.Messages.Select(m => m.Text)));
            return task.Result;
        }

        private static bool Pause()
        {
            System.Threading.Thread.Sleep(1);
            return true;
        }

        public NavigationResult Go(string path) => Run(Navigable.NavigateAsync(new Uri(path.Contains(':', StringComparison.Ordinal) ? path : "https://app.test" + path)));

        /// <summary>Runs script in the active document as a loop task and then whatever it queued.</summary>
        public void Script(string source)
        {
            ScriptingContext c = Active;
            c.Loop.QueueTask(TaskSource.Miscellaneous, () => c.RunClassicScript(source, "test.js"));
            Settle();
        }

        // Runs everything that is queued and waits, bounded, for fetches that are on their way back from the thread pool.
        public void Settle()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Sync.RunUntilEmpty();
            }
            while ((Active.Loop.ExternalOperations > 0 || Navigable.IsNavigating) && clock.Elapsed < TimeSpan.FromSeconds(10) && Pause());
        }

        public string Eval(string source) => Active.Engine.ToDisplayString(Active.Engine.Evaluate(source));
    }

    private const string Tracer = "<script>" +
        "addEventListener('beforeunload', () => console.log('{0} beforeunload'));" +
        "addEventListener('pagehide', e => console.log('{0} pagehide ' + e.persisted));" +
        "addEventListener('unload', () => console.log('{0} unload'));" +
        "document.addEventListener('DOMContentLoaded', () => console.log('{0} DOMContentLoaded'));" +
        "addEventListener('load', () => console.log('{0} load'));" +
        "addEventListener('pageshow', e => console.log('{0} pageshow ' + e.persisted));" +
        "</script><p id={0}>{0}</p>";

    private static string Traced(string name) => Tracer.Replace("{0}", name, StringComparison.Ordinal);

    [Fact]
    public void A_replaced_document_is_freed_with_what_its_script_made_when_the_host_asks()
    {
        Rig r = new Rig { FreesReplacedDocuments = true }
            .Page("/a.html", "<p id=a>A</p><script>var kept = new Array(1000).fill('x')</script>")
            .Page("/b.html", "<p id=b>B</p>").Start();
        Assert.Equal(NavigationOutcome.Completed, r.Go("/a.html").Outcome);
        r.Settle();
        WeakReference replaced = DocumentOf(r.Navigable);

        Assert.Equal(NavigationOutcome.Completed, r.Go("/b.html").Outcome);
        r.Settle();
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(replaced.IsAlive);
        Assert.Equal("B", r.Active.MainWorld.Evaluate("document.getElementById('b').textContent", "t.js").ToString());
    }

    // In a method of its own, so that nothing on the test's stack holds the document.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DocumentOf(Navigable navigable) => new(navigable.ActiveContext.Document);

    [Fact]
    public void A_navigation_fetches_the_page_and_fires_the_unload_and_load_events_in_order()
    {
        Rig r = new Rig().Page("/a.html", Traced("A")).Page("/b.html", Traced("B")).Start();
        Assert.Equal(NavigationOutcome.Completed, r.Go("/a.html").Outcome);
        Assert.Equal(["A DOMContentLoaded", "A load", "A pageshow false"], r.Log);

        NavigationResult second = r.Go("/b.html");
        Assert.Equal(NavigationOutcome.Completed, second.Outcome);
        Assert.Equal("https://app.test/b.html", second.Url.AbsoluteUri);
        Assert.Equal(
            ["A DOMContentLoaded", "A load", "A pageshow false", "A beforeunload", "A pagehide false", "A unload", "B DOMContentLoaded", "B load", "B pageshow false"],
            r.Log);
        Assert.Equal("B", r.Eval("document.getElementById('B').textContent"));
        Assert.Equal(["https://app.test/a.html", "https://app.test/b.html"], r.Navigable.HistoryUrls.Select(u => u.AbsoluteUri));
    }

    [Fact]
    public void The_old_document_runs_nothing_after_it_was_unloaded()
    {
        Rig r = new Rig().Page("/a.html", "<script>setTimeout(() => console.log('late A'), 5);</script>").Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        ScriptingContext old = r.Active;
        r.Go("/b.html");
        r.Clock.Advance(TimeSpan.FromMilliseconds(50));
        r.Sync.RunUntilEmpty();
        Assert.DoesNotContain("late A", r.Log);
        Assert.True(old.Loop.IsRunningTask == false);
    }

    [Fact]
    public void The_WindowProxy_is_one_object_for_every_document_in_C_sharp_and_in_script()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        WindowProxy proxy = r.Navigable.WindowProxy;
        RecursiveAI.OneWebRuntime.Html.Window firstWindow = r.Navigable.ActiveWindow;
        Assert.Same(firstWindow, proxy.Window);
        ScriptingContext firstContext = r.Active;
        JsValue seenByFirst = firstContext.Engine.Evaluate("window");
        Assert.Equal("true", r.Eval("String(window === self && self === globalThis && window.window === window && this === window)"));

        r.Go("/b.html");
        Assert.Same(proxy, r.Navigable.WindowProxy);
        Assert.NotSame(firstWindow, r.Navigable.ActiveWindow);
        Assert.Same(r.Navigable.ActiveWindow, proxy.Window);
        // The object the first document's script called window is the one the second document's script calls window.
        JsValue seenBySecond = r.Active.Engine.Evaluate("window");
        Assert.True(seenByFirst.IsObject && seenBySecond.IsObject);
        Assert.Same(seenByFirst.AsObject, seenBySecond.AsObject);
        Assert.Equal("true", r.Eval("String(window === self && self === globalThis && window.window === window && this === window)"));
        Assert.Equal("https://app.test/b.html", r.Eval("window.location.href"));
        // The earlier document's global, seen through its proxy, is now the new document's window.
        Assert.Equal("https://app.test/b.html", firstContext.Engine.ToDisplayString(firstContext.Engine.Evaluate("window.location.href")));
    }

    [Fact]
    public void A_cross_document_back_and_forward_round_trip_loads_each_entry_again()
    {
        Rig r = new Rig().Page("/a.html", Traced("A")).Page("/b.html", Traced("B")).Start();
        r.Go("/a.html");
        r.Go("/b.html");
        Assert.Equal("2", r.Eval("String(history.length)"));
        r.ResetLog();

        r.Script("history.back()");
        Assert.Equal("https://app.test/a.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal(0, r.Navigable.HistoryIndex);
        Assert.Equal("2", r.Eval("String(history.length)"));
        Assert.Equal(["B beforeunload", "B pagehide false", "B unload", "A DOMContentLoaded", "A load", "A pageshow false"], r.Log);
        Assert.Equal(2, r.Resolver.Requests.Count(u => u.EndsWith("/a.html", StringComparison.Ordinal)));

        r.ResetLog();
        r.Script("history.forward()");
        Assert.Equal("https://app.test/b.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal(1, r.Navigable.HistoryIndex);
        Assert.Equal(["A beforeunload", "A pagehide false", "A unload", "B DOMContentLoaded", "B load", "B pageshow false"], r.Log);

        r.Script("history.go(-2)");
        Assert.Equal("https://app.test/b.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal(1, r.Navigable.HistoryIndex);
        r.Script("history.go(-1)");
        Assert.Equal("https://app.test/a.html", r.Active.DocumentUrl.AbsoluteUri);
    }

    [Fact]
    public void Same_document_entries_keep_working_and_an_entrys_state_survives_being_loaded_again()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/a2.html", "<p>a2</p>").Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        r.Script("history.pushState({n: 1}, '', '/a2.html'); location.hash = '#x'; globalThis.seen = []; addEventListener('popstate', e => seen.push(JSON.stringify(e.state)));");
        Assert.Equal("3", r.Eval("String(history.length)"));

        // Entries of the same document are traversed in place, with popstate.
        r.Script("history.back()");
        Assert.Equal("https://app.test/a2.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal("[\"{\\\"n\\\":1}\"]", r.Eval("JSON.stringify(seen)"));
        r.Script("history.forward()");
        Assert.Equal("https://app.test/a2.html#x", r.Active.DocumentUrl.AbsoluteUri);

        r.Go("/b.html");
        Assert.Equal("4", r.Eval("String(history.length)"));
        // The first document is gone (there is no back/forward cache), so each of its entries loads from its own URL, without the fragment.
        r.Script("history.back()");
        Assert.Equal("https://app.test/a2.html#x", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Contains("https://app.test/a2.html", r.Resolver.Requests);
        Assert.Equal("null", r.Eval("JSON.stringify(history.state)"));
        r.Script("history.back()");
        Assert.Equal("https://app.test/a2.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal("1", r.Eval("String(history.state.n)"));
        Assert.Equal("4", r.Eval("String(history.length)"));
    }

    [Fact]
    public void A_javascript_URL_that_gives_a_string_replaces_the_document_and_one_that_does_not_changes_nothing()
    {
        Rig r = new Rig().Page("/a.html", Traced("A")).Start();
        r.Go("/a.html");
        ScriptingContext before = r.Active;
        r.Script("location.href = \"javascript:console.log('ran');void 0\"");
        Assert.Same(before, r.Active);
        Assert.Contains("ran", r.Log);
        Assert.DoesNotContain("A pagehide false", r.Log);

        int length = r.Navigable.HistoryLength;
        r.Script("location.href = \"javascript:'<p id=made>made</p>'\"");
        Assert.NotSame(before, r.Active);
        Assert.Equal("made", r.Eval("document.getElementById('made').textContent"));
        Assert.Equal("https://app.test/a.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal(length, r.Navigable.HistoryLength);
        Assert.Contains("A pagehide false", r.Log);
    }

    [Fact]
    public void A_beforeunload_listener_that_asks_to_stay_cancels_only_when_the_hosts_prompt_says_so()
    {
        const string Page = "<script>onbeforeunload = e => 'stay?';</script>";

        // No policy: the engine shows no prompt, so the document is left.
        Rig none = new Rig().Page("/a.html", Page).Page("/b.html", "<p>b</p>").Start();
        none.Go("/a.html");
        Assert.Equal(NavigationOutcome.Completed, none.Go("/b.html").Outcome);

        var stay = new Prompt { Leave = false };
        Rig staying = new Rig(stay).Page("/a.html", Page).Page("/b.html", "<p>b</p>").Start();
        staying.Go("/a.html");
        ScriptingContext kept = staying.Active;
        Assert.Equal(NavigationOutcome.Cancelled, staying.Go("/b.html").Outcome);
        Assert.Same(kept, staying.Active);
        Assert.Equal(["https://app.test/b.html"], stay.Confirmed);
        Assert.DoesNotContain("https://app.test/b.html", staying.Resolver.Requests);

        var leave = new Prompt { Leave = true };
        Rig leaving = new Rig(leave).Page("/a.html", Page).Page("/b.html", "<p>b</p>").Start();
        leaving.Go("/a.html");
        Assert.Equal(NavigationOutcome.Completed, leaving.Go("/b.html").Outcome);
        Assert.Equal("https://app.test/b.html", leaving.Active.DocumentUrl.AbsoluteUri);
    }

    private sealed class Prompt : INavigationPolicy
    {
        public bool Leave { get; init; }

        public List<string> Confirmed { get; } = [];

        public bool ConfirmLeave(NavigationRequest request)
        {
            Confirmed.Add(request.Url.AbsoluteUri);
            return Leave;
        }
    }

    [Fact]
    public void The_host_can_veto_or_take_over_a_navigation()
    {
        var policy = new Decider();
        Rig r = new Rig(policy).Page("/a.html", "<p>a</p>").Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        ScriptingContext kept = r.Active;
        policy.Answer = NavigationDecision.Cancel;
        Assert.Equal(NavigationOutcome.Cancelled, r.Go("/b.html").Outcome);
        policy.Answer = NavigationDecision.Handled;
        Assert.Equal(NavigationOutcome.Handled, r.Go("/b.html").Outcome);
        Assert.Same(kept, r.Active);
        Assert.DoesNotContain("https://app.test/b.html", r.Resolver.Requests);
        Assert.Equal(["https://app.test/b.html", "https://app.test/b.html"], policy.Asked.Select(a => a.Url.AbsoluteUri).Skip(1));
    }

    private sealed class Decider : INavigationPolicy
    {
        public NavigationDecision Answer { get; set; } = NavigationDecision.Proceed;

        public List<NavigationRequest> Asked { get; } = [];

        public NavigationDecision Decide(NavigationRequest request)
        {
            Asked.Add(request);
            return Asked.Count == 1 ? NavigationDecision.Proceed : Answer;
        }
    }

    [Fact]
    public void A_later_navigation_replaces_one_that_is_still_loading()
    {
        Rig r = new Rig().Page("/slow.html", "<p>slow</p>").Page("/fast.html", "<p id=fast>fast</p>").Start();
        TaskCompletionSource gate = r.Resolver.Hold("https://app.test/slow.html");
        Task<NavigationResult> slow = r.Navigable.NavigateAsync(new Uri("https://app.test/slow.html"));
        r.Sync.RunUntilEmpty();
        Assert.False(slow.IsCompleted);
        NavigationResult fast = r.Go("/fast.html");
        Assert.Equal(NavigationOutcome.Completed, fast.Outcome);
        gate.SetResult();
        r.Sync.RunUntilEmpty();
        Assert.Equal(NavigationOutcome.Superseded, r.Run(slow).Outcome);
        Assert.Equal("https://app.test/fast.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal(1, r.Navigable.HistoryLength);
    }

    [Fact]
    public void A_link_click_a_script_assignment_and_reload_navigate()
    {
        Rig r = new Rig().Page("/a.html", "<a id=l href=\"/b.html\">go</a><a id=t href=\"/b.html\" target=_blank>new</a>").Page("/b.html", "<script>globalThis.v = (globalThis.v ?? 0) + 1;</script><p>b</p>").Start();
        r.Go("/a.html");
        ScriptingContext first = r.Active;
        r.Script("document.getElementById('t').click()");
        Assert.Same(first, r.Active);
        Task<NavigationResult> clicked = r.Navigable.NavigateAsync(new Uri("https://app.test/a.html"), NavigationKind.Replace);
        r.Run(clicked);
        r.Script("document.getElementById('l').click()");
        Assert.Equal("https://app.test/b.html", r.Active.DocumentUrl.AbsoluteUri);
        ScriptingContext b = r.Active;
        r.Script("location.reload()");
        Assert.NotSame(b, r.Active);
        Assert.Equal("https://app.test/b.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal(2, r.Resolver.Requests.Count(u => u.EndsWith("/b.html", StringComparison.Ordinal)));
        Assert.Equal(2, r.Navigable.HistoryLength);
        Assert.Equal("1", r.Eval("String(v)"));
    }

    [Fact]
    public void Origins_follow_the_URL_and_about_blank_takes_its_creators()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Start();
        // The initial about:blank has an opaque origin of its own.
        Assert.Equal("null", r.Eval("location.origin"));
        r.Go("/a.html");
        Assert.Equal("https://app.test", r.Eval("location.origin"));
        Assert.Equal("https://app.test", r.Eval("origin"));
        ScriptingContext page = r.Active;
        r.Script("location.href = 'about:blank'");
        Assert.Equal("about:blank", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal("https://app.test", r.Eval("origin"));
        Assert.Equal("https://app.test", r.Eval("location.origin"));
        Assert.True(OriginAccess.SameOrigin(page, r.Active));

        r.Go("data:text/html,<p id=d>data</p>");
        Assert.Equal("d", r.Eval("document.getElementById('d').id"));
        Assert.Equal("null", r.Eval("origin"));
        Assert.Equal("null", r.Eval("location.origin"));
        ScriptingContext data = r.Active;
        Assert.False(OriginAccess.SameOrigin(page, data));
        r.Go("data:text/html,<p>other</p>");
        Assert.False(OriginAccess.SameOrigin(data, r.Active));
    }

    [Fact]
    public void The_cross_origin_Location_rules_expose_only_href_writes_and_replace()
    {
        Assert.True(OriginAccess.IsCrossOriginLocationMember("replace", true));
        Assert.True(OriginAccess.IsCrossOriginLocationMember("href", true));
        Assert.False(OriginAccess.IsCrossOriginLocationMember("href", false));
        Assert.False(OriginAccess.IsCrossOriginLocationMember("assign", true));
        Assert.False(OriginAccess.IsCrossOriginLocationMember("origin", false));
    }

    [Fact]
    public void Responses_are_handled_by_their_type_and_status()
    {
        Rig r = new Rig()
            .Page("/t.txt", "a <b> & c", "text/plain")
            .Page("/x.xml", "<doc><item id=\"i\"/></doc>", "application/xml")
            .Page("/none", "", "text/html", 204)
            .Page("/err", "<p id=e>broken</p>", "text/html", 404)
            .Page("/bin", "zz", "application/octet-stream")
            .Page("/p.png", "x", "image/png").Start();
        Assert.Equal(NavigationOutcome.Completed, r.Go("/t.txt").Outcome);
        Assert.Equal("a <b> & c", r.Eval("document.querySelector('pre').textContent"));
        Assert.Equal(NavigationOutcome.Completed, r.Go("/x.xml").Outcome);
        Assert.Equal("doc", r.Eval("document.documentElement.localName"));
        ScriptingContext stay = r.Active;
        Assert.Equal(NavigationOutcome.NoContent, r.Go("/none").Outcome);
        Assert.Same(stay, r.Active);
        Assert.Equal(NavigationOutcome.Unsupported, r.Go("/bin").Outcome);
        Assert.Equal(NavigationOutcome.Failed, r.Go("/missing").Outcome);
        Assert.Same(stay, r.Active);
        // An error status still shows its body, as a browser shows an error page the server sent.
        Assert.Equal(NavigationOutcome.Completed, r.Go("/err").Outcome);
        Assert.Equal("broken", r.Eval("document.getElementById('e').textContent"));
        Assert.Equal(NavigationOutcome.Completed, r.Go("/p.png").Outcome);
        Assert.Equal("https://app.test/p.png", r.Eval("document.querySelector('img').src"));
    }

    [Fact]
    public void Init_scripts_run_in_every_new_document_before_its_own_scripts()
    {
        Rig r = new Rig().Page("/a.html", "<script>console.log('a sees ' + window.injected)</script>")
            .Page("/b.html", "<script>console.log('b sees ' + window.injected)</script>").Start();
        r.Navigable.InitScripts.Add("window.injected = location.pathname");
        r.Go("/a.html");
        r.Script("location.href = 'b.html'");
        Assert.Equal(["a sees /a.html", "b sees /b.html"], r.Log);
    }

    [Fact]
    public void Leaving_a_shown_document_hides_it_after_pagehide_and_nothing_navigates_from_its_unload()
    {
        Rig r = new Rig().Page("/a.html", "<script>addEventListener('pagehide', () => { console.log('pagehide ' + document.visibilityState); location.href = 'c.html'; });"
            + "document.addEventListener('visibilitychange', () => console.log('visibilitychange ' + document.visibilityState));"
            + "addEventListener('unload', () => console.log('unload ' + document.hidden));</script>").Page("/b.html", "<p>b</p>").Page("/c.html", "<p>c</p>").Start();
        r.Go("/a.html");
        r.Go("/b.html");
        Assert.Equal(["pagehide visible", "visibilitychange hidden", "unload true"], r.Log);
        Assert.Equal("https://app.test/b.html", r.Active.DocumentUrl.AbsoluteUri);
    }

    [Fact]
    public void A_script_redirect_while_loading_replaces_the_entry()
    {
        Rig r = new Rig().Page("/login", "<script>location.href = '/home'</script>").Page("/home", "<p>home</p>").Start();
        r.Go("/login");
        r.Settle();
        Assert.Equal(["https://app.test/home"], r.Navigable.HistoryUrls.Select(u => u.AbsoluteUri));
    }

    [Fact]
    public void The_documents_of_a_navigable_share_session_storage_and_another_navigable_does_not()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        r.Script("sessionStorage.setItem('token', 't'); addEventListener('pagehide', () => localStorage.setItem('left', 'a'))");
        r.Go("/b.html");
        Assert.Equal("t,a", r.Eval("sessionStorage.getItem('token') + ',' + localStorage.getItem('left')"));
        Rig other = new Rig().Page("/a.html", "<p>a</p>").Start();
        other.Go("/a.html");
        Assert.Equal("null", other.Eval("String(sessionStorage.getItem('token'))"));
    }

    [Theory]
    [InlineData("location.reload()")]
    [InlineData("location.href = location.href")]
    [InlineData("history.pushState(null, '', '#' + Math.random()); location.reload()")]
    public void A_page_that_navigates_forever_keeps_no_old_document_and_can_be_stopped(string script)
    {
        Rig r = new Rig().Page("/a.html", "<script>const big = new Array(10000).fill(1); " + script + "</script>").Start();
        var documents = new List<WeakReference>();
        r.Navigable.DocumentActivated += c => documents.Add(new WeakReference(c));
        Task<NavigationResult> first = r.Navigable.NavigateAsync(new Uri("https://app.test/a.html"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (documents.Count < 100 && clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (!r.Sync.RunNext())
            {
                System.Threading.Thread.Sleep(1);
            }
        }

        Assert.Equal(100, documents.Count);
        r.Navigable.Stop();
        r.Settle();
        Assert.False(r.Navigable.IsNavigating);
        Assert.Equal(100, documents.Count);
        Assert.InRange(r.Navigable.HistoryLength, 1, 50);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.InRange(documents.Count(d => d.IsAlive), 0, 3);
        Assert.True(first.IsCompleted);
    }

    [Theory]
    [InlineData("x\u2020")]
    [InlineData("\u0001")]
    public void Setting_a_protocol_that_is_no_scheme_throws_and_goes_nowhere(string value)
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Start();
        r.Go("/a.html");
        ScriptingContext page = r.Active;
        r.Script("try { location.protocol = '" + value + "' } catch (e) { console.log(e.name) } location.protocol = 'ftp'");
        Assert.Equal(["SyntaxError"], r.Log);
        Assert.Same(page, r.Active);
        Assert.Single(r.Resolver.Requests);
    }

    [Fact]
    public void A_URL_that_System_Uri_cannot_hold_fails_like_a_network_error()
    {
        Rig r = new Rig().Page("/a.html", "<a id=l href='http://a{b}/'>x</a>").Start();
        r.Go("/a.html");
        ScriptingContext page = r.Active;
        r.Script("for (const f of [() => location.href = 'http://a{b}/', () => location.assign('http://%7B/'), () => location.host = '{{x}}', () => document.getElementById('l').click(), () => history.pushState(1, '', 'a{b}')]) { try { f() } catch (e) { console.log(e.name + ' ' + e.message) } }");
        Assert.Same(page, r.Active);
        Assert.Single(r.Resolver.Requests);
    }

    [Fact]
    public void A_navigation_sends_the_cookies_the_page_set()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        r.Script("document.cookie = 'session=1'; location.href = 'b.html'");
        ResourceRequest sent = r.Resolver.Sent.Last();
        Assert.Equal("/b.html", sent.Url.AbsolutePath);
        Assert.Contains(sent.Headers, h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase) && h.Value == "session=1");
        Assert.Equal("session=1", r.Eval("document.cookie"));
    }

    private sealed class Downloads : INavigationPolicy
    {
        public List<string> Taken { get; } = [];

        public bool TakeResponse(NavigationRequest request, ResourceResponse response)
        {
            using (response)
            {
                Taken.Add(request.Download + "|" + new System.IO.StreamReader(response.Body).ReadToEnd());
            }

            return true;
        }
    }

    [Fact]
    public void A_response_that_is_not_shown_goes_to_the_host_and_the_document_stays()
    {
        var downloads = new Downloads();
        Rig r = new Rig(downloads).Page("/a.html", "<a id=d href=f.txt download=name.txt>d</a>").Page("/f.txt", "text", "text/plain")
            .Page("/f.zip", "zip", "application/zip").Page("/api", "{}", "application/json").Start();
        r.Go("/a.html");
        r.Script("document.getElementById('d').click()");
        NavigationResult zip = r.Go("/f.zip");
        Assert.Equal((NavigationOutcome.Handled, 200), (zip.Outcome, zip.Status));
        Assert.Equal(["name.txt|text", "|zip"], downloads.Taken);
        Assert.Equal("https://app.test/a.html", r.Active.DocumentUrl.AbsoluteUri);
        Assert.Equal(NavigationOutcome.Completed, r.Go("/api").Outcome);
        Assert.Equal("{}", r.Eval("document.body.textContent"));
    }

    [Fact]
    public void A_POST_carries_its_body_and_referrer_and_a_reload_sends_it_again()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/post", "<script>console.log(document.referrer)</script>").Start();
        r.Go("/a.html");
        var post = new NavigationRequest(new Uri("https://app.test/post"), NavigationKind.Push)
        {
            Method = "POST",
            Body = "q=1"u8.ToArray(),
            ContentType = "application/x-www-form-urlencoded",
            Referrer = new Uri("https://app.test/a.html#x"),
        };
        Assert.Equal(200, r.Run(r.Navigable.NavigateAsync(post)).Status);
        r.Run(r.Navigable.ReloadAsync());
        ResourceRequest[] sent = [.. r.Resolver.Sent.Where(q => q.Url.AbsolutePath == "/post")];
        Assert.Equal(2, sent.Length);
        Assert.All(sent, q => Assert.Equal(("POST", "q=1", "https://app.test/a.html"), (q.Method, System.Text.Encoding.ASCII.GetString(q.Body.Span), q.Referrer!.AbsoluteUri)));
        Assert.Equal(["https://app.test/a.html", "https://app.test/a.html"], r.Log);
    }

    [Fact]
    public void Entries_of_one_document_share_the_document_that_was_loaded_again()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/b.html", "<p>b</p>").Start();
        var same = new List<string>();
        r.Go("/a.html");
        r.Script("history.pushState(1, '', '?one')");
        r.Run(r.Navigable.ReloadAsync());
        r.Navigable.SameDocumentNavigated += (u, _) => same.Add(u.Query);
        ScriptingContext reloaded = r.Active;
        r.Script("history.back()");
        r.Go("https://app.test/a.html#part");
        Assert.Same(reloaded, r.Active);
        Assert.Equal(["", ""], same);
    }

    [Fact]
    public void A_change_of_address_in_one_document_says_what_made_it()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Start();
        r.Go("/a.html");
        var seen = new List<string>();
        r.Navigable.SameDocumentNavigated += (u, kind) => seen.Add(kind + " " + u.PathAndQuery + u.Fragment);

        r.Script("location.hash = 'one'");
        r.Script("history.pushState(null, '', '#two')");
        r.Script("history.replaceState(null, '', '?three')");
        r.Script("history.back()");
        r.Go("https://app.test/a.html#four");
        r.Script("document.open(); document.close()");

        Assert.Equal(["Fragment /a.html#one", "HistoryUpdate /a.html#two", "HistoryUpdate /a.html?three", "Traversal /a.html#one", "Fragment /a.html#four"], seen);
    }

    [Fact]
    public void A_frames_history_entry_shows_the_address_of_its_page()
    {
        Rig r = new Rig().Page("/a.html", "<iframe src=one.html></iframe>").Page("/one.html", "1").Page("/two.html", "2").Start();
        r.Go("/a.html");
        r.Script("document.querySelector('iframe').src = 'two.html'");
        r.Script("document.querySelector('iframe').src = 'two.html#part'");

        Assert.Equal(["https://app.test/a.html", "https://app.test/a.html", "https://app.test/a.html"], r.Navigable.HistoryUrls.Select(u => u.AbsoluteUri));
        Assert.Equal(2, r.Navigable.HistoryIndex);
    }

    [Theory]
    [InlineData("X-Frame-Options", "DENY", "", "X-Frame-Options")]
    [InlineData("Content-Security-Policy", "frame-ancestors 'none'", "", "Content Security Policy")]
    [InlineData("X-Other", "x", "<meta http-equiv=Content-Security-Policy content=\"frame-src 'none'\">", "Content Security Policy")]
    public void A_refused_frame_is_told_to_the_host_with_the_reason(string header, string value, string policy, string reason)
    {
        Rig r = new Rig().Page("/a.html", policy + "<p>a</p>").Page("/framed.html", "framed").Start();
        r.Resolver.Headers("https://app.test/framed.html", new(header, value));
        r.Go("/a.html");
        var refused = new List<string>();
        r.Navigable.FrameAttached += frame => frame.NavigationRefused += (u, why) => refused.Add(u.AbsolutePath + " " + why);

        r.Script("const f = document.createElement('iframe'); f.src = 'framed.html'; document.body.append(f)");

        Assert.Equal(["/framed.html " + reason], refused);
    }

    [Fact]
    public void A_document_reopened_while_an_image_loads_still_waits_for_it_and_loads_once()
    {
        Rig r = new Rig().Page("/a.html", "<img src=i.png>").Page("/i.png", "x", "image/png").Start();
        System.Threading.Tasks.TaskCompletionSource image = r.Resolver.Hold("https://app.test/i.png");
        Task<NavigationResult> arriving = Reopen(r, before: "");
        Assert.Equal("interactive", r.Eval("document.readyState"));

        image.SetResult();
        r.Run(arriving);
        r.Settle();

        Assert.Equal(["load"], r.Log);
        Assert.Equal("complete", r.Eval("document.readyState"));
    }

    [Fact]
    public void A_document_reopened_after_a_navigation_that_brought_nothing_stops_loading_its_images()
    {
        Rig r = new Rig().Page("/a.html", "<img src=i.png>").Page("/i.png", "x", "image/png").Page("/none", "", status: 204).Start();
        r.Resolver.Hold("https://app.test/i.png");

        Reopen(r, before: "location.href = '/none'");
        Pump(r, () => r.Eval("document.readyState") == "complete");

        Assert.Equal(["load"], r.Log);
    }

    // Loads /a.html as far as it gets, then runs document.open, write and close in it.
    private static Task<NavigationResult> Reopen(Rig r, string before)
    {
        Task<NavigationResult> arriving = r.Navigable.NavigateAsync(new Uri("https://app.test/a.html"));
        Pump(r, () => r.Active.DocumentUrl.AbsolutePath == "/a.html" && r.Eval("document.readyState") == "interactive");
        if (before.Length > 0)
        {
            r.Script(before);
        }

        r.ResetLog();
        ScriptingContext context = r.Active;
        context.Loop.QueueTask(TaskSource.Miscellaneous, () => context.RunClassicScript(
            "document.open(); addEventListener('load', () => console.log('load')); document.write('<p>new</p>'); document.close()", "test.js"));
        for (int i = 0; i < 20; i++)
        {
            r.Sync.RunUntilEmpty();
        }

        return arriving;
    }

    private static void Pump(Rig r, Func<bool> done)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            r.Sync.RunUntilEmpty();
            System.Threading.Thread.Sleep(1);
        }
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(10));
        Assert.True(done());
    }

    private sealed class OnePixel : IImageDecoder
    {
        public bool TryDecode(Uri url, ReadOnlyMemory<byte> bytes, out DecodedImage image)
        {
            image = new DecodedImage(1, 1);
            return true;
        }
    }

    [Fact]
    public void A_document_without_a_navigable_still_hands_navigation_to_the_host()
    {
        var sync = new ManualSynchronizationContext();
        var recording = new RecordingNavigation();
        var host = new WebHost { SynchronizationContext = sync, Navigation = recording };
        var context = new ScriptingContext(host, new Uri("https://app.test/index.html"));
        context.Loop.QueueTask(TaskSource.Miscellaneous, () => context.RunClassicScript("location.assign('/next.html')", "t.js"));
        sync.RunUntilEmpty();
        Assert.Equal(["https://app.test/next.html"], recording.Requests.Select(q => q.Url.AbsoluteUri));
    }
}
