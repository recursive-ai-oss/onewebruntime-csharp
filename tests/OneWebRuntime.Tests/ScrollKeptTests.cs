using RecursiveAI.OneWebRuntime.Dom;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>An element's scroll offset belongs to the element: edits elsewhere in the page do not move it (CSSOM View §6, scrolling).</summary>
public sealed class ScrollKeptTests
{
    private const string Page = "<!doctype html><body style='margin:0'><div id='wrap' style='height:200px;display:flex;flex-direction:column'><div id='scroller' style='flex:1;overflow:auto'><div style='height:2000px'>tall</div></div><div id='panel' style='height:30px'>panel</div></div></body>";

    [Fact]
    public void Removing_a_sibling_of_a_scroller_keeps_its_scroll_offset()
    {
        var env = new LayoutEnv(Page, 400, 260);
        Element scroller = env.Id("scroller");
        scroller.ScrollTop = 300;
        Assert.Equal(300, scroller.ScrollTop);
        env.Id("panel").Remove();
        Assert.Equal(300, scroller.ScrollTop);
    }

    [Fact]
    public void Rebuilding_the_content_of_a_scroller_keeps_its_scroll_offset()
    {
        var env = new LayoutEnv(Page, 400, 260);
        Element scroller = env.Id("scroller");
        scroller.ScrollTop = 300;
        Assert.Equal(300, scroller.ScrollTop);
        for (int i = 0; i < 3; i++)
        {
            Element extra = env.Document.CreateElement("div");
            extra.TextContent = "x";
            scroller.AppendChild(extra);
            _ = extra.GetBoundingClientRect();
        }
        Assert.Equal(300, scroller.ScrollTop);
    }

    [Fact]
    public void Focusing_with_preventScroll_a_field_inside_a_scrolled_scroller_keeps_the_offset()
    {
        var env = new LayoutEnv("<!doctype html><body style='margin:0'><div id='scroller' style='height:200px;overflow:auto'><div id='ed' contenteditable='true' style='height:2000px'>tall</div></div><input id='f'></body>", 400, 260);
        Element scroller = env.Id("scroller");
        scroller.ScrollTop = 300;
        var ed = (RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("ed");
        ed.Focus(new RecursiveAI.OneWebRuntime.Html.FocusOptions { PreventScroll = true });
        Assert.Equal(300, scroller.ScrollTop);
        ((RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("f")).Focus(null);
        ed.Focus(new RecursiveAI.OneWebRuntime.Html.FocusOptions { PreventScroll = true });
        Assert.Equal(300, scroller.ScrollTop);
    }
}
