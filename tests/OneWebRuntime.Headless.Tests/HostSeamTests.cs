using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What the host is told: of <c>window.print()</c>, and of what each request is for and whether a person started it.</summary>
public sealed class HostSeamTests
{
    private static void Run(HeadlessPage page, string script)
    {
        page.RunOnLoop(() => page.Script.Engine.Evaluate(script));
        page.RunUntilIdle(200);
    }

    private static string Log(HeadlessPage page) => page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate("log.splice(0).join()")));

    [Fact]
    public void Print_calls_the_host_between_beforeprint_and_afterprint_of_the_window_and_its_frames()
    {
        const string listen = "<script>for (const t of ['beforeprint', 'afterprint']) addEventListener(t, () => { top.log.push((window === top ? '' : 'frame:') + t); print(); });</script>";
        var files = new MapResolver()
            .Add("/index.html", "<script>var log = [];</script>" + listen + "<iframe src='in.html'></iframe><iframe id=boxed sandbox='allow-scripts allow-same-origin' src='boxed.html'></iframe>")
            .Add("/in.html", listen)
            .Add("/boxed.html", "<p></p>");
        HeadlessPage? page = null;
        using HeadlessPage loaded = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions
        {
            Resolver = files,
            Print = context => page!.Script.Engine.Evaluate("log.push('print " + context.DocumentUrl.AbsolutePath + "')"),
        });
        page = loaded;
        page.RunUntilIdle();
        Run(page, "print()");
        Assert.Equal("beforeprint,frame:beforeprint,print /index.html,afterprint,frame:afterprint", Log(page));
        Run(page, "document.getElementById('boxed').contentWindow.print()");
        Assert.Equal("", Log(page));
    }

    [Fact]
    public void A_print_the_host_starts_fires_the_events_once_although_the_page_calls_print_in_them()
    {
        var files = new MapResolver().Add("/index.html", "<script>var log = []; onbeforeprint = () => { log.push('beforeprint'); print(); }; onafterprint = () => log.push('afterprint');</script>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Print = _ => Assert.Fail("print() was not ignored") });
        page.RunUntilIdle();
        page.RunOnLoop(() =>
        {
            page.Script.Print(() => page.Script.Engine.Evaluate("log.push('copy')"));
            return true;
        });
        Assert.Equal("beforeprint,copy,afterprint", Log(page));
    }

    private sealed class Recording(MapResolver files) : IResourceResolver
    {
        private readonly List<string> _seen = [];

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (_seen)
            {
                _seen.Add(request.Url.PathAndQuery + " " + request.Destination + (request.IsUserActivated ? " user" : ""));
            }

            return files.FetchAsync(request, cancellationToken);
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            files.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

        public string[] Take()
        {
            lock (_seen)
            {
                string[] seen = _seen.Order(StringComparer.Ordinal).ToArray();
                _seen.Clear();
                return seen;
            }
        }
    }

    [Fact]
    public void Requests_say_their_destination()
    {
        var files = new Recording(new MapResolver()
            .Add("/index.html", "<link rel=stylesheet href=s.css><link rel=preload as=track href=p.vtt><link rel=preload as=fetch href=p.json crossorigin>"
                + "<script src=s.js></script><img src=i.png><iframe src=f.html></iframe><video src=v.webm><track default src=t.vtt></video><audio src=a.webm></audio>"
                + "<script>new Worker('w.js'); new SharedWorker('sw.js'); fetch('data.json');</script>")
            .Add("/s.css", "", "text/css").Add("/s.js", "", "text/javascript").Add("/w.js", "importScripts('imported.js')", "text/javascript")
            .Add("/sw.js", "", "text/javascript").Add("/imported.js", "", "text/javascript").Add("/f.html", ""));
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = new MediaElementTests.Playback() });
        page.RunUntilIdle(1000);
        SpinWait.SpinUntil(() => false, 200);
        page.RunUntilIdle(1000);
        string[] seen = files.Take();
        foreach (string expected in new[]
        {
            "/a.webm audio", "/data.json ", "/f.html iframe", "/i.png image", "/imported.js script", "/p.json ", "/p.vtt track", "/s.css style", "/s.js script",
            "/sw.js sharedworker", "/t.vtt track", "/v.webm video", "/w.js worker",
        })
        {
            Assert.Contains(expected, seen);
        }
    }

    [Fact]
    public void A_navigation_says_whether_the_users_act_started_it()
    {
        var files = new Recording(new MapResolver()
            .Add("/index.html", "<body style='margin:0'><a href=link.html target=f style='display:block;width:50px;height:20px'>link</a><iframe name=f src=f.html></iframe>")
            .Add("/f.html", "").Add("/link.html", "").Add("/script.html", "").Add("/quiet.html", "").Add("/opened.html", "").Add("/next.html", ""));
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        // The renderer also reads an iframe's address as a picture.
        Assert.Equal("/f.html iframe, /index.html document user", string.Join(", ", files.Take().Where(r => r != "/f.html image")));

        Run(page, "frames.f.location.href = 'quiet.html'");
        Assert.Equal(["/quiet.html iframe"], files.Take());
        page.Interact(input => input.ClickAt(10, 10));
        page.RunUntilIdle(200);
        Assert.Equal(["/link.html iframe user"], files.Take());
        page.RunOnLoop(() =>
        {
            page.Script.NotifyUserActivation();
            return true;
        });
        Run(page, "location.href = 'script.html'");
        Assert.Equal(["/script.html document user"], files.Take());
        _ = page.Navigable.NavigateAsync(new Uri(Pages.Root, "next.html"));
        page.RunUntilIdle();
        Assert.Equal(["/next.html document user"], files.Take());
    }
}
