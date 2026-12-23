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

/// <summary>Violation events, violation reports and nonce hiding.</summary>
public sealed class SecurityPolicyViolationTests
{
    private const string App = "https://app.test/";

    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, (string Body, string Type, (string, string)[] Headers)> _routes = [];

        public List<(string Method, string Url, string Type, string Body)> Sent { get; } = [];

        public Server On(string url, string body = "", string type = "text/javascript", params (string, string)[] headers)
        {
            _routes[url] = (body, type, headers);
            return this;
        }

        public List<(string Method, string Url, string Type, string Body)> Snapshot()
        {
            lock (Sent)
            {
                return [.. Sent];
            }
        }

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (Sent)
            {
                Sent.Add((request.Method, request.Url.AbsoluteUri, request.Headers.FirstOrDefault(h => h.Key == "Content-Type").Value ?? string.Empty,
                    System.Text.Encoding.UTF8.GetString(request.Body.Span)));
            }

            var reply = _routes.GetValueOrDefault(request.Url.AbsoluteUri, ("", "text/javascript", []));
            List<KeyValuePair<string, string>> headers =
            [
                new("Content-Type", reply.Type), new("Access-Control-Allow-Origin", App.TrimEnd('/')), new("Access-Control-Allow-Headers", "content-type"),
                .. reply.Headers.Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2)),
            ];
            return new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(reply.Body))) { Headers = headers });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static HeadlessPage Load(Server server, string html, params (string, string)[] headers)
    {
        server.On(App, html, "text/html", headers);
        HeadlessPage page = HeadlessPage.Load(new Uri(App), new HeadlessOptions { Resolver = server });
        page.RunUntilIdle();
        return page;
    }

    private static List<string> Log(HeadlessPage page) =>
        page.Console.Select(m => m.Text).Where(t => !t.Contains("Content Security Policy", StringComparison.Ordinal)).ToList();

    private const string Listen = "<script nonce=n>const seen = e => console.log([e.effectiveDirective, e.blockedURI, e.disposition, e.sample, " +
        "e.target.id || e.target.nodeName, e.statusCode, e instanceof SecurityPolicyViolationEvent].join(' '));" +
        "document.addEventListener('securitypolicyviolation', seen)</script>";

    [Fact]
    public void The_event_fires_at_the_element_or_the_document()
    {
        using HeadlessPage page = Load(new Server(), Listen + "<script id=inline>window.a = 1</script><button id=b onclick='x()'>b</button>" +
            "<img src=https://img.test/a.png?q#f><script nonce=n>b.click(); try { eval('1') } catch {}</script>",
            ("Content-Security-Policy", "script-src 'nonce-n' 'report-sample'; img-src 'self'"));
        Assert.Equal(
            [
                "img-src https://img.test/a.png?q enforce  #document 200 true",
                "script-src-attr inline enforce x() b 200 true",
                "script-src-elem inline enforce window.a = 1 inline 200 true",
                "script-src eval enforce 1 #document 200 true",
            ],
            Log(page).Order(StringComparer.Ordinal).OrderBy(l => l.StartsWith("img", StringComparison.Ordinal) ? 0 : l.Contains("-attr", StringComparison.Ordinal) ? 1 : l.Contains("-elem", StringComparison.Ordinal) ? 2 : 3));
    }

    [Fact]
    public void Report_uri_gets_a_post_for_enforced_and_report_only_policies()
    {
        var server = new Server();
        using HeadlessPage page = Load(server, Listen + "<img src=https://img.test/a.png>",
            ("Content-Security-Policy-Report-Only", "img-src 'self'; report-uri /r https://log.test/r"));
        page.RunUntil(() => server.Snapshot().Count(s => s.Method == "POST") >= 2);
        Assert.Equal(["img-src https://img.test/a.png report  #document 200 true"], Log(page));
        var posts = server.Snapshot().Where(s => s.Method == "POST").OrderBy(s => s.Url, StringComparer.Ordinal).ToList();
        Assert.Equal([App + "r", "https://log.test/r"], posts.Select(p => p.Url));
        Assert.All(posts, p => Assert.Equal("application/csp-report", p.Type));
        Assert.Contains("\"blocked-uri\":\"https://img.test/a.png\"", posts[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"disposition\":\"report\"", posts[0].Body, StringComparison.Ordinal);
        // The picture itself was still asked for.
        Assert.Contains(server.Snapshot(), s => s.Url == "https://img.test/a.png");
    }

    [Fact]
    public void Report_to_replaces_report_uri_and_asks_another_origin_first()
    {
        var server = new Server();
        using HeadlessPage page = Load(server, "<img src=https://img.test/a.png>",
            ("Reporting-Endpoints", "main=\"https://log.test/to\", bad=\"http://plain.test/\""),
            ("Content-Security-Policy", "img-src 'self'; report-uri /old; report-to main"));
        page.RunUntil(() => server.Snapshot().Any(s => s.Method == "POST"));
        var sent = server.Snapshot().Where(s => s.Url.StartsWith("https://log.test/", StringComparison.Ordinal)).ToList();
        Assert.Equal(["OPTIONS", "POST"], sent.Select(s => s.Method));
        Assert.Equal("application/reports+json", sent[1].Type);
        Assert.Contains("\"type\":\"csp-violation\"", sent[1].Body, StringComparison.Ordinal);
        Assert.DoesNotContain(server.Snapshot(), s => s.Url == App + "old" || s.Url == "https://img.test/a.png");
    }

    [Fact]
    public void Nonces_are_hidden_under_a_header_policy_and_still_work()
    {
        const string html = "<script nonce=n id=s>const s = document.getElementById('s'); console.log([s.getAttribute('nonce'), s.nonce, " +
            "document.querySelectorAll('script[nonce=n]').length, s.cloneNode(true).nonce].join('|'));" +
            "const t = document.createElement('script'); t.nonce = s.nonce; t.textContent = \"console.log('added')\"; document.documentElement.append(t)</script>" +
            "<style nonce=n>p { color: rgb(1, 2, 3) }</style><p id=p>p</p><script nonce=n>console.log(getComputedStyle(p).color)</script>";
        using HeadlessPage header = Load(new Server(), html, ("Content-Security-Policy", "default-src 'nonce-n'"));
        Assert.Equal(["|n|0|n", "added", "rgb(1, 2, 3)"], Log(header));
        using HeadlessPage meta = Load(new Server(), "<head><meta http-equiv=content-security-policy content=\"default-src 'nonce-n'\"></head>" + html);
        Assert.StartsWith("n|n|", Log(meta)[0], StringComparison.Ordinal);
        using HeadlessPage none = Load(new Server(), html);
        Assert.StartsWith("n|n|", Log(none)[0], StringComparison.Ordinal);
    }
}
