using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// CSSOM View §6.1 (clientWidth/clientHeight): for the root element they are the viewport's width and height excluding the size of
// any rendered scroll bar, while innerWidth/innerHeight include it. Classic scroll bars are 15px, as observed in Chrome.
public sealed class RootClientSizeTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private const string Report = "<script>const r = document.documentElement; console.log(r.clientWidth + 'x' + r.clientHeight + ' ' + innerWidth + 'x' + innerHeight);</script>";

    [Fact]
    public void A_horizontal_scroll_bar_takes_its_height_from_the_root_client_height()
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body style='margin:0'><div style='width:2000px;height:10px'></div>" + Report);
        Assert.Equal("800x585 800x600", Log(page));
    }

    [Fact]
    public void A_vertical_scroll_bar_takes_its_width_from_the_root_client_width()
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body style='margin:0'><div style='width:10px;height:2000px'></div>" + Report);
        Assert.Equal("785x600 800x600", Log(page));
    }

    [Fact]
    public void Without_overflow_the_root_client_size_is_the_viewport()
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body style='margin:0'><div style='width:10px;height:10px'></div>" + Report);
        Assert.Equal("800x600 800x600", Log(page));
    }
}
