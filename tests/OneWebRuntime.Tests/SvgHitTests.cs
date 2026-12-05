using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Pointer input reaches the shapes of an inline SVG (SVG 2 §16.4 pointer-events; CSSOM View elementFromPoint): the shape under the point, not the outermost svg.</summary>
public sealed class SvgHitTests
{
    private const string Page = "<!doctype html><body style='margin:0'><svg id='s' width='200' height='100' viewBox='0 0 200 100'>"
        + "<circle id='c' cx='50' cy='50' r='20' fill='red'/><rect id='r' x='120' y='30' width='40' height='40' fill='blue'/>"
        + "<rect id='none' x='10' y='80' width='20' height='10' fill='green' pointer-events='none'/></svg></body>";

    [Fact]
    public void ElementFromPoint_finds_the_shape_under_the_point()
    {
        var env = new LayoutEnv(Page);
        Assert.Same(env.Id("c"), env.Document.ElementFromPoint(50, 50));
        Assert.Same(env.Id("r"), env.Document.ElementFromPoint(140, 50));
        Assert.Same(env.Id("s"), env.Document.ElementFromPoint(90, 50));
        Assert.Same(env.Id("s"), env.Document.ElementFromPoint(20, 85));
    }

    [Fact]
    public void A_click_on_a_shape_is_dispatched_to_it()
    {
        var env = new InputEnv(Page);
        var seen = new List<string>();
        env.Document.On("click", e => seen.Add(((Element)e.Target!).Id), new AddEventListenerOptions { Capture = true });
        env.Do(i => i.ClickAt(140, 50));
        env.Do(i => i.ClickAt(90, 50));
        Assert.Equal(["r", "s"], seen);
    }
}
