using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Headless;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace OneWebRuntime.Headless.Tests;

// Images drawn on canvases: the pixels, and whether they may be read back.
public sealed class CanvasImageTests
{
    private const string App = "https://app.test";
    private const string Other = "https://other.test";

    // Each 2x2, opaque.
    private static readonly byte[] Red = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII=");
    private static readonly byte[] Blue = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEElEQVR4nGNgYPj/H4KhDAA/0gf5tBJPzQAAAABJRU5ErkJggg==");

    private const string Tainted = "SecurityError SecurityError";

    // look(canvas): the first pixel and whether toDataURL works; each says SecurityError where the canvas may not be read.
    // draw(source): the same of a new canvas with the source drawn on it.
    private const string Script = """
        const canvas = () => { const c = document.createElement('canvas'); c.width = c.height = 4; return c; };
        const look = c => {
          let pixel, url;
          try { const d = c.getContext('2d').getImageData(0, 0, 1, 1).data; pixel = d[3] === 0 ? 'empty' : d[0] > 200 ? 'red' : d[2] > 200 ? 'blue' : d.join(); } catch (e) { pixel = e.name; }
          try { c.toDataURL(); url = 'url'; } catch (e) { url = e.name; }
          return pixel + ' ' + url;
        };
        const draw = source => { const c = canvas(); c.getContext('2d').drawImage(source, 0, 0); return look(c); };
        const load = (src, cors) => new Promise((ok, no) => { const i = new Image(); if (cors !== undefined) i.crossOrigin = cors; i.onload = () => ok(i); i.onerror = () => no(new Error('not loaded: ' + src)); i.src = src; });
        const loaded = i => new Promise(ok => { i.onload = () => ok(i); });
        const say = (...what) => console.log(what.join(' '));
        """;

    private sealed record Reply(byte[] Body, string Type = "image/png", int Status = 200, (string, string)[]? Headers = null);

    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, Func<ResourceRequest, Reply>> _routes = [];

        public List<ResourceRequest> Requests { get; } = [];

        public Server()
        {
            On(App + "/red.png", new Reply(Red));
            On(App + "/blue.png", new Reply(Blue));
            On(Other + "/red.png", new Reply(Red));
            On(Other + "/open.png", new Reply(Blue, Headers: [("Access-Control-Allow-Origin", "*")]));
            // One address, two answers: anyone may read the blue one, which a CORS request gets; the red one is private.
            On(Other + "/two.png", r => r.Mode == "cors" ? new Reply(Blue, Headers: [("Access-Control-Allow-Origin", "*"), ("Cache-Control", "no-store")]) : new Reply(Red));
        }

        public Server On(string url, Reply reply) => On(url, _ => reply);

        public Server On(string url, Func<ResourceRequest, Reply> route)
        {
            _routes[url] = route;
            return this;
        }

        public Server Redirect(string url, string to) => On(url, new Reply([], Status: 302, Headers: [("Location", to)]));

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            Reply reply;
            lock (Requests)
            {
                Requests.Add(request);
                if (!_routes.TryGetValue(request.Url.GetLeftPart(UriPartial.Path), out Func<ResourceRequest, Reply>? route))
                {
                    throw new ResourceResolverException("no such file: " + request.Url);
                }

                reply = route(request);
            }

            List<KeyValuePair<string, string>> headers = [new("Content-Type", reply.Type), .. (reply.Headers ?? []).Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2))];
            return new(new ResourceResponse(reply.Status, new MemoryStream(reply.Body)) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static Reply Text(string body, string type = "text/html") => new(System.Text.Encoding.UTF8.GetBytes(body), type);

    private static string Run(Server server, string script, string markup = "", ICanvasHost? canvas = null)
    {
        server.On(App + "/", Text("<!doctype html><body>" + markup + "<script>" + Script + "onload = async () => { try {" + script + "} catch (e) { say('threw', e.name, e.message) } };</script>"));
        using HeadlessPage page = HeadlessPage.Load(new Uri(App + "/"), new HeadlessOptions { Resolver = server, Canvas = canvas ?? new OneImageCanvasHost() });
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void An_image_element_is_drawn_and_made_into_bitmaps_and_patterns()
    {
        var server = new Server().On(App + "/r.svg", Text("<svg xmlns='http://www.w3.org/2000/svg' width='2' height='2'><rect width='2' height='2' fill='#f00'/></svg>", "image/svg+xml"));
        string log = Run(server, """
            say(draw(markup));
            say(draw(await load('/red.png')));
            say(draw(await load('/r.svg')));
            say(draw(await createImageBitmap(markup)));
            const c = canvas(), x = c.getContext('2d'); x.fillStyle = x.createPattern(markup, 'repeat'); x.fillRect(0, 0, 4, 4); say(look(c));
            """, "<img id=markup src=/red.png>");
        Assert.Equal("red url|red url|red url|red url|red url", log);
    }

    [Fact]
    public void An_image_of_two_pixels_to_one_is_drawn_at_its_size_in_CSS_pixels()
    {
        string log = Run(new Server(), """
            const reach = source => { const c = canvas(), x = c.getContext('2d'); x.drawImage(source, 0, 0); return x.getImageData(0, 0, 1, 1).data[3] + ',' + x.getImageData(1, 1, 1, 1).data[3]; };
            say(dense.naturalWidth, reach(dense));
            const b = await createImageBitmap(dense); say(b.width, reach(b));
            const c = canvas(), x = c.getContext('2d'); x.drawImage(dense, 0, 0, 1, 1, 0, 0, 4, 4); say(look(c));
            """, "<img id=dense srcset='/red.png 2x'>");
        Assert.Equal("1 255,0|2 255,255|red url", log);
    }

    [Fact]
    public void Own_images_and_foreign_ones_that_CORS_allows_stay_readable()
    {
        string log = Run(new Server(), """
            for (const [src, cors] of [['/red.png'], ['https://other.test/open.png', 'anonymous']]) {
              const i = await load(src, cors);
              const c = canvas(), x = c.getContext('2d'); x.fillStyle = x.createPattern(i, 'repeat'); x.fillRect(0, 0, 4, 4);
              say(draw(i), draw(await createImageBitmap(i)), look(c), draw(c));
            }
            """);
        Assert.Equal("red url red url red url red url|blue url blue url blue url blue url", log);
    }

    [Fact]
    public void A_closed_bitmap_does_not_make_a_tainted_canvas_readable_again()
    {
        string log = Run(new Server(), """
            const i = await load('https://other.test/red.png');
            const shown = canvas(), x = shown.getContext('bitmaprenderer');
            x.transferFromImageBitmap(await createImageBitmap(i));
            const clean = await createImageBitmap(canvas()); clean.close();
            try { x.transferFromImageBitmap(clean); } catch (e) { say(e.name); }
            try { shown.toDataURL(); say('url'); } catch (e) { say(e.name); }
            """);
        Assert.Equal("InvalidStateError|SecurityError", log);
    }

    [Fact]
    public void Data_and_blob_images_stay_readable_and_a_foreign_bitmap_cannot_be_cloned()
    {
        string log = Run(new Server(), """
            const bytes = await (await fetch('/red.png')).blob();
            say(draw(await load(URL.createObjectURL(bytes))));
            say(draw(await load(URL.createObjectURL(bytes), 'anonymous')));
            const c = canvas(); c.getContext('2d').drawImage(await createImageBitmap(bytes), 0, 0);
            say(draw(await load(c.toDataURL())));
            say(draw(await load(c.toDataURL(), 'anonymous')));
            const foreign = await createImageBitmap(await load('https://other.test/red.png'));
            try { structuredClone(foreign); say('cloned'); } catch (e) { say(e.name); }
            try { structuredClone(foreign, { transfer: [foreign] }); say('moved'); } catch (e) { say(e.name, foreign.width); }
            """);
        Assert.Equal("red url|red url|red url|red url|DataCloneError|DataCloneError 2", log);
    }

    // The file is all an SVG picture may use: naming itself must not draw it inside itself without end.
    [Fact]
    public void An_SVG_picture_that_names_itself_is_drawn()
    {
        const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='4' height='4'><rect width='4' height='4' fill='#00f'/>"
            + "<image href='image.svg' width='2' height='2'/></svg>";
        var server = new Server().On(App + "/image.svg", Text(Svg, "image/svg+xml"));
        Assert.Equal("blue url", Run(server, "say(draw(await load('/image.svg')));"));
    }

    [Fact]
    public void A_foreign_image_without_CORS_taints_whatever_it_reaches()
    {
        string log = Run(new Server(), """
            const i = await load('https://other.test/red.png');
            say(draw(i));
            const bitmap = await createImageBitmap(i);
            say(draw(bitmap));
            say(draw(await createImageBitmap(i, 0, 0, 1, 1)));
            const dirty = canvas(); dirty.getContext('2d').drawImage(i, 0, 0);
            say(draw(dirty));
            say(draw(await createImageBitmap(dirty)));
            for (const source of [i, bitmap, dirty]) {
              const c = canvas(), x = c.getContext('2d'); x.fillStyle = x.createPattern(source, 'repeat'); x.fillRect(0, 0, 4, 4); say(look(c));
              const d = canvas(), y = d.getContext('2d'); y.strokeStyle = y.createPattern(source, 'repeat'); say(look(d));
            }
            const o = new OffscreenCanvas(4, 4), ox = o.getContext('2d'); ox.drawImage(i, 0, 0);
            try { await o.convertToBlob(); say('read'); } catch (e) { say(e.name); }
            say(draw(o));
            const moved = o.transferToImageBitmap();
            say(draw(moved));
            const shown = canvas(); shown.getContext('bitmaprenderer').transferFromImageBitmap(moved);
            try { shown.toDataURL(); say('read'); } catch (e) { say(e.name); }
            """);
        string[] expected = [.. Enumerable.Repeat(Tainted, 11), "SecurityError", Tainted, Tainted, "SecurityError"];
        Assert.Equal(string.Join("|", expected), log);
    }

    // The pixels and whether they may be read come from the same response, whatever else was loaded from the address.
    [Theory]
    [InlineData("const private_ = await load(u), open = await load(u, 'anonymous');")]
    [InlineData("const open = await load(u, 'anonymous'), private_ = await load(u);")]
    public void One_address_loaded_with_and_without_CORS_keeps_the_two_apart(string loads)
    {
        string log = Run(new Server(), "const u = 'https://other.test/two.png';" + loads + "say(draw(private_)); say(draw(open)); say(draw(private_)); say(draw(await createImageBitmap(open)));");
        Assert.Equal(string.Join("|", Tainted, "blue url", Tainted, "blue url"), log);
    }

    [Theory]
    [InlineData("", "crossorigin")]
    [InlineData("crossorigin", "")]
    public void One_address_loaded_in_two_frames_keeps_the_two_apart(string outer, string inner)
    {
        var server = new Server().On(App + "/frame.html", Text($"<img {inner} src=https://other.test/two.png>"));
        string log = Run(server, "const theirs = frames[0].document.querySelector('img'); say(draw(mine)); say(draw(theirs)); say(draw(mine));",
            $"<img id=mine {outer} src=https://other.test/two.png><iframe src=/frame.html></iframe>");
        string first = outer.Length == 0 ? Tainted : "blue url", second = inner.Length == 0 ? Tainted : "blue url";
        Assert.Equal(string.Join("|", first, second, first), log);
    }

    // The address answers once with a redirect to another site's picture and then with the page's own.
    [Fact]
    public void An_address_that_stops_redirecting_elsewhere_gives_the_later_load_its_own_picture()
    {
        int asked = 0;
        var server = new Server()
            .On(App + "/turn.png", _ => asked++ == 0 ? new Reply([], Status: 302, Headers: [("Location", Other + "/red.png")]) : new Reply(Blue))
            .On(App + "/frame.html", Text("<body>"));
        string log = Run(server, """
            const first = await load('/turn.png');
            const i = frames[0].document.createElement('img');
            await new Promise(ok => { i.onload = ok; i.src = '/turn.png'; frames[0].document.body.append(i); });
            say(draw(first)); say(draw(i)); say(draw(first));
            """, "<iframe src=/frame.html></iframe>");
        Assert.Equal(string.Join("|", Tainted, "blue url", Tainted), log);
    }

    [Fact]
    public void A_redirect_to_another_site_taints_and_so_does_one_that_comes_back()
    {
        var server = new Server()
            .Redirect(App + "/out.png", Other + "/red.png")
            .Redirect(App + "/round.png", Other + "/back")
            .Redirect(Other + "/back", App + "/red.png");
        string log = Run(server, "say(draw(await load('/out.png'))); say(draw(await load('/round.png')));");
        Assert.Equal(Tainted + "|" + Tainted, log);
    }

    [Fact]
    public void A_foreign_SVG_taints_and_an_own_one_loads_no_foreign_images()
    {
        const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='4' height='4'><rect width='2' height='4' fill='#00f'/>"
            + "<image href='https://other.test/secret.png' x='2' width='2' height='4'/></svg>";
        var server = new Server()
            .On(App + "/own.svg", Text(Svg, "image/svg+xml"))
            .On(Other + "/their.svg", Text(Svg, "image/svg+xml"))
            .On(Other + "/secret.png", new Reply(Red));
        string log = Run(server, """
            const own = await load('/own.svg');
            const c = canvas(), x = c.getContext('2d'); x.drawImage(own, 0, 0); say(look(c), x.getImageData(3, 1, 1, 1).data[3]);
            say(draw(await load('https://other.test/their.svg')));
            """);
        Assert.Equal("blue url 0|" + Tainted, log);
        Assert.DoesNotContain(server.Requests, r => r.Url.AbsoluteUri == Other + "/secret.png");
    }

    [Fact]
    public void A_changed_src_keeps_the_old_picture_and_its_origin_until_the_new_one_is_there()
    {
        string log = Run(new Server(), """
            const i = await load('/blue.png');
            i.src = 'https://other.test/red.png'; say(draw(i));
            await loaded(i); say(draw(i));
            i.src = '/blue.png?again'; say(draw(i));
            await loaded(i); say(draw(i));
            const early = new Image(); early.src = 'https://other.test/red.png'; early.src = '/blue.png?early'; await loaded(early); say(draw(early));
            const late = new Image(); late.src = '/blue.png?late'; late.src = 'https://other.test/red.png'; await loaded(late); say(draw(late));
            """);
        Assert.Equal(string.Join("|", "blue url", Tainted, Tainted, "blue url", "blue url", Tainted), log);
    }

    [Fact]
    public void A_changed_crossorigin_keeps_each_answer_with_its_own_origin()
    {
        string log = Run(new Server(), """
            const u = 'https://other.test/two.png';
            const a = new Image(); a.src = u; a.crossOrigin = 'anonymous'; await loaded(a); say(draw(a));
            const b = new Image(); b.crossOrigin = 'anonymous'; b.src = u; b.removeAttribute('crossorigin'); await loaded(b); say(draw(b));
            a.removeAttribute('crossorigin'); say(draw(a));
            await loaded(a); say(draw(a));
            a.crossOrigin = 'anonymous'; say(draw(a));
            await loaded(a); say(draw(a));
            """);
        Assert.Equal(string.Join("|", "blue url", Tainted, "blue url", Tainted, Tainted, "blue url"), log);
    }

    [Fact]
    public void An_image_drawn_again_is_not_decoded_again()
    {
        var canvas = new Counting(new OneImageCanvasHost());
        string log = Run(new Server(), """
            const a = await load('/red.png'), b = await load('/blue.png');
            const x = canvas().getContext('2d');
            for (let n = 0; n < 20; n++) { x.drawImage(a, 0, 0); x.drawImage(b, 0, 0); await createImageBitmap(a); }
            say('drawn');
            """, canvas: canvas);
        Assert.Equal("drawn", log);
        Assert.Equal(2, canvas.Images);
    }

    private sealed class Counting(ICanvasHost inner) : ICanvasHost
    {
        public int Images { get; private set; }

        public ICanvasSurface? CreateSurface(int width, int height) => inner.CreateSurface(width, height);

        public CanvasTextLayout? LayoutText(string text, CanvasFont font, CanvasTextStyle style) => inner.LayoutText(text, font, style);

        public ICanvasSurface? Decode(ReadOnlySpan<byte> bytes) => inner.Decode(bytes);

        public ICanvasSurface? DecodeImage(ReadOnlySpan<byte> bytes)
        {
            Images++;
            GC.Collect();
            return inner.DecodeImage(bytes);
        }
    }
}
