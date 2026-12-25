using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Headless;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace OneWebRuntime.Headless.Tests;

// What stays in memory once a page is disposed, while the things a host gave it live on.
public sealed class PageReleaseTests
{
    private sealed class Files : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string body = request.Url.AbsolutePath switch
            {
                "/" => """
                    <!doctype html><body><p id=a>a</p><iframe src=/frame.html></iframe><canvas></canvas><script>
                    window.kept = [document.getElementById('a'), new Blob(['x']), new URLSearchParams('a=1')];
                    setInterval(() => document.body.offsetWidth, 100);
                    new MutationObserver(() => {}).observe(document.body, { childList: true });
                    new BroadcastChannel('c').onmessage = () => {};
                    addEventListener('resize', () => {});
                    localStorage.a = '1';
                    fetch('/frame.html').then(r => r.text());
                    new Worker('/worker.js').postMessage(1);
                    </script>
                    """,
                "/frame.html" => "<!doctype html><p>f</p><script>parent.fromFrame = document.body</script>",
                "/worker.js" => "onmessage = () => {}",
                _ => throw new ResourceResolverException("no such file"),
            };
            var headers = new List<KeyValuePair<string, string>> { new("Content-Type", request.Url.AbsolutePath.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/html") };
            return new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string What, WeakReference Ref)[] LoadAndDispose(HeadlessOptions options, RecursiveAI.OneWebRuntime.Dom.Event? service, bool close)
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), options);
        page.RunUntilIdle(1000);
        if (service is not null)
        {
            page.Script.Realm.Wrap(service);
        }

        (string, WeakReference)[] held =
        [
            ("page", new WeakReference(page)),
            ("scripting context", new WeakReference(page.Script)),
            ("script engine", new WeakReference(page.Script.Engine)),
            ("document", new WeakReference(page.Script.Document)),
        ];
        if (close)
        {
            page.Navigable.Close();
        }

        return held;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nothing_of_a_disposed_page_is_held(bool closedFirst)
    {
        var options = new HeadlessOptions { Resolver = new Files() };
        (string What, WeakReference Ref)[] held = LoadAndDispose(options, null, closedFirst);
        Collect(held);
        Assert.Empty(Array.ConvertAll(Array.FindAll(held, h => h.Ref.IsAlive), h => h.What));
        GC.KeepAlive(options);
    }

    // A platform object holds its script object, so one of the host's that a page's script has seen keeps that page while the host keeps it.
    [Fact]
    public void An_object_the_host_keeps_holds_the_page_that_wrapped_it_until_it_is_let_go()
    {
        var options = new HeadlessOptions { Resolver = new Files() };
        var (held, service) = DisposeWithService(options);
        Collect(held);
        Assert.False(service.IsAlive);
        Assert.Empty(Array.ConvertAll(Array.FindAll(held, h => h.Ref.IsAlive), h => h.What));
        GC.KeepAlive(options);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ((string What, WeakReference Ref)[], WeakReference) DisposeWithService(HeadlessOptions options)
    {
        var service = new RecursiveAI.OneWebRuntime.Dom.Event("shared");
        (string What, WeakReference Ref)[] held = LoadAndDispose(options, service, false);
        Collect(held);
        Assert.True(Array.Find(held, h => h.What == "script engine").Ref.IsAlive);
        GC.KeepAlive(service);
        return (held, new WeakReference(service));
    }

    private static void Collect((string What, WeakReference Ref)[] held)
    {
        for (int i = 0; i < 20 && Array.Exists(held, h => h.Ref.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(50);
        }
    }

    // Twenty pages of one host, one after another, each with frames and input (whose events are pooled): nothing of any stays, whatever the
    // runtime keeps from page to page.
    [Fact]
    public void Pages_opened_and_closed_one_after_another_leave_nothing()
    {
        var options = new HeadlessOptions { Resolver = new Files() };
        var engines = new List<WeakReference>();
        for (int i = 0; i < 20; i++)
        {
            UseAndClose(options, engines);
        }

        for (int i = 0; i < 20 && engines.Exists(e => e.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(50);
        }

        Assert.True(engines.Count >= 20);
        Assert.Empty(engines.FindAll(e => e.IsAlive));
        GC.KeepAlive(options);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UseAndClose(HeadlessOptions options, List<WeakReference> engines)
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), options);
        page.RunUntilIdle(1000);
        Run(page, "for (const type of ['pointerdown', 'pointermove', 'click', 'keydown', 'input', 'focus', 'wheel']) addEventListener(type, e => { window.last = e; e.target.classList?.add('seen') }, true)");
        page.Interact(input =>
        {
            input.ClickAt(20, 20);
            input.PressKey("a");
            input.Wheel(20, 20, 0, 10);
        });
        page.RunUntilIdle(1000);
        engines.Add(new WeakReference(page.RunOnLoop(() => page.Script.Engine)));
        Run(page, "location.href = '/frame.html'");
        page.RunUntilIdle(1000);
        engines.Add(new WeakReference(page.RunOnLoop(() => page.Script.Engine)));
        page.Navigable.Close();
    }

    private static void Run(HeadlessPage page, string script) => page.RunOnLoop(() => page.Script.Engine.Evaluate(script).IsUndefined);
}
