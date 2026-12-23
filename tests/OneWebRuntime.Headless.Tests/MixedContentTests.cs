using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What a secure page may load over an insecure connection (Mixed Content).</summary>
public sealed class MixedContentTests
{
    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, (string Body, string Type, int Status, (string, string)[] Headers)> _routes = [];

        public List<string> Requests { get; } = [];

        public Server On(string url, string body = "", string type = "text/html", int status = 200, params (string, string)[] headers)
        {
            _routes[url] = (body, type, status, headers);
            return this;
        }

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request.Url.AbsoluteUri);
            }

            var reply = _routes.GetValueOrDefault(request.Url.AbsoluteUri, ("", "text/javascript", 200, [("Access-Control-Allow-Origin", "*")]));
            List<KeyValuePair<string, string>> headers = [new("Content-Type", reply.Type), .. reply.Headers.Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2))];
            return new(new ResourceResponse(reply.Status, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(reply.Body))) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(url.AbsoluteUri);
            }

            throw new ResourceResolverException("no sockets");
        }
    }

    private static HeadlessPage Load(Server server, string url, string html)
    {
        server.On(url, html);
        HeadlessPage page = HeadlessPage.Load(new Uri(url), new HeadlessOptions { Resolver = server });
        page.RunUntilIdle();
        return page;
    }

    private const string Loads = "<script src=http://other.test/s.js></script><link rel=stylesheet href=http://other.test/s.css>" +
        "<img src=http://other.test/i.png><img srcset=http://other.test/set.png><img src=http://10.0.0.1/n.png><script src=http://localhost/l.js></script>" +
        "<script>fetch('http://other.test/f').catch(e => console.log('fetch ' + e.name)); const x = new XMLHttpRequest(); x.open('GET', 'http://other.test/x', false);" +
        "try { x.send() } catch (e) { console.log('xhr ' + e.name) }" +
        "const w = new WebSocket('ws://other.test/w'); w.onerror = () => console.log('socket error')</script>";

    [Fact]
    public void A_secure_page_upgrades_pictures_and_blocks_the_rest()
    {
        var server = new Server();
        using HeadlessPage page = Load(server, "https://app.test/", Loads);
        string[] insecure = server.Requests.Where(u => u.StartsWith("http:", StringComparison.Ordinal) || u.StartsWith("ws:", StringComparison.Ordinal)).Distinct().ToArray();
        Assert.Equal(["http://localhost/l.js"], insecure);
        Assert.Contains("https://other.test/i.png", server.Requests);
        string log = string.Join("|", page.Console.Select(m => m.Text));
        Assert.Contains("fetch TypeError", log);
        Assert.Contains("xhr NetworkError", log);
        Assert.Contains("socket error", log);
    }

    [Fact]
    public void An_insecure_page_loads_as_before()
    {
        var server = new Server();
        using HeadlessPage page = Load(server, "http://app.test/", Loads);
        foreach (string url in new[] { "s.js", "s.css", "i.png", "set.png", "f", "x" })
        {
            Assert.Contains("http://other.test/" + url, server.Requests);
        }

        Assert.Contains("ws://other.test/w", server.Requests);
    }

    [Fact]
    public void A_secure_page_does_not_frame_an_insecure_one_even_through_a_redirect()
    {
        var server = new Server()
            .On("http://other.test/direct", "<script>parent.postMessage('direct', '*')</script>")
            .On("https://other.test/hop", status: 302, headers: [("Location", "http://other.test/direct")])
            .On("https://other.test/fine", "<script>fetch('http://other.test/inner').catch(() => {}); parent.postMessage('fine', '*')</script>");
        using HeadlessPage page = Load(server, "https://app.test/", "<script>onmessage = e => console.log(e.data)</script>" +
            "<iframe src=http://other.test/direct></iframe><iframe src=https://other.test/hop></iframe><iframe src=https://other.test/fine></iframe>");
        Assert.Equal("fine", string.Join("|", page.Console.Where(m => m.Text is "fine" or "direct").Select(m => m.Text)));
        Assert.DoesNotContain(server.Requests, u => u.StartsWith("http:", StringComparison.Ordinal));
    }
}
