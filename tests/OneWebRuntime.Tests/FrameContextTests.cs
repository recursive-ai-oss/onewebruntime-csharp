using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Parsing;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// Which document is at work around frames: no microtask checkpoint while a frame is being inserted (HTML "clean up after running script"
// asks for one only with an empty script stack), and a job or a request belongs to its own document, whoever runs the queue.
public sealed class FrameContextTests(ITestOutputHelper output)
{
    private sealed record Asked(string Url, string? Current, string? Referrer, string? TopLevel, string? Origin, string? Cookie)
    {
        public override string ToString() => $"{Url} current={Current} referrer={Referrer} top={TopLevel} origin={Origin} cookie={Cookie}";
    }

    private sealed class Recorder(TestResolver inner) : IResourceResolver
    {
        public List<Asked> All { get; } = [];

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            All.Add(new Asked(
                request.Url.AbsoluteUri,
                ScriptingContext.Current?.DocumentUrl.AbsoluteUri,
                request.Referrer?.AbsoluteUri,
                request.TopLevelUrl?.AbsoluteUri,
                request.InitiatorOrigin,
                request.Headers.FirstOrDefault(h => string.Equals(h.Key, "cookie", StringComparison.OrdinalIgnoreCase)).Value));
            return inner.FetchAsync(request, cancellationToken);
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    // A page fed to the parser, adopted by a navigable so that it can have frames.
    private static (Env Env, Navigable Navigable, Recorder Requests) Parsed()
    {
        var parser = new IncrementalParser(new IncrementalParserOptions { ContentType = "text/html; charset=utf-8", ScriptingEnabled = true });
        var files = new TestResolver();
        var requests = new Recorder(files);
        var env = new Env(parser.Document, requests, images: new NavigationTests.OnePixel());
        env.Page.Parser!.Attach(parser);
        return (env, Navigable.Adopt(env.Page), requests);
    }

    private static void Feed(Env env, string html)
    {
        env.Page.Parser!.Feed(System.Text.Encoding.UTF8.GetBytes(html + "<!--" + new string(' ', 2048) + "-->"));
        env.Page.Parser!.End();
        env.Run();
    }

    [Theory]
    [InlineData("<body><iframe></iframe>", false)]
    [InlineData("<body><iframe></iframe>", true)]
    [InlineData("<body><script>document.body.appendChild(document.createElement('iframe'));log('inserted')</script>", false)]
    [InlineData("<body><div id=d></div><script>d.innerHTML='<iframe></iframe>';log('inserted')</script>", false)]
    [InlineData("<body><iframe srcdoc=\"<iframe></iframe>\"></iframe>", false)]
    public void Host_script_in_a_new_frame_runs_no_microtask_while_the_frame_is_inserted(string html, bool activated)
    {
        (Env env, Navigable navigable, _) = Parsed();
        var queued = new List<bool[]>();
        var during = new List<bool>();
        navigable.FrameAttached += frame =>
        {
            void RunHostScript(ScriptingContext context)
            {
                bool[] ran = new bool[1];
                queued.Add(ran);
                env.Page.Loop.Microtasks.Enqueue(() => ran[0] = true);
                context.MainWorld.Evaluate("Promise.resolve().then(()=>1)");
                context.RunClassicScript("1", "host.js");
                // A frame's first, blank document is the one made while the element is inserted; a later navigation commits in a task of
                // its own, where a checkpoint after script is right.
                if (context.DocumentUrl.AbsoluteUri == "about:blank")
                {
                    during.Add(ran[0]);
                }
            }

            if (activated)
            {
                frame.DocumentActivated += RunHostScript;
            }
            else
            {
                frame.DocumentCreated += RunHostScript;
            }
        };

        Feed(env, "<!doctype html>" + html);
        env.RunUntil(() => queued.Count > 0 && queued.All(q => q[0]));
        Assert.NotEmpty(during);
        Assert.DoesNotContain(true, during);
        Assert.Empty(env.Console.Messages);
    }

    [Fact]
    public void Host_script_in_a_frame_with_nothing_running_is_followed_by_a_checkpoint()
    {
        (Env env, Navigable navigable, _) = Parsed();
        Feed(env, "<!doctype html><body><iframe></iframe>");
        bool ran = false;
        env.Page.Loop.Microtasks.Enqueue(() => ran = true);
        navigable.Children[0].ActiveContext.MainWorld.Evaluate("1");
        Assert.True(ran);
    }

    [Fact]
    public void An_image_before_a_frame_the_host_scripts_is_asked_for_once_by_its_own_document()
    {
        (Env env, Navigable navigable, Recorder requests) = Parsed();
        env.Page.Host.Cookies.Add(new RecursiveAI.OneWebRuntime.Cookies.Cookie("a", "1", "app.test"), env.Clock.UtcNow);
        navigable.FrameAttached += frame => frame.DocumentCreated += context => context.MainWorld.Evaluate("1");

        Feed(env, "<!doctype html><body><img src=a.png><iframe></iframe>");
        env.RunUntil(() => requests.All.Count > 0);

        requests.All.ForEach(r => output.WriteLine(r.ToString()));
        Asked image = Assert.Single(requests.All);
        Assert.Equal("https://app.test/a.png", image.Url);
        Assert.Equal(Env.PageUrl, image.Referrer);
        Assert.Equal(Env.PageUrl, image.TopLevel);
        Assert.Equal("https://app.test", image.Origin);
        Assert.Equal("a=1", image.Cookie);
        Assert.Equal(Env.PageUrl, image.Current);
    }

    private const string Top = "https://app.test/index.html";
    private const string Inner = "https://app.test/sub/frame.html";

    // A page with a frame of the same origin, so of the same microtask queue, in another directory.
    private static (ManualSynchronizationContext Sync, ManualClock Clock, RecordingConsole Console, Recorder Requests, Navigable Navigable) Framed(
        string top, string frame)
    {
        var sync = new ManualSynchronizationContext();
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var console = new RecordingConsole();
        var files = new TestResolver();
        files.Add(Top, "<!doctype html>" + top + "<iframe src=sub/frame.html></iframe>", "text/html");
        files.Add(Inner, "<!doctype html>" + frame, "text/html");
        files.Add("https://app.test/sub/mod.js", "export default 1;");
        files.Add("https://app.test/sub/x", "x", "text/plain");
        var requests = new Recorder(files);
        Navigable navigable = Navigable.Create(new WebHost
        {
            Clock = clock,
            Scheduler = clock,
            SynchronizationContext = sync,
            Resolver = requests,
            Console = console,
            ImageDecoder = new NavigationTests.OnePixel(),
        });
        Task<NavigationResult> load = navigable.NavigateAsync(new Uri(Top));
        Pump(sync, clock, () => load.IsCompleted);
        return (sync, clock, console, requests, navigable);
    }

    private static void Pump(ManualSynchronizationContext sync, ManualClock clock, Func<bool> done, int seconds = 20)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            sync.RunUntilEmpty();
            if (done() || watch.Elapsed > TimeSpan.FromSeconds(seconds))
            {
                return;
            }

            clock.Advance(TimeSpan.FromMilliseconds(1));
            Thread.Sleep(1);
        }
    }

    private void AssertFrames(Recorder requests, params string[] names)
    {
        requests.All.ForEach(r => output.WriteLine(r.ToString()));
        foreach (string name in names)
        {
            string url = "https://app.test/sub/" + name;
            Asked asked = Assert.Single(requests.All, r => r.Url == url || r.Url == "https://app.test/" + name);
            Assert.Equal(url, asked.Url);
            Assert.Equal(Inner, asked.Referrer);
            Assert.Equal(Inner, asked.Current);
        }
    }

    [Theory]
    [InlineData("Promise.resolve().then(()=>fetch('n'))")]
    [InlineData("(async()=>{await null; fetch('n')})()")]
    [InlineData("(async()=>{await fetch('x'); fetch('n')})()")]
    [InlineData("(async()=>{await new Promise(r=>setTimeout(r,5)); fetch('n')})()")]
    [InlineData("(async()=>{await new Promise(r=>parent.go=r); fetch('n')})()")]
    [InlineData("new Promise(r=>parent.go=r).then(()=>fetch('n'))")]
    [InlineData("queueMicrotask(()=>fetch('n'))")]
    [InlineData("(async()=>{await parent.later; fetch('n')})()")]
    [InlineData("Promise.resolve().then(()=>{new Image().src='n'})")]
    [InlineData("(async()=>{await new Promise(r=>parent.go=r); new Image().src='n'})()")]
    [InlineData("(async()=>{await new Promise(r=>parent.go=r); import('./n')})()")]
    [InlineData("(async()=>{await null; const x=new XMLHttpRequest(); x.open('GET','n'); x.send()})()")]
    [InlineData("Promise.resolve().then(()=>{const l=document.createElement('link'); l.rel='stylesheet'; l.href='n'; document.head.appendChild(l)})")]
    public void A_load_from_a_job_of_a_frame_is_the_frames(string script)
    {
        var page = Framed("<script>var go, later = new Promise(r => setTimeout(r, 50))</script>", "<head></head><body><script>" + script + "</script>");
        using (page.Navigable.ActiveContext.MakeCurrent())
        {
            page.Navigable.ActiveContext.Loop.QueueTask(TaskSource.DomManipulation, () => page.Navigable.ActiveContext.RunClassicScript("window.go && go()", "go.js"));
        }

        Pump(page.Sync, page.Clock, () => page.Requests.All.Any(r => r.Url.EndsWith("/n", StringComparison.Ordinal)));
        AssertFrames(page.Requests, "n");
    }

    [Theory]
    [InlineData("frames[0].document.body.appendChild(Object.assign(frames[0].document.createElement('img'), {src:'n'}))")]
    [InlineData("const d=frames[0].document; d.head.appendChild(Object.assign(d.createElement('link'), {rel:'stylesheet', href:'n'}))")]
    [InlineData("const d=frames[0].document; d.body.appendChild(Object.assign(d.createElement('script'), {src:'n'}))")]
    public void A_load_the_parent_starts_in_a_frames_document_is_the_frames(string script)
    {
        var page = Framed("", "<head></head><body>");
        page.Navigable.ActiveContext.MainWorld.Evaluate(script);
        Pump(page.Sync, page.Clock, () => page.Requests.All.Any(r => r.Url.EndsWith("/n", StringComparison.Ordinal)));
        AssertFrames(page.Requests, "n");
    }

    [Theory]
    [InlineData("Promise.resolve().then(()=>fetch('x'))")]
    [InlineData("(async()=>{await null; await fetch('x')})()")]
    [InlineData("(async()=>{await new Promise(r=>parent.go=r); await fetch('x')})()")]
    public void A_job_of_a_frame_is_held_to_the_frames_policy(string script)
    {
        var page = Framed(
            "<script>var go</script>",
            "<meta http-equiv=content-security-policy content=\"connect-src 'none'\"><body><script>" + script + "</script>");
        page.Navigable.ActiveContext.MainWorld.Evaluate("window.go && go()");
        Pump(page.Sync, page.Clock, () => page.Console.Messages.Count > 0, 5);
        Assert.DoesNotContain(page.Requests.All, r => r.Url == "https://app.test/sub/x" || r.Url == "https://app.test/x");
        Assert.NotEmpty(page.Console.Messages);
    }

    [Fact]
    public void Code_from_a_string_in_a_job_of_a_frame_is_held_to_the_frames_policy()
    {
        var page = Framed(
            "",
            "<meta http-equiv=content-security-policy content=\"script-src 'unsafe-inline'\"><body><script>" +
            "(async()=>{await null; try { eval('1'); console.log('ran') } catch { console.log('refused') }})()</script>");
        Pump(page.Sync, page.Clock, () => page.Console.Messages.Any(m => m.Text is "ran" or "refused"), 5);
        Assert.Contains(page.Console.Messages, m => m.Text == "refused");
    }
}
