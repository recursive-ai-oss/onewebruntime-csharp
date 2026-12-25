using System;
using System.Linq;
using System.Runtime.CompilerServices;
using RecursiveAI.OneWebRuntime.Fetch;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// HTML: markup in a document without a browsing context (and in template contents) fetches nothing; it does once it is moved into the page.
public sealed class DetachedDocumentRequestsTests
{
    private const string Markup =
        "const M = `<img src=/img><video src=/video></video><video><track default src=/track></video><audio><source src=/audio type=media></audio>"
        + "<link rel=stylesheet href=/css><style>@import url(/import);</style><link rel=preload as=image href=/preload><link rel=modulepreload href=/modpre><iframe src=/iframe></iframe>`;"
        + "const hd = () => document.implementation.createHTMLDocument(''), dp = () => new DOMParser().parseFromString(M, 'text/html');"
        + "const all = d => [...d.head.children, ...d.body.children], put = n => document.body.appendChild(n);";

    private static string Requests(string steps)
    {
        var files = new MapResolver().Add("/blank", "<body>").Add("/index.html",
            "<!doctype html><body><iframe id=f src=/blank></iframe><script>" + Markup + "onload = () => setTimeout(() => { " + steps + " });</script>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"),
            new HeadlessOptions { Resolver = files, LoadImages = true, Playback = new MediaElementTests.Playback() });
        page.RunUntilIdle();
        Assert.Empty(page.Console);
        return string.Join(' ', files.Requests.Where(p => p != "/index.html" && !p.StartsWith("/blank", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("const d = hd(); d.head.innerHTML = M; d.body.innerHTML = M; d.styleSheets.length")]
    [InlineData("dp().styleSheets.length")]
    [InlineData("const d = hd(); d.open(); d.write(M); d.close()")]
    [InlineData("const d = hd(), s = d.head.appendChild(d.createElement('style')); s.sheet.insertRule('@import url(/import);'); d.createElement('img').src = '/img'")]
    [InlineData("const t = document.createElement('template'); t.innerHTML = M; put(t)")]
    [InlineData("const t = document.createElement('template'); put(t); const i = t.content.appendChild(document.createElement('img')); i.src = '/img'; t.content.ownerDocument.createElement('img').src = '/img'")]
    [InlineData("const d = f.contentDocument; f.remove(); d.head.innerHTML = M; d.body.innerHTML = M")]
    [InlineData("const x = new XMLHttpRequest(); x.responseType = 'document'; x.onload = () => x.response.body.innerHTML = M; x.open('GET', '/blank'); x.send()")]
    [InlineData("const d = f.contentDocument; f.onload = () => { d.body.innerHTML = M; d.body.appendChild(d.createElement('script')).src = '/script' }; f.src = '/blank?2'")]
    public void Markup_outside_the_page_fetches_nothing(string steps) => Assert.Equal("", Requests(steps));

    [Theory]
    [InlineData("document.body.innerHTML = M")]
    [InlineData("for (const n of all(dp())) put(document.importNode(n, true))")]
    [InlineData("for (const n of all(dp())) put(document.adoptNode(n))")]
    [InlineData("for (const n of all(dp())) put(n)")]
    [InlineData("const t = document.createElement('template'); t.innerHTML = M; for (const n of [...t.content.children]) put(n)")]
    [InlineData("const t = document.createElement('template'); t.innerHTML = M; put(document.importNode(t.content, true))")]
    public void Markup_moved_into_the_page_is_fetched_then(string steps) => Assert.Equal("/css /iframe /img /import /modpre /preload /track /video", Requests(steps));

    [Fact]
    public void An_image_adopted_by_the_page_is_fetched_without_being_inserted() =>
        Assert.Equal("/img", Requests("window.kept = document.adoptNode(new DOMParser().parseFromString('<img src=/img>', 'text/html').querySelector('img'))"));

    [Fact]
    public void A_track_whose_video_leaves_the_document_at_once_reports_no_error() => Assert.Equal("", Requests(
        "const v = put(document.createElement('video')); v.innerHTML = '<track src=/track default>'; hd().body.appendChild(v)"));

    [Fact]
    public void An_image_a_script_of_the_page_makes_is_fetched() => Assert.Equal("/img", Requests("new Image().src = '/img'"));

    [Fact]
    public void Nodes_of_a_response_document_are_fetched_once_the_page_takes_them() =>
        Assert.Equal("/css /img /track /video", Requests(
            "const x = new XMLHttpRequest(); x.responseType = 'document'; x.onload = () => { const d = x.response;"
            + " d.body.innerHTML = '<img src=/img><link rel=stylesheet href=/css><video src=/video><track default src=/track></video>';"
            + " const [i, l, v] = d.body.children; put(document.adoptNode(i)); put(document.importNode(l, true)); put(v) }; x.open('GET', '/blank'); x.send()"));

    [Fact]
    public void A_dropped_response_document_is_collected()
    {
        var files = new MapResolver().Add("/index.html", "<body>").Add("/response", "<p>text</p>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        WeakReference document = Fetch(page);
        page.RunUntilIdle();
        for (int i = 0; i < 4; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(document.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Fetch(HeadlessPage page)
    {
        XMLHttpRequest request = page.RunOnLoop(() =>
        {
            var x = new XMLHttpRequest();
            x.Open("GET", "/response");
            x.ResponseType = XMLHttpRequestResponseType.Document;
            x.Send();
            return x;
        });
        page.RunUntilIdle();
        WeakReference? document = page.RunOnLoop(() => request.Response is { } made ? new WeakReference(made) : null);
        Assert.NotNull(document);
        return document;
    }
}
