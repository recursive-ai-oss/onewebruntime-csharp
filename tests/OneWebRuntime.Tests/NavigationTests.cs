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
    internal sealed class Rig(INavigationPolicy? policy = null)
    {
        public ManualSynchronizationContext Sync { get; } = new();

        public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public TestResolver Resolver { get; } = new();

        public RecordingConsole Console { get; } = new();

        public bool FreesReplacedDocuments { get; init; }

        public bool KeepsDocuments { get; init; }

        // Shared by two rigs that stand for two windows of one profile.
        public IStorageResolver Storage { get; init; } = new InMemoryStorageResolver();

        public Navigable Navigable { get; private set; } = null!;

        public Rig Start()
        {
            var host = new WebHost
            {
                Clock = Clock,
                Scheduler = Clock,
                Storage = Storage,
                SynchronizationContext = Sync,
                Resolver = Resolver,
                Console = Console,
                NavigationPolicy = policy,
                ImageDecoder = new OnePixel(),
                FreesReplacedDocuments = FreesReplacedDocuments,
                KeepDocument = KeepsDocuments ? _ => true : null,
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

    // Without the unload listener, which keeps a document from being kept.
    private static string Kept(string name) => Traced(name).Replace("addEventListener('unload', () => console.log('" + name + " unload'));", string.Empty, StringComparison.Ordinal);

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
    public void A_kept_document_and_its_frames_get_pagehide_and_pageshow_and_run_nothing_in_between()
    {
        Rig r = new Rig { KeepsDocuments = true }
            .Page("/a.html", Kept("A") + "<iframe src=f.html></iframe>")
            .Page("/f.html", Kept("F") + "<script>addEventListener('pageshow', e => console.log('F ' + document.visibilityState))</script>")
            .Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        r.Settle();
        r.Script("setTimeout(() => console.log('A timer'), 5)");
        r.ResetLog();

        r.Go("/b.html");
        r.Clock.Advance(TimeSpan.FromMilliseconds(50));
        r.Settle();
        Assert.Equal(["A beforeunload", "F beforeunload", "A pagehide true", "F pagehide true"], r.Log);

        r.ResetLog();
        Assert.Equal(NavigationOutcome.Completed, r.Run(r.Navigable.TraverseAsync(-1)).Outcome);
        r.Settle();
        Assert.Contains("A pageshow true", r.Log);
        Assert.Contains("F pageshow true", r.Log);
        Assert.Contains("F visible", r.Log);
        Assert.Contains("A timer", r.Log);
        Assert.DoesNotContain("A load", r.Log);
    }

    // What a page does, and what the page after it asks for, which it gets only if the first one is out of its way.
    private const string HoldLock = "navigator.locks.request('x', () => new Promise(() => {}));";

    private const string WantLock = "navigator.locks.request('x', () => console.log('got it'));";

    private const string HoldDatabase = "indexedDB.open('d', 1).onsuccess = e => { window.db = e.target.result; };";

    private const string WantDatabase = "indexedDB.open('d', 2).onsuccess = () => console.log('got it');";

    private const string WantDeletion = "indexedDB.deleteDatabase('d').onsuccess = () => console.log('got it');";

    private static Rig Holder(string script, bool inFrame = false)
    {
        string page = "<script>" + script + "</script>";
        Rig r = new Rig { KeepsDocuments = true }
            .Page("/a.html", inFrame ? "<iframe src=f.html></iframe>" : page)
            .Page("/f.html", page)
            .Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        r.Settle();
        return r;
    }

    [Theory]
    [InlineData(HoldLock, WantLock, false)]
    [InlineData(HoldLock, WantLock, true)]
    [InlineData("navigator.locks.request('x', { mode: 'shared' }, () => new Promise(() => {}));", WantLock, false)]
    // Asked for and not yet answered when the page is left.
    [InlineData("addEventListener('pagehide', () => indexedDB.open('d', 1));", WantDatabase, false)]
    [InlineData("addEventListener('pagehide', () => navigator.locks.request('x', () => new Promise(() => {})));", WantLock, false)]
    public void A_page_that_would_stall_the_next_one_is_not_kept(string hold, string want, bool inFrame)
    {
        Rig r = Holder(hold, inFrame);

        r.Go("/b.html");
        r.Settle();
        Assert.Empty(r.Navigable.KeptDocuments);
        r.ResetLog();
        r.Script(want);
        Assert.Equal(["got it"], r.Log);
    }

    [Theory]
    [InlineData("navigator.locks.request('x', () => new Promise(done => addEventListener('pagehide', () => done())));")]
    [InlineData(HoldDatabase + "addEventListener('pagehide', () => db.close());")]
    [InlineData("indexedDB.open('d', 1).onsuccess = e => e.target.result.close(); navigator.locks.request('x', () => {});")]
    public void A_page_that_has_let_go_is_kept(string script)
    {
        Rig r = Holder(script);

        r.Go("/b.html");
        r.Settle();
        Assert.Single(r.Navigable.KeptDocuments);
    }

    [Theory]
    [InlineData(HoldLock, WantLock)]
    [InlineData(HoldDatabase, WantDatabase)]
    public void A_page_that_only_waits_behind_another_window_is_not_kept(string hold, string want)
    {
        var storage = new InMemoryStorageResolver();
        Rig other = new Rig { Storage = storage }.Page("/o.html", "<p>o</p>").Start();
        other.Go("/o.html");
        other.Script(hold);
        // The lock is waited for, or the upgrade is blocked by the other window's connection.
        Rig r = new Rig { KeepsDocuments = true, Storage = storage }
            .Page("/a.html", "<script>" + want + "</script>").Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        r.Settle();
        Assert.DoesNotContain("got it", r.Log);

        r.Go("/b.html");
        r.Settle();

        Assert.Empty(r.Navigable.KeptDocuments);
    }

    [Fact]
    public void A_page_left_by_going_back_is_not_kept_while_it_holds_a_lock()
    {
        Rig r = new Rig { KeepsDocuments = true }
            .Page("/a.html", "<p>a</p>").Page("/b.html", "<script>" + HoldLock + "</script>").Start();
        r.Go("/a.html");
        r.Go("/b.html");
        r.Settle();

        r.Run(r.Navigable.TraverseAsync(-1));
        r.Settle();

        Assert.Empty(r.Navigable.KeptDocuments);
        r.ResetLog();
        r.Script(WantLock);
        Assert.Equal(["got it"], r.Log);
    }

    // A database with one store, and a connection that stays open.
    private const string Store = "var q = indexedDB.open('d', 1); q.onupgradeneeded = () => q.result.createObjectStore('s'); q.onsuccess = () => { window.db = q.result; };";

    private const string ReadStore = "var q = indexedDB.open('d'); q.onsuccess = () => { var all = q.result.transaction('s').objectStore('s').getAll(); all.onsuccess = () => console.log(all.result.join()); };";

    [Theory]
    [InlineData("indexedDB.open('d', 2)", false)]
    [InlineData("indexedDB.open('d', 2)", true)]
    [InlineData("indexedDB.deleteDatabase('d')", false)]
    [InlineData("indexedDB.deleteDatabase('d')", true)]
    public void A_kept_page_makes_way_for_an_upgrade_or_deletion_and_going_back_loads_it_again(string request, bool inFrame)
    {
        Rig r = Holder(HoldDatabase + "console.log('ran');", inFrame);
        r.Go("/b.html");
        r.Settle();
        Assert.Single(r.Navigable.KeptDocuments);

        r.ResetLog();
        r.Script("var q = " + request + "; q.onblocked = () => console.log('blocked'); q.onsuccess = () => console.log('got it');");
        Assert.Equal(["got it"], r.Log);
        Assert.Empty(r.Navigable.KeptDocuments);

        r.ResetLog();
        r.Run(r.Navigable.TraverseAsync(-1));
        r.Settle();
        Assert.Contains("ran", r.Log);
    }

    [Fact]
    public void A_kept_page_shown_again_still_has_its_connection()
    {
        Rig r = Holder(Store);
        r.Go("/b.html");
        r.Settle();
        Assert.Single(r.Navigable.KeptDocuments);

        r.Run(r.Navigable.TraverseAsync(-1));
        r.Settle();
        r.ResetLog();
        r.Script("var t = db.transaction('s', 'readwrite'); t.objectStore('s').put('written', 1); t.oncomplete = () => console.log('done');");

        Assert.Equal(["done"], r.Log);
    }

    [Theory]
    // Each write is placed from the answer to the one before.
    [InlineData("var s = db.transaction('s', 'readwrite').objectStore('s'); s.put('one', 1).onsuccess = () => s.put('two', 2);")]
    [InlineData("var s = db.transaction('s', 'readwrite').objectStore('s'); var p = q => new Promise(done => q.onsuccess = done); (async () => { await p(s.put('one', 1)); await p(s.put('two', 2)); })();")]
    // The connection too is only asked for on the way out.
    [InlineData("var o = indexedDB.open('d'); o.onsuccess = () => { var s = o.result.transaction('s', 'readwrite').objectStore('s'); s.put('one', 1); s.put('two', 2); };")]
    public void A_page_left_in_the_middle_of_a_transaction_is_not_kept_and_its_writes_are_all_there(string leaving)
    {
        Rig r = Holder(Store + "addEventListener('pagehide', () => { " + leaving + " });");

        r.Go("/b.html");
        r.Settle();

        Assert.Empty(r.Navigable.KeptDocuments);
        r.ResetLog();
        r.Script(ReadStore);
        Assert.Equal(["one,two"], r.Log);
    }

    [Theory]
    [InlineData("indexedDB.open('d', 2)", "versionchange 2")]
    [InlineData("indexedDB.deleteDatabase('d')", "versionchange null")]
    public void A_page_gone_back_to_is_still_connected_when_the_page_left_upgraded_or_deleted_on_its_way_out(string leaving, string told)
    {
        Rig r = new Rig { KeepsDocuments = true }
            .Page("/a.html", "<script>" + Store + "q.addEventListener('success', () => db.onversionchange = e => console.log('versionchange ' + e.newVersion));</script>")
            .Page("/b.html", "<script>addEventListener('pagehide', () => " + leaving + ");</script>").Start();
        r.Go("/a.html");
        r.Settle();
        r.Go("/b.html");
        r.Settle();
        Assert.Single(r.Navigable.KeptDocuments);

        r.ResetLog();
        r.Run(r.Navigable.TraverseAsync(-1));
        r.Settle();
        r.Script("var t = db.transaction('s'); t.objectStore('s').count(); t.oncomplete = () => console.log('done');");
        Assert.Equal([told, "done"], r.Log);

        // A deletion goes on without the page that asked for it, once this one lets go; an upgrade is given up.
        r.ResetLog();
        r.Script((leaving.Contains("delete", StringComparison.Ordinal) ? "db.close();" : string.Empty) + "indexedDB.open('d').onsuccess = e => console.log('opened ' + e.target.result.version);");
        Assert.Equal(["opened 1"], r.Log);
    }

    [Fact]
    public void A_page_left_with_a_transaction_that_does_not_end_keeps_only_what_was_committed()
    {
        Rig r = Holder(Store + "addEventListener('pagehide', () => { db.transaction('s', 'readwrite').objectStore('s').put('whole', 1);"
            + " var s = db.transaction('s', 'readwrite').objectStore('s'); var n = 2; (function again() { s.put('part', n++).onsuccess = again; })(); });");

        r.Go("/b.html");
        r.Settle();

        Assert.Empty(r.Navigable.KeptDocuments);
        r.ResetLog();
        r.Script(ReadStore);
        Assert.Equal(["whole"], r.Log);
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
    public void The_WindowProxy_is_one_object_in_C_sharp_and_each_document_of_an_unrelated_window_has_its_own_in_script()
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
        Assert.NotSame(seenByFirst.AsObject, r.Active.Engine.Evaluate("window").AsObject);
        Assert.Equal("true", r.Eval("String(window === self && self === globalThis && window.window === window && this === window)"));
        Assert.Equal("https://app.test/b.html", r.Eval("window.location.href"));
        Assert.Equal("https://app.test/a.html", firstContext.Engine.ToDisplayString(firstContext.Engine.Evaluate("window.location.href")));
        // For C#, the window that was left has no page around it any more.
        Assert.Null(firstWindow.Top);
        Assert.Null(firstWindow.Parent);
    }

    [Theory]
    [InlineData("var map = new WeakMap(); map.set(window, {})")]
    [InlineData("var map = new WeakMap(); map.set(window, map)")]
    [InlineData("class Base { constructor(o) { return o; } } class Marked extends Base { #document = document; } new Marked(window)")]
    public void A_document_left_by_a_navigation_is_freed_though_it_keyed_something_on_its_window(string script)
    {
        Rig r = new Rig().Page("/a.html", "<script>" + script + "</script>").Page("/b.html", "<script></script>").Start();
        WeakReference left = Leave(r);
        for (int i = 0; i < 4 && left.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(left.IsAlive);
        GC.KeepAlive(r);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Leave(Rig r)
    {
        r.Go("/a.html");
        var left = new WeakReference(r.Active);
        r.Go("/b.html");
        r.Settle();
        return left;
    }

    [Fact]
    public void A_kept_page_with_a_frame_is_freed_when_it_is_discarded()
    {
        Rig r = new Rig { KeepsDocuments = true, FreesReplacedDocuments = true }
            .Page("/a.html", "<iframe src=/f.html></iframe>").Page("/f.html", "<p>f</p>").Page("/b.html", "<p>b</p>").Start();
        WeakReference left = Leave(r, "/a.html");
        Discard(r);
        for (int i = 0; i < 4 && left.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(left.IsAlive);
        GC.KeepAlive(r);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Discard(Rig r)
    {
        r.Navigable.DiscardKept(Assert.Single(r.Navigable.KeptDocuments));
        r.Settle();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Leave(Rig r, string from)
    {
        r.Go(from);
        r.Settle();
        var left = new WeakReference(r.Active.Document);
        r.Go("/b.html");
        r.Settle();
        return left;
    }

    [Fact]
    public void A_kept_page_comes_back_with_its_own_window()
    {
        Rig r = new Rig { KeepsDocuments = true }.Page("/a.html", "<script>var saved = window; var map = new WeakMap(); map.set(window, 'kept');</script>").Page("/b.html", "<p>b</p>");
        r.Start();
        r.Go("/a.html");
        ScriptingContext first = r.Active;
        JsValue window = first.Engine.Evaluate("window");

        r.Go("/b.html");
        Assert.NotSame(window.AsObject, r.Active.Engine.Evaluate("window").AsObject);
        r.Script("history.back()");

        Assert.Same(first, r.Active);
        Assert.Same(window.AsObject, r.Active.Engine.Evaluate("window").AsObject);
        Assert.Equal("true kept https://app.test/a.html", r.Eval("`${saved === window} ${map.get(window)} ${window.location.href}`"));
        r.Script("location.href = '/b.html'");
        Assert.Equal("https://app.test/b.html", r.Active.DocumentUrl.AbsoluteUri);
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

    // The host's page is still on its way while the one shown goes on asking for others.
    [Theory]
    [InlineData("location.reload()")]
    [InlineData("location.href = 'c.html'")]
    [InlineData("location.replace('c.html')")]
    [InlineData("history.go(0)")]
    [InlineData("const a = document.body.appendChild(document.createElement('a')); a.href = 'c.html'; a.click()")]
    [InlineData("const f = document.body.appendChild(document.createElement('form')); f.action = 'c.html'; f.submit()")]
    public void A_navigation_of_the_host_is_not_replaced_by_one_the_page_starts(string script)
    {
        Rig r = new Rig().Page("/a.html", "<body>a").Page("/b.html", "b").Page("/c.html", "c").Start();
        r.Go("/a.html");
        ScriptingContext first = r.Active;
        TaskCompletionSource gate = r.Resolver.Hold("https://app.test/b.html");
        Task<NavigationResult> left = r.Navigable.NavigateAsync(new Uri("https://app.test/b.html"));
        first.Loop.QueueTask(TaskSource.Miscellaneous, () => first.RunClassicScript(script, "page.js"));
        for (int turn = 0; turn < 50; turn++)
        {
            r.Sync.RunUntilEmpty();
            System.Threading.Thread.Sleep(1);
        }

        Assert.Same(first, r.Active);
        gate.SetResult();
        Assert.Equal(NavigationOutcome.Completed, r.Run(left).Outcome);
        Assert.Equal("https://app.test/b.html", r.Active.DocumentUrl.AbsoluteUri);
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

    internal sealed class OnePixel : IImageDecoder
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
