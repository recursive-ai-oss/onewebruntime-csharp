using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class WheelDeltaTests
{
    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    // The values Chrome gives, for the user's wheel and for events a script makes.
    [Fact]
    public void The_legacy_wheel_deltas_are_what_old_scripts_expect()
    {
        const string Html = "<!DOCTYPE html><body style='margin:0'><div id=t style='height:100px'></div><script>var log = [];"
            + "const g = e => [e.wheelDelta, e.wheelDeltaX, e.wheelDeltaY, e.deltaX, e.deltaY].join();"
            + "t.addEventListener('wheel', e => log.push(g(e)));</script>";
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = new MapResolver().Add("/index.html", Html) });
        page.RunUntilIdle(1000);
        page.Interact(input => input.Wheel(30, 30, 0, 40));
        page.Interact(input => input.Wheel(30, 30, -300, 0));
        page.RunUntilIdle(1000);
        Assert.Equal("-120,0,-120,0,40|120,120,0,-300,0", Eval(page, "log.join('|')"));

        Assert.Equal("2,0,2,0,2.5|10,10,0,10,0|240,5,240,-5,-240", Eval(page, """
            [{ deltaY: 2.5, deltaMode: 1 }, { deltaX: 10 }, { wheelDeltaX: 5, wheelDeltaY: 240 }].map(i => g(new WheelEvent('wheel', i))).join('|')
            """));
    }
}
