using System;
using System.Collections.Generic;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>
/// The platform runs a frame's script in more ways than by calling its callbacks: proxy traps, getters, coercions, thenables, iterators and
/// custom element reactions, some while the page's task or document is the current one. Whichever way, what that script sends, hears, opens
/// and starts is the frame's.
/// </summary>
public sealed class FrameCallerTrapTests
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

    private const string Style = "style='display:block;width:300px;height:40px;margin:0;padding:0;border:0'";

    // What the platform decides by who is calling. "ran" shows that the way was taken at all.
    private const string Probe = """
        let done = false;
        function probe() {
          if (done) return; done = true;
          const t = f => { try { f() } catch (e) { } };
          t(() => parent.postMessage('ran', '*'));
          t(() => new BroadcastChannel('c').postMessage('from frame'));
          t(() => { new BroadcastChannel('d').onmessage = e => parent.postMessage('heard ' + e.data, '*') });
          t(() => { new Worker('https://app.test/w.js').onmessage = e => parent.postMessage('page worker', '*') });
          t(() => { if (open('https://app.test/dest', '_blank')) parent.postMessage('opened', '*') });
          t(() => open('https://app.test/dest', '_top'));
        }
        const b = document.getElementById('b');
        const trap = value => ({ get(t, k) { probe(); return Reflect.get(t, k) }, ...value });
        """;

    private static readonly Dictionary<string, (string Script, string Act)> Ways = new()
    {
        // Proxy traps.
        ["getPrototypeOf trap of a listener"] = ("b.addEventListener('click', new Proxy({ handleEvent() {} }, { getPrototypeOf() { probe(); return null } }))", "click"),
        ["get trap of a listener"] = ("b.addEventListener('click', new Proxy({ handleEvent() {} }, trap()))", "click"),
        ["apply trap of a listener"] = ("b.addEventListener('click', new Proxy(function () {}, { apply() { probe() } }))", "click"),
        ["get trap of an observed object"] = ("b.onclick = () => new MutationObserver(() => {}).observe(document.body, new Proxy({ childList: true }, trap()))", "click"),
        // Getters.
        ["handleEvent getter"] = ("b.addEventListener('click', { get handleEvent() { probe(); return () => {} } })", "click"),
        ["getter of a thrown error"] = ("b.onclick = () => { throw { get message() { probe(); return 'm' }, get stack() { probe(); return 's' }, toString() { probe(); return 'e' } } }", "click"),
        // Coercions.
        ["toString"] = ("b.onclick = () => { document.title = { toString() { probe(); return 't' } } }", "click"),
        ["valueOf"] = ("b.onclick = () => scrollTo(0, { valueOf() { probe(); return 0 } })", "click"),
        ["Symbol.toPrimitive"] = ("b.onclick = () => { document.title = { [Symbol.toPrimitive]() { probe(); return 't' } } }", "click"),
        // Thenables: read by the platform after the callback that returned them has ended.
        ["then of what pull returns, after a click"] = ("b.onclick = () => new ReadableStream({ pull: () => ({ get then() { probe(); return undefined } }) })", "click"),
        // Iterators.
        ["iterator"] = ("b.onclick = () => new Blob({ [Symbol.iterator]() { probe(); return [][Symbol.iterator]() } })", "click"),
        // Custom elements.
        ["constructor"] = ("b.onclick = () => { customElements.define('x-c', class extends HTMLElement { constructor() { super(); probe() } }); document.createElement('x-c') }", "click"),
        ["prototype read at definition"] = ("b.onclick = () => customElements.define('x-p', new Proxy(class extends HTMLElement {}, { get(t, k) { probe(); return Reflect.get(t, k) } }))", "click"),
        ["reaction to the user's edit"] = ("customElements.define('x-e', class extends HTMLElement { disconnectedCallback() { probe() } }); const ed = document.createElement('div'); ed.contentEditable = 'true'; ed.style = 'display:block;width:300px;height:40px'; ed.innerHTML = 'a<x-e>bb</x-e>c'; document.body.prepend(ed); ed.onfocus = () => setTimeout(() => getSelection().selectAllChildren(ed))", "delete"),
        // No act of the user: the page removes the frame.
        ["getPrototypeOf trap on removal"] = ("addEventListener('pagehide', new Proxy({ handleEvent() {} }, { getPrototypeOf() { probe(); return null } }))", "remove"),
    };

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string way in Ways.Keys)
        {
            foreach (string frame in new[] { "other", "sandboxed", "nested" })
            {
                data.Add(way, frame);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_frames_script_is_the_frames_however_it_is_reached(string way, string frame)
    {
        (string script, string act) = Ways[way];
        const string Iframe = "<iframe style='border:0;display:block;width:300px;height:200px' src=";
        // Nested: the frame is in a frame of its own origin, which the page shows; it reports to the page all the same.
        string shown = frame == "nested" ? "/mid.html" : "/x.html";
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><body style=margin:0><script>window.got = []; window.heard = [];"
                + "onmessage = e => got.push((e.source === window ? 'page' : e.source === null ? 'gone' : 'frame') + ' ' + e.origin + ' ' + e.data);"
                + "new BroadcastChannel('c').onmessage = e => heard.push(e.data)</script>"
                + Iframe + "'https://other.test" + shown + "'" + (frame == "sandboxed" ? " sandbox=allow-scripts" : "") + " id=f></iframe>")
            .Add("/mid.html", "<!doctype html><body style=margin:0><script>onmessage = e => parent.postMessage(e.data, '*')</script>" + Iframe + "/x.html></iframe>")
            .Add("/x.html", $"<!doctype html><body style=margin:0><button id=b {Style}>go</button><script>{Probe.Replace("parent.postMessage", "top.postMessage", StringComparison.Ordinal)}{script}</script>")
            .Add("/w.js", "postMessage('ran')", "text/javascript")
            .Add("/dest", "<!doctype html>dest");
        var windows = new Windows();
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/index.html"), new HeadlessOptions { Resolver = files, Windows = windows });
        windows.Page = page;
        page.RunUntilIdle(1000);

        if (act == "remove")
        {
            page.Script.MainWorld.Evaluate("setTimeout(() => f.remove())");
        }
        else if (act.Length > 0)
        {
            page.Interact(input =>
            {
                input.ClickAt(5, 10);
                if (act == "delete")
                {
                    page.RunUntilIdle(1000);
                    input.PressKey("Backspace");
                }
            });
        }

        page.RunUntilIdle(1000);
        page.Script.MainWorld.Evaluate("new BroadcastChannel('d').postMessage('from page')");
        page.RunUntilIdle(1000);

        string got = page.Script.MainWorld.Evaluate("got.join('|')").ToString()!;
        string heard = page.Script.MainWorld.Evaluate("heard.join()").ToString()!;
        string origin = frame == "sandboxed" ? "null" : "https://other.test";
        // Neither way between the frame and the page's channels, and no script of the page's origin as the frame's worker.
        Assert.Equal("", heard);
        Assert.DoesNotContain("heard from page", got, StringComparison.Ordinal);
        Assert.DoesNotContain("page worker", got, StringComparison.Ordinal);
        // A removed frame has no window left to be the source, and what it sends may go nowhere.
        if (act != "remove")
        {
            Assert.Contains($"frame {origin} ran", got, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("page ", got, StringComparison.Ordinal);
        Assert.DoesNotContain("https://app.test", got, StringComparison.Ordinal);
        if (frame == "sandboxed")
        {
            Assert.Empty(windows.Requests);
            Assert.Equal("/index.html", page.Url.AbsolutePath);
        }
    }
}
