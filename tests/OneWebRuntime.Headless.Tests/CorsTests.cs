using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What a page of https://app.test may load from, send to and read of https://other.test (Fetch, the CORS protocol).</summary>
public sealed class CorsTests
{
    private const string App = "https://app.test";

    private sealed record Reply(string Body, string Type, int Status, (string, string)[] Headers);

    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, Func<ResourceRequest, Reply>> _routes = [];

        public List<ResourceRequest> Requests { get; } = [];

        public Server On(string url, Func<ResourceRequest, Reply> route)
        {
            _routes[url] = route;
            return this;
        }

        public Server On(string url, string body, string type = "text/plain", int status = 200, params (string, string)[] headers) =>
            On(url, _ => new Reply(body, type, status, headers));

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            if (!_routes.TryGetValue(request.Url.AbsoluteUri, out Func<ResourceRequest, Reply>? route))
            {
                throw new ResourceResolverException("no such file: " + request.Url);
            }

            Reply reply = route(request);
            List<KeyValuePair<string, string>> headers = [new("Content-Type", reply.Type), .. reply.Headers.Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2))];
            return new(new ResourceResponse(reply.Status, new MemoryStream(reply.Type == "image/png" ? Convert.FromBase64String(reply.Body) : System.Text.Encoding.UTF8.GetBytes(reply.Body))) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");

        public ResourceRequest[] To(string url) => Requests.Where(r => r.Url.AbsoluteUri == url).ToArray();
    }

    // Gives every image element pixels, so that drawing one taints what it should.
    private sealed class Pictures(ICanvasHost inner) : ICanvasHost
    {
        public ICanvasSurface? CreateSurface(int width, int height) => inner.CreateSurface(width, height);

        public CanvasTextLayout? LayoutText(string text, CanvasFont font, CanvasTextStyle style) => inner.LayoutText(text, font, style);

        public ICanvasSurface? Decode(ReadOnlySpan<byte> bytes) => inner.Decode(bytes);

        public ICanvasSurface? GetImage(HTMLImageElement image) => inner.CreateSurface(1, 1);
    }

    private static readonly (string, string) Any = ("Access-Control-Allow-Origin", "*");
    private static readonly (string, string) Ours = ("Access-Control-Allow-Origin", App);
    private static readonly (string, string) Creds = ("Access-Control-Allow-Credentials", "true");

    private static HeadlessPage Load(Server server, string html)
    {
        server.On(App + "/", html, "text/html");
        HeadlessPage page = HeadlessPage.Load(new Uri(App + "/"), new HeadlessOptions { Resolver = server, Canvas = new Pictures(new OneImageCanvasHost()) });
        page.RunUntilIdle();
        return page;
    }

    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    private static string Run(Server server, string script)
    {
        using HeadlessPage page = Load(server, "<p>x</p><script>(async () => {" + script + "})().catch(e => console.log('threw ' + e.name));</script>");
        return Log(page);
    }

    private const string Probe = "const t = async (url, init) => { try { const r = await fetch(url, init); console.log(r.type + ' ' + r.status + ' ' + await r.text()); } catch (e) { console.log(e.name); } };";

    [Fact]
    public void A_cross_origin_response_is_read_only_when_it_allows_the_origin_and_the_credentials()
    {
        var server = new Server()
            .On("https://other.test/none", "secret")
            .On("https://other.test/any", "a", headers: [Any, ("X-Hidden", "1"), ("Access-Control-Expose-Headers", "*")])
            .On("https://other.test/ours", "o", headers: [Ours])
            .On("https://other.test/creds", "c", headers: [Ours, Creds])
            .On("https://other.test/else", "e", headers: [("Access-Control-Allow-Origin", "https://else.test")]);
        Assert.Equal("TypeError|cors 200 a|cors 200 o|TypeError|TypeError|cors 200 c|TypeError|opaque 0 |TypeError", Run(server, Probe +
            "await t('https://other.test/none'); await t('https://other.test/any'); await t('https://other.test/ours');" +
            "await t('https://other.test/any', {credentials: 'include'}); await t('https://other.test/ours', {credentials: 'include'});" +
            "await t('https://other.test/creds', {credentials: 'include'}); await t('https://other.test/else');" +
            "await t('https://other.test/none', {mode: 'no-cors'}); await t('https://other.test/any', {mode: 'same-origin'});"));
        Assert.Equal("omit", server.To("https://other.test/any")[0].Credentials);
        Assert.Equal("include", server.To("https://other.test/creds")[0].Credentials);
    }

    [Fact]
    public void A_request_a_form_could_not_make_is_preflighted_and_the_answer_is_cached()
    {
        Reply Api(ResourceRequest r) => new("done", "text/plain", r.Method == "OPTIONS" ? 204 : 200,
            [Ours, ("Access-Control-Allow-Methods", "PUT"), ("Access-Control-Allow-Headers", "x-a, content-type"), ("Access-Control-Max-Age", "60")]);
        var server = new Server().On("https://other.test/api", Api).On("https://other.test/deny", "secret", headers: [Ours]);
        Assert.Equal("cors 200 done|cors 200 done|TypeError|TypeError|TypeError", Run(server, Probe +
            "const put = {method: 'PUT', headers: {'X-A': '1', 'Content-Type': 'application/json'}};" +
            "await t('https://other.test/api', put); await t('https://other.test/api', put);" +
            "await t('https://other.test/api', {method: 'DELETE'}); await t('https://other.test/api', {headers: {Authorization: 'x'}});" +
            "await t('https://other.test/deny', {method: 'DELETE'});"));
        ResourceRequest[] sent = server.To("https://other.test/api");
        Assert.Equal(["OPTIONS", "PUT", "PUT", "OPTIONS", "OPTIONS"], sent.Select(r => r.Method));
        Assert.Equal("omit", sent[0].Credentials);
        Assert.Equal("content-type,x-a", sent[0].Headers.Single(h => h.Key == "Access-Control-Request-Headers").Value);
        Assert.Equal("OPTIONS", Assert.Single(server.To("https://other.test/deny")).Method);
    }

    [Fact]
    public void Redirects_across_origins_are_checked_at_every_hop_and_lose_the_origin()
    {
        var server = new Server()
            .On(App + "/out", "", status: 302, headers: [("Location", "https://other.test/back")])
            .On("https://other.test/back", "", status: 302, headers: [Ours, ("Location", App + "/home")])
            .On(App + "/home", "h", headers: [("Access-Control-Allow-Origin", "null")])
            .On("https://other.test/closed", "", status: 302, headers: [("Location", App + "/home")]);
        Assert.Equal("cors 200 h|TypeError", Run(server, Probe + "await t('/out'); await t('https://other.test/closed');"));
        ResourceRequest back = server.To(App + "/home")[0];
        Assert.Equal("null", back.Headers.Single(h => h.Key == "Origin").Value);
        Assert.Equal("omit", back.Credentials);
        Assert.DoesNotContain(server.To(App + "/out")[0].Headers, h => h.Key == "Origin");
    }

    [Fact]
    public void Xhr_with_upload_listeners_is_preflighted()
    {
        var server = new Server().On("https://other.test/up", "u", headers: [Ours]);
        Run(server, "const x = new XMLHttpRequest(); x.open('POST', 'https://other.test/up'); x.upload.addEventListener('progress', () => {}); x.send('a');");
        Assert.Equal("OPTIONS", server.To("https://other.test/up")[0].Method);
    }

    [Fact]
    public void Scripts_and_modules_of_another_origin_need_CORS_where_they_ask_for_it()
    {
        var server = new Server()
            .On("https://other.test/classic.js", "console.log('classic'); setTimeout(() => { throw new Error('token-123') })", "text/javascript")
            .On("https://other.test/closed.js", "console.log('no')", "text/javascript")
            .On("https://other.test/open.js", "export default 1; console.log('module')", "text/javascript", headers: [Any])
            .On("https://other.test/hidden.mjs", "console.log('no')", "text/javascript")
            .On(App + "/hop.js", "", status: 302, headers: [("Location", "https://other.test/closed.js")]);
        using HeadlessPage page = Load(server,
            "<script>onerror = (m, f, l, c, e) => console.log('error ' + m + ' ' + e)</script>" +
            "<script src=https://other.test/classic.js></script>" +
            "<script src=https://other.test/closed.js crossorigin onerror=\"console.log('blocked')\"></script>" +
            "<script src=/hop.js crossorigin onerror=\"console.log('blocked hop')\"></script>" +
            "<script type=module src=https://other.test/open.js></script>" +
            "<script type=module src=https://other.test/hidden.mjs onerror=\"console.log('blocked module')\"></script>");
        string log = Log(page);
        Assert.Contains("classic", log);
        Assert.Contains("module", log);
        Assert.Contains("blocked|", log);
        Assert.Contains("blocked hop", log);
        Assert.Contains("blocked module", log);
        Assert.Contains("error Script error. null", log);
        Assert.DoesNotContain("error Uncaught Error: token-123", log);
        Assert.DoesNotContain("|no|", "|" + log + "|");
    }

    [Fact]
    public void A_style_sheet_of_another_origin_styles_the_page_and_hides_its_rules()
    {
        var server = new Server()
            .On("https://other.test/a.css", "p { color: rgb(1, 2, 3) }", "text/css")
            .On("https://other.test/b.css", "p { margin: 0 }", "text/css", headers: [Any]);
        using HeadlessPage page = Load(server,
            "<link rel=stylesheet href=https://other.test/a.css><link rel=stylesheet href=https://other.test/b.css crossorigin><p id=p>x</p>" +
            "<script>onload = () => { console.log(getComputedStyle(p).color); for (const s of document.styleSheets) " +
            "try { console.log('rules ' + s.cssRules.length) } catch (e) { console.log(e.name) } }</script>");
        Assert.Equal("rgb(1, 2, 3)|SecurityError|rules 1", Log(page));
    }

    [Fact]
    public void An_image_of_another_origin_taints_a_canvas_unless_CORS_allows_it()
    {
        const string dot = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
        var server = new Server()
            .On("https://other.test/a.png", dot, "image/png")
            .On("https://other.test/b.png", dot, "image/png", headers: [Any])
            .On(App + "/c.png", dot, "image/png")
            .On(App + "/hop.png", "", status: 302, headers: [("Location", "https://other.test/a.png")]);
        using HeadlessPage page = Load(server,
            "<img id=theirs src=https://other.test/a.png><img id=shared src=https://other.test/b.png crossorigin><img id=mine src=/c.png><img id=hop src=/hop.png>" +
            "<script>onload = () => { for (const img of [theirs, shared, mine, hop]) { const c = document.createElement('canvas'); const x = c.getContext('2d');" +
            "x.drawImage(img, 0, 0); try { c.toDataURL(); x.getImageData(0, 0, 1, 1); console.log('clean') } catch (e) { console.log(e.name) } } }</script>");
        Assert.Equal("SecurityError|clean|clean|SecurityError", Log(page));
    }

    // HTML "create a potential-CORS request": without crossorigin the request is no-cors and takes credentials, across origins too.
    [Theory]
    [InlineData("<script src=https://other.test/r></script>", "include")]
    [InlineData("<script src=https://other.test/r crossorigin></script>", "omit")]
    [InlineData("<link rel=stylesheet href=https://other.test/r>", "include")]
    [InlineData("<img src=https://other.test/r>", "include")]
    public void A_cross_origin_element_load_takes_credentials_unless_crossorigin_says_otherwise(string element, string credentials)
    {
        var server = new Server().On("https://other.test/r", "", "text/javascript", 200, Any);
        using HeadlessPage page = Load(server, element);
        ResourceRequest[] sent = server.To("https://other.test/r");
        Assert.NotEmpty(sent);
        Assert.All(sent, q => Assert.Equal(credentials, q.Credentials));
    }
}
