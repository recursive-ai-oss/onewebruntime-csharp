using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What a host loads for a document by itself is held to the document's policies.</summary>
public sealed class LoadPolicyTests
{
    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, (byte[] Body, string Type, (string, string)[] Headers)> _routes = [];
        private readonly Dictionary<string, string> _redirects = [];

        public List<string> Requests { get; } = [];

        public Server On(string url, string body, string type = "text/html", params (string, string)[] headers) =>
            On(url, System.Text.Encoding.UTF8.GetBytes(body), type, headers);

        public Server On(string url, byte[] body, string type, params (string, string)[] headers)
        {
            _routes[url] = (body, type, headers);
            return this;
        }

        public Server Redirect(string from, string to)
        {
            _redirects[from] = to;
            return this;
        }

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string url = request.Url.AbsoluteUri;
            lock (Requests)
            {
                Requests.Add(url);
            }

            if (_redirects.TryGetValue(url, out string? to))
            {
                if (request.Redirect != "follow")
                {
                    return new(new ResourceResponse(302, Stream.Null) { Headers = [new("Location", to)] });
                }

                lock (Requests)
                {
                    Requests.Add(to);
                }

                url = to;
            }

            var reply = _routes.GetValueOrDefault(url, ([], "text/plain", []));
            List<KeyValuePair<string, string>> headers = [new("Content-Type", reply.Type), new("Access-Control-Allow-Origin", "*"),
                .. reply.Headers.Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2))];
            return new(new ResourceResponse(_routes.ContainsKey(url) ? 200 : 404, new MemoryStream(reply.Body)) { Headers = headers, FinalUrl = new Uri(url) });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static HeadlessPage Open(Server server, string url = "https://app.test/")
    {
        HeadlessPage page = HeadlessPage.Load(new Uri(url), new HeadlessOptions { Resolver = server });
        page.RunUntilIdle();
        return page;
    }

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    [Fact]
    public void A_host_is_told_what_to_fetch_and_violations_are_reported()
    {
        var server = new Server().On("https://app.test/", "<script nonce=n>document.addEventListener('securitypolicyviolation', e => console.log(e.blockedURI))</script>",
            "text/html", ("Content-Security-Policy", "script-src 'nonce-n'; img-src https:; base-uri 'self'"), ("Referrer-Policy", "origin"));
        using HeadlessPage page = Open(server);
        LoadDecision Ask(LoadCheck load) => page.RunOnLoop(() => page.Script.CheckLoad(load));

        LoadDecision picture = Ask(new LoadCheck(ResourceKind.Image, new Uri("http://other.test/i.png")));
        Assert.Equal(new LoadDecision(new Uri("https://other.test/i.png"), new Uri("https://app.test/")), picture);
        Assert.Null(Ask(new LoadCheck(ResourceKind.Image, new Uri("http://other.test/i.png")) { ReferrerPolicy = "never" }).Referrer);
        // Mixed content: a chosen picture is not upgraded, a script never.
        Assert.False(Ask(new LoadCheck(ResourceKind.Image, new Uri("http://other.test/i.png")) { FromImageSet = true }).Allowed);
        Assert.False(Ask(new LoadCheck(ResourceKind.Script, new Uri("http://other.test/s.js")) { Nonce = "n" }).Allowed);
        Uri script = new("https://other.test/s.js");
        Assert.True(Ask(new LoadCheck(ResourceKind.Script, script) { Nonce = "n", RedirectedFrom = new Uri("https://app.test/r.js") }).Allowed);
        Assert.False(Ask(new LoadCheck(ResourceKind.Script, new Uri("https://other.test/quiet.js")) { Report = false }).Allowed);
        Assert.False(Ask(new LoadCheck(ResourceKind.Script, script)).Allowed);
        Assert.False(page.RunOnLoop(() => page.Script.AllowsBaseUrl(new Uri("https://other.test/"))));
        page.RunUntilIdle();

        Assert.Equal(["https://other.test/s.js"], page.Console.Select(m => m.Text).Where(t => t.StartsWith("http", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_host_decodes_a_style_sheet_as_the_page_does()
    {
        var server = new Server().On("https://app.test/", "", "text/html; charset=windows-1251");
        using HeadlessPage page = Open(server);
        byte[] sheet = [(byte)'.', 0xE6];
        Uri url = new("https://app.test/s.css");

        Assert.Equal(".\u0436", page.RunOnLoop(() => page.Script.DecodeStyleSheet(url, sheet, "text/css")));
        Assert.Equal(".\u00e6", page.RunOnLoop(() => page.Script.DecodeStyleSheet(url, sheet, "text/css; charset=windows-1252")));
    }

    [Fact]
    public void Pictures_and_fonts_in_a_frame_follow_the_frames_policy()
    {
        const string Frame = "<link rel=stylesheet href=look.css><body>text";
        static string Look(string name) => $"@font-face {{ font-family: f; src: url({name}.woff2) }} body {{ margin: 0; height: 50px; font-family: f; background-image: url({name}.png) }}";
        var server = new Server()
            // The page refuses every picture and font; one frame refuses them too, the other does not.
            .On("https://app.test/", "<iframe src=https://open.test/></iframe><iframe src=https://shut.test/></iframe><body style='background-image:url(top.png)'>",
                "text/html", ("Content-Security-Policy", "img-src 'none'; font-src 'none'"))
            .On("https://open.test/", Frame).On("https://open.test/look.css", Look("open"), "text/css")
            .On("https://shut.test/", Frame, "text/html", ("Content-Security-Policy", "img-src 'none'; font-src 'none'")).On("https://shut.test/look.css", Look("shut"), "text/css");
        using HeadlessPage page = Open(server);
        page.Capture();

        Assert.Equal(
            ["https://open.test/open.png", "https://open.test/open.woff2"],
            server.Requests.Where(u => u.EndsWith(".png", StringComparison.Ordinal) || u.EndsWith(".woff2", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_sheet_allowed_by_its_nonce_is_used_after_a_redirect()
    {
        var server = new Server()
            .On("https://app.test/", "<link rel=stylesheet nonce=n href=s.css><p>x</p>", "text/html", ("Content-Security-Policy", "style-src 'nonce-n'"))
            .Redirect("https://app.test/s.css", "https://cdn.test/s.css")
            .On("https://cdn.test/s.css", "p { height: 77px }", "text/css");
        using HeadlessPage page = Open(server);

        Assert.Equal("77", Eval(page, "document.querySelector('p').offsetHeight"));
    }

    [Fact]
    public void What_layout_reads_on_a_secure_page_is_upgraded_or_not_asked_for()
    {
        var server = new Server()
            .On("https://app.test/", "<link rel=stylesheet href=s.css><p>x</p>")
            .On("https://app.test/s.css", "@import 'http://other.test/i.css'; p { width: 9px; height: 9px; background: url(http://other.test/bg.png) }", "text/css");
        using HeadlessPage page = Open(server);
        page.Capture();

        Assert.Contains("https://other.test/bg.png", server.Requests);
        Assert.DoesNotContain(server.Requests, u => u.StartsWith("http:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_response_says_what_may_be_asked_for_before_its_document_exists()
    {
        var policy = new ResponseLoadPolicy(new Uri("https://app.test/a/page?q=1"),
        [
            new("Content-Security-Policy", "script-src 'nonce-abc'; style-src 'self' http://cdn.test https://cdn.test; base-uri 'self'; upgrade-insecure-requests"),
            new("Referrer-Policy", "origin"),
        ]);

        Assert.False(policy.IsSandboxed);
        Assert.Null(policy.CheckLoad(new LoadCheck(ResourceKind.Script, new Uri("https://app.test/s.js")) { ParserInserted = true }).Url);
        LoadDecision script = policy.CheckLoad(new LoadCheck(ResourceKind.Script, new Uri("http://other.test/s.js")) { Nonce = "abc", ParserInserted = true });
        Assert.Equal("https://other.test/s.js", script.Url?.AbsoluteUri);
        Assert.Equal("https://app.test/", script.Referrer?.AbsoluteUri);
        LoadDecision sheet = policy.CheckLoad(new LoadCheck(ResourceKind.Style, new Uri("https://app.test/s.css")) { ReferrerPolicy = "unsafe-url" });
        Assert.Equal("https://app.test/a/page?q=1", sheet.Referrer?.AbsoluteUri);
        Assert.False(policy.CheckLoad(new LoadCheck(ResourceKind.Style, new Uri("https://elsewhere.test/s.css"))).Allowed);
        Assert.False(policy.AllowsBaseUrl(new Uri("https://elsewhere.test/")));
        Assert.True(new ResponseLoadPolicy(new Uri("https://app.test/"), [new("Content-Security-Policy", "sandbox allow-scripts")]).IsSandboxed);
        Assert.False(new ResponseLoadPolicy(new Uri("https://app.test/"), []).CheckLoad(new LoadCheck(ResourceKind.Script, new Uri("http://other.test/s.js"))).Allowed);
    }

    [Theory]
    [InlineData("sandbox", false)]
    [InlineData("sandbox allow-scripts", false)]
    [InlineData("sandbox allow-same-origin", true)]
    [InlineData("default-src 'self'", true)]
    public void The_features_of_a_response_are_those_of_its_document(string csp, bool own)
    {
        var server = new Server().On("https://app.test/", "<p>x", "text/html", ("Content-Security-Policy", csp), ("Permissions-Policy", "ch-ua-model=self"));
        using HeadlessPage page = Open(server);
        var early = new ResponseLoadPolicy(new Uri("https://app.test/"), [new("Content-Security-Policy", csp), new("Permissions-Policy", "ch-ua-model=self")]);

        foreach (string feature in (string[])["ch-ua-arch", "ch-ua-model"])
        {
            foreach (string target in (string[])["https://app.test", "https://other.test"])
            {
                Assert.Equal(page.RunOnLoop(() => page.Script.FeaturePolicy.Allows(feature, false, target)), early.FeaturePolicy.Allows(feature, false, target));
            }

            Assert.Equal(own, early.FeaturePolicy.Allows(feature, false, "https://app.test"));
        }
    }
}
