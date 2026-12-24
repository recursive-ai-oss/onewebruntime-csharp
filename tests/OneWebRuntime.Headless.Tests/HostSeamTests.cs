using System;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What the host is told: of <c>window.print()</c>.</summary>
public sealed class HostSeamTests
{
    private static void Run(HeadlessPage page, string script)
    {
        page.RunOnLoop(() => page.Script.Engine.Evaluate(script));
        page.RunUntilIdle(200);
    }

    private static string Log(HeadlessPage page) => page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate("log.splice(0).join()")));

    [Fact]
    public void Print_calls_the_host_between_beforeprint_and_afterprint_of_the_window_and_its_frames()
    {
        const string listen = "<script>for (const t of ['beforeprint', 'afterprint']) addEventListener(t, () => { top.log.push((window === top ? '' : 'frame:') + t); print(); });</script>";
        var files = new MapResolver()
            .Add("/index.html", "<script>var log = [];</script>" + listen + "<iframe src='in.html'></iframe><iframe id=boxed sandbox='allow-scripts allow-same-origin' src='boxed.html'></iframe>")
            .Add("/in.html", listen)
            .Add("/boxed.html", "<p></p>");
        HeadlessPage? page = null;
        using HeadlessPage loaded = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions
        {
            Resolver = files,
            Print = context => page!.Script.Engine.Evaluate("log.push('print " + context.DocumentUrl.AbsolutePath + "')"),
        });
        page = loaded;
        page.RunUntilIdle();
        Run(page, "print()");
        Assert.Equal("beforeprint,frame:beforeprint,print /index.html,afterprint,frame:afterprint", Log(page));
        Run(page, "document.getElementById('boxed').contentWindow.print()");
        Assert.Equal("", Log(page));
    }
}
