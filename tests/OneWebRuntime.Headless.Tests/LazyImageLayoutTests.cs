using System;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class LazyImageLayoutTests
{
    // HTML §4.8.4.3: a lazy image far from the viewport is not fetched, so it has no size of its own until it is.
    [Fact(Skip = "Needs a OneRender later than 1.9.0, which gives an image with an empty chosen source no room; 1.9.0 shows its alt text.")]
    public void A_lazy_image_far_from_the_viewport_takes_no_room_until_fetched()
    {
        const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='100' height='170'></svg>";
        const string Html = "<!DOCTYPE html><body style='margin:0'><img id=a src=a.svg loading=lazy><div style='height:5000px'></div>"
            + "<img id=b src=b.svg loading=lazy alt=cover><img id=c src=c.svg loading=lazy width=40 height=30>"
            + "<script>onload = () => setTimeout(() => console.log([...document.images].map(i => i.offsetWidth + 'x' + i.offsetHeight).join(' ')), 100)</script>";
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions
        {
            Resolver = new MapResolver().Add("/index.html", Html).Add("/a.svg", Svg, "image/svg+xml").Add("/b.svg", Svg, "image/svg+xml").Add("/c.svg", Svg, "image/svg+xml"),
        });
        page.RunUntilIdle(1000);
        Assert.Equal("100x170 0x0 40x30", string.Join("|", page.Console.Select(m => m.Text)));
    }
}
