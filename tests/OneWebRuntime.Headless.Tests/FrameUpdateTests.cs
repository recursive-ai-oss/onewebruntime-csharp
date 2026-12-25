using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>A layout update of a page with frames that did not change neither lays them out nor makes garbage.</summary>
public sealed class FrameUpdateTests
{
    [Fact]
    public void Unchanged_frames_are_not_laid_out_again()
    {
        var files = new MapResolver().Add("/a.html", "<!doctype html><p id=p>one</p>");
        using HeadlessPage page = Pages.Open(files, "<!doctype html><iframe src=a.html></iframe><iframe src=a.html></iframe><iframe src=a.html></iframe>");
        page.RunUntilIdle();
        page.RunOnLoop(() =>
        {
            var frames = page.Navigable.Children;
            Assert.Equal(3, frames.Count);
            for (int i = 0; i < 20; i++)
            {
                page.Layout.UpdateStyleAndLayout();
            }
            int flushes = page.View.MutationFlushCount;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                page.Layout.UpdateStyleAndLayout();
            }
            long each = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
            Assert.Equal(flushes, page.View.MutationFlushCount);
            Assert.True(each < 100, $"{each} bytes an update");

            // A change in a frame still reaches its layout through the page's update.
            var p = (RecursiveAI.OneWebRuntime.Dom.Element)frames[1].ActiveContext.DocumentObject!.GetElementById("p")!;
            double height = p.GetBoundingClientRect().Height;
            p.SetAttribute("style", "height: 90px");
            page.Layout.UpdateStyleAndLayout();
            Assert.Equal(90, p.GetBoundingClientRect().Height);
            Assert.NotEqual(height, p.GetBoundingClientRect().Height);
        });
    }
}
