using System;
using System.Text;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A look for layout shifts and largest paints over a page it has seen makes next to no garbage.</summary>
public sealed class TimelineGarbageTests
{
    [Fact]
    public void A_look_at_text_already_seen_and_hidden_text_allocates_little()
    {
        var html = new StringBuilder("<!doctype html><body>");
        for (int i = 0; i < 300; i++)
        {
            html.Append("<div><p>some words here <b>and more</b></p>\n</div>\n");
            html.Append("<p style='visibility:hidden;position:fixed;top:0'>hidden words</p><p style='opacity:0;position:fixed;top:0'>faded words</p>");
        }
        var env = new LayoutEnv(html.ToString());
        env.Task(() => env.Page.Engine.Evaluate("""
            var sizes = [];
            new PerformanceObserver(list => sizes.push(...list.getEntries().map(e => e.size))).observe({ type: 'largest-contentful-paint', buffered: true });
            new PerformanceObserver(() => {}).observe({ type: 'layout-shift' });
            """));
        for (int i = 0; i < 4; i++)
        {
            env.Frame();
        }
        Assert.Equal("true", env.Page.Engine.ToDisplayString(env.Page.Engine.Evaluate("sizes.length > 0")));
        long most = 0;
        for (int k = 0; k < 4; k++)
        {
            env.Task(() => env.Document.Body!.SetAttribute("data-k", "x" + k));
            env.Document.Ctx.Services.Provider!.UpdateStyleAndLayout();
            // Past the pause a large page has between looks.
            env.Clock.Advance(TimeSpan.FromSeconds(2));
            long before = GC.GetAllocatedBytesForCurrentThread();
            env.Page.Rendering.Rendered();
            // The first looks grow the two tables of boxes that are kept from then on.
            long got = k < 2 ? 0 : GC.GetAllocatedBytesForCurrentThread() - before;
            most = Math.Max(most, got);
        }
        Assert.True(most < 4000, $"{most} bytes a look");
    }
}
