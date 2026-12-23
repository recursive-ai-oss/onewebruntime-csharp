using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// The renderer styles with the sheets the document fetched: each is asked for once, and applies when it arrives.
public sealed class LateStyleSheetHeadlessTests
{
    private sealed class Counting(MapResolver files) : IResourceResolver
    {
        public List<string> Asked { get; } = [];

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            lock (Asked)
            {
                Asked.Add(request.Url.AbsolutePath);
            }

            return files.FetchAsync(request, cancellationToken);
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(System.Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            files.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    [Fact]
    public void A_late_sheet_and_its_import_are_fetched_once_and_laid_out()
    {
        var files = new Counting(new MapResolver()
            .Add("/index.html", "<!doctype html><div id=d style='position:absolute'>x</div>")
            .Add("/late.css", "@import 'in.css'; #d { width: 100px }", "text/css")
            .Add("/in.css", "#d { height: 50px }", "text/css"));
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        string Eval(string script) => page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

        // A layout read before the sheet arrives neither applies it nor fetches it.
        Assert.Equal("false", Eval("var l = document.createElement('link'); l.rel = 'stylesheet'; l.href = 'late.css'; document.head.append(l); String(d.offsetWidth === 100)"));
        page.RunUntilIdle();

        Assert.Equal("100 50", Eval("d.offsetWidth + ' ' + d.offsetHeight"));
        Assert.Equal(["/late.css", "/in.css"], files.Asked.Where(p => p.EndsWith(".css", System.StringComparison.Ordinal)));
        Assert.Equal("false", Eval("l.href = 'gone.css'; String(d.offsetWidth === 100)"));
        page.RunUntilIdle();
        Assert.Equal(1, files.Asked.Count(p => p == "/gone.css"));
    }
}
