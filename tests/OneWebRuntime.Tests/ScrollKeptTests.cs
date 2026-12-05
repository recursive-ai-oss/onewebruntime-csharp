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

    [Fact]
    public void Focusing_an_editing_host_whose_selection_is_between_its_children_keeps_the_scroll_offset()
    {
        const string Html = "<!doctype html><body style='margin:0'><div id='scroller' style='height:200px;overflow:auto'><div id='ed' contenteditable='true'><div style='height:100px'>one</div><div id='gap' style='height:1500px'></div><div style='height:100px'>two</div></div></div><input id='f'></body>";
        var env = new LayoutEnv(Html, 400, 260);
        Element scroller = env.Id("scroller");
        var ed = (RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("ed");
        var field = (RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("f");
        Selection selection = env.Document.GetSelection()!;
        selection.SetBaseAndExtent(ed, 1, env.Id("gap"), 0);
        scroller.ScrollTop = 700;
        field.Focus(null);
        scroller.ScrollTop = 700;
        ed.Focus(new RecursiveAI.OneWebRuntime.Html.FocusOptions { PreventScroll = true });
        Assert.Equal(700, scroller.ScrollTop);
    }

    [Fact]
    public void Focusing_an_editing_host_with_a_caret_right_after_a_spacer_keeps_the_scroll_offset()
    {
        string lines = string.Concat(System.Linq.Enumerable.Repeat("<div class='l' style='height:20px'>text</div>", 30));
        string html = "<!doctype html><body style='margin:0'><div style='height:240px;display:flex;flex-direction:column'><div id='scroller' style='flex:1;overflow:auto'><div id='ed' contenteditable='true'><div id='gap' style='height:1200px'></div>" + lines + "<div style='height:1200px'></div></div></div><input id='f'></div></body>";
        var env = new LayoutEnv(html, 400, 260);
        Element scroller = env.Id("scroller");
        var ed = (RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("ed");
        var field = (RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("f");
        scroller.ScrollTop = 1100;
        field.Focus(null);
        env.Document.GetSelection()!.Collapse(ed, 1);
        scroller.ScrollTop = 1100;
        ed.Focus(new RecursiveAI.OneWebRuntime.Html.FocusOptions { PreventScroll = true });
        Assert.Equal(1100, scroller.ScrollTop);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Blurring_a_field_that_was_typed_in_keeps_the_scroll_offset_of_a_scroller_beside_it(bool typed)
    {
        const string Html = "<!doctype html><body style='margin:0'><div style='height:240px;display:flex;flex-direction:column'><div id='scroller' style='flex:1;overflow:auto'><div style='height:2000px'>tall</div></div><div><input id='f'></div></div></body>";
        var env = new InputEnv(Html, 400, 260);
        Element scroller = env.Id("scroller");
        var field = (RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("f");
        env.Do(_ => field.Focus(null));
        if (typed) { env.Do(i => i.TypeText("ab")); }
        scroller.ScrollTop = 700;
        env.Do(_ => field.Blur());
        Assert.Equal(700, scroller.ScrollTop);
    }

    [Theory]
    [InlineData(":focus", false)]
    [InlineData(":focus", true)]
    [InlineData(":focus-within", false)]
    public void A_focus_style_change_does_not_move_the_scroll_offset_of_a_scroller_with_a_sticky_child(string pseudo, bool sticky)
    {
        string html = "<!doctype html><style>.w " + pseudo + " { outline: 2px solid blue } .g { position: sticky; left: 0; float: left; width: 20px; height: 2000px; background: #ccc }</style><body style='margin:0'><div class='w' style='height:240px;display:flex;flex-direction:column'><div id='scroller' style='flex:1;overflow:auto;display:flex'>" + (sticky ? "<div class='g'></div>" : "") + "<div style='height:2000px'>tall</div></div><div><input id='f'></div></div></body>";
        var env = new InputEnv(html, 400, 260);
        Element scroller = env.Id("scroller");
        var field = (RecursiveAI.OneWebRuntime.Html.HTMLElement)env.Id("f");
        env.Do(_ => field.Focus(null));
        scroller.ScrollTop = 700;
        Assert.Equal(700, scroller.ScrollTop);
        env.Do(_ => field.Blur());
        Assert.Equal(700, scroller.ScrollTop);
    }
}
