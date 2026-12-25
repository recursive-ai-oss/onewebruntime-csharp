using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Navigation Timing and Resource Timing: what the engine sees itself, what a host's resolver adds, and what another origin keeps back.</summary>
public sealed class ResourceTimingTests
{
    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, (string Body, string Type, (string, string)[] Headers, int Status)> _routes = [];

        public Func<Uri, ResourceTiming?> Timing { get; set; } = static _ => null;

        public Server On(string url, string body, string type, int status = 200, params (string, string)[] headers)
        {
            _routes[url] = (body, type, headers, status);
            return this;
        }

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            if (!_routes.TryGetValue(request.Url.AbsoluteUri, out var route))
            {
                throw new ResourceResolverException("no such file: " + request.Url);
            }

            List<KeyValuePair<string, string>> headers = [new("Content-Type", route.Type)];
            foreach ((string name, string value) in route.Headers)
            {
                headers.Add(new(name, value));
            }

            return new(new ResourceResponse(route.Status, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(route.Body))) { Headers = headers, Timing = Timing(request.Url) });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static TimeSpan Ms(double value) => TimeSpan.FromMilliseconds(value);

    private static readonly string[] Reported = ["https://app.test/bg.png", "https://app.test/bg.png", "https://app.test/a.js", "https://other.test/closed.png"];

    private static ResourceTiming Network() => new()
    {
        DomainLookupStart = Ms(1),
        DomainLookupEnd = Ms(2),
        ConnectStart = Ms(3),
        SecureConnectionStart = Ms(4),
        ConnectEnd = Ms(5),
        RequestStart = Ms(6),
        ResponseStart = Ms(7),
        ResponseEnd = Ms(8),
        NextHopProtocol = "h2",
        TransferSize = 500,
        EncodedBodySize = 100,
    };

    private static HeadlessPage Load(Server server, string url = "https://app.test/")
    {
        HeadlessPage page = HeadlessPage.Load(new Uri(url), new HeadlessOptions { Resolver = server });
        page.RunUntilIdle();
        return page;
    }

    private static string Eval(HeadlessPage page, string script)
    {
        string result = "";
        page.RunOnLoop(() => result = page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
        return result;
    }

    private const string Row =
        "globalThis.row = n => { const e = performance.getEntriesByName(n)[0]; return !e ? 'none' : [e.initiatorType, e.startTime, e.domainLookupStart, e.domainLookupEnd, e.connectStart, e.secureConnectionStart, e.connectEnd, e.requestStart, e.responseStart, e.responseEnd, e.nextHopProtocol, e.transferSize, e.encodedBodySize, e.decodedBodySize, e.responseStatus].join('|'); };";

    [Fact]
    public void The_navigation_entry_and_performance_timing_carry_what_the_host_reports()
    {
        var server = new Server { Timing = static _ => Network() }.On("https://app.test/", "<!DOCTYPE html><p>hi", "text/html");
        using HeadlessPage page = Load(server);
        Assert.Equal("navigate|0|1|2|3|4|5|6|7|8|h2|500|100|20|200", Eval(page,
            "(() => { const e = performance.getEntriesByType('navigation')[0]; return [e.type, e.fetchStart, e.domainLookupStart, e.domainLookupEnd, e.connectStart, e.secureConnectionStart, e.connectEnd, e.requestStart, e.responseStart, e.responseEnd, e.nextHopProtocol, e.transferSize, e.encodedBodySize, e.decodedBodySize, e.responseStatus].join('|'); })()"));
        Assert.Equal("0|1|6|7|8|8|0", Eval(page,
            "(() => { const t = performance.timing, o = t.navigationStart; return [t.fetchStart - o, t.domainLookupStart - o, t.requestStart - o, t.responseStart - o, t.responseEnd - o, t.domLoading - o, t.redirectStart].join('|'); })()"));
    }

    [Fact]
    public void A_host_that_reports_nothing_gets_ordered_times_and_sizes_the_engine_saw()
    {
        var server = new Server()
            .On("https://app.test/", "<!DOCTYPE html><script src=a.js></script><img src=b.svg>", "text/html")
            .On("https://app.test/a.js", "window.ran = 1", "text/javascript")
            .On("https://app.test/b.svg", "<svg xmlns='http://www.w3.org/2000/svg' width='1' height='1'/>", "image/svg+xml");
        using HeadlessPage page = Load(server);
        Assert.Equal("script|0|0|0|0|0|0|0|0|0||314|14|14|200", Eval(page, Row + "row('https://app.test/a.js')"));
        Assert.Equal("img", Eval(page, "performance.getEntriesByName('https://app.test/b.svg')[0].initiatorType"));
        Assert.Equal("2", Eval(page, "performance.getEntriesByType('resource').length"));
    }

    // What only the renderer asks for, sent on to another origin: the values are those a browser gives for the same redirects.
    [Fact]
    public void A_read_of_the_renderers_redirected_to_another_origin_shows_what_every_step_allows()
    {
        (string, string) open = ("Timing-Allow-Origin", "https://app.test");
        (string, string) cors = ("Access-Control-Allow-Origin", "https://app.test");
        (string, string) To(string url) => ("Location", url);
        var server = new Server { Timing = static _ => Network() }
            .On("https://app.test/", "<!DOCTYPE html><style>@import '/sheet'; i { display: block; width: 9px; height: 9px }"
                + " #a { background: url(/open.png) } #b { background: url(/back.png) } #c { background: url(/third.png) } #d { background: url(/closed.png) }"
                + " @font-face { font-family: f; src: url(/open.woff2) } @font-face { font-family: g; src: url(/shut.woff2) }</style>"
                + "<i id=a></i><i id=b></i><i id=c></i><i id=d></i><p style='font-family: f'>x</p><p style='font-family: g'>x</p>", "text/html")
            .On("https://app.test/sheet", "", "text/css", 302, To("https://other.test/sheet"))
            .On("https://other.test/sheet", "p { color: red }", "text/css", 200, open)
            .On("https://app.test/open.png", "", "image/png", 302, To("https://other.test/open.png"))
            .On("https://other.test/open.png", "x", "image/png", 200, open)
            .On("https://app.test/back.png", "", "image/png", 302, To("https://other.test/back.png"))
            .On("https://other.test/back.png", "", "image/png", 302, To("https://app.test/own.png"), open)
            .On("https://app.test/own.png", "x", "image/png")
            .On("https://app.test/third.png", "", "image/png", 302, To("https://other.test/third.png"))
            .On("https://other.test/third.png", "", "image/png", 302, To("https://third.test/third.png"), open)
            .On("https://third.test/third.png", "x", "image/png", 200, open)
            .On("https://app.test/closed.png", "", "image/png", 302, To("https://other.test/closed.png"))
            .On("https://other.test/closed.png", "x", "image/png")
            .On("https://app.test/open.woff2", "", "font/woff2", 302, To("https://other.test/open.woff2"))
            .On("https://other.test/open.woff2", "x", "font/woff2", 200, open, cors)
            .On("https://app.test/shut.woff2", "", "font/woff2", 302, To("https://other.test/shut.woff2"))
            .On("https://other.test/shut.woff2", "x", "font/woff2", 200, open);
        using HeadlessPage page = Load(server);
        page.Capture();
        page.RunUntilIdle();
        string Seen(string path) => Eval(page, "(e => e ? [+(e.requestStart > 0), e.transferSize, e.responseStatus].join('|') : 'none')(performance.getEntriesByName('https://app.test/" + path + "')[0])");
        Assert.Equal("1|500|0", Seen("sheet"));
        Assert.Equal("1|500|0", Seen("open.png"));
        Assert.Equal("0|0|0", Seen("back.png"));
        Assert.Equal("0|0|0", Seen("third.png"));
        Assert.Equal("0|0|0", Seen("closed.png"));
        Assert.Equal("1|500|200", Seen("open.woff2"));
        Assert.Equal("none", Seen("shut.woff2"));
        Assert.Equal("0", Eval(page, "String(performance.getEntriesByType('resource').filter(e => !e.name.startsWith('https://app.test/')).length)"));
    }

    [Fact]
    public void A_response_that_fails_the_CORS_check_has_an_entry_that_says_nothing_of_it()
    {
        var server = new Server { Timing = static _ => Network() }
            .On("https://app.test/", "<!DOCTYPE html><script>fetch('https://other.test/shut').catch(() => {}); fetch('https://other.test/said').then(r => r.text());</script>", "text/html")
            .On("https://other.test/shut", "secret", "text/x-secret", 404, ("Timing-Allow-Origin", "*"))
            .On("https://other.test/said", "xx", "text/x-ok", 404, ("Access-Control-Allow-Origin", "*"));
        using HeadlessPage page = Load(server);
        string Seen(string name) => Eval(page, "(e => [e.responseStatus, e.contentType, e.transferSize, e.decodedBodySize, e.requestStart].join('|'))(performance.getEntriesByName('https://other.test/" + name + "')[0])");
        Assert.Equal("0||0|0|0", Seen("shut"));
        Assert.Equal("404|text/x-ok|0|0|0", Seen("said"));
    }

    [Fact]
    public void Another_origin_is_timed_only_as_far_as_Timing_Allow_Origin_lets_it_be()
    {
        var server = new Server { Timing = static url => url.Host == "other.test" ? Network() : null }
            .On("https://app.test/", "<!DOCTYPE html><script src=https://other.test/closed.js></script><script src=https://other.test/open.js></script>", "text/html")
            .On("https://other.test/closed.js", "1", "text/javascript")
            .On("https://other.test/open.js", "1", "text/javascript", 200, ("Timing-Allow-Origin", "https://app.test"));
        using HeadlessPage page = Load(server);
        Assert.Equal("script|0|0|0|0|0|0|0|0|8||0|0|0|0", Eval(page, Row + "row('https://other.test/closed.js')"));
        Assert.Equal("script|0|1|2|3|4|5|6|7|8|h2|500|100|1|0", Eval(page, Row + "row('https://other.test/open.js')"));
    }

    [Fact]
    public void Redirects_the_engine_follows_make_one_entry_under_the_address_asked_for()
    {
        var server = new Server()
            .On("https://app.test/", "<!DOCTYPE html>", "text/html", 302, ("Location", "/page"))
            .On("https://app.test/page", "<!DOCTYPE html><script src=old.js></script>", "text/html")
            .On("https://app.test/old.js", "", "text/javascript", 301, ("Location", "/new.js"))
            .On("https://app.test/new.js", "1", "text/javascript");
        using HeadlessPage page = Load(server);
        Assert.Equal("1|1|1|https://app.test/page", Eval(page,
            "(() => { const e = performance.getEntriesByType('navigation')[0]; return [e.redirectCount, performance.navigation.redirectCount, +(performance.timing.redirectStart > 0), e.name].join('|'); })()"));
        Assert.Equal("https://app.test/old.js|true", Eval(page,
            "performance.getEntriesByType('resource').map(e => e.name + '|' + (e.redirectEnd === e.fetchStart)).join()"));
    }

    [Fact]
    public void Fetches_reach_an_observer_and_a_full_buffer_says_so()
    {
        var server = new Server()
            .On("https://app.test/", "<!DOCTYPE html>", "text/html")
            .On("https://app.test/1", "one", "text/plain")
            .On("https://app.test/2", "two", "text/plain")
            .On("https://app.test/3", "three", "text/plain");
        using HeadlessPage page = Load(server);
        Assert.Equal("true", Eval(page, "PerformanceObserver.supportedEntryTypes.includes('resource')"));
        Eval(page, """
            globalThis.seen = []; globalThis.full = 0;
            performance.setResourceTimingBufferSize(1);
            performance.onresourcetimingbufferfull = () => { full++; performance.setResourceTimingBufferSize(2); };
            new PerformanceObserver(list => seen.push(...list.getEntries().map(e => e.initiatorType + ' ' + e.name.slice(-1)))).observe({ type: 'resource' });
            fetch('/1').then(r => r.text()).then(() => fetch('/2')).then(() => fetch('/3'));
            """);
        page.RunUntilIdle();
        Assert.Equal("fetch 1,fetch 2,fetch 3", Eval(page, "seen.join()"));
        Assert.Equal("2|1", Eval(page, "performance.getEntriesByType('resource').length + '|' + (full > 0 ? 1 : 0)"));
        Assert.Equal("0", Eval(page, "performance.clearResourceTimings(), performance.getEntriesByType('resource').length"));
    }

    [Fact]
    public void A_host_that_fetched_ahead_starts_the_entry_before_the_engine_asked()
    {
        var server = new Server
        {
            Timing = static url => url.AbsolutePath == "/early"
                ? new ResourceTiming { Start = Ms(-50), DomainLookupStart = Ms(-40), DomainLookupEnd = Ms(-35), ResponseEnd = Ms(-30) }
                : url.AbsolutePath == "/ancient" ? new ResourceTiming { Start = Ms(-100000) } : null,
        }
            .On("https://app.test/", "<!DOCTYPE html>", "text/html")
            .On("https://app.test/early", "e", "text/plain")
            .On("https://app.test/ancient", "a", "text/plain");
        using HeadlessPage page = Load(server);
        page.RunOnLoop(() => page.Clock.Advance(Ms(100)));
        double now = double.Parse(Eval(page, "performance.now()"), System.Globalization.CultureInfo.InvariantCulture);
        Eval(page, "fetch('/early'); fetch('/ancient');");
        page.RunUntilIdle();
        string early = FormattableString.Invariant($"{now - 50}|{now - 40}|{now - 35}|{now - 30}|{now - 30}|20");
        Assert.Equal(early, Eval(page, "(e => [e.startTime, e.domainLookupStart, e.domainLookupEnd, e.responseStart, e.responseEnd, e.duration].join('|'))(performance.getEntriesByName('https://app.test/early')[0])"));
        Assert.Equal("0", Eval(page, "performance.getEntriesByName('https://app.test/ancient')[0].startTime"));
    }

    [Fact]
    public void A_fetch_the_host_reports_makes_one_entry_unless_the_engine_made_it()
    {
        var server = new Server()
            .On("https://app.test/", "<!DOCTYPE html><script src=a.js></script>", "text/html")
            .On("https://app.test/a.js", "1", "text/javascript");
        using HeadlessPage page = Load(server);
        page.RunOnLoop(() =>
        {
            page.Clock.Advance(Ms(100));
            foreach (string url in Reported)
            {
                var request = new ResourceRequest(new Uri(url), ResourceKind.Image) { Mode = "no-cors", InitiatorType = "css" };
                using var response = new ResourceResponse(200) { Timing = new ResourceTiming { ResponseStart = Ms(5), ResponseEnd = Ms(8), TransferSize = 400 } };
                page.Script.ReportResourceTiming(request, response, Ms(20), 70);
            }
        });
        Assert.Equal("script:a.js,css:bg.png,css:closed.png", Eval(page, "performance.getEntriesByType('resource').map(e => e.initiatorType + ':' + e.name.split('/').pop()).join()"));
        Assert.Equal("8|5|400|70", Eval(page, "(e => [e.duration, e.responseStart - e.startTime, e.transferSize, e.decodedBodySize].join('|'))(performance.getEntriesByName('https://app.test/bg.png')[0])"));
        Assert.Equal("8|0|0", Eval(page, "(e => [e.duration, e.responseStart, e.transferSize].join('|'))(performance.getEntriesByName('https://other.test/closed.png')[0])"));
    }

    [Fact]
    public void The_document_of_a_frame_makes_no_resource_entry()
    {
        var server = new Server()
            .On("https://app.test/", "<!DOCTYPE html><iframe src=d.bin></iframe>", "text/html")
            .On("https://app.test/d.bin", "x", "application/octet-stream");
        using HeadlessPage page = Load(server);
        Assert.Equal("0", Eval(page, "performance.getEntriesByType('resource').length"));
    }
}
