using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// What a script that draws on a worker's canvas needs: fonts of its own, bitmaps that travel, and messages that wait for its module.
public sealed class WorkerGraphicsTests
{
    private static readonly byte[] s_mono = OneRender.Fonts.DefaultFonts.Faces.First(f => f.FileName == "LiberationMono-Regular.ttf").ReadAllBytes();

    [Fact]
    public void A_worker_has_fonts_of_its_own_and_draws_with_them()
    {
        const string Page = """
            const w = new Worker('fonts.js', { type: 'module' });
            await new Promise(done => w.onmessage = e => { if (e.data === 'done') done(); else log.push(e.data); });
            const x = document.createElement('canvas').getContext('2d');
            const equal = () => x.measureText('iiii').width === x.measureText('wwww').width;
            x.font = '20px Mine'; log.push('page ' + equal());
            const f = new FontFace('Mine', await (await fetch('/mono.ttf')).arrayBuffer());
            document.fonts.add(f); await f.loaded; log.push('page added ' + equal());
            """;
        const string Fonts = """
            import './dep.js';
            const say = s => postMessage(s);
            try {
              say(self.fonts.size + ' ' + fonts.status);
              const x = new OffscreenCanvas(10, 10).getContext('2d');
              const equal = () => x.measureText('iiii').width === x.measureText('wwww').width;
              x.font = '20px Mine'; say('before ' + equal());
              let done = 0; fonts.onloadingdone = e => done += e.fontfaces.length;
              const bytes = await (await fetch('/mono.ttf')).arrayBuffer();
              const f = new FontFace('Mine', bytes); await f.loaded; say('not added ' + equal());
              fonts.add(f); say('added ' + equal());
              const u = new FontFace('Url', 'url(mono.ttf)'); fonts.add(u); await u.load(); x.font = '20px Url'; say('url ' + equal());
              const v = new FontFace('View', new Uint8Array(bytes)); await v.loaded; say('view ' + v.status);
              const b = new FontFace('Blob', `url(${URL.createObjectURL(new Blob([bytes]))})`); await b.load(); say('blob ' + b.status);
              await new FontFace('Bad', new Uint8Array([1, 2, 3]).buffer).loaded.catch(e => say(e.name));
              await new FontFace('Gone', 'url(no-such.woff2)').load().catch(e => say(e.name));
              await fonts.ready; say(fonts.size + ' ' + fonts.status + ' ' + done);
            } catch (e) { say(e.name + ': ' + e.message); }
            say('done');
            """;
        Assert.Equal(
            "0 loaded|before false|not added false|added true|url true|view loaded|blob loaded|SyntaxError|NetworkError|2 loaded 1|page false|page added true",
            Run(Page, ("fonts.js", Fonts), ("dep.js", "")));
    }

    [Fact]
    public void A_font_a_worker_removes_is_gone_from_its_canvas_text()
    {
        const string Page = """
            const w = new Worker('fonts.js');
            await new Promise(done => w.onmessage = e => { log.push(e.data); done(); });
            """;
        const string Fonts = """
            (async () => {
              const x = new OffscreenCanvas(10, 10).getContext('2d');
              const equal = name => { x.font = '20px ' + name; return x.measureText('iiii').width === x.measureText('wwww').width; };
              const bytes = await (await fetch('/mono.ttf')).arrayBuffer();
              const a = new FontFace('A', bytes), b = new FontFace('B', bytes);
              await a.loaded; await b.loaded; fonts.add(a); fonts.add(b);
              const seen = [equal('A') + ' ' + equal('B')];
              fonts.delete(a); seen.push(equal('A') + ' ' + equal('B'));
              fonts.add(a); seen.push(equal('A') + ' ' + equal('B'));
              fonts.clear(); seen.push(equal('A') + ' ' + equal('B'));
              postMessage(seen.join(', '));
            })().catch(e => postMessage(e.name + ': ' + e.message));
            """;
        Assert.Equal("true true, false true, true true, false false", Run(Page, ("fonts.js", Fonts)));
    }

    [Fact]
    public void A_worker_font_from_a_blob_or_data_URL_is_held_to_the_font_policy()
    {
        const string Page = """
            for (const name of ['open.js', 'closed.js']) {
              const w = new Worker(name);
              await new Promise(done => w.onmessage = e => { log.push(e.data); done(); });
            }
            """;
        const string Fonts = """
            (async () => {
              const bytes = await (await fetch('/mono.ttf')).arrayBuffer();
              const data = 'data:font/ttf;base64,' + btoa(Array.from(new Uint8Array(bytes), c => String.fromCharCode(c)).join(''));
              const seen = [];
              for (const url of [URL.createObjectURL(new Blob([bytes])), data])
                seen.push(await new FontFace('A', `url(${url})`).load().then(f => f.status, e => e.name));
              postMessage(seen.join(' '));
            })().catch(e => postMessage(e.name + ': ' + e.message));
            """;
        Assert.Equal("loaded loaded|NetworkError NetworkError", Run(Page, ("open.js", Fonts), ("closed.js", Fonts)));
    }

    [Fact]
    public void A_bitmap_is_cloned_or_moved_and_a_moved_one_is_closed_where_it_was()
    {
        const string Page = """
            const bitmap = await createImageBitmap(new ImageData(4, 4));
            const copy = structuredClone(bitmap);
            const moved = structuredClone({ a: bitmap, b: bitmap }, { transfer: [bitmap] });
            log.push(copy.width + ' ' + moved.a.width + ' ' + (moved.a === moved.b) + ' ' + bitmap.width);
            const refused = f => { try { f(); log.push('allowed'); } catch (e) { log.push(e.name); } };
            refused(() => structuredClone(bitmap));
            refused(() => structuredClone(1, { transfer: [bitmap] }));
            refused(() => structuredClone({ bitmap }));
            refused(() => history.pushState(copy, ''));
            refused(() => history.pushState({ copy }, ''));
            refused(() => structuredClone(copy, { transfer: [copy, copy] }));
            refused(() => structuredClone({ copy, f() {} }, { transfer: [copy] }));
            log.push('kept ' + copy.width);
            const alone = structuredClone(copy, { transfer: [copy] });
            log.push(alone.width + ' ' + copy.width);
            structuredClone(null, { transfer: [alone] });
            log.push('unused ' + alone.width);
            const state = await createImageBitmap(new ImageData(4, 4));
            refused(() => navigation.updateCurrentEntry({ state: { state } }));
            try { await navigation.navigate('#a', { state }).committed; log.push('allowed'); } catch (e) { log.push(e.name); }
            """;
        Assert.Equal(
            "4 4 true 0|DataCloneError|DataCloneError|DataCloneError|DataCloneError|DataCloneError|DataCloneError|DataCloneError|kept 4|4 0|unused 0|DataCloneError|DataCloneError",
            Run(Page));
    }

    [Fact]
    public void Bitmaps_travel_to_a_worker_and_back_with_their_pixels()
    {
        const string Page = """
            const c = new OffscreenCanvas(5, 5), x = c.getContext('2d'); x.fillStyle = '#f00'; x.fillRect(0, 0, 5, 5);
            const red = b => { const o = new OffscreenCanvas(5, 5).getContext('2d'); o.drawImage(b, 0, 0); return o.getImageData(4, 4, 1, 1).data[0]; };
            const w = new Worker('echo.js');
            const ask = (message, transfer) => new Promise(done => { w.onmessage = e => done(e.data); w.postMessage(message, transfer); });
            for (const [wrap, move] of [[false, true], [true, true], [true, false], [false, false]]) {
              const b = c.transferToImageBitmap(); x.fillStyle = '#f00'; x.fillRect(0, 0, 5, 5);
              const back = await ask(wrap ? { b } : b, move ? [b] : []);
              log.push(back.saw + ' ' + red(back.b) + ' ' + back.left + ' ' + b.width);
            }
            const one = new BroadcastChannel('b'), others = [new BroadcastChannel('b'), new BroadcastChannel('b')];
            const heard = Promise.all(others.map(o => new Promise(done => o.onmessage = e => done(e.data))));
            one.postMessage(await createImageBitmap(c));
            const [p, q] = await heard;
            p.close(); log.push('channel ' + p.width + ' ' + red(q));
            """;
        const string Echo = """
            onmessage = e => {
              const b = e.data.b ?? e.data;
              const o = new OffscreenCanvas(b.width, b.height).getContext('2d'); o.drawImage(b, 0, 0);
              const saw = o.getImageData(0, 0, 1, 1).data[0];
              const width = b.width; postMessage({ saw, b, left: width }, [b]);
            };
            """;
        Assert.Equal("255 255 5 0|255 255 5 0|255 255 5 5|255 255 5 5|channel 0 255", Run(Page, ("echo.js", Echo)));
    }

    // Chrome delivers what was posted before the module graph ran, and drops it when the listener comes after a top-level await.
    [Fact]
    public void Messages_posted_to_a_module_worker_wait_for_its_graph_to_run()
    {
        const string Page = """
            for (const [name, type] of [['plain.js', 'module'], ['importing.js', 'module'], ['classic.js', 'classic'], ['awaiting.js', 'module'], ['late.js', 'module']]) {
              const w = new Worker(name, { type });
              await new Promise(done => {
                w.onmessage = e => {
                  if (e.data === 'ready') { w.postMessage('second'); return; }
                  log.push(e.data); done();
                };
                w.postMessage('first');
              });
            }
            const shared = new SharedWorker('shared.js', { type: 'module' });
            await new Promise(done => { shared.port.onmessage = e => { log.push(e.data); done(); }; shared.port.postMessage('first'); });
            """;
        Assert.Equal(
            "plain first|importing first|classic first|awaiting first|late second|shared first",
            Run(
                Page,
                ("plain.js", "onmessage = e => postMessage('plain ' + e.data);"),
                ("importing.js", "import './dep.js'; onmessage = e => postMessage('importing ' + e.data);"),
                ("classic.js", "onmessage = e => postMessage('classic ' + e.data);"),
                ("awaiting.js", "import './dep.js'; onmessage = e => postMessage('awaiting ' + e.data); await new Promise(() => {});"),
                ("late.js", "import './dep.js'; await new Promise(r => setTimeout(r, 20)); onmessage = e => postMessage('late ' + e.data); postMessage('ready');"),
                ("shared.js", "import './dep.js'; onconnect = e => { const p = e.ports[0]; p.onmessage = m => p.postMessage('shared ' + m.data); };"),
                ("dep.js", "export {};")));
    }

    // Runs the script in a page whose files are the ones given; the result is what it put in `log`.
    private static string Run(string script, params (string Name, string Body)[] files)
    {
        var server = new Files(files.ToDictionary(f => "/" + f.Name, f => f.Body));
        server.Scripts["/"] = "<!DOCTYPE html><body><script>const log = []; (async () => {" + script + "})().catch(e => log.push(e.name + ': ' + e.message)).then(() => window.done = true);</script>";
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions { Resolver = server });
        // Workers answer from their own threads.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool done = false;
        while (!done && clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            page.RunUntilIdle(100);
            done = page.RunOnLoop(() => page.Script.Engine.Evaluate("window.done === true").AsBoolean);
            Thread.Sleep(2);
        }

        return page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate("log.join('|')")));
    }

    private sealed class Files(Dictionary<string, string> scripts) : IResourceResolver
    {
        public Dictionary<string, string> Scripts => scripts;

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string path = request.Url.AbsolutePath;
            (byte[] Body, string Type) file = path == "/mono.ttf" ? (s_mono, "font/ttf")
                : scripts.TryGetValue(path, out string? text) ? (System.Text.Encoding.UTF8.GetBytes(text), path == "/" ? "text/html" : "text/javascript")
                : throw new ResourceResolverException("no such file: " + request.Url);
            List<KeyValuePair<string, string>> headers = [new("Content-Type", file.Type)];
            if (path == "/closed.js")
            {
                headers.Add(new("Content-Security-Policy", "font-src 'none'"));
            }

            return new(new ResourceResponse(200, new MemoryStream(file.Body)) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }
}
