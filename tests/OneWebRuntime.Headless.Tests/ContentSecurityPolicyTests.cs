using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What a Content Security Policy lets a document load and run.</summary>
public sealed class ContentSecurityPolicyTests
{
    private const string App = "https://app.test/";

    private sealed class Server : IResourceResolver
    {
        private readonly Dictionary<string, (string Body, string Type, int Status, (string, string)[] Headers)> _routes = [];

        public List<string> Requests { get; } = [];

        public Server On(string url, string body = "", string type = "text/javascript", int status = 200, params (string, string)[] headers)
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

            var reply = _routes.GetValueOrDefault(request.Url.AbsoluteUri, ("", "text/javascript", 200, []));
            List<KeyValuePair<string, string>> headers = [new("Content-Type", reply.Type), new("Access-Control-Allow-Origin", "*"), .. reply.Headers.Select(h => new KeyValuePair<string, string>(h.Item1, h.Item2))];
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

    private static HeadlessPage Load(Server server, string html, string? policy = null, string name = "Content-Security-Policy")
    {
        server.On(App, html, "text/html", headers: policy is null ? [] : [(name, policy)]);
        HeadlessPage page = HeadlessPage.Load(new Uri(App), new HeadlessOptions { Resolver = server });
        page.RunUntilIdle();
        return page;
    }

    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text).Where(t => !t.Contains("Content Security Policy", StringComparison.Ordinal)));

    private static string Hash(string text) => "'sha256-" + Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))) + "'";

    [Fact]
    public void Inline_code_needs_a_nonce_a_hash_or_unsafe_inline()
    {
        const string hashed = "console.log('hashed')";
        string html = "<script nonce=abc>console.log('nonce')</script><script>" + hashed + "</script><script>console.log('bad')</script>" +
            "<script nonce=abc x='<script'>console.log('dangling')</script><button id=b onclick=\"console.log('handler')\">b</button>" +
            "<a id=a href=\"javascript:console.log('url')\">a</a><script nonce=abc>b.click(); a.click()</script>";
        using HeadlessPage strict = Load(new Server(), html, "script-src 'unsafe-inline' 'nonce-abc' " + Hash(hashed));
        Assert.Equal("nonce|hashed", Log(strict));
        using HeadlessPage open = Load(new Server(), html, "default-src 'unsafe-inline'");
        Assert.Equal("nonce|hashed|bad|dangling|handler|url", Log(open));
    }

    [Fact]
    public void Each_kind_of_load_falls_under_its_directive()
    {
        const string html = "<script src=https://cdn.test/s.js></script><script src=https://evil.test/s.js></script>" +
            "<link rel=stylesheet href=https://cdn.test/s.css><link rel=stylesheet href=/own.css><img src=https://img.test/i.png><img src=/own.png>" +
            "<script nonce=n>fetch('https://api.test/v1/x').then(() => console.log('api')); fetch('https://api.test/v2/x').catch(() => console.log('v2 refused'));" +
            "fetch('data:,x').catch(() => console.log('data refused')); new WebSocket('wss://evil.test/w').onerror = () => console.log('socket refused');" +
            "const s = document.createElement('script'); s.src = 'data:text/javascript,console.log(1)'; s.onerror = () => console.log('data script refused'); document.body.append(s)</script>";
        var server = new Server();
        using HeadlessPage page = Load(server, html,
            "default-src 'none'; script-src 'nonce-n' cdn.test; style-src 'self'; img-src *.test; connect-src https://api.test/v1/");
        Assert.Equal(
            [App, "https://api.test/v1/x", App + "own.css", App + "own.png", "https://cdn.test/s.js", "https://img.test/i.png"],
            server.Requests.Distinct().Order(StringComparer.Ordinal).OrderBy(u => u != App));
        foreach (string line in new[] { "api", "v2 refused", "data refused", "socket refused", "data script refused" })
        {
            Assert.Contains(line, Log(page));
        }
    }

    [Fact]
    public void A_redirect_is_checked_again_without_its_path()
    {
        var server = new Server()
            .On("https://cdn.test/lib/hop.js", status: 302, headers: [("Location", "https://cdn.test/elsewhere.js")])
            .On("https://cdn.test/lib/out.js", status: 302, headers: [("Location", "https://evil.test/x.js")]);
        using HeadlessPage page = Load(server, "<script src=https://cdn.test/lib/hop.js></script><script src=https://cdn.test/lib/out.js></script>", "script-src https://cdn.test/lib/");
        Assert.Contains("https://cdn.test/elsewhere.js", server.Requests);
        Assert.DoesNotContain("https://evil.test/x.js", server.Requests);
    }

    [Fact]
    public void Strict_dynamic_trusts_what_a_nonced_script_adds_and_not_what_the_parser_finds()
    {
        var server = new Server()
            .On("https://cdn.test/added.js", "console.log('added')")
            .On("https://app.test/parsed.js", "console.log('parsed')")
            .On("https://app.test/m.js", "import './dep.js'; console.log('module')")
            .On("https://app.test/dep.js", "console.log('dep')");
        using HeadlessPage page = Load(server,
            "<script src=/parsed.js></script><script type=module src=/m.js nonce=n></script>" +
            "<script nonce=n>const s = document.createElement('script'); s.src = 'https://cdn.test/added.js'; document.documentElement.append(s)</script>",
            "script-src 'nonce-n' 'strict-dynamic' 'self' 'unsafe-inline'");
        Assert.Equal(["added", "dep", "module"], Log(page).Split('|').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_nonce_passes_to_the_imports_of_its_module()
    {
        var server = new Server().On("https://app.test/m.js", "import './dep.js'; console.log('module')").On("https://app.test/dep.js", "console.log('dep')");
        using HeadlessPage page = Load(server, "<script type=module src=/m.js nonce=n></script>", "script-src 'nonce-n'");
        Assert.Equal("dep|module", Log(page));
    }

    [Fact]
    public void Without_unsafe_eval_the_page_compiles_no_strings_and_the_host_still_does()
    {
        using HeadlessPage page = Load(new Server(),
            "<script nonce=n>for (const f of [() => eval('1'), () => new Function('return 1')]) try { f(); console.log('compiled') } catch (e) { console.log(e.name) }" +
            "setTimeout(\"console.log('timer')\", 0); function pageEval() { return eval('2') }</script>",
            "script-src 'nonce-n'");
        Assert.Equal("EvalError|EvalError", Log(page));
        var isolated = page.Script.GetOrCreateIsolatedWorld("host");
        Assert.Equal(3, page.RunOnLoop(() => isolated.Evaluate("eval('new Function(\"return 3\")()')").AsNumber));
        Assert.Equal(2, page.RunOnLoop(() => page.Script.MainWorld.Evaluate("pageEval()").AsNumber));
    }

    [Fact]
    public void A_meta_policy_applies_from_where_it_is_and_report_only_blocks_nothing()
    {
        using HeadlessPage meta = Load(new Server(), "<head><script>console.log('before')</script><meta http-equiv=Content-Security-Policy content=\"script-src 'none'\">" +
            "<script>console.log('after')</script></head>");
        Assert.Equal("before", Log(meta));
        using HeadlessPage report = Load(new Server(), "<script>console.log('ran')</script>", "script-src 'none'", "Content-Security-Policy-Report-Only");
        Assert.Equal("ran", Log(report));
        Assert.Contains(report.Console, m => m.Text.StartsWith("Report only: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Documents_without_a_response_of_their_own_keep_the_policy()
    {
        using HeadlessPage page = Load(new Server(),
            "<script nonce=n>window.addEventListener('message', e => console.log(e.data))</script>" +
            "<iframe id=blank></iframe><iframe srcdoc=\"<script>parent.postMessage('srcdoc bad','*')</script><script nonce=n>parent.postMessage('srcdoc','*')</script>\"></iframe>" +
            "<iframe sandbox=allow-scripts srcdoc=\"<script>parent.postMessage('sandboxed bad','*')</script><script nonce=n>parent.postMessage('sandboxed','*')</script>\"></iframe>" +
            "<script nonce=n>const d = blank.contentDocument, s = d.createElement('script'); s.textContent = \"console.log('blank bad')\"; d.body.append(s)</script>",
            "script-src 'nonce-n'");
        Assert.Equal(["sandboxed", "srcdoc"], Log(page).Split('|').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Workers_are_held_to_worker_src_and_to_their_own_policy()
    {
        var server = new Server()
            .On("https://app.test/w.js", "fetch('https://api.test/x').then(() => postMessage('fetched'), () => postMessage('refused'))",
                headers: [("Content-Security-Policy", "connect-src 'none'")]);
        using HeadlessPage page = Load(server,
            "<script>new Worker('/w.js').onmessage = e => console.log(e.data);" +
            "const b = new Worker(URL.createObjectURL(new Blob(['postMessage(1)']))); b.onerror = () => console.log('blob refused')</script>",
            "worker-src 'self'");
        page.RunUntil(() => Log(page).Split('|').Length == 2);
        Assert.Equal(["blob refused", "refused"], Log(page).Split('|').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Strict_dynamic_passes_trust_to_elements_and_workers_a_script_makes()
    {
        const string html = "<script>console.log('parser')</script><script nonce=n>const s = document.createElement('script'); " +
            "s.textContent = \"console.log('made')\"; document.head.append(s); " +
            "try { new Worker('/w.js'); console.log('worker') } catch (e) { console.log(e.name) }</script>";
        using HeadlessPage page = Load(new Server(), html, "script-src 'nonce-n' 'strict-dynamic'");
        Assert.Equal("made|worker", Log(page));
    }

    [Fact]
    public void A_sheet_allowed_by_its_nonce_is_painted()
    {
        var server = new Server().On(App + "s.css", "p { width: 7px; display: block }", "text/css");
        using HeadlessPage page = Load(server, "<link rel=stylesheet href=s.css nonce=n><p id=p>p</p><script nonce=n>console.log(p.offsetWidth)</script>",
            "default-src 'nonce-n'");
        Assert.Equal("7", Log(page));
    }

    [Fact]
    public void A_refused_script_fires_error_in_its_place_among_ordered_scripts()
    {
        using HeadlessPage page = Load(new Server().On(App + "a.js", "console.log('a runs')").On(App + "c.js", "console.log('c runs')"),
            "<script nonce=n>for (const [name, src] of [['a', '/a.js'], ['b', 'https://other.test/b.js'], ['m', 'http://app.test/m.js'], ['c', '/c.js']]) {"
            + "const s = document.createElement('script'); s.async = false; s.src = src; s.onload = () => console.log(name + ' load'); "
            + "s.onerror = () => console.log(name + ' error'); document.head.append(s); }</script>",
            "script-src 'self' 'nonce-n' http://app.test");
        Assert.Equal("a runs|a load|b error|m error|c runs|c load", Log(page));
    }
}
