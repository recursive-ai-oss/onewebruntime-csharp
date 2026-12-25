using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// A smooth scroll moves over the frames that follow; reading back right after the call gives the old position, as in browsers.
public sealed class SmoothScrollTests
{
    [Theory]
    [InlineData("smooth", "scrollTo(0, 2000)", 0)]
    [InlineData("smooth", "scrollTo({top: 2000, behavior: 'instant'})", 2000)]
    [InlineData("auto", "scrollTo(0, 2000)", 2000)]
    [InlineData("auto", "scrollTo({top: 2000, behavior: 'smooth'})", 0)]
    [InlineData("auto", "scrollBy({top: 2000, behavior: 'smooth'})", 0)]
    [InlineData("smooth", "document.documentElement.scrollTop = 2000", 0)]
    [InlineData("smooth", "end.scrollIntoView()", 0)]
    [InlineData("smooth", "end.scrollIntoViewIfNeeded(false)", 0)]
    [InlineData("smooth", "link.click()", 0)]
    public void A_scroll_is_smooth_where_the_page_or_the_call_asks_for_it(string css, string call, int atOnce)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><style>html{scroll-behavior:" + css + "} body{margin:0}</style><a id=link href=#end>go</a>"
            + "<div style=height:2000px></div><p id=end style=margin:0>end</p><div style=height:3000px></div>"
            + "<script>let steps = 0; addEventListener('scroll', () => steps++); addEventListener('scrollend', () => console.log('end', scrollY > 1400, steps > 1));"
            + "onload = () => { " + call + "; console.log(Math.round(scrollY)) }</script>");
        page.RunUntilIdle();

        Assert.Equal(atOnce + ",end true " + (atOnce == 0 ? "true" : "false"), string.Join(",", page.Console.Select(m => m.Text)));
    }
}
