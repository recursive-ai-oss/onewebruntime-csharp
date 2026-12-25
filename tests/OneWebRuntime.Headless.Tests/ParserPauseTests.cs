using System;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// A parser that has worked long enough on the page's clock stops after a script and goes on in a later task.
public sealed class ParserPauseTests
{
    // Makes the page's clock pass, so that the script that calls it has taken long.
    private const string Busy = "<script>function busy() { document.documentElement.click() }" +
        "addEventListener('load', () => console.log('load'));" +
        "document.addEventListener('DOMContentLoaded', () => console.log('ready'));</script>";

    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private static HeadlessPage Open(string html, MapResolver? files = null)
    {
        files = (files ?? new MapResolver()).Add("/index.html", Busy + html);
        return HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions
        {
            Resolver = files,
            BeforeScripts = page => page.Script.DocumentObject!.Click += _ => page.Clock.Advance(TimeSpan.FromMilliseconds(200)),
        });
    }

    [Fact]
    public void A_timer_takes_its_turn_between_scripts_once_the_parser_has_worked_long()
    {
        using HeadlessPage page = Open("<script>setTimeout(() => console.log('timer ' + !!document.getElementById('b') + ' ' + document.readyState));" +
            "Promise.resolve().then(() => console.log('microtask')); busy()</script><p id=b></p><script>console.log('second ' + !!document.getElementById('b'))</script>");
        page.RunUntilIdle();
        Assert.Equal("microtask,timer false loading,second true,ready,load", Log(page));
    }

    [Fact]
    public void Nothing_takes_a_turn_while_the_clock_stands_still()
    {
        using HeadlessPage page = Open("<script>setTimeout(() => console.log('timer'))</script><script>console.log('second')</script>");
        page.RunUntilIdle();
        Assert.Equal("second,ready,load,timer", Log(page));
    }

    [Fact]
    public void Deferred_and_later_blocking_scripts_keep_their_order_across_pauses()
    {
        var files = new MapResolver()
            .Add("/d.js", "console.log('deferred')", "text/javascript")
            .Add("/s.js", "console.log('blocking'); busy()", "text/javascript");
        using HeadlessPage page = Open("<script defer src=d.js></script><script>busy()</script><script src=s.js></script>" +
            "<script>console.log('inline'); busy()</script><p>end</p>", files);
        page.RunUntilIdle();
        Assert.Equal("blocking,inline,deferred,ready,load", Log(page));
    }

    [Fact]
    public void The_parser_does_not_pause_inside_document_write()
    {
        using HeadlessPage page = Open("<script>setTimeout(() => console.log('timer'));" +
            "document.write('<script>busy(); console.log(\"written\")<\\/script><i id=w></i>');" +
            "console.log('after write ' + !!document.getElementById('w'))</script><script>console.log('next')</script>");
        page.RunUntilIdle();
        Assert.Equal("written,after write true,timer,next,ready,load", Log(page));
    }

    // As between two chunks from the network, there is no insertion point: the write opens the document again (HTML §8.4.3).
    [Fact]
    public void Write_during_a_pause_replaces_the_document_and_the_rest_of_the_input_is_dropped()
    {
        using HeadlessPage page = Open("<script>setTimeout(() => { document.write('<p id=n>new</p>'); document.close(); " +
            "setTimeout(() => console.log(Array.from(document.body.children, e => e.id).join())) }); busy()</script>" +
            "<p id=old></p><script>console.log('never')</script>");
        page.RunUntilIdle();
        Assert.Equal("n", page.Console[page.Console.Count - 1].Text);
        Assert.DoesNotContain("never", Log(page), StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_opened_during_a_pause_stays_loading_until_it_is_closed()
    {
        using HeadlessPage page = Open("<script>setTimeout(() => { document.open(); document.write('<p>a</p>');" +
            "document.addEventListener('DOMContentLoaded', () => console.log('ready again')); addEventListener('load', () => console.log('load again'));" +
            "const later = new MessageChannel(); later.port1.onmessage = () => { console.log(document.readyState); document.write('<p>b</p>'); document.close(); " +
            "console.log(document.body.textContent) }; later.port2.postMessage(0) });" +
            "busy()</script><script>console.log('never')</script>");
        page.RunUntilIdle();
        Assert.Equal("loading,ab,ready again,load again", Log(page));
    }

    [Fact]
    public void A_frame_removed_while_its_parser_pauses_goes_no_further()
    {
        using HeadlessPage page = Open("<iframe id=f srcdoc=\"<script>parent.setTimeout(() => { parent.console.log('remove'); " +
            "parent.document.getElementById('f').remove() }); parent.busy()</script><script>parent.console.log('never')</script>\"></iframe>");
        page.RunUntilIdle();
        Assert.Equal("ready,remove,load", Log(page));
    }
}
