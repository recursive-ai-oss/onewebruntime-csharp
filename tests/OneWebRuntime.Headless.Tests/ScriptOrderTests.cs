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

    // Logs what the page does with the readiness of the document at that moment.
    private const string Log = "<!doctype html><script>var log = s => console.log(s + ' ' + document.readyState);"
        + "addEventListener('load', () => log('load')); document.addEventListener('DOMContentLoaded', () => log('dcl'));"
        + "addEventListener('pageshow', () => log('pageshow'))</script>";

    // The values are what Chrome prints for the same pages. HTML "the end": the fetching of a module script delays the load event, a
    // top-level await in it does not; and an answer from the network comes after a document that has nothing else to wait for has loaded.
    [Theory]
    // Two answers awaited one after the other, between other module and deferred scripts.
    [InlineData("<script type=module>log('m1'); await fetch('/a.txt'); log('answered'); addEventListener('load', () => log('late')); await fetch('/a.txt'); log('again')</script>"
        + "<script type=module>log('m2')</script><script defer src=d.js></script>",
        "m1 interactive,m2 interactive,defer interactive,dcl interactive,load complete,pageshow complete,answered complete,again complete")]
    // The same in an external module, whose load event waits for the module's end without holding the document.
    [InlineData("<script type=module src=t.js onload=\"log('onload')\"></script><script type=module>log('m2')</script><script defer src=d.js></script>",
        "t interactive,m2 interactive,defer interactive,dcl interactive,load complete,pageshow complete,t answered complete,onload complete")]
    // A module whose import waits at top level: it runs later, the scripts after it don't.
    [InlineData("<script type=module>import '/t.js'; log('importer')</script><script type=module>log('m2')</script>",
        "t interactive,m2 interactive,dcl interactive,load complete,pageshow complete,t answered complete,importer complete")]
    // Waiting for the load event itself.
    [InlineData("<script type=module>await new Promise(r => addEventListener('load', r)); log('after')</script>",
        "dcl interactive,load complete,after complete,pageshow complete")]
    // Waiting for a timer.
    [InlineData("<script type=module>log('m1'); await new Promise(r => setTimeout(r, 50)); log('resumed')</script><script type=module>log('m2')</script>",
        "m1 interactive,m2 interactive,dcl interactive,load complete,pageshow complete,resumed complete")]
    // What a classic script fetches while the parser runs.
    [InlineData("<script>fetch('/a.txt').then(() => log('answered')); log('inline')</script><p>x</p>",
        "inline loading,dcl interactive,load complete,pageshow complete,answered complete")]
    public void The_document_loads_before_top_level_awaits_and_answers_from_the_network(string markup, string expected)
    {
        var files = new MapResolver()
            .Add("/index.html", Log + markup)
            .Add("/t.js", "log('t'); await fetch('/a.txt'); log('t answered')", "text/javascript")
            .Add("/d.js", "log('defer')", "text/javascript")
            .Add("/a.txt", "a", "text/plain");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal(expected, string.Join(",", page.Console.Select(m => m.Text)));
    }
}
