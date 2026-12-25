using System;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// As Chrome does, and as the standard's "no insertion point" rule reads: document.write from a timer while the parser waits for a script or
// a style sheet opens the document again. What was waited for is dropped, and the document stays loading until it is closed.
public sealed class WriteWhileParserWaitsTests
{
    private const string Write = "<script>setTimeout(() => { document.write('<p>W</p>'); log.push('wrote') })</script>";

    [Theory]
    [InlineData("<p>before</p>" + Write + "<script src=/held></script><p>after</p>", "text/javascript")]
    [InlineData(Write + "<link rel=stylesheet href=/held><script>log.push('ran')</script><p>after</p>", "text/css")]
    [InlineData("<body><p>before</p>" + Write + "<link rel=stylesheet href=/held><script>log.push('ran')</script><p>after</p>", "text/css")]
    public void A_write_from_a_timer_replaces_the_document(string markup, string type)
    {
        var rig = new TargetNavigationTests.Rig().Page("/", "<script>var log = [];</script>" + markup);
        rig.Resolver.Add("https://app.test/held", type == "text/css" ? "p { color: red }" : "log.push('ran')", type);
        TaskCompletionSource gate = rig.Resolver.Hold("https://app.test/held");
        _ = rig.Main.NavigateAsync(new Uri("https://app.test/"));
        rig.Pump();
        ((ManualClock)rig.Host.Clock).Advance(TimeSpan.FromMilliseconds(10));
        rig.Pump();
        gate.SetResult();
        rig.Pump();
        Assert.Contains("https://app.test/held", rig.Resolver.Requests);
        Assert.Equal("wrote | <p>W</p> | loading", rig.Eval("[log.join(), document.body.innerHTML, document.readyState].join(' | ')"));
    }
}
