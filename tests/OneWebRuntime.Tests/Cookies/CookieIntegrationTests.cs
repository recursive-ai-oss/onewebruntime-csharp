using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cookies;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Cookies;

// Cookies through the engine: document.cookie, the Cookie request header and Set-Cookie responses for fetch(), credentials modes and redirects.
public sealed class CookieIntegrationTests
{
    // Answers by URL with the headers the test configured, and records every request it saw.
    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, (int Status, KeyValuePair<string, string>[] Headers)> _routes = [];

        public List<ResourceRequest> Seen { get; } = [];

        public Server Route(string url, int status = 200, params (string Name, string Value)[] headers)
        {
            _routes[url] = (status, [.. headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value))]);
            return this;
        }

        public string? CookieHeader(int index) => Seen[index].Headers.FirstOrDefault(h => string.Equals(h.Key, "cookie", StringComparison.OrdinalIgnoreCase)).Value;

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (Seen)
            {
                Seen.Add(request);
            }

            (int status, KeyValuePair<string, string>[] headers) = _routes.TryGetValue(request.Url.AbsoluteUri, out var r) ? r : (200, []);
            return ValueTask.FromResult(new ResourceResponse(status, new MemoryStream("ok"u8.ToArray())) { Headers = headers, FinalUrl = request.Url });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static (Env Env, Server Server, CookieJar Jar) Page()
    {
        var server = new Server();
        var env = new Env(MutableDocument.Parse("<!doctype html><p>x</p>"), server);
        return (env, server, env.Page.Host.Cookies);
    }

    private static string Sorted(string? header) => string.Join("; ", (header ?? "").Split("; ").Order(StringComparer.Ordinal));

    // Starts a script that ends by logging "done", and waits for it: fetch() answers from another thread.
    private static void RunAsync(Env env, string script)
    {
        env.Script(script);
        env.RunUntil(() => env.Log.Contains("done"));
    }

    [Fact]
    public void Document_cookie_reads_and_writes_the_jar_and_hides_http_only_cookies()
    {
        (Env env, _, CookieJar jar) = Page();
        jar.Add(new Cookie("server", "1", "app.test") { HttpOnly = true }, env.Clock.UtcNow);
        env.Script("""
            log('start:' + document.cookie);
            document.cookie = 'a=1; Path=/';
            document.cookie = 'b=2; Path=/; SameSite=Strict; Secure';
            document.cookie = 'c=3; HttpOnly; Path=/';
            document.cookie = 'server=hijacked; Path=/';
            log('now:' + document.cookie.split('; ').sort().join('|'));
            document.cookie = 'a=; Max-Age=0; Path=/';
            log('after:' + document.cookie.split('; ').sort().join('|'));
            """);
        Assert.Equal(["start:", "now:a=1|b=2", "after:b=2"], env.Log);
        Assert.Equal("1", jar.GetAllCookies(env.Clock.UtcNow).Single(c => c.Name == "server").Value);
    }

    [Fact]
    public void Document_cookie_is_empty_and_ignores_writes_without_a_browsing_context_and_navigator_reports_cookies_on()
    {
        (Env env, _, CookieJar jar) = Page();
        env.Script("""
            const doc = new DOMParser().parseFromString('<p>x</p>', 'text/html');
            doc.cookie = 'x=1';
            log('parsed:[' + doc.cookie + ']');
            log('enabled:' + navigator.cookieEnabled);
            document.cookie = 'real=1';
            log('own:' + document.cookie);
            """);
        Assert.Equal(["parsed:[]", "enabled:true", "own:real=1"], env.Log);
        jar.Enabled = false;
        env.Script("log('off:' + navigator.cookieEnabled + '[' + document.cookie + ']');");
        Assert.Equal("off:false[]", env.Log[^1]);
    }

    [Fact]
    public void Same_origin_fetches_carry_cookies_and_store_what_the_response_sets()
    {
        (Env env, Server server, CookieJar jar) = Page();
        server.Route("https://app.test/login", 200, ("Set-Cookie", "sid=abc; Path=/; HttpOnly; SameSite=Lax"), ("Set-Cookie", "theme=dark; Path=/"));
        jar.Add(new Cookie("seed", "1", "app.test"), env.Clock.UtcNow);
        RunAsync(env, "fetch('/login').then(r => { log('set-cookie visible: ' + r.headers.has('set-cookie')); return fetch('/next'); }).then(() => log('done'));");
        Assert.Equal("seed=1", server.CookieHeader(0));
        Assert.Equal("seed=1; sid=abc; theme=dark", Sorted(server.CookieHeader(1)));
        Assert.Equal("set-cookie visible: false", env.Log[0]);
        env.Script("log('script sees: ' + document.cookie.split('; ').sort().join('|'));");
        Assert.Equal("script sees: seed=1|theme=dark", env.Log[^1]);
    }

    [Fact]
    public void Credentials_modes_decide_whether_cookies_go_out_and_come_back()
    {
        (Env env, Server server, CookieJar jar) = Page();
        server.Route("https://app.test/set", 200, ("Set-Cookie", "fresh=1; Path=/"));
        jar.Add(new Cookie("seed", "1", "app.test"), env.Clock.UtcNow);
        RunAsync(env, "fetch('/set', { credentials: 'omit' }).then(() => fetch('/probe')).then(() => log('done'));");
        Assert.Null(server.CookieHeader(0));
        Assert.Equal("seed=1", server.CookieHeader(1));
    }

    [Fact]
    public void A_cross_origin_fetch_sends_a_partitioned_cookie_only_with_credentials_include()
    {
        (Env env, Server server, CookieJar jar) = Page();
        jar.Add(new Cookie("p", "1", "api.other.test") { Secure = true, SameSite = CookieSameSite.None, PartitionKey = "https://app.test" }, env.Clock.UtcNow);
        jar.Add(new Cookie("u", "1", "api.other.test") { Secure = true, SameSite = CookieSameSite.None }, env.Clock.UtcNow);
        RunAsync(env, """
            fetch('https://api.other.test/a', { mode: 'no-cors' })
              .then(() => fetch('https://api.other.test/b', { mode: 'no-cors', credentials: 'include' }))
              .then(() => log('done'));
            """);
        Assert.Null(server.CookieHeader(0));
        // The unpartitioned cookie is a third-party cookie and stays blocked; the partitioned one belongs to this top-level site.
        Assert.Equal("p=1", server.CookieHeader(1));
    }

    [Fact]
    public void Cookies_set_by_each_hop_of_a_redirect_are_stored_and_sent_to_the_next_hop()
    {
        (Env env, Server server, CookieJar _) = Page();
        server.Route("https://app.test/start", 302, ("Location", "/middle"), ("Set-Cookie", "hop1=1; Path=/"));
        server.Route("https://app.test/middle", 302, ("Location", "/end"), ("Set-Cookie", "hop2=1; Path=/"));
        RunAsync(env, "fetch('/start').then(r => log('url:' + r.url + ' redirected:' + r.redirected)).then(() => log('done'));");
        Assert.Equal(3, server.Seen.Count);
        Assert.Null(server.CookieHeader(0));
        Assert.Equal("hop1=1", server.CookieHeader(1));
        Assert.Equal("hop1=1; hop2=1", Sorted(server.CookieHeader(2)));
    }

    [Fact]
    public void Lax_cookies_stay_home_on_cross_site_subresource_requests_and_the_jar_is_shared_with_the_host()
    {
        (Env env, Server server, CookieJar jar) = Page();
        jar.Add(new Cookie("lax", "1", "api.other.test") { Secure = true, SameSite = CookieSameSite.Lax, PartitionKey = "https://app.test" }, env.Clock.UtcNow);
        RunAsync(env, "fetch('https://api.other.test/x', { mode: 'no-cors', credentials: 'include' }).then(() => log('done'));");
        Assert.Null(server.CookieHeader(0));
        Assert.Single(jar.GetAllCookies(env.Clock.UtcNow));
    }
}
