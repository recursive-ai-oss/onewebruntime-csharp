using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>CSSOM View §10: <c>Range.getClientRects()</c> and <c>getBoundingClientRect()</c> report where the characters of a range are, which editors use to place a caret and to scroll to it.</summary>
public sealed class RangeRectTests
{
    private const string Page = "<!doctype html><body style='margin:0;font:16px monospace'><p id='p' style='margin:0;width:200px;white-space:pre-wrap'>abcdefghij klmnopqrstuvwxyz</p><p id='q' style='margin:0'>one <b id='b'>two</b> three</p></body>";

    private static (LayoutEnv Env, Range Range) Over(string id, uint start, uint end)
    {
        var env = new LayoutEnv(Page, 400, 260);
        Node text = env.Id(id).FirstChild!;
        Range range = env.Document.CreateRange();
        range.SetStart(text, start);
        range.SetEnd(text, end);
        return (env, range);
    }

    [Fact]
    public void A_range_inside_a_text_node_reports_the_characters_it_covers()
    {
        var (env, range) = Over("p", 2, 5);
        DOMRectList rects = range.GetClientRects();
        Assert.Equal(1u, rects.Length);
        DOMRect p = env.Id("p").GetBoundingClientRect();
        DOMRect r = rects.Item(0)!;
        Assert.True(r.Left > p.Left);
        Assert.True(r.Width > 0);
        Assert.InRange(r.Top, p.Top, p.Bottom);
        Assert.Equal(r.Width, range.GetBoundingClientRect().Width, 3);

        // The pieces add up: characters 0-2 then 2-5 cover what 0-5 covers.
        var (_, a) = Over("p", 0, 2);
        var (_, b) = Over("p", 2, 5);
        var (_, whole) = Over("p", 0, 5);
        Assert.Equal(whole.GetBoundingClientRect().Width, a.GetBoundingClientRect().Width + b.GetBoundingClientRect().Width, 2);
    }

    [Fact]
    public void A_collapsed_range_in_text_is_one_rectangle_without_width_at_its_position()
    {
        var (_, caret) = Over("p", 3, 3);
        DOMRectList rects = caret.GetClientRects();
        Assert.Equal(1u, rects.Length);
        Assert.Equal(0, rects.Item(0)!.Width);
        var (_, upTo) = Over("p", 0, 3);
        Assert.Equal(upTo.GetBoundingClientRect().Right, rects.Item(0)!.Left, 2);
    }

    [Fact]
    public void A_range_across_a_line_wrap_gives_one_rectangle_per_line()
    {
        // 26 letters and a space do not fit in 200 px of 16 px monospace: the text wraps after the space.
        var (_, range) = Over("p", 5, 20);
        DOMRectList rects = range.GetClientRects();
        Assert.Equal(2u, rects.Length);
        Assert.True(rects.Item(1)!.Top > rects.Item(0)!.Top);
    }

    [Fact]
    public void A_range_over_text_and_an_element_lists_both_in_tree_order()
    {
        var env = new LayoutEnv(Page, 400, 260);
        Node q = env.Id("q");
        Range range = env.Document.CreateRange();
        range.SetStart(q.FirstChild!, 2);
        range.SetEnd(q.LastChild!, 3);
        var lefts = new List<double>();
        DOMRectList rects = range.GetClientRects();
        for (uint i = 0; i < rects.Length; i++)
        {
            lefts.Add(rects.Item(i)!.Left);
        }
        Assert.True(lefts.Count >= 3);
        Assert.True(lefts[0] < lefts[^1]);
    }
}
