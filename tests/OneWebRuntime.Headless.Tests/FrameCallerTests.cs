using System;
using System.Collections.Generic;
using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>
/// A frame's listener that runs in a task of the page around it (input, its frame being removed, the page dispatching at it) runs as the
/// frame (HTML "prepare to run script"): what it sends, hears, opens and starts is the frame's.
/// </summary>
public sealed class FrameCallerTests
{
    private sealed class Windows : IWindowHost
    {
        public HeadlessPage? Page { get; set; }

        public List<WindowOpenRequest> Requests { get; } = [];

        public bool AllowsPopups => true;

        public Navigable? Open(WindowOpenRequest request)
        {
            Requests.Add(request);
            return Navigable.Create(Page!.Navigable.Host);
        }
    }

    private const string App = "https://app.test";
    private const string Other = "https://other.test";
    private const string Style = "style='display:block;width:300px;height:40px;margin:0;padding:0;border:0'";

    // Everything here is what the platform decides by who is calling. It is reported from a task of the frame's own, and what arrives
    // later adds to it.
    private const string Probe = """
        const seen = {}; let ran = false;
        const report = () => parent.postMessage('seen ' + Object.entries(seen).map(e => e.join('=')).sort().join(' '), '*');
        function probe(now) {
          if (ran) return; ran = true;
          const t = (name, f) => { try { seen[name] = String(f()) } catch (e) { seen[name] = e.name } };
          t('sent', () => parent.postMessage('sent', '*'));
          new BroadcastChannel('c').postMessage('from frame');
          new BroadcastChannel('d').onmessage = e => { parent.postMessage('heard ' + e.data, '*') };
          t('href', () => location.href.split('/')[2]);
          t('worker', () => { new Worker('https://app.test/w.js').onmessage = e => { seen.pageWorker = e.data }; return 'started' });
          t('open', () => open('https://app.test/dest', '_blank') && 'window');
          // With the user's act a frame may take the page somewhere unless it is sandboxed.
          if (self.origin === 'null') t('top', () => open('https://app.test/dest', '_top') && 'window');
          if (now) report(); else setTimeout(report, 50);
        }
        """;

    public static TheoryData<string, bool> Ways()
    {
        var data = new TheoryData<string, bool>();
        foreach (string way in new[] { "click", "pointerdown", "pointerover", "key", "input", "focus", "wheel", "drag", "object", "proxy", "bound", "attribute", "removed" })
        {
            data.Add(way, false);
            data.Add(way, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void A_frame_of_another_origin_runs_as_itself(string way, bool sandboxed)
    {
        string listen = way switch
        {
            "click" => "b.onclick = () => probe()",
            "pointerdown" => "b.onpointerdown = () => probe()",
            "pointerover" => "b.onpointerover = () => probe()",
            "key" => "i.onkeydown = () => probe()",
            "input" => "i.oninput = () => probe()",
            "focus" => "i.onfocus = () => probe()",
            "wheel" => "addEventListener('wheel', () => probe())",
            "drag" => "d.ondragstart = () => probe()",
            "object" => "b.addEventListener('click', { __proto__: null, handleEvent: () => probe() })",
            "proxy" => "b.addEventListener('click', new Proxy(function () { probe() }, {}))",
            "bound" => "b.addEventListener('click', probe.bind(null, false))",
            "attribute" => "b.setAttribute('onclick', 'probe()')",
            _ => "onpagehide = () => probe(true)",
        };
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><body style=margin:0><script>window.got = []; window.heard = [];"
                + "onmessage = e => got.push((e.source === f.contentWindow ? 'frame ' : e.source === window ? 'page ' : '? ') + e.origin + ' ' + e.data);"
                + "new BroadcastChannel('c').onmessage = e => heard.push(e.data)</script>"
                + "<iframe id=f style='border:0;display:block;width:300px;height:200px' src='" + Other + "/x.html'"
                + (sandboxed ? " sandbox=allow-scripts" : "") + "></iframe>")
            .Add("/x.html", $"<!doctype html><body style='margin:0;height:2000px'><button id=b {Style}>go</button><input id=i {Style}><div id=d draggable=true {Style}>drag</div><script>{Probe}{listen}</script>")
            .Add("/w.js", "postMessage('ran')", "text/javascript")
            .Add("/dest", "<!doctype html>dest");
        var windows = new Windows();
        using HeadlessPage page = HeadlessPage.Load(new Uri(App + "/index.html"), new HeadlessOptions { Resolver = files, Windows = windows });
        windows.Page = page;
        page.RunUntilIdle();

        if (way == "removed")
        {
            page.Script.MainWorld.Evaluate("setTimeout(() => f.remove())");
        }
        else
        {
            page.Interact(input =>
            {
                switch (way)
                {
                    case "pointerover": input.MoveTo(10, 10); break;
                    case "key": input.ClickAt(10, 60); input.PressKey("a"); break;
                    case "input": input.ClickAt(10, 60); input.TypeText("a"); break;
                    case "focus": input.ClickAt(10, 60); break;
                    case "wheel": input.Wheel(10, 150, 0, 100); break;
                    case "drag": input.MoveTo(10, 100); input.PressButton(); input.MoveTo(50, 100); input.MoveTo(120, 100); input.ReleaseButton(); break;
                    default: input.ClickAt(10, 10); break;
                }
            });
        }

        page.RunUntilIdle(1000);
        page.Script.MainWorld.Evaluate("new BroadcastChannel('d').postMessage('from page')");
        page.RunUntilIdle(1000);

        Assert.Equal(App + "/index.html", page.Url.AbsoluteUri);
        // Neither what the frame says on a channel is heard by the page, nor the other way round.
        Assert.Equal("", page.Script.MainWorld.Evaluate("heard.join()").ToString());
        Assert.DoesNotContain("heard from page", page.Script.MainWorld.Evaluate("got.join()").ToString(), StringComparison.Ordinal);
        // A removed frame has no window to report from, and opens nothing.
        if (way == "removed")
        {
            Assert.Empty(windows.Requests);
            return;
        }

        string origin = sandboxed ? "null" : Other;
        string[] got = page.Script.MainWorld.Evaluate("got.join('|')").ToString()!.Split('|');
        Assert.Equal($"frame {origin} sent", got[0]);
        string open = sandboxed ? "open=null" : "open=window";
        Assert.StartsWith($"frame {origin} seen href=other.test {open} ", got[1]);
        // Neither the page's script as the frame's worker (refused, or never heard from) nor what the page broadcasts.
        Assert.DoesNotContain("pageWorker", got[^1]);
        Assert.DoesNotContain(got, message => message.Contains("heard from page", StringComparison.Ordinal));
        Assert.Equal(sandboxed ? 0 : 1, windows.Requests.Count);
    }

    [Fact]
    public void A_frames_listener_the_page_dispatches_to_runs_as_the_frame()
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><body><script>onmessage = e => window.from = e.source === f.contentWindow</script><iframe id=f src=/x.html></iframe>")
            .Add("/x.html", "<!doctype html><body><script>addEventListener('z', () => parent.postMessage('m', '*'))</script>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(App + "/index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();

        page.Script.MainWorld.Evaluate("setTimeout(() => f.contentWindow.dispatchEvent(new Event('z')))");
        page.RunUntilIdle(1000);

        Assert.Equal("true", page.Script.MainWorld.Evaluate("String(window.from)").ToString());
    }
}
