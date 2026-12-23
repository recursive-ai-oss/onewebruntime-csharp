using System;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class ScriptOrderTests
{
    // A loader that adds a script which expects the body. The sheet after the loader is one a browser has already asked for
    // when the loader runs, so it arrives first and the parser reaches the body before the added script runs.
    [Theory]
    [InlineData("")]
    [InlineData("s.async = false;")]
    public void A_script_added_by_a_script_does_not_overtake_the_sheets_the_parser_waits_for(string ordering)
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><head><script src=loader.js></script><link rel=stylesheet href=a.css><script>console.log('inline')</script></head><body><p>x</p>")
            .Add("/loader.js", "const s = document.createElement('script'); s.src = 'added.js'; " + ordering + "s.onload = () => console.log('load ' + !!document.body); document.head.append(s)", "text/javascript")
            .Add("/added.js", "console.log('added ' + !!document.body)", "text/javascript")
            .Add("/a.css", "p { color: navy }", "text/css");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal(["inline", "added true", "load true"], page.Console.Select(m => m.Text));
    }
}
