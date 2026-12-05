using System;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class WatchdogTests
{
    private static HeadlessPage Open(string html, TimeSpan? timeout = null)
    {
        var files = new MapResolver();
        files.Add("/index.html", html);
        return HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, ScriptTimeout = timeout ?? TimeSpan.FromMilliseconds(300) });
    }

    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Where(m => !m.Text.StartsWith("Script stopped", StringComparison.Ordinal)).Select(m => m.Text));

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("Promise.resolve().then(() => { while (true) {} })")]
    [InlineData("document.body.addEventListener('x', () => { while (true) {} }); document.body.dispatchEvent(new Event('x'))")]
    [InlineData("Promise.resolve().then(function f() { Promise.resolve().then(f); })")]
    public void A_runaway_task_ends_the_run_with_ScriptTimeout_and_the_page_carries_on(string runaway)
    {
        using HeadlessPage page = Open("<!doctype html><body><script>setTimeout(() => { " + runaway + " }, 10); setTimeout(() => console.log('later'), 20);</script>");
        RunResult first = page.RunUntilIdle();
        Assert.Equal(StopReason.ScriptTimeout, first.Reason);
        Assert.Contains(page.Console, m => m.Text.StartsWith("Script stopped", StringComparison.Ordinal));
        RunResult second = page.RunUntilIdle();
        Assert.Equal(StopReason.Idle, second.Reason);
        Assert.Equal("later", Log(page));
    }

    [Fact]
    public void The_watchdog_can_be_switched_off()
    {
        using HeadlessPage page = Open("<!doctype html><body><script>console.log('x')</script>", TimeSpan.Zero);
        Assert.Equal(StopReason.Idle, page.RunUntilIdle().Reason);
    }

    [Fact]
    public void Blob_text_settles_for_invalid_UTF8_in_a_row_of_awaits()
    {
        using HeadlessPage page = Open("<!doctype html><body><script>(async () => { for (const bytes of [[192, 193, 245], [0xEF, 0xBB, 0xBF, 0x50], [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, 0x50], [0xFF, 0xFE, 0x50, 0x00], [0xFE, 0xFF, 0, 0x50]]) { const t = await new Blob([new Uint8Array(bytes)]).text(); console.log(Array.from(t, c => c.charCodeAt(0).toString(16)).join(' ')); } console.log('done'); })()</script>");
        Assert.Equal(StopReason.Idle, page.RunUntilIdle().Reason);
        Assert.Equal("fffd fffd fffd,50,feff 50,fffd fffd 50 0,fffd fffd 0 50,done", Log(page));
    }
}
