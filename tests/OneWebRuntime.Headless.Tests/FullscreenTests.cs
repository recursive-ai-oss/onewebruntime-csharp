using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>The Fullscreen API: what a page may ask, what the host is told, and that the screen is always the host's to take back.</summary>
public sealed class FullscreenTests
{
    private sealed class Screen : IFullscreenHost
    {
        public bool Refuse { get; set; }

        public List<string> Told { get; } = [];

        public bool Enter(FullscreenRequest request)
        {
            Told.Add("enter " + request.Element.LocalName + " " + request.Origin);
            return !Refuse;
        }

        public void Exit(Navigable window) => Told.Add("exit");
    }

    // Writes down what happens, as the page hears it.
    private const string Listen =
        "<script>var log = []; var say = m => top.log.push(m);"
        + "for (const t of ['fullscreenchange', 'fullscreenerror']) document.addEventListener(t, e => say((window === top ? '' : 'frame:') + t + ' ' + e.target.tagName));"
        + "var go = e => (e || document.getElementById('box')).requestFullscreen().then(() => say('taken'), x => say(x.name));</script>";

    private const string Box = "<body style='margin:0'><div id=box style='width:100px;height:50px'></div>" + Listen;

    private static HeadlessPage Open(MapResolver files, string html, Screen screen)
    {
        files.Add("/index.html", html);
        HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Fullscreen = screen });
        page.RunUntilIdle();
        return page;
    }

    private static string Eval(HeadlessPage page, string script)
    {
        string result = page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
        page.RunUntilIdle(100);
        return result;
    }

    // As after a click of the person's.
    private static void Act(HeadlessPage page, string script)
    {
        page.RunOnLoop(() =>
        {
            page.Script.NotifyUserActivation();
            return true;
        });
        Eval(page, script);
    }

    private static string Log(HeadlessPage page) => Eval(page, "log.splice(0).join()");

    private const string State =
        "(b => [document.fullscreenElement === b, b.matches(':fullscreen'), b.matches(':-webkit-full-screen'), b.matches(':modal'), getComputedStyle(b).position, b.getBoundingClientRect().width, b.getBoundingClientRect().height, document.adoptedStyleSheets.length].join())(document.getElementById('box'))";

    [Fact]
    public void An_element_fills_the_viewport_after_a_click_and_goes_back()
    {
        var screen = new Screen();
        using HeadlessPage page = Open(new MapResolver(), Box, screen);
        Eval(page, "go()");
        Assert.Equal("TypeError,fullscreenerror DIV", Log(page));
        Assert.Empty(screen.Told);

        Act(page, "go(); say(String(document.fullscreenElement))");
        Assert.Equal("null,taken,fullscreenchange DIV", Log(page));
        Assert.Equal("true,true,true,true,fixed,800,600,0", Eval(page, State));
        Assert.True(page.Navigable.IsFullscreen);

        // The page's own list of sheets stays its own, and replacing it leaves the element as it is shown.
        Eval(page, "const s = new CSSStyleSheet(); s.replaceSync('#box { width: 3px !important }'); document.adoptedStyleSheets = [s]");
        Assert.Equal("true,true,true,true,fixed,800,600,1", Eval(page, State));

        // The activation was spent.
        Assert.Equal("false", Eval(page, "String(navigator.userActivation.isActive)"));
        Eval(page, "document.exitFullscreen()");
        Assert.Equal("fullscreenchange DIV", Log(page));
        Assert.Equal("false,false,false,false,static,3,50,1", Eval(page, State));
        Assert.False(page.Navigable.IsFullscreen);
        Assert.Equal(["enter div https://headless.test", "exit"], screen.Told);
    }

    [Fact]
    public void The_host_refuses_and_takes_the_screen_back_whatever_the_page_does()
    {
        var screen = new Screen { Refuse = true };
        using HeadlessPage page = Open(new MapResolver(), Box, screen);
        Act(page, "go()");
        Assert.Equal("TypeError,fullscreenerror DIV", Log(page));
        Assert.False(page.Navigable.IsFullscreen);

        screen.Refuse = false;
        Eval(page, "Object.defineProperty(Navigator.prototype, 'userActivation', { get: () => ({ isActive: true }) });"
            + "document.addEventListener('fullscreenchange', () => { if (!document.fullscreenElement) go(); })");
        Act(page, "go()");
        Log(page);

        // Another click not yet used when the person leaves: it counts for nothing afterwards.
        page.RunOnLoop(() =>
        {
            page.Script.NotifyUserActivation();
            return true;
        });
        screen.Told.Clear();
        page.Navigable.ExitFullscreen();
        Assert.False(page.Navigable.IsFullscreen);
        page.RunUntilIdle(100);
        Assert.Equal("fullscreenchange DIV,TypeError,fullscreenerror DIV", Log(page));
        Assert.Equal("false,false,false,false,static,100,50,0", Eval(page, State));
        Assert.Empty(screen.Told);

        // Asked before the person left, answered after: refused.
        page.RunOnLoop(() =>
        {
            page.Script.NotifyUserActivation();
            page.Script.Engine.Evaluate("go()");
            page.Navigable.ExitFullscreen();
            return true;
        });
        page.RunUntilIdle(100);
        Assert.False(page.Navigable.IsFullscreen);
    }

    [Theory]
    [InlineData("document.getElementById('box').remove()")]
    [InlineData("location.href = 'other.html'")]
    public void Removing_the_element_or_leaving_the_document_leaves(string script)
    {
        var screen = new Screen();
        using HeadlessPage page = Open(new MapResolver().Add("/other.html", "<p></p>"), Box, screen);
        Act(page, "go()");
        Eval(page, script);
        Assert.False(page.Navigable.IsFullscreen);
        Assert.Equal("exit", screen.Told[^1]);
        Assert.Equal("true", Eval(page, "String(document.fullscreenElement === null)"));
    }

    [Theory]
    [InlineData("https://headless.test", "", null, true)]
    [InlineData("https://other.test", "", null, false)]
    [InlineData("https://other.test", "allowfullscreen", null, true)]
    [InlineData("https://other.test", "allow=fullscreen", null, true)]
    [InlineData("https://other.test", "allow=\"fullscreen 'none'\" allowfullscreen", null, false)]
    [InlineData("https://other.test", "allow=\"fullscreen https://third.test\"", null, false)]
    [InlineData("https://other.test", "allowfullscreen", "camera=(), fullscreen=(self)", false)]
    [InlineData("https://other.test", "allowfullscreen", "fullscreen=(self \"https://other.test\")", true)]
    [InlineData("https://headless.test", "allowfullscreen", "fullscreen=()", false)]
    [InlineData("https://headless.test", "sandbox=allow-scripts", null, false)]
    public void A_frame_takes_the_screen_only_where_policy_lets_it(string origin, string attributes, string? header, bool allowed)
    {
        var files = new MapResolver().Add("/in.html", "<body><div id=box></div><script>"
            + "const tell = m => parent.postMessage(m, '*'); addEventListener('message', () => document.exitFullscreen());"
            + "document.onfullscreenchange = () => tell('frame changed ' + !!document.fullscreenElement); tell('enabled ' + document.fullscreenEnabled);</script>");
        if (header is not null)
        {
            files.AddHeader("/index.html", "Permissions-Policy", header);
        }

        var screen = new Screen();
        using HeadlessPage page = Open(files, "<body style='margin:0'><iframe " + attributes + " src='" + origin + "/in.html' style='width:300px;height:100px'></iframe>"
            + "<script>var log = []; onmessage = e => log.push(e.data); document.onfullscreenchange = () => log.push('parent changed ' + !!document.fullscreenElement)</script>", screen);
        Assert.Equal("enabled " + (allowed ? "true" : "false"), Log(page));

        void InFrame(string script)
        {
            page.RunOnLoop(() =>
            {
                var context = page.Navigable.Children[0].ActiveContext;
                context.NotifyUserActivation();
                context.JsRealm.Evaluate(script);
                return true;
            });
            page.RunUntilIdle(100);
        }

        InFrame("document.getElementById('box').requestFullscreen().catch(e => tell(e.name))");
        const string Frame = "(f => [document.fullscreenElement === f, f.getBoundingClientRect().width].join())(document.querySelector('iframe'))";
        if (!allowed)
        {
            Assert.Equal("TypeError", Log(page));
            Assert.Empty(screen.Told);
            return;
        }

        // The frame's element fills the screen with it.
        Assert.Equal("parent changed true,frame changed true", Log(page));
        Assert.Equal("true,800", Eval(page, Frame));

        // Leaving from inside leaves all the way out.
        InFrame("document.exitFullscreen()");
        Assert.Equal("parent changed false,frame changed false", Log(page));
        Assert.StartsWith("false,30", Eval(page, Frame), StringComparison.Ordinal);
        Assert.Equal("exit", screen.Told[^1]);

        InFrame("document.getElementById('box').requestFullscreen()");
        Eval(page, "document.querySelector('iframe').remove()");
        Assert.False(page.Navigable.IsFullscreen);
        Assert.Equal("exit", screen.Told[^1]);
    }

    [Fact]
    public void Nothing_is_left_over_the_page_after_the_element_shown_is_removed()
    {
        using HeadlessPage page = Open(new MapResolver(), Box + "<button id=b style='display:block' onclick=\"log.push('clicked')\">b</button>", new Screen());
        Act(page, "var el = document.getElementById('box'); go()");
        Eval(page, "el.remove(); log.length = 0");
        page.Interact(input => input.ClickAt(11, 10));
        page.RunUntilIdle(100);
        Assert.EndsWith("clicked", Log(page), StringComparison.Ordinal);
    }

    [Fact]
    public void Promises_of_a_removed_frames_document_are_heard()
    {
        var files = new MapResolver().Add("/in.html", "<div id=box></div>" + Listen).Add("/other.html", "");
        using HeadlessPage page = Open(files, "<script>var log = []; var frame = () => document.querySelector('iframe'); var heard = n => [() => log.push(n + ' done'), e => log.push(n + ' ' + e.name)];</script>"
            + "<iframe allowfullscreen src='in.html'></iframe>", new Screen());
        var seen = new List<string>();
        string Try(string script)
        {
            Eval(page, "var w = frame().contentWindow, d = frame().contentDocument, box = d.getElementById('box')");
            Act(page, script);
            string r = Log(page);
            Eval(page, "frame()?.remove(); document.body.insertAdjacentHTML('beforeend', '<iframe allowfullscreen src=in.html></iframe>')");
            return r;
        }
        seen.Add(Try("log.push('sync')"));
        seen.Add(Try("frame().remove(); w.Promise.resolve().then(...heard('resolved'))"));
        seen.Add(Try("var p = new w.Promise(r => w.r = r); p.then(...heard('later')); var r = w.r; frame().remove(); r()"));
        seen.Add(Try("frame().remove(); box.requestFullscreen().then(...heard('enter'))"));
        seen.Add(Try("frame().remove(); d.exitFullscreen().then(...heard('exit'))"));
        seen.Add(Try("box.requestFullscreen().then(...heard('pending')); frame().remove()"));
        seen.Add(Try("d.exitFullscreen().then(...heard('live'))"));
        Assert.Equal("sync | resolved done | later done | enter TypeError | exit TypeError | pending TypeError | live TypeError", string.Join(" | ", seen));
    }

    [Fact]
    public void The_page_behind_has_no_scrollbars_and_keeps_its_style_attribute()
    {
        using HeadlessPage page = Open(new MapResolver(), Box + "<div style='height:2000px'></div>", new Screen());
        const string Root = "[getComputedStyle(document.documentElement).overflowY, document.documentElement.getAttribute('style'), document.adoptedStyleSheets.length].join()";
        Act(page, "go()");
        Assert.Equal("hidden,,0", Eval(page, Root));
        Eval(page, "document.adoptedStyleSheets = []");
        Assert.Equal("hidden,,0", Eval(page, Root));
        Eval(page, "document.exitFullscreen()");
        Assert.Equal("visible,,0", Eval(page, Root));
        // The root element itself scrolls as before.
        Act(page, "document.documentElement.requestFullscreen()");
        Assert.Equal("visible,,0", Eval(page, Root));
    }

    // As a window does it: the larger viewport after Enter, the windowed one back inside Exit.
    private sealed class Window : IFullscreenHost
    {
        public HeadlessPage? Page { get; set; }

        public bool Enter(FullscreenRequest request) => true;

        public void Exit(Navigable window) => Page!.Resize(800, 600);
    }

    [Theory]
    [InlineData("document.exitFullscreen()")]
    [InlineData("document.getElementById('box').remove()")]
    public void The_scroll_position_comes_back_after_full_screen(string leave)
    {
        var window = new Window();
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions
        {
            Resolver = new MapResolver().Add("/index.html", Box + "<div style='height:2000px'></div>"),
            Fullscreen = window,
        });
        window.Page = page;
        page.RunUntilIdle();
        // Further down than the taller viewport goes.
        Eval(page, "scrollTo(0, 1400)");
        string before = Eval(page, "String(scrollY)");
        Act(page, "go()");
        page.RunOnLoop(() =>
        {
            page.Resize(1600, 1200);
            return true;
        });
        page.RunUntilIdle(100);
        Eval(page, leave);
        Assert.Equal(before, Eval(page, "String(scrollY)"));
    }

    [Theory]
    [InlineData("https://headless.test")]
    [InlineData("https://other.test")]
    public void Clicks_and_keys_reach_what_a_full_screen_frame_shows(string origin)
    {
        const string Inside = "<body style='margin:0'><button id=b style='display:block;width:100px;height:40px' onclick='document.body.requestFullscreen()'>full</button>"
            + "<input id=i style='position:absolute;left:600px;top:400px;width:100px;height:40px'><div id=far style='position:absolute;left:700px;top:550px;width:90px;height:40px'></div>"
            + "<script>far.onclick = () => top.postMessage('far', '*'); i.onkeydown = e => top.postMessage('key ' + e.key, '*'); i.oninput = () => top.postMessage('value ' + i.value, '*')</script>";
        var files = new MapResolver().Add("/in.html", Inside);
        using HeadlessPage page = Open(files, "<body style='margin:0'><script>var log = []; onmessage = e => log.push(e.data)</script>"
            + "<div style='height:100px'></div><iframe allowfullscreen src='" + origin + "/in.html' style='margin-left:50px;width:300px;height:100px'></iframe>"
            + "<div style='position:absolute;left:0;top:0;width:800px;height:600px' id=cover></div><script>cover.style.display = 'none'</script>", new Screen());

        page.Interact(input => input.ClickAt(62, 120));
        page.RunUntilIdle(200);
        Assert.True(page.Navigable.IsFullscreen);
        // Where the frame shows these only when it fills the screen.
        page.Interact(input => input.ClickAt(745, 570));
        page.Interact(input => input.ClickAt(650, 420));
        page.Interact(input => input.TypeText("a"));
        page.RunUntilIdle(200);

        Assert.Equal("far,key a,value a", Log(page));
    }
}
