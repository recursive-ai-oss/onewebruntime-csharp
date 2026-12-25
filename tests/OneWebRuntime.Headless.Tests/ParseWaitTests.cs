using System;
using System.Linq;
using System.Threading;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// A page on virtual time with nothing else to do is not finished while it waits for a script's parse, however long that takes.
public sealed class ParseWaitTests
{
    [Theory]
    [InlineData("<script src=big.js></script>")]
    [InlineData("<script async src=big.js></script>")]
    [InlineData("<script type=module src=big.js></script>")]
    [InlineData("<script>import('./big.js')</script>")]
    public void Loading_waits_for_a_parse_that_takes_longer_than_a_read(string script)
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html>" + script)
            .Add("/big.js", "/*" + new string('x', 40_000) + "*/ console.log('big')", "text/javascript");
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/index.html"), new HeadlessOptions
        {
            Resolver = files,
            BeforeScripts = p => p.Script.PreparedScripts!.BeforeParse = _ => Thread.Sleep(1000),
        });
        page.RunUntilIdle();
        Assert.Equal(["big"], page.Console.Select(m => m.Text));
    }

    [Fact]
    public void Running_steps_on_the_loop_runs_a_long_script_they_add()
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html>")
            .Add("/big.js", "/*" + new string('x', 40_000) + "*/ console.log('big')", "text/javascript");
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/index.html"), new HeadlessOptions
        {
            Resolver = files,
            BeforeScripts = p => p.Script.PreparedScripts!.BeforeParse = _ => Thread.Sleep(200),
        });
        page.RunOnLoop(() => _ = page.Script.Engine.Evaluate("const s = document.createElement('script'); s.src = 'big.js'; document.head.appendChild(s)"));
        Assert.Equal(["big"], page.Console.Select(m => m.Text));
    }
}
