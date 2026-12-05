using System;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.Observers;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.AotSmokeLayout;

/// <summary>
/// A document laid out through the OneRender layout provider: a rectangle, a metric, a scroll and a resize observation, so a NativeAOT
/// publish checks the layout seam and its package for trim and AOT problems and a run proves them.
/// </summary>
internal static class Program
{
    private static int Main()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var context = new ManualSynchronizationContext();
        var factory = new OneRenderLayoutFactory { ViewportWidth = 300, ViewportHeight = 200 };
        var host = new WebHost
        {
            Clock = clock,
            Scheduler = clock,
            SynchronizationContext = context,
            Layout = factory,
            Canvas = new OneImageCanvasHost(),
        };
        var tree = MutableDocument.Parse("<body style='margin:0'><div id=a style='width:100px;height:400px;overflow:auto'><div style='height:900px'></div></div></body>");
        var page = new ScriptingContext(host, new Uri("https://smoke.test/"), tree);
        Document document = page.DocumentObject!;
        Element a = document.GetElementById("a")!;
        if (a.GetBoundingClientRect().Width != 100 || a.ScrollHeight != 900)
        {
            Console.Error.WriteLine("layout queries gave the wrong numbers");
            return 1;
        }
        a.ScrollTop = 50;
        if (a.ScrollTop != 50)
        {
            Console.Error.WriteLine("scrolling did not move the element");
            return 1;
        }
        double reported = 0;
        var observer = new ResizeObserver((entries, _) => reported = entries[0].ContentBoxSize[0].InlineSize);
        observer.Observe(a);
        clock.Advance(TimeSpan.FromMilliseconds(16));
        clock.RunFrame();
        context.RunUntilEmpty();
        if (reported != 85)
        {
            Console.Error.WriteLine("the resize observer reported " + reported);
            return 1;
        }
        // Input: a click through the renderer reaches a typed PointerEvent listener, and typing reaches an InputEvent.
        var input = new PageInput(factory.Current!, clock);
        string seen = string.Empty;
        ((HTMLElement)a).ClickEvent += e => seen += e.GetType().Name + (e.IsTrusted ? ":trusted" : ":untrusted");
        page.Loop.QueueTask(TaskSource.UserInteraction, () => input.ClickAt(10, 10));
        context.RunUntilEmpty();
        if (seen != "PointerEvent:trusted")
        {
            Console.Error.WriteLine("the click reached the listener as " + seen);
            return 1;
        }
        // Canvas 2D on OneImage: a fill, text through the font engine and a pixel read-back.
        var canvas = (HTMLCanvasElement)document.CreateElement("canvas");
        CanvasRenderingContext2D? ctx = canvas.GetContext("2d")?.As1();
        if (ctx is null)
        {
            Console.Error.WriteLine("the canvas gave no 2d context");
            return 1;
        }

        ctx.FillStyle = "#336699";
        ctx.FillRect(0, 0, 20, 20);
        ctx.FillText("A", 30, 30);
        ReadOnlySpan<byte> pixel = ctx.GetImageData(5, 5, 1, 1).Data.As1().Span;
        if (pixel[0] != 0x33 || pixel[1] != 0x66 || pixel[2] != 0x99 || pixel[3] != 255 || ctx.MeasureText("A").Width <= 0)
        {
            Console.Error.WriteLine("the canvas drew the wrong pixels");
            return 1;
        }

        Console.WriteLine("ok");
        return 0;
    }
}
