using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>A blob URL belongs to the origin that made it (File API, "blob URL store"); the answers are those a browser gives.</summary>
public sealed class BlobUrlOriginTests
{
    // A frame or worker that fetches, makes or revokes what it is told to.
    private const string Frame = """
        <script>onmessage = async e => {
          const [url, what] = e.data;
          let r = 'done';
          if (what === 'own') r = await fetch(URL.createObjectURL(new Blob(['own']))).then(x => x.text(), () => 'ERR');
          else if (what === 'revoke') URL.revokeObjectURL(url);
          else if (what === 'make') r = URL.createObjectURL(new Blob(['child']));
          else if (what === 'xhr') { try { const x = new XMLHttpRequest(); x.open('GET', url, false); x.send(); r = x.responseText; } catch { r = 'ERR'; } }
          else r = await fetch(url).then(x => x.text(), () => 'ERR');
          parent.postMessage(r, '*');
        };</script>
        """;

    private const string WorkerScript =
        "onmessage = async e => { const [url, what] = e.data; if (what === 'make') { postMessage(URL.createObjectURL(new Blob(['worker']))); return; } postMessage(await fetch(url).then(x => x.text(), () => 'ERR')); };";

    private const string Helpers = """
        const log = [];
        const ask = (target, message) => new Promise(done => {
          const from = target instanceof Worker ? target : window;
          from.addEventListener('message', e => done(e.data), { once: true });
          if (target instanceof Worker) target.postMessage(message); else target.postMessage(message, '*');
        });
        const frame = set => new Promise(done => { const f = document.createElement('iframe'); set(f); f.onload = () => done(f); document.body.appendChild(f); });
        const read = url => fetch(url).then(x => x.text(), () => 'ERR');
        """;

    private sealed class Site(string script, string? policy = null) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            (string body, string type) = request.Url.AbsolutePath switch
            {
                "/" => ("<!DOCTYPE html><body><script>" + Helpers + "(async () => {" + script + "; window.done = true; })();</script>", "text/html"),
                "/frame" => (Frame, "text/html"),
                "/w.js" => (WorkerScript, "text/javascript"),
                _ => ("", "text/plain"),
            };
            List<KeyValuePair<string, string>> headers = [new("Content-Type", type)];
            if (policy is not null && request.Url.AbsolutePath == "/")
            {
                headers.Add(new("Content-Security-Policy", policy));
            }

            return new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static string Run(string script, string? policy = null)
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions { Resolver = new Site(script, policy) });
        bool Done() => page.Script.Engine.Evaluate("window.done === true").AsBoolean;
        // Workers answer from their own threads.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool done = false;
        while (!done && clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            page.RunUntilIdle(100);
            done = page.RunOnLoop(Done);
            Thread.Sleep(2);
        }

        return page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate("log.join(', ')")));
    }

    [Fact]
    public void The_documents_of_an_origin_read_each_others_URLs_until_the_maker_is_gone()
    {
        string log = Run("""
            const url = URL.createObjectURL(new Blob(['parent']));
            const same = await frame(f => f.src = '/frame');
            log.push('same ' + await ask(same.contentWindow, [url, 'get']), 'xhr ' + await ask(same.contentWindow, [url, 'xhr']));
            const child = await ask(same.contentWindow, ['', 'make']);
            log.push('child ' + await read(child));
            same.remove();
            log.push('removed ' + await read(child));
            const blank = await frame(f => {});
            log.push('blank ' + await blank.contentWindow.fetch(url).then(x => x.text(), () => 'ERR'));
            const doc = await frame(f => f.srcdoc = "<script>fetch('" + url + "').then(x => x.text()).then(t => parent.postMessage(t, '*'), () => parent.postMessage('ERR', '*'))<\/script>");
            log.push('srcdoc ' + await new Promise(d => addEventListener('message', e => d(e.data), { once: true })));
            const other = await frame(f => f.src = '/frame');
            await ask(other.contentWindow, [url, 'revoke']);
            log.push('revoked ' + await read(url))
            """);
        Assert.Equal("same parent, xhr parent, child child, removed ERR, blank parent, srcdoc parent, revoked ERR", log);
    }

    [Fact]
    public void Another_origin_and_a_sandboxed_frame_reach_only_their_own()
    {
        string log = Run("""
            const url = URL.createObjectURL(new Blob(['parent']));
            const other = await frame(f => f.src = 'https://other.test/frame');
            log.push('cross ' + await ask(other.contentWindow, [url, 'get']));
            await ask(other.contentWindow, [url, 'revoke']);
            log.push('kept ' + await read(url));
            const one = await frame(f => { f.sandbox = 'allow-scripts'; f.src = '/frame'; });
            const two = await frame(f => { f.sandbox = 'allow-scripts'; f.src = '/frame'; });
            log.push('sandboxed ' + await ask(one.contentWindow, [url, 'get']), 'own ' + await ask(one.contentWindow, ['', 'own']));
            const its = await ask(one.contentWindow, ['', 'make']);
            log.push('other sandbox ' + await ask(two.contentWindow, [its, 'get']), 'parent ' + await read(its))
            """);
        Assert.Equal("cross ERR, kept parent, sandboxed ERR, own own, other sandbox ERR, parent ERR", log);
    }

    [Fact]
    public void Workers_of_the_origin_share_them_too()
    {
        string log = Run("""
            const url = URL.createObjectURL(new Blob(['parent']));
            const worker = new Worker('/w.js');
            log.push('worker ' + await ask(worker, [url, 'get']));
            const made = await ask(worker, ['', 'make']);
            log.push('made ' + await read(made));
            worker.terminate();
            for (let i = 0; i < 500 && await read(made) !== 'ERR'; i++) await new Promise(d => setTimeout(d, 10));
            log.push('terminated ' + await read(made));
            const fromBlob = new Worker(URL.createObjectURL(new Blob([
              "onmessage = async e => postMessage(await fetch(e.data[0]).then(x => x.text(), () => 'ERR'))"], { type: 'text/javascript' })));
            log.push('blob worker ' + await ask(fromBlob, [url, 'get']))
            """);
        Assert.Equal("worker parent, made worker, terminated ERR, blob worker parent", log);
    }

    // The renderer's own read: a picture a document without an origin made for itself.
    [Fact]
    public void A_sandboxed_document_paints_a_picture_of_its_own()
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions
        {
            Resolver = new Site("""
                const svg = "<svg xmlns='http://www.w3.org/2000/svg' width='40' height='40'><rect width='40' height='40' fill='#000'/></svg>";
                document.body.style.margin = '0';
                const box = document.body.appendChild(document.createElement('div'));
                box.style.cssText = 'width:40px;height:40px;background:url(' + URL.createObjectURL(new Blob([svg], { type: 'image/svg+xml' })) + ')'
                """, "sandbox allow-scripts"),
        });
        page.RunUntilIdle();
        page.Capture();
        page.RunUntilIdle();
        var shown = page.Capture();
        Assert.Equal(0, shown.Pixels[((5 * shown.Width) + 5) * 4]);
    }
}
