using System;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Frames load into their own navigables; same-origin documents share objects and another origin's are out of reach.</summary>
public sealed class IframeHeadlessTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    private static HeadlessPage Open(MapResolver files, string html)
    {
        HeadlessPage page = Pages.Open(files, html);
        page.RunUntilIdle();
        return page;
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("close")]
    [InlineData("remove")]
    public void A_window_closes_although_a_nested_frame_could_not_be_made(string what)
    {
        var files = new MapResolver().Add("/a.html", "<iframe srcdoc=\"<iframe></iframe>\"></iframe>");
        using HeadlessPage page = Pages.Open(files, "<iframe id=f></iframe>");
        page.RunUntilIdle();
        int frames = 0;
        page.Navigable.FrameAttached += frame =>
        {
            if (++frames != 2)
            {
                return;
            }

            // The second is inside the first, which is inside f.
            if (what == "stop")
            {
                page.Script.Engine.Terminate();
            }
            else if (what == "close")
            {
                page.Navigable.Close();
            }
            else
            {
                Assert.NotNull(frame.Parent);
                frame.Parent!.ContainerElement!.Remove();
            }
        };
        try
        {
            page.RunOnLoop(() => page.Script.Engine.Evaluate("document.getElementById('f').src = 'a.html'"));
            page.RunUntilIdle();
        }
        catch (Exception e) when (e is OneEcma.JsException or OneEcma.JsLimitException or InvalidOperationException)
        {
            // What a stopped engine does to the work under way.
        }

        page.RunOnLoop(() =>
        {
            page.Navigable.Close();
            return true;
        });
        Assert.True(frames >= 2);
        Assert.Empty(page.Navigable.Children);
    }

    [Theory]
    [InlineData("<iframe id=f></iframe>")]
    [InlineData("<iframe id=f srcdoc='<p>x'></iframe>")]
    public void Script_of_a_frame_without_an_address_resolves_requests_against_its_parent(string markup)
    {
        using HeadlessPage page = Open(new MapResolver(), markup);
        Assert.Equal("true", Eval(page, "document.getElementById('f').contentWindow.eval(\"new Request('/m')\").url === new URL('/m', location).href"));
    }

    [Fact]
    public void Frames_load_in_order_and_before_their_parent()
    {
        var files = new MapResolver()
            .Add("/a.html", "<script>parent.console.log('a script')</script><iframe srcdoc=\"<script>top.console.log('inner')</script>\" onload=\"top.console.log('inner element')\"></iframe><body onload=\"parent.console.log('a load')\">");
        using HeadlessPage page = Open(files,
            "<iframe id=blank onload=\"console.log('blank element')\"></iframe><iframe id=a src=a.html onload=\"console.log('a element')\"></iframe>"
            + "<script>console.log('parsed'); addEventListener('load', () => console.log('load'))</script>");
        Assert.Equal("blank element,parsed,a script,inner,inner element,a load,a element,load", Log(page));
    }

    [Theory]
    [InlineData("const e = document.createElement('i'); e.x = 1; const a = d.adoptNode(e); return [a === e, a.x]")]
    [InlineData("const e = document.createElement('i'); e.x = 1; d.body.appendChild(e); return [d.body.lastChild === e, d.body.lastChild.x]")]
    [InlineData("const c = new AbortController(); return [Object.getOwnPropertyDescriptor(w.AbortController.prototype, 'signal').get.call(c) === c.signal, 1]")]
    [InlineData("const s = new URL('https://a.test/?q=1'); const p = s.searchParams; return [Object.getOwnPropertyDescriptor(w.URL.prototype, 'searchParams').get.call(s) === p, 1]")]
    [InlineData("const b = d.body; b.x = 1; f.remove(); return [d.body === b, d.body.x]")]
    [InlineData("let seen; const t = new EventTarget(), ev = new Event('x'); w.EventTarget.prototype.addEventListener.call(t, 'x', new w.Function('e', 'this.seen = e')); t.dispatchEvent(ev); return [t.seen === ev, 1]")]
    [InlineData("let first, second; w.EventTarget.prototype.addEventListener.call(document, 'click', new w.Function('e', 'parent.first = e')); document.addEventListener('click', e => second = e); document.body.click(); return [window.first === second && second instanceof Event, 1]")]
    public void An_object_has_one_script_object_whichever_frame_asks(string script)
    {
        using HeadlessPage page = Open(new MapResolver(), "<iframe id=f></iframe>");
        Assert.Equal("true,1", Eval(page, "(() => { const f = document.getElementById('f'), w = f.contentWindow, d = f.contentDocument; " + script + " })().join()"));
    }

    [Fact]
    public void An_element_of_a_removed_frame_read_again_settles_its_promises()
    {
        using HeadlessPage page = Open(new MapResolver(), "<iframe id=f></iframe>");
        Eval(page, "(() => { const f = document.getElementById('f'), i = f.contentDocument.createElement('img'); i.id = 'i'; document.body.appendChild(i); f.remove(); })()");
        Eval(page, "document.getElementById('i').decode().then(() => console.log('decoded'), () => console.log('rejected'))");
        page.RunUntilIdle();
        Assert.Equal("rejected", Log(page));
    }

    [Fact]
    public void Same_origin_documents_share_objects_and_know_each_other()
    {
        var files = new MapResolver().Add("/a.html", "<p id=p>in a</p><script>window.made = { list: [1, 2] }; parent.fromChild = [3];</script>");
        using HeadlessPage page = Open(files, "<iframe id=f name=side src=a.html></iframe>");
        Assert.Equal("true true true in a true", Eval(page,
            "const f = document.getElementById('f'), w = f.contentWindow; [w.made.list instanceof w.Array, w.parent === window && w.top === window, w.frameElement === f, f.contentDocument.getElementById('p').textContent, fromChild instanceof w.Array].join(' ')"));
        Assert.Equal("1 true true true", Eval(page, "[length, frames[0] === w, window.side === w, f.contentDocument === w.document].join(' ')"));
        Assert.Equal("https://headless.test/a.html b", Eval(page, "const d = f.contentDocument; d.body.append(document.createTextNode('b')); [w.location.href, d.body.lastChild.textContent].join(' ')"));
        Assert.Equal("0 true ", Eval(page, "f.remove(); [length, w.closed, w.parent].join(' ')"));
    }

    [Fact]
    public void Another_origin_gives_only_what_html_allows()
    {
        var files = new MapResolver().Add("/a.html",
            "<p>secret</p><script>window.secret = 1; localStorage.k = 'v'; addEventListener('message', e => { e.source.postMessage([e.data, e.origin, e.source === parent], e.origin) })</script>");
        using HeadlessPage page = Open(files, "<iframe id=f src=https://other.test/a.html></iframe><script>addEventListener('message', e => console.log(JSON.stringify(e.data) + ' ' + e.origin + ' ' + (e.source === f.contentWindow)))</script>");
        Assert.Equal("true", Eval(page, "window.w = f.contentWindow; String(f.contentDocument === null)"));
        foreach (string member in new[] { "w.secret", "w.document", "w.frameElement", "w.localStorage", "w.name", "w.eval", "w.location.href", "w.location.toString", "Object.defineProperty(w, 'x', { value: 1 })", "delete w.location", "w.secret = 2" })
        {
            Assert.Equal("SecurityError", Eval(page, "try { " + member + "; 'reached' } catch (e) { e.name }"));
        }

        Assert.Equal("true true true false ", Eval(page, "[w === f.contentWindow, w.parent === window, w.top === window, w.closed, Object.getPrototypeOf(w)].join(' ')"));
        Eval(page, "w.postMessage('hi', 'https://wrong.test'); w.postMessage('hello', '*')");
        page.RunUntilIdle();
        Assert.Equal("[\"hello\",\"https://headless.test\",true] https://other.test true", Log(page));
    }

    [Fact]
    public void The_window_is_the_same_object_as_a_frame_moves_between_origins_and_back()
    {
        var files = new MapResolver().Add("/a.html", "<script>window.here = 'a'</script>").Add("/b.html", "<script>window.here = 'b'</script>");
        using HeadlessPage page = Open(files, "<iframe id=f></iframe><script>window.w = f.contentWindow;</script>");
        Eval(page, "f.src = 'https://other.test/a.html'");
        page.RunUntilIdle();
        Assert.Equal("true SecurityError", Eval(page, "[w === f.contentWindow, (() => { try { return w.here } catch (e) { return e.name } })()].join(' ')"));
        // javascript: from another origin's asker does not run in the frame.
        Eval(page, "f.src = \"javascript:parent.console.log('ran')\"");
        page.RunUntilIdle();
        Eval(page, "w.location = 'https://headless.test/b.html'");
        page.RunUntilIdle();
        Assert.Equal("true b", Eval(page, "[w === f.contentWindow, w.here].join(' ')"));
        Assert.Equal("", Log(page));
    }

    [Fact]
    public void A_sandboxed_frame_is_opaque_and_runs_script_only_when_allowed()
    {
        const string child = "<script>parent.postMessage([origin, (() => { try { return parent.document.title } catch (e) { return e.name } })(), (() => { try { localStorage.x = 1; return 'stored' } catch (e) { return e.name } })()], '*')</script>";
        var files = new MapResolver().Add("/a.html", child);
        using HeadlessPage page = Open(files, "<script>addEventListener('message', e => console.log(e.origin + ' ' + JSON.stringify(e.data)))</script><iframe sandbox src=a.html></iframe>");
        Assert.Equal("", Log(page));
        Eval(page, "const g = document.createElement('iframe'); g.sandbox = 'allow-scripts'; g.src = 'a.html'; document.body.append(g); window.g = g;");
        page.RunUntilIdle();
        Assert.Equal("null [\"null\",\"SecurityError\",\"SecurityError\"]", Log(page));
        Assert.Equal("null", Eval(page, "String(g.contentDocument)"));
    }

    [Fact]
    public void A_frame_is_laid_out_in_its_element_and_follows_its_size()
    {
        var files = new MapResolver().Add("/a.html", "<style>body{margin:0}div{width:50%;height:20px}@media (max-width:250px){div{height:40px}}</style><div id=d></div>");
        using HeadlessPage page = Open(files, "<body style=margin:0><iframe id=f src=a.html style='width:400px;height:100px;border:5px solid;margin-left:10px'></iframe>");
        const string read = "const w = f.contentWindow, r = w.document.getElementById('d').getBoundingClientRect(); [w.innerWidth, w.innerHeight, r.width, r.height].join(' ')";
        Assert.Equal("400 100 200 20", Eval(page, read));
        Assert.Equal("200 100 100 40", Eval(page, "f.style.width = '200px'; { " + read + " }"));
        page.RunOnLoop(() =>
        {
            Assert.True(page.Navigable.Children[0].TryGetContentRect(out double x, out double y, out double width, out double height));
            Assert.Equal((15d, 5d, 200d, 100d), (x, y, width, height));
            return true;
        });
    }

    [Fact]
    public void Cookies_in_a_frame_are_judged_against_the_page_and_third_party_storage_is_apart()
    {
        var jar = new RecursiveAI.OneWebRuntime.Cookies.CookieJar();
        var now = new System.DateTimeOffset(2000, 1, 1, 0, 0, 0, System.TimeSpan.Zero);
        foreach (string host in new[] { "headless.test", "other.test" })
        {
            var url = new System.Uri("https://" + host + "/");
            var context = new RecursiveAI.OneWebRuntime.Cookies.CookieContext { TopLevelUrl = url };
            jar.SetFromHeader("strict=1; SameSite=Strict; Secure", url, context, now);
            jar.SetFromHeader("none=1; SameSite=None; Secure", url, context, now);
        }

        var files = new MapResolver().Add("/a.html", "<script>localStorage.x = (localStorage.x || '') + 'f'; parent.postMessage(document.cookie + ' ' + localStorage.x, '*')</script>");
        files.Add("/index.html", "<script>addEventListener('message', e => console.log(e.data))</script><iframe src=a.html></iframe><iframe src=https://other.test/a.html></iframe>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Cookies = jar });
        page.RunUntilIdle();
        // The jar blocks third-party cookies by default; the frame of another site sees none.
        Assert.Equal([" f", "strict=1; none=1 f"], page.Console.Select(m => m.Text).Order(System.StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void A_host_reaches_a_frame_of_any_origin_in_its_own_world_and_in_an_isolated_one()
    {
        var files = new MapResolver().Add("/a.html", "<title>inner</title><script>var mine = 1</script>");
        using HeadlessPage page = Pages.Open(files, "<p></p>");
        page.Navigable.InitScripts.Add("var injected = location.href");
        var seen = new System.Collections.Generic.List<string>();
        page.Navigable.FrameAttached += frame => frame.DocumentLoaded += c => seen.Add(frame.Id > 0 ? c.DocumentUrl.AbsoluteUri : "");
        Eval(page, "const f = document.createElement('iframe'); f.src = 'https://other.test/a.html'; document.body.append(f)");
        page.RunUntilIdle();
        Assert.Equal(["https://other.test/a.html"], seen);
        page.RunOnLoop(() =>
        {
            RecursiveAI.OneWebRuntime.Hosting.ScriptingContext frame = page.Navigable.Children[0].ActiveContext;
            Assert.Equal("1 https://other.test/a.html", frame.JsRealm.Evaluate("mine + ' ' + injected").AsString);
            var world = frame.GetOrCreateIsolatedWorld("host");
            Assert.Equal("inner undefined true", world.Evaluate("document.title + ' ' + typeof mine + ' ' + (frameElement === null && parent !== window)").AsString);
            return true;
        });
    }

    [Fact]
    public void A_frame_that_reloads_without_end_stops_at_the_bound()
    {
        var files = new MapResolver().Add("/a.html", "<script>location.reload()</script>");
        using HeadlessPage page = Pages.Open(files, "<iframe src=a.html></iframe>");
        for (int round = 0; round < 2_000 && !page.Console.Any(m => m.Text.StartsWith("A frame was not loaded", System.StringComparison.Ordinal)); round++)
        {
            page.RunUntilIdle(10);
        }

        page.RunUntilIdle(100);
        // One warning, and nothing loads after it.
        Assert.Single(page.Console, m => m.Text.StartsWith("A frame was not loaded", System.StringComparison.Ordinal));
        int loads = 0;
        page.Navigable.Children[0].DocumentActivated += _ => loads++;
        page.RunUntilIdle(1_000);
        Assert.Equal(0, loads);
    }

    [Fact]
    public void A_sandbox_changed_on_the_element_applies_at_the_next_navigation_and_cannot_send_the_page_back()
    {
        var files = new MapResolver().Add("/a.html", "<script>parent.postMessage(origin, '*'); addEventListener('message', () => history.back())</script>");
        using HeadlessPage page = Open(files, "<script>addEventListener('message', e => console.log(e.data))</script><iframe id=f src=a.html></iframe>");
        Eval(page, "history.pushState(1, '', '#one'); f.sandbox = 'allow-scripts'; f.contentWindow.location.reload()");
        page.RunUntilIdle();
        Assert.Equal("https://headless.test,null", Log(page));
        Eval(page, "f.contentWindow.postMessage('back', '*')");
        page.RunUntilIdle();
        Assert.Equal("#one", Eval(page, "location.hash"));
        Assert.Equal("true", Eval(page, "String(f.sandbox.supports('allow-scripts'))"));
    }

    [Fact]
    public void History_back_returns_the_frame_to_its_earlier_document()
    {
        var files = new MapResolver().Add("/a.html", "a").Add("/b.html", "b");
        using HeadlessPage page = Open(files, "<iframe id=f src=a.html></iframe>");
        Eval(page, "f.contentWindow.location.href = 'b.html'");
        page.RunUntilIdle();
        Assert.Equal("2 b", Eval(page, "[history.length, f.contentDocument.body.textContent].join(' ')"));
        Eval(page, "history.back()");
        page.RunUntilIdle();
        Assert.Equal("a https://headless.test/index.html", Eval(page, "[f.contentDocument.body.textContent, location.href].join(' ')"));
    }

    [Fact]
    public void Removing_frames_releases_them_and_a_page_that_frames_itself_stops()
    {
        using HeadlessPage page = Open(new MapResolver(), "<iframe src=index.html></iframe>");
        Assert.Single(page.Navigable.Children);
        Assert.Single(page.Navigable.Children[0].Children);
        Assert.Empty(page.Navigable.Children[0].Children[0].Children);

        var documents = new System.Collections.Generic.List<System.WeakReference>();
        Eval(page, "const g = document.createElement('iframe'); g.id = 'g'; document.body.append(g)");
        page.Navigable.Children[1].DocumentActivated += c => documents.Add(new System.WeakReference(c));
        for (int i = 0; i < 20; i++)
        {
            Eval(page, "g.src = 'https://other.test/index.html?" + i + "'");
            page.RunUntilIdle();
        }

        Eval(page, "g.remove()");
        page.RunUntilIdle();
        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();
        Assert.Single(page.Navigable.Children);
        // Each document of another origin had an engine of its own, which goes with it.
        Assert.Equal(20, documents.Count);
        Assert.InRange(documents.Count(d => d.IsAlive), 0, 1);
    }
}
