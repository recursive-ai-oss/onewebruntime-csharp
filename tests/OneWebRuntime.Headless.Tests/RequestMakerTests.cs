using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class RequestMakerTests
{
    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    private sealed class Recording(IResourceResolver inner) : IResourceResolver
    {
        public List<ResourceRequest> Requests { get; } = [];

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            return inner.FetchAsync(request, cancellationToken);
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    [Fact]
    public void Style_sheets_and_scripts_are_requested_by_their_document_against_its_base()
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><head><base href='/assets/'><link rel=stylesheet href=a.css><link rel=stylesheet href=b.css crossorigin><style>@import 'c.css';</style><script src=s.js></script><script type=module src=m.js></script></head><body><p id=p>x</p><script>console.log(getComputedStyle(p).color)</script>")
            .Add("/assets/a.css", "p { color: rgb(1, 2, 3) }", "text/css")
            .Add("/assets/b.css", "", "text/css")
            .Add("/assets/c.css", "", "text/css")
            .Add("/assets/s.js", "", "text/javascript")
            .Add("/assets/m.js", "", "text/javascript");
        var recording = new Recording(files);
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = recording });
        page.RunUntilIdle();
        Assert.Equal("rgb(1, 2, 3)", Log(page));

        string[] seen = recording.Requests.Skip(1)
            .Select(r => $"{r.Url.AbsolutePath} {r.Mode} {r.Credentials} {r.InitiatorOrigin}")
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(
            [
                "/assets/a.css no-cors include https://headless.test",
                "/assets/b.css cors same-origin https://headless.test",
                // The renderer reads sheets by address alone.
                "/assets/b.css no-cors include https://headless.test",
                "/assets/c.css no-cors include https://headless.test",
                "/assets/m.js cors same-origin https://headless.test",
                "/assets/s.js no-cors same-origin https://headless.test",
            ],
            seen);
    }

    [Fact]
    public void A_base_element_that_follows_the_first_layout_still_resolves_style_sheets()
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><head><script>document.documentElement.offsetWidth</script><base href='/assets/'><link rel=stylesheet href=a.css><style>@import 'c.css';</style></head><body><p id=p>x</p><script>console.log(getComputedStyle(p).color, p.offsetHeight)</script>")
            .Add("/assets/a.css", "p { color: rgb(1, 2, 3) }", "text/css")
            .Add("/assets/c.css", "p { height: 77px }", "text/css");
        var recording = new Recording(files);
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = recording });
        page.RunUntilIdle();
        Assert.Equal("rgb(1, 2, 3) 77", Log(page));
        Assert.Equal(["/assets/a.css", "/assets/c.css"], recording.Requests.Skip(1).Select(r => r.Url.AbsolutePath).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("fetch('https://other.test/x')")]
    [InlineData("fetch('https://other.test/x', { method: 'POST', mode: 'no-cors' })")]
    public void A_fetch_from_an_opaque_origin_sends_origin_null(string call)
    {
        var recording = new Recording(new MapResolver());
        using HeadlessPage page = HeadlessPage.Load(new Uri("data:text/html,x"), new HeadlessOptions { Resolver = new DataDocument(recording) });
        page.RunOnLoop(() => page.Script.RunClassicScript(call + ".catch(() => {})", "f.js"));
        page.RunUntilIdle();
        ResourceRequest sent = recording.Requests.Single(r => r.Url.Host == "other.test");
        Assert.Equal("null", sent.Headers.Single(h => h.Key == "Origin").Value);
        Assert.Null(sent.InitiatorOrigin);
    }

    private sealed class DataDocument(IResourceResolver inner) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            request.Url.Scheme == "data"
                ? new(new ResourceResponse(200, new MemoryStream("x"u8.ToArray())) { FinalUrl = request.Url, Headers = [new("Content-Type", "text/html")] })
                : inner.FetchAsync(request, cancellationToken);

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    [Fact]
    public void A_window_posting_to_itself_is_the_source()
    {
        using HeadlessPage page = Pages.Open("<script>addEventListener('message', e => console.log(e.data, e.source === window)); postMessage('m', '*')</script>");
        page.RunUntilIdle();
        Assert.Equal("m true", Log(page));
    }
}
