using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Layout asked for while a document is still arriving makes the renderer's page from part of it; what comes later updates that page.
public sealed class PageBuildTests
{
    [Fact]
    public void A_page_asked_for_early_is_built_once_and_takes_the_rest_of_the_document()
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><head>"
                + "<script>window.early = document.documentElement.offsetWidth + pageXOffset;</script>"
                + "<link rel=stylesheet href=a.css></head><body><div id=a>a</div>"
                + "<script>window.middle = a.offsetWidth; performance.mark('m');</script>"
                + "<style>#b { width: 70px }</style><link rel=stylesheet href=b.css><div id=b>b</div><div id=c>c</div>"
                + "<script>window.late = [a.offsetWidth, b.offsetWidth, c.offsetWidth].join();</script></body>")
            .Add("/a.css", "#a { width: 50px }", "text/css")
            .Add("/b.css", "#c { width: 90px }", "text/css");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();

        Assert.Equal("800,50,50,70,90", page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate("[early, middle, late].join()"))));
        Assert.Equal(1, page.LayoutPagesMade);
        Assert.Equal(0, page.View.MutationRebuildCount);
    }

    [Fact]
    public void Asking_for_boxes_again_and_again_allocates_nothing()
    {
        var files = new MapResolver().Add("/index.html", "<!doctype html><p id=p>one <span>two</span></p>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        long allocated = page.RunOnLoop(() =>
        {
            var layout = page.Layout;
            var element = page.Document.GetElementById("p");
            var rects = new System.Collections.Generic.List<RecursiveAI.OneWebRuntime.Host.LayoutRect>(16);
            long before = 0;
            for (int i = 0; i < 200; i++)
            {
                if (i == 100)
                {
                    before = System.GC.GetAllocatedBytesForCurrentThread();
                }

                Assert.True(layout.HasBox(element));
                layout.GetClientRects(element, rects);
            }

            return System.GC.GetAllocatedBytesForCurrentThread() - before;
        });

        // Without the kept buffer each pair of calls allocates over a kilobyte.
        Assert.InRange(allocated, 0, 20_000);
    }

    [Fact]
    public void An_image_address_asked_about_again_is_the_same_string()
    {
        var pool = new RecursiveAI.OneWebRuntime.Layout.AddressPool();
        string address = "data:image/png;base64," + new string('A', 500);
        string first = pool.Get(address);

        Assert.Equal(address, first);
        Assert.Same(first, pool.Get(new string(address.ToCharArray())));
        // Addresses that differ only in the middle, which the hash does not see, stay apart.
        string other = address[..200] + "B" + address[201..];
        Assert.Equal(other, pool.Get(other.ToCharArray()));
        Assert.Same(first, pool.Get(address));
    }
}
