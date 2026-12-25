using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OneApp;
using OnePlatform;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

// A window made from HTML text runs the markup's scripts (HTML "prepare the script element" and "the end").
public sealed class HtmlWindowTests
{
    private sealed class Files(Dictionary<string, string> files) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(files.TryGetValue(request.Url.AbsolutePath, out string? body)
                ? new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { FinalUrl = request.Url, Headers = [new KeyValuePair<string, string>("Content-Type", "text/javascript")] }
                : new ResourceResponse(404) { FinalUrl = request.Url });

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static (AppHost Host, OneAppWebRuntime Web) Open(string html, Dictionary<string, string>? files = null)
    {
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Resolver = new Files(files ?? []) });
        AppHost host = new AppOptions(html) { Backend = PlatformBackendKind.Headless, UseGpu = false }.CreateHost(web);
        return (host, web);
    }

    private static string Eval(OneAppWebRuntime web, string script) => web.Web.Script.Engine.ToDisplayString(web.Web.Script.Engine.Evaluate(script));

    private static void StepUntil(AppHost host, Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
        {
            host.Step(5);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'unsafe-inline'", false)]
    public void What_the_window_reads_to_paint_for_a_script_is_held_to_the_policy(string? policy, bool read)
    {
        var asked = new List<string>();
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Resolver = new Asked(asked) });
        string meta = policy is null ? "" : "<meta http-equiv=Content-Security-Policy content=\"" + policy + "\">";
        string html = meta + "<div id=p></div><script>const s = document.createElement('style'); s.textContent = \"@import 'https://other.test/a.css'; #p { width: 9px; height: 9px; background-image: url(https://other.test/b.png) }\"; document.body.appendChild(s); window.ran = 1</script>";
        AppHost host = new AppOptions(html) { Backend = PlatformBackendKind.Headless, UseGpu = false }.CreateHost(web);
        using (host)
        using (web)
        {
            for (int i = 0; i < 20; i++)
            {
                host.Step(5);
            }

            Assert.Equal("1", Eval(web, "String(window.ran)"));
            lock (asked)
            {
                Assert.Equal(read, asked.Contains("https://other.test/a.css"));
                Assert.Equal(read, asked.Contains("https://other.test/b.png"));
            }
        }
    }

    [Fact]
    public void A_meta_policy_of_the_windows_html_holds_its_scripts()
    {
        var (host, web) = Open("<meta http-equiv=Content-Security-Policy content=\"script-src 'none'\"><script>window.ran = 1</script>");
        using (host)
        using (web)
        {
            for (int i = 0; i < 20; i++)
            {
                host.Step(5);
            }

            Assert.Equal("undefined", Eval(web, "String(window.ran)"));
        }
    }

    private sealed class Asked(List<string> asked) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (asked)
            {
                asked.Add(request.Url.AbsoluteUri);
            }

            return ValueTask.FromResult(new ResourceResponse(404) { FinalUrl = request.Url });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    [Fact]
    public void A_module_script_in_the_windows_html_runs()
    {
        var (host, web) = Open("<div id=c>-</div><script type=module>document.getElementById('c').textContent='ran'</script>");
        using (host)
        using (web)
        {
            StepUntil(host, () => web.Web.Document.GetElementById("c")!.TextContent == "ran");
            Assert.Equal("ran", web.Web.Document.GetElementById("c")!.TextContent);
        }
    }

    [Fact]
    public void Classic_defer_module_and_async_scripts_run_in_the_specified_order()
    {
        const string html = """
            <script>window.log = []; const note = s => log.push(s);
              document.addEventListener('DOMContentLoaded', () => note('DOMContentLoaded'));
              addEventListener('load', () => note('load'));
              note('inline ' + document.readyState)</script>
            <script defer src=defer.js></script>
            <script type=module>note('module ' + document.readyState)</script>
            <script src=blocking.js></script>
            <script async src=async.js></script>
            <script>note('inline after blocking')</script>
            """;
        var (host, web) = Open(html, new Dictionary<string, string>
        {
            ["/defer.js"] = "note('defer')",
            ["/blocking.js"] = "note('blocking')",
            ["/async.js"] = "note('async')",
        });
        using (host)
        using (web)
        {
            StepUntil(host, () => Eval(web, "String(!!window.log && log.includes('load'))") == "true");
            string log = Eval(web, "log.filter(e => e !== 'async').join()");
            Assert.Equal("inline loading,blocking,inline after blocking,defer,module interactive,DOMContentLoaded,load", log);
            // An async script has no place in that order, but runs after what preceded it in the markup and before load.
            Assert.Equal("true", Eval(web, "String(log.indexOf('async') > log.indexOf('blocking') && log.indexOf('async') < log.indexOf('load'))"));
        }
    }

    [Fact]
    public void Web_works_as_soon_as_the_host_exists_and_runs_before_the_pages_scripts()
    {
        var (host, web) = Open("<p id=p>x</p><script>document.getElementById('p').textContent = window.fromHost</script>");
        using (host)
        using (web)
        {
            web.Web.RunScript("window.fromHost = 'from the host'");
            StepUntil(host, () => web.Web.Document.GetElementById("p")!.TextContent != "x");
            Assert.Equal("from the host", web.Web.Document.GetElementById("p")!.TextContent);
        }
    }

    [Fact]
    public void Document_write_from_the_windows_scripts_leaves_the_page_in_place()
    {
        var (host, web) = Open("<p id=p>kept</p><script>document.write('<p>gone</p>'); window.after = true</script>");
        using (host)
        using (web)
        {
            StepUntil(host, () => Eval(web, "String(window.after)") == "true");
            Assert.Equal("kept", web.Web.Document.GetElementById("p")!.TextContent);
        }
    }

    [Fact]
    public void A_window_without_scripts_creates_no_script_environment()
    {
        var (host, web) = Open("<p>plain</p>");
        using (host)
        using (web)
        {
            host.Step(0);
            Assert.False(web.HasScript);
            Assert.Equal("plain", web.Web.Document.QuerySelector("p")!.TextContent);
        }
    }
}
