using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>A headless page navigates by itself: links, <c>location</c> and history across documents load the next document into the same page.</summary>
public sealed class NavigationHeadlessTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    private const string First = "<!doctype html><body style='margin:0'>" +
        "<a id=l href='/b.html' style='position:absolute;left:10px;top:10px;width:80px;height:30px'>go</a>" +
        "<script>console.log('a'); addEventListener('pagehide', () => console.log('a pagehide'));</script>";

    private const string Second = "<!doctype html><body style='margin:0'><div id=b style='width:50px;height:20px'>b</div>" +
        "<script>console.log('b'); addEventListener('pageshow', () => console.log('b pageshow'));</script>";

    [Fact]
    public void A_click_on_a_link_loads_the_next_document_into_the_page_with_its_layout()
    {
        var files = new MapResolver().Add("/b.html", Second);
        using HeadlessPage page = Pages.Open(files, First);
        Assert.Equal("a", Log(page));
        page.Interact(i => i.ClickAt(20, 20));
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
        Assert.Equal("a,a pagehide,b,b pageshow", Log(page));
        Assert.Equal("50", Eval(page, "String(document.getElementById('b').getBoundingClientRect().width)"));
        Assert.True(page.View.ViewportWidth > 0);
        Assert.Equal(2, page.Navigable.HistoryLength);
        Assert.Same(page.Script, page.Navigable.ActiveContext);
    }

    [Fact]
    public void History_back_returns_to_the_first_document_and_forward_to_the_second()
    {
        var files = new MapResolver().Add("/b.html", Second);
        using HeadlessPage page = Pages.Open(files, First);
        Eval(page, "location.href = '/b.html'");
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
        Eval(page, "history.back()");
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/index.html", page.Url.AbsoluteUri);
        Assert.Equal("a,a pagehide,b,b pageshow,a", Log(page));
        Eval(page, "history.forward()");
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
    }

    [Fact]
    public void A_policy_that_takes_a_link_over_keeps_the_page_where_it_is()
    {
        var files = new MapResolver().Add("/b.html", Second);
        var policy = new Taker();
        files.Add("/index.html", First);
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, NavigationPolicy = policy });
        page.Interact(i => i.ClickAt(20, 20));
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/index.html", page.Url.AbsoluteUri);
        Assert.Equal(["https://headless.test/b.html"], policy.Taken);
    }

    [Fact]
    public void A_redirect_by_script_while_the_first_document_loads_shows_the_target_with_the_init_scripts()
    {
        var files = new MapResolver().Add("/b.html", "<script>console.log('b ' + window.injected)</script>");
        files.Add("/index.html", "<script>location.href = '/b.html'</script>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, InitScripts = ["window.injected = location.pathname"] });
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
        Assert.Equal("b /b.html", Log(page));
        Assert.Equal(1, page.Navigable.HistoryLength);
    }

    [Fact]
    public void Steps_queued_behind_a_navigation_run_in_the_document_it_loads()
    {
        var files = new MapResolver().Add("/b.html", Second);
        using HeadlessPage page = Pages.Open(files, First);
        _ = page.Navigable.NavigateAsync(new System.Uri(Pages.Root, "b.html"));
        Assert.Equal("https://headless.test/b.html", Eval(page, "location.href"));
    }

    // IndexedDB's databases outlive the document: a connection it never closed must go with it, finished transactions or not.
    [Theory]
    [InlineData("window.ready = 1")]
    [InlineData("o.onsuccess = () => window.ready = 1")]
    [InlineData("o.onsuccess = () => { window.ready = 1; const s = o.result.transaction('s', 'readwrite').objectStore('s'); (function spin() { s.put(1, 1).onsuccess = spin; })(); }")]
    [InlineData("o.onupgradeneeded = () => { window.ready = 1; const s = o.transaction.objectStore('s'); (function spin() { s.put(1, 1).onsuccess = spin; })(); }")]
    public void A_document_left_with_a_database_open_is_freed_and_blocks_no_one(string script)
    {
        var files = new MapResolver()
            .Add("/index.html", script == "window.ready = 1" ? "<script>window.ready = 1</script>" : "<script>const o = indexedDB.open('d'); o.addEventListener('upgradeneeded', () => { if (!o.result.objectStoreNames.contains('s')) o.result.createObjectStore('s'); }); " + script + "</script>")
            .Add("/b.html", "<script>const o = indexedDB.open('d', 5); o.onsuccess = () => window.opened = o.result.version;</script>");
        files.Add("/start.html", Second);
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "start.html"), new HeadlessOptions { Resolver = files, StepBudget = 50 });
        _ = page.Navigable.NavigateAsync(new System.Uri(Pages.Root, "index.html"));
        for (int round = 0; Eval(page, "window.ready") != "1" && round < 200; round++)
        {
            page.RunUntilIdle(10);
        }

        System.WeakReference old = Leave(page);
        for (int round = 0; Eval(page, "window.opened") != "5" && round < 200; round++)
        {
            page.RunUntilIdle(10);
        }

        Assert.Equal("5", Eval(page, "window.opened"));
        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();
        Assert.False(old.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static System.WeakReference Leave(HeadlessPage page)
    {
        var context = page.Navigable.ActiveContext;
        _ = page.Navigable.NavigateAsync(new System.Uri(Pages.Root, "b.html"));
        for (int round = 0; page.Url.AbsolutePath != "/b.html" && round < 1_000; round++)
        {
            page.RunUntilIdle(10);
        }

        return new System.WeakReference(context);
    }

    // Everything here makes a host-wide object hold something of the document.
    private const string Busy = "<!doctype html><style>@media (min-width:1px){p{color:red}}</style><p>p</p><img src=x.png loading=lazy><canvas></canvas><script>"
        + "matchMedia('(min-width:1px)').onchange = () => 1; localStorage.a = 1; addEventListener('storage', () => 1); new BroadcastChannel('c').onmessage = () => 1;"
        + "document.querySelector('canvas').getContext('2d').fillRect(0, 0, 1, 1); setInterval(() => 1, 10); requestAnimationFrame(() => 1); document.body.offsetHeight;"
        + "location.reload();</script>";

    [Theory]
    [InlineData("<script>location.reload()</script>")]
    [InlineData(Busy)]
    [InlineData("<meta http-equiv=refresh content=0>" + Busy)]
    [InlineData("<meta http-equiv=Refresh content='0; url=index.html'>")]
    public void A_page_that_reloads_forever_stays_bounded_and_can_be_left(string html)
    {
        var files = new MapResolver().Add("/index.html", html).Add("/b.html", Second);
        var documents = new System.Collections.Generic.List<System.WeakReference>();
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, StepBudget = 20 });
        page.Navigable.DocumentActivated += c => documents.Add(new System.WeakReference(c));
        for (int round = 0; documents.Count < 60 && round < 10_000; round++)
        {
            page.RunUntilIdle(10);
        }

        Assert.True(documents.Count >= 60, "the page stopped after " + documents.Count);
        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();
        Assert.InRange(documents.Count(d => d.IsAlive), 0, 3);
        _ = page.Navigable.NavigateAsync(new System.Uri(Pages.Root, "b.html"));
        for (int round = 0; page.Url.AbsolutePath != "/b.html" && round < 1_000; round++)
        {
            page.RunUntilIdle(10);
        }

        Assert.Equal("/b.html", page.Url.AbsolutePath);
    }

    [Theory]
    [InlineData("5;url=/b.html", "/b.html")]
    [InlineData(" 5.9 , URL = 'b.html'ignored", "/b.html")]
    [InlineData("5 b.html", "/b.html")]
    [InlineData(".5;url=\"b.html", "/b.html")]
    [InlineData("5;urn.html", "/urn.html")]
    [InlineData("soon; url=b.html", null)]
    [InlineData("5url=b.html", null)]
    [InlineData("5; url=javascript:console.log('ran')", null)]
    public void A_meta_refresh_goes_after_its_delay_and_replaces_the_entry(string content, string? path)
    {
        var files = new MapResolver().Add("/b.html", Second).Add("/urn.html", Second);
        using HeadlessPage page = Pages.Open(files, "<meta http-equiv=refresh content=\"" + content.Replace("\"", "&quot;") + "\">");
        if (!content.StartsWith('.'))
        {
            page.RunUntilIdle(4_000);
            Assert.Equal("/index.html", page.Url.AbsolutePath);
        }

        page.RunUntilIdle(10_000);
        Assert.Equal(path ?? "/index.html", page.Url.AbsolutePath);
        Assert.Equal(1, page.Navigable.HistoryLength);
    }

    [Fact]
    public void The_first_refresh_wins_one_added_by_script_counts_and_stop_cancels_it()
    {
        var files = new MapResolver().Add("/b.html", Second).Add("/c.html", Second);
        using HeadlessPage page = Pages.Open(files, "<p>p</p>");
        Eval(page, "document.head.innerHTML = '<meta http-equiv=refresh content=\"2;url=b.html\"><meta http-equiv=refresh content=\"1;url=c.html\">'");
        page.RunUntilIdle(5_000);
        Assert.Equal("/b.html", page.Url.AbsolutePath);
        Eval(page, "const m = document.createElement('meta'); m.httpEquiv = 'refresh'; m.content = '2;url=c.html'; document.head.append(m)");
        page.Navigable.Stop();
        page.RunUntilIdle(5_000);
        Assert.Equal("/b.html", page.Url.AbsolutePath);
    }

    [Fact]
    public void Pageshow_fires_at_load_on_the_first_document()
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), "<script>addEventListener('load', () => console.log('load')); addEventListener('pageshow', e => console.log('pageshow ' + e.persisted));</script>");
        Assert.Equal("load,pageshow false", Log(page));
    }

    [Fact]
    public void A_fragment_scrolls_to_its_element_at_load_and_on_navigation()
    {
        var files = new MapResolver().Add("/b.html", "<body style=margin:0><div style=height:2000px></div><p id='two words'>t</p><a name=named></a><div style=height:2000px></div>");
        using HeadlessPage page = Pages.Open(files, First);
        Eval(page, "location.href = 'b.html#two%20words'");
        page.RunUntilIdle();
        // The paragraph follows 2000 px of content and its own 16 px margin.
        Assert.Equal("2016", Eval(page, "String(Math.round(scrollY))"));
        Eval(page, "location.hash = 'top'");
        Assert.Equal("0", Eval(page, "String(scrollY)"));
        Eval(page, "location.hash = 'named'");
        Assert.NotEqual("0", Eval(page, "String(scrollY)"));
    }

    [Fact]
    public void The_first_document_is_fetched_with_the_seeded_cookies_and_its_own_are_kept()
    {
        var jar = new RecursiveAI.OneWebRuntime.Cookies.CookieJar();
        var resolver = new CookieEcho();
        var url = new System.Uri(Pages.Root, "index.html");
        using (HeadlessPage.Load(url, new HeadlessOptions { Resolver = resolver, Cookies = jar }))
        {
        }

        using HeadlessPage again = HeadlessPage.Load(url, new HeadlessOptions { Resolver = resolver, Cookies = jar });
        Assert.Equal([null, "seen=1"], resolver.Sent);
        Assert.Equal("seen=1", Eval(again, "document.cookie"));
    }

    private sealed class CookieEcho : RecursiveAI.OneWebRuntime.Host.IResourceResolver
    {
        public System.Collections.Generic.List<string?> Sent { get; } = [];

        public System.Threading.Tasks.ValueTask<RecursiveAI.OneWebRuntime.Host.ResourceResponse> FetchAsync(RecursiveAI.OneWebRuntime.Host.ResourceRequest request, System.Threading.CancellationToken cancellationToken)
        {
            Sent.Add(request.Headers.FirstOrDefault(h => h.Key.Equals("cookie", System.StringComparison.OrdinalIgnoreCase)).Value);
            return new(new RecursiveAI.OneWebRuntime.Host.ResourceResponse(200, new System.IO.MemoryStream("<p>x</p>"u8.ToArray()))
            {
                FinalUrl = request.Url,
                Headers = [new("Content-Type", "text/html"), new("Set-Cookie", "seen=1; Secure")],
            });
        }

        public System.Threading.Tasks.ValueTask<RecursiveAI.OneWebRuntime.Host.IWebSocketChannel> ConnectWebSocketAsync(System.Uri url, System.Collections.Generic.IReadOnlyList<string> protocols, string? initiatorOrigin, System.Threading.CancellationToken cancellationToken) =>
            throw new RecursiveAI.OneWebRuntime.Host.ResourceResolverException("no sockets");
    }

    private sealed class Taker : RecursiveAI.OneWebRuntime.Host.INavigationPolicy
    {
        public System.Collections.Generic.List<string> Taken { get; } = [];

        public RecursiveAI.OneWebRuntime.Host.NavigationDecision Decide(RecursiveAI.OneWebRuntime.Host.NavigationRequest request)
        {
            Taken.Add(request.Url.AbsoluteUri);
            return RecursiveAI.OneWebRuntime.Host.NavigationDecision.Handled;
        }
    }
}
