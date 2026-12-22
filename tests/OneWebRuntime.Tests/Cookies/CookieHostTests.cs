using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cookies;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Cookies;

// The jar as a host uses it: with no document, from several threads, and behind the two choices of who handles cookies.
public sealed class CookieHostTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static ResourceResponse Response(int status, params (string Name, string Value)[] headers) =>
        new(status) { Headers = [.. headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value))] };

    private static string? CookieOf(ResourceRequest request) =>
        request.Headers.FirstOrDefault(h => string.Equals(h.Key, "Cookie", StringComparison.OrdinalIgnoreCase)).Value;

    [Fact]
    public void A_plain_http_client_attaches_and_stores_by_request()
    {
        var jar = new CookieJar();
        var login = new ResourceRequest(new Uri("https://a.example/login"), ResourceKind.Document) { Mode = "navigate", Method = "POST" };
        Assert.Same(login, jar.AttachCookies(login, Now));
        Assert.Equal(2, jar.StoreCookies(login, Response(302, ("Set-Cookie", "s=1; HttpOnly; Path=/"), ("set-cookie", "t=2; SameSite=Strict")), Now));
        Assert.Equal("s=1; t=2", CookieOf(jar.AttachCookies(new ResourceRequest(new Uri("https://a.example/home"), ResourceKind.Fetch), Now)));

        // Another site's page asking: only the initiator says so, and that is enough to withhold SameSite cookies.
        var cross = new ResourceRequest(new Uri("https://a.example/home"), ResourceKind.Image) { Mode = "no-cors", InitiatorOrigin = "https://b.example" };
        Assert.Null(CookieOf(jar.AttachCookies(cross, Now)));
        var omit = new ResourceRequest(new Uri("https://a.example/home"), ResourceKind.Fetch) { Credentials = "omit" };
        Assert.Null(CookieOf(jar.AttachCookies(omit, Now)));
        Assert.Equal(0, jar.StoreCookies(omit, Response(200, ("Set-Cookie", "u=3")), Now));

        // A navigation sends credentials whatever origin started it.
        var link = new ResourceRequest(new Uri("https://a.example/home"), ResourceKind.Document) { Mode = "navigate", InitiatorOrigin = "https://b.example" };
        Assert.Equal("s=1", CookieOf(jar.AttachCookies(link, Now)));
    }

    [Fact]
    public void The_host_reads_sets_and_deletes_with_every_attribute()
    {
        var jar = new CookieJar();
        int changes = 0;
        jar.Changed += (_, _) => changes++;
        var full = new Cookie("id", "v", "example.com")
        {
            HostOnly = false, Path = "/app", Secure = true, HttpOnly = true, SameSite = CookieSameSite.None,
            Expires = Now.AddDays(1), PartitionKey = "https://top.test",
        };
        jar.Add(full, Now);
        jar.Add(new Cookie("id", "w", "example.com"), Now);
        Cookie back = jar.GetAllCookies(Now).Single(c => c.PartitionKey is not null);
        Assert.Equal(("v", false, "/app", true, true, CookieSameSite.None, Now.AddDays(1)), (back.Value, back.HostOnly, back.Path, back.Secure, back.HttpOnly, back.SameSite, back.Expires));
        Assert.True(back.AppliesTo(new Uri("https://sub.example.com/app/x")));
        Assert.False(back.AppliesTo(new Uri("http://sub.example.com/app")));
        Assert.False(back.AppliesTo(new Uri("https://sub.example.com/other")));
        Assert.Equal(1, jar.RemoveWhere(c => c.Name == "id" && c.AppliesTo(new Uri("https://example.com/"))));
        Assert.Equal(1, jar.Count);
        Assert.Equal(3, changes);
        jar.Add(new Cookie("gone", "", "example.com") { Expires = Now }, Now);
        Assert.Equal(3, changes);
    }

    [Theory]
    [InlineData("a", "1", ".example.com", "/")]
    [InlineData("a", "1", "Example.com", "/")]
    [InlineData("a", "1", "", "/")]
    [InlineData("a", "1", "example.com", "x")]
    [InlineData("a", "1\r\nX-Evil: 1", "example.com", "/")]
    [InlineData("a", "1; b=2", "example.com", "/")]
    [InlineData("a=b", "1", "example.com", "/")]
    public void A_cookie_that_would_corrupt_a_header_is_refused(string name, string value, string domain, string path)
    {
        var jar = new CookieJar();
        Assert.Throws<ArgumentException>(() => jar.Add(new Cookie(name, value, domain) { Path = path }, Now));
        Assert.Equal(0, jar.Count);
    }

    [Fact]
    public void Cookies_of_one_instant_keep_the_order_they_were_set_in()
    {
        var jar = new CookieJar();
        var url = new Uri("https://a.example/");
        for (int i = 0; i < 40; i++)
        {
            jar.SetFromHeader("c" + i + "=1", url, new CookieContext(), Now);
        }

        jar.SetFromHeader("c3=2", url, new CookieContext(), Now);
        Assert.Equal(Enumerable.Range(0, 40).Select(i => "c" + i), jar.GetCookies(url, new CookieContext(), Now).Select(c => c.Name));
    }

    [Fact]
    public async Task Threads_share_one_jar()
    {
        var jar = new CookieJar(new CookieJarOptions { MaxCookies = 200, MaxCookiesPerDomain = 50 });
        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(
            () =>
            {
                var url = new Uri("https://h" + (t % 4) + ".example/");
                for (int i = 0; i < 500; i++)
                {
                    jar.SetFromHeader("c" + (i % 80) + "=" + i + "; Max-Age=" + (i % 3), url, new CookieContext(), Now.AddSeconds(i % 5));
                    jar.GetCookieHeader(url, new CookieContext(), Now.AddSeconds(i % 7));
                    if (i % 100 == 0)
                    {
                        jar.RemoveWhere(c => c.Name == "c1");
                        jar.GetAllCookies(Now);
                    }
                }
            },
            TestContext.Current.CancellationToken)));
        Assert.Equal(jar.Count, jar.Clear());
    }

    [Fact]
    public void A_websocket_url_is_the_same_site_as_its_http_origin() =>
        Assert.Equal(CookieJar.SiteOf(new Uri("https://www.example.com/")), CookieJar.SiteOf(new Uri("wss://ws.example.com/")));

    // Records what reaches it; redirects /a to /b and /b across origins.
    private sealed class Server : IResourceResolver
    {
        public List<ResourceRequest> Seen { get; } = [];

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            ResourceResponse response = request.Url.AbsoluteUri switch
            {
                "https://a.test/a" => Response(302, ("Location", "/b"), ("Set-Cookie", "hop=1; Path=/")),
                "https://a.test/b" => Response(307, ("Location", "https://other.test/c")),
                _ => Response(200),
            };
            return ValueTask.FromResult(response);
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken)
        {
            Seen.Add(handshake);
            throw new ResourceResolverException("no sockets");
        }
    }

    [Fact]
    public async Task The_engine_follows_subresource_redirects_so_each_hop_has_its_own_cookies()
    {
        var jar = new CookieJar();
        jar.Add(new Cookie("mine", "1", "a.test"), Now);
        var server = new Server();
        var resolver = new CookieResolver(server, jar, CookieHandling.Engine, new ManualClock(Now), () => new Uri("https://a.test/page"));
        var request = new ResourceRequest(new Uri("https://a.test/a"), ResourceKind.Script) { Mode = "no-cors", Headers = [new("Authorization", "x")] };
        using ResourceResponse response = await resolver.FetchAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal("https://other.test/c", response.FinalUrl?.AbsoluteUri);
        Assert.Equal(["mine=1", "mine=1; hop=1", null], server.Seen.Select(CookieOf));
        Assert.DoesNotContain(server.Seen[2].Headers, h => h.Key == "Authorization");
        Assert.All(server.Seen, r => Assert.Equal("manual", r.Redirect));
    }

    [Fact]
    public async Task A_resolver_that_handles_cookies_gets_the_request_untouched_but_for_the_top_level_url()
    {
        var jar = new CookieJar();
        jar.Add(new Cookie("mine", "1", "a.test"), Now);
        var server = new Server();
        var resolver = new CookieResolver(server, jar, CookieHandling.Resolver, new ManualClock(Now), () => new Uri("https://a.test/page"));
        using ResourceResponse response = await resolver.FetchAsync(new ResourceRequest(new Uri("https://a.test/a"), ResourceKind.Script), TestContext.Current.CancellationToken);
        Assert.Equal(302, response.Status);
        ResourceRequest seen = Assert.Single(server.Seen);
        Assert.Equal((null, "follow", "https://a.test/page"), (CookieOf(seen), seen.Redirect, seen.TopLevelUrl?.AbsoluteUri));
        Assert.Equal(1, jar.Count);
    }

    [Theory]
    [InlineData(CookieHandling.Engine, "mine=1")]
    [InlineData(CookieHandling.Resolver, null)]
    public async Task A_websocket_handshake_carries_the_page_cookies(CookieHandling handling, string? expected)
    {
        var jar = new CookieJar();
        jar.Add(new Cookie("mine", "1", "a.test") { HttpOnly = true }, Now);
        var server = new Server();
        var resolver = new CookieResolver(server, jar, handling, new ManualClock(Now), () => new Uri("https://a.test/page"));
        await Assert.ThrowsAsync<ResourceResolverException>(async () =>
            await resolver.ConnectWebSocketAsync(new Uri("wss://a.test/s"), [], "https://a.test", TestContext.Current.CancellationToken));
        Assert.Equal(expected, CookieOf(Assert.Single(server.Seen)));
    }
}
