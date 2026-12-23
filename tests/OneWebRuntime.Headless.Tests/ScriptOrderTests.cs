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

    // HTML "the end": the deferred scripts follow the markup and DOMContentLoaded waits for them, not for every script that runs as
    // soon as it can. A blocking script and a deferred one the host answers at once are not overtaken by one added earlier.
    [Fact]
    public void Scripts_added_by_a_script_do_not_overtake_the_parser_or_hold_DOMContentLoaded()
    {
        var files = new MapResolver()
            .Add("/index.html", "<!doctype html><head><script>addEventListener('DOMContentLoaded', () => console.log('loaded'));"
                + "const s = document.createElement('script'); s.src = 'a.js'; document.head.append(s)</script></head>"
                + "<body><script src=blocking.js></script><script defer src=defer.js></script><p>x</p>")
            .Add("/a.js", "console.log('added'); const t = document.createElement('script'); t.src = 'b.js'; document.head.append(t)", "text/javascript")
            .Add("/b.js", "console.log('chained')", "text/javascript")
            .Add("/blocking.js", "console.log('blocking')", "text/javascript")
            .Add("/defer.js", "console.log('deferred')", "text/javascript");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal(["blocking", "deferred", "loaded", "added", "chained"], page.Console.Select(m => m.Text));
    }
}
