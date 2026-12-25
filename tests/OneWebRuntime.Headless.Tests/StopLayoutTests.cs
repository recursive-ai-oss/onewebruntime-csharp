using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Ending a page ends a layout that is under way. The fonts tell how far a layout got, and end the page from inside one.</summary>
public sealed class StopLayoutTests(ITestOutputHelper output)
{
    private const int Paragraphs = 4000;

    private sealed class Fonts : IFontProvider
    {
        private readonly IFontProvider _inner = OneRender.Image.FontProviders.CreateDefault();

        public int Shaped;

        // Run once, when this many runs of text have been shaped.
        public int At = int.MaxValue;
        public Action? Then;
        public Stopwatch Since = new();

        public FontCatalog Catalog => _inner.Catalog;

        public ResolvedFontList Resolve(in ComputedValues style) => _inner.Resolve(in style);

        public FontMetricsInfo GetMetrics(in ComputedValues style) => _inner.GetMetrics(in style);

        public ShapedText Shape(ReadOnlySpan<char> text, in ComputedValues style, bool rightToLeft = false)
        {
            if (++Shaped == At)
            {
                Since.Restart();
                Then?.Invoke();
            }

            return _inner.Shape(text, in style, rightToLeft);
        }
    }

    private sealed class Server(string html = "<!doctype html><body></body>") : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html))) { Headers = [new("Content-Type", "text/html")] });

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, System.Collections.Generic.IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static HeadlessPage Load(Fonts fonts) => HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions { Resolver = new Server(), Fonts = fonts });

    // Adds a long run of paragraphs to a document without laying it out.
    private static string Fill(string document, string open = "", string item = "<p>", string close = "") =>
        "{ const dd = " + document + "; let h = '" + open + "'; for (let i = 0; i < " + Paragraphs.ToString(CultureInfo.InvariantCulture) +
        "; i++) h += '" + item + "paragraph ' + i + ' with a few words to measure'; dd.body.innerHTML = h + '" + close + "'; }";

    private static void FromAnotherThread(Action action)
    {
        var thread = new Thread(() => action());
        thread.Start();
        thread.Join();
    }

    private static int WholeLayout(string? fill = null)
    {
        var fonts = new Fonts();
        using HeadlessPage page = Load(fonts);
        page.Script.RunClassicScript(fill ?? Fill("document"), "fill.js");
        int before = fonts.Shaped;
        page.Script.RunClassicScript("document.body.offsetHeight", "layout.js");
        return fonts.Shaped - before;
    }

    // Ends the page's script from another thread a tenth of the way into the layout that follows.
    private static void TerminateDuringLayout(HeadlessPage page, Fonts fonts, int whole)
    {
        fonts.At = fonts.Shaped + (whole / 10);
        fonts.Then = () => FromAnotherThread(page.Script.TerminateScript);
    }

    [Fact]
    public void Terminating_a_page_ends_its_layout()
    {
        int whole = WholeLayout();
        var fonts = new Fonts();
        using HeadlessPage page = Load(fonts);
        page.Script.RunClassicScript(Fill("document"), "fill.js");
        int before = fonts.Shaped;
        TerminateDuringLayout(page, fonts, whole);

        page.Script.RunClassicScript("try { document.body.offsetHeight } catch (e) { console.log('caught ' + e) } for (;;) {}", "layout.js");

        fonts.Since.Stop();
        output.WriteLine($"stopped {fonts.Since.Elapsed.TotalMilliseconds:F0} ms after the request; shaped {fonts.Shaped - before} of {whole}");
        Assert.True(fonts.Shaped - before < whole / 2, $"shaped {fonts.Shaped - before} of {whole}");
        Assert.DoesNotContain(page.Console, m => m.Text.Contains("caught", StringComparison.Ordinal));

        // The host's own later calls find a page without layout, and start none.
        int after = fonts.Shaped;
        Assert.Equal(0, page.DomDocument.Body!.GetBoundingClientRect().Height);
        page.Resize(300, 300);
        Assert.NotNull(page.Capture());
        page.RunUntilIdle();
        Assert.Equal(after, fonts.Shaped);
    }

    // The kinds of layout that take their children in loops of their own.
    [Theory]
    [InlineData("<div style=display:flex;flex-direction:column>", "<div>", "</div>")]
    [InlineData("<div style=display:flex;flex-wrap:wrap>", "<div>", "</div>")]
    [InlineData("<div style=display:grid;grid-template-columns:repeat(3,1fr)>", "<div>", "</div>")]
    [InlineData("<table>", "<tr><td>", "</table>")]
    [InlineData("<div style=position:relative>", "<div style=position:absolute>", "</div>")]
    public void Terminating_a_page_ends_every_kind_of_layout(string open, string item, string close)
    {
        // An item opened by a div closes the one before it, after an empty first one.
        string fill = item.StartsWith("<div", StringComparison.Ordinal)
            ? Fill("document", open + item, "</div>" + item, "</div>" + close)
            : Fill("document", open, item, close);
        int whole = WholeLayout(fill);
        var fonts = new Fonts();
        using HeadlessPage page = Load(fonts);
        page.Script.RunClassicScript(fill, "fill.js");
        int before = fonts.Shaped;
        TerminateDuringLayout(page, fonts, whole);

        page.Script.RunClassicScript("document.body.offsetHeight; for (;;) {}", "layout.js");

        fonts.Since.Stop();
        output.WriteLine($"stopped {fonts.Since.Elapsed.TotalMilliseconds:F0} ms after the request; shaped {fonts.Shaped - before} of {whole}");
        Assert.True(fonts.Shaped - before < whole / 2, $"shaped {fonts.Shaped - before} of {whole}");
    }

    [Fact]
    public void Terminating_a_page_ends_the_layout_of_its_frame()
    {
        int whole = WholeLayout();
        var fonts = new Fonts();
        using HeadlessPage page = Load(fonts);
        page.Script.RunClassicScript("window.f = document.createElement('iframe'); document.body.append(f); document.body.offsetHeight", "frame.js");
        page.RunUntilIdle();
        page.Script.RunClassicScript(Fill("f.contentDocument"), "fill.js");
        int before = fonts.Shaped;
        TerminateDuringLayout(page, fonts, whole);

        page.Script.RunClassicScript("f.contentDocument.body.offsetHeight; for (;;) {}", "layout.js");

        Assert.True(fonts.Shaped - before < whole / 2, $"shaped {fonts.Shaped - before} of {whole}");
    }

    [Fact]
    public void A_removed_frame_is_not_laid_out()
    {
        var fonts = new Fonts();
        using HeadlessPage page = Load(fonts);
        page.Script.RunClassicScript("window.f = document.createElement('iframe'); document.body.append(f); f.contentDocument.body.offsetHeight", "frame.js");
        page.RunUntilIdle();
        page.Script.RunClassicScript("window.d = f.contentDocument; f.remove()", "remove.js");
        int before = fonts.Shaped;

        page.Script.RunClassicScript(Fill("d") + " console.log('height ' + d.body.offsetHeight)", "layout.js");

        Assert.Equal(before, fonts.Shaped);
        Assert.Contains(page.Console, m => m.Text.Contains("height 0", StringComparison.Ordinal));
    }

    [Fact]
    public void A_stopped_layout_leaves_another_page_of_the_same_fonts_whole()
    {
        int whole = WholeLayout();
        var fonts = new Fonts();
        using HeadlessPage kept = Load(fonts);
        using HeadlessPage ended = Load(fonts);
        kept.Script.RunClassicScript(Fill("document"), "fill.js");
        kept.Script.RunClassicScript("document.body.offsetHeight", "layout.js");
        double height = kept.DomDocument.Body!.GetBoundingClientRect().Height;
        ended.Script.RunClassicScript(Fill("document"), "fill.js");
        TerminateDuringLayout(ended, fonts, whole);
        ended.Script.RunClassicScript("document.body.offsetHeight", "layout.js");
        fonts.Then = null;

        kept.Script.RunClassicScript("document.body.append(document.createElement('p')); document.body.lastChild.textContent = 'one more'", "more.js");

        Assert.True(kept.DomDocument.Body!.GetBoundingClientRect().Height > height);
    }

    [Fact]
    public void A_stopped_page_is_let_go_of()
    {
        int whole = WholeLayout();
        (WeakReference page, WeakReference layout) = LoadStopAndClose(whole);
        for (int i = 0; i < 4; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(page.IsAlive, "the document is still held");
        Assert.False(layout.IsAlive, "the layout is still held");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Document, WeakReference Layout) LoadStopAndClose(int whole)
    {
        var fonts = new Fonts();
        using HeadlessPage page = Load(fonts);
        page.Script.RunClassicScript(Fill("document"), "fill.js");
        TerminateDuringLayout(page, fonts, whole);
        page.Script.RunClassicScript("document.body.offsetHeight", "layout.js");
        fonts.Then = null;
        return (new WeakReference(page.Layout.Page.MutableDocument), new WeakReference(page.Layout.Page));
    }

    [Fact]
    public void A_page_ended_before_its_first_layout_is_blank()
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions
        {
            Resolver = new Server("<!doctype html><p style='background: black'>text"),
            BeforeScripts = p => p.Script.TerminateScript(),
        });

        AssertEndedWithoutLayout(page);
    }

    [Fact]
    public void A_page_ended_from_another_thread_during_its_first_layout_is_blank()
    {
        var fonts = new Fonts();
        var html = new StringBuilder("<!doctype html>");
        for (int i = 0; i < Paragraphs; i++)
        {
            html.Append("<p style='background: black'>a few words to measure");
        }

        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions
        {
            Resolver = new Server(html.ToString()),
            Fonts = fonts,
            // The first text shaped is inside the first layout.
            BeforeScripts = p =>
            {
                fonts.At = 1;
                fonts.Then = () => FromAnotherThread(p.Script.TerminateScript);
            },
        });

        Assert.True(fonts.Shaped >= 1);
        AssertEndedWithoutLayout(page);
    }

    private static void AssertEndedWithoutLayout(HeadlessPage page)
    {
        Assert.Equal(0, page.Paint().Count);
        page.Resize(100, 100);
        Assert.Equal((800d, 600d), (page.Width, page.Height));
        var image = page.Capture();
        Assert.Equal((800, 600), (image.Width, image.Height));
        Assert.False(image.Pixels.AsSpan().ContainsAnyExcept((byte)255), "not blank");
        Assert.Contains("ended", Assert.Throws<InvalidOperationException>(() => page.Layout).Message, StringComparison.Ordinal);
        Assert.Contains("ended", Assert.Throws<InvalidOperationException>(() => page.View).Message, StringComparison.Ordinal);
        page.RunUntilIdle();
    }
}
