using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What a request says about the page it comes from (Referrer Policy).</summary>
public sealed class ReferrerPolicyTests
{
    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, (string Body, string Type, int Status, (string, string)[] Headers)> _routes = [];

        public List<ResourceRequest> Requests { get; } = [];

        public Server On(string url, string body = "", string type = "text/html", int status = 200, params (string, string)[] headers)
        {
            _routes[url] = (body, type, status, headers);
            return this;
        }

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            var reply = _routes.GetValueOrDefault(request.Url.GetLeftPart(UriPartial.Query), ("", "text/plain", 200, [("Access-Control-Allow-Origin", "*")]));
            List<KeyValuePair<string, string>> headers = [new("Content-Type", reply.Type), .. reply.Headers.Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2))];
            return new(new ResourceResponse(reply.Status, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(reply.Body))) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");

        // The renderer reads pictures and sheets a second time, so there can be two requests: both must say the same.
        public string Referrer(string url) => Requests.Where(r => r.Url.AbsoluteUri == url).ToList() is { Count: > 0 } sent
            ? Assert.Single(sent.Select(r => r.Referrer?.AbsoluteUri ?? "").Distinct())
            : throw new InvalidOperationException("Not requested: " + url);
    }

    private const string Page = "https://app.test/a/page?q=1";

    private static HeadlessPage Load(Server server, string html, params (string, string)[] headers)
    {
        server.On(Page, html, headers: headers);
        HeadlessPage page = HeadlessPage.Load(new Uri(Page + "#secret"), new HeadlessOptions { Resolver = server });
        page.RunUntilIdle();
        return page;
    }

    [Fact]
    public void By_default_another_origin_learns_the_origin_and_insecure_ones_nothing()
    {
        var server = new Server();
        using HeadlessPage page = Load(server, "<script src=/same.js></script><img src=https://other.test/i.png>" +
            "<script>fetch('https://other.test/f')</script>");
        Assert.Equal(Page, server.Referrer("https://app.test/same.js"));
        Assert.Equal("https://app.test/", server.Referrer("https://other.test/i.png"));
        Assert.Equal("https://app.test/", server.Referrer("https://other.test/f"));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("meta")]
    public void A_document_policy_covers_its_loads_and_an_element_or_a_call_overrides_it(string from)
    {
        var server = new Server();
        (string, string)[] headers = from == "header" ? [("Referrer-Policy", "bogus, no-referrer")] : [];
        string meta = from == "meta" ? "<meta name=referrer content=never>" : "";
        using HeadlessPage page = Load(server, meta + "<script src=/same.js></script><img src=https://other.test/i.png>" +
            "<img src=https://other.test/u.png referrerpolicy=unsafe-url><link rel=stylesheet href=/s.css referrerpolicy=origin>" +
            "<script>fetch('https://other.test/f', {method: 'POST', mode: 'no-cors'}); fetch('/g', {referrerPolicy: 'origin'})</script>", headers);
        Assert.Equal("", server.Referrer("https://app.test/same.js"));
        Assert.Equal("", server.Referrer("https://other.test/i.png"));
        Assert.Equal(Page, server.Referrer("https://other.test/u.png"));
        Assert.Equal("https://app.test/", server.Referrer("https://app.test/s.css"));
        Assert.Equal("https://app.test/", server.Referrer("https://app.test/g"));
        ResourceRequest post = server.Requests.First(r => r.Url.AbsoluteUri == "https://other.test/f");
        Assert.Equal("null", post.Headers.Single(h => h.Key == "Origin").Value);
    }

    [Fact]
    public void A_redirect_can_change_the_policy_of_the_next_hop()
    {
        var server = new Server()
            .On("https://app.test/r.js", status: 302, headers: [("Location", "https://app.test/to.js"), ("Referrer-Policy", "origin")])
            .On("https://app.test/r", status: 302, headers: [("Location", "https://app.test/to"), ("Referrer-Policy", "no-referrer")]);
        using HeadlessPage page = Load(server, "<script src=/r.js></script><script>fetch('/r')</script>");
        Assert.Equal("https://app.test/", server.Referrer("https://app.test/to.js"));
        Assert.Equal("", server.Referrer("https://app.test/to"));
    }

    [Theory]
    [InlineData("<a id=a href=https://other.test/n>n</a>", "https://app.test/")]
    [InlineData("<a id=a href=https://other.test/n referrerpolicy=unsafe-url>n</a>", Page)]
    [InlineData("<a id=a href=https://other.test/n rel=noreferrer>n</a>", "")]
    [InlineData("<meta name=referrer content=no-referrer><a id=a href=https://other.test/n>n</a>", "")]
    [InlineData("<a id=a href=http://other.test/n>n</a>", "")]
    public void A_navigation_follows_the_policy_of_the_link_and_its_document(string html, string expected)
    {
        var server = new Server().On("https://other.test/n", "<script>console.log('[' + document.referrer + ']')</script>").On("http://other.test/n", "<script>console.log('[' + document.referrer + ']')</script>");
        using HeadlessPage page = Load(server, html);
        page.RunOnLoop(() => page.Script.RunClassicScript("a.click()", "t.js"));
        page.RunUntilIdle();
        Assert.Equal(expected, server.Referrer(html.Contains("href=http:", StringComparison.Ordinal) ? "http://other.test/n" : "https://other.test/n"));
        Assert.Equal("[" + expected + "]", page.Console.Single().Text);
    }
}
