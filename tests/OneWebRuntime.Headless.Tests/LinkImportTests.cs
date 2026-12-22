using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// A linked sheet's @import rules are its critical subresources (HTML, link type "stylesheet").
public sealed class LinkImportTests
{
    [Fact]
    public void A_script_after_a_link_sees_the_imported_rules_and_load_fires_after_them()
    {
        var files = new MapResolver()
            .Add("/a.css", "@import 'b.css'; @import 'gone.css' screen; @import 'a.css';", "text/css")
            .Add("/b.css", "@import 'c.css';", "text/css")
            .Add("/c.css", "body{color:red}", "text/css");
        using HeadlessPage page = Pages.Open(files, """
            <!doctype html><link rel=stylesheet href=/a.css onload="console.log('load', getComputedStyle(document.body || document.documentElement).color)">
            <body><script>console.log('script', getComputedStyle(document.body).color)</script>
            """);
        page.RunUntilIdle();
        string log = string.Join("|", page.Console.Select(m => m.Text));
        Assert.Contains("script rgb(255, 0, 0)", log);
        Assert.Contains("load ", log);
    }
}
