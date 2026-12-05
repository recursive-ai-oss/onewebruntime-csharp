using System;
using System.Threading;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The script watchdog: runaway script is stopped, what it queued is dropped, and the loop carries on with the next task.</summary>
public sealed class WatchdogTests
{
    private static Env Page() => new(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<html><body><p>x</p></body></html>"), scriptTimeout: TimeSpan.FromMilliseconds(300));

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("Promise.resolve().then(() => { while (true) {} });")]
    [InlineData("queueMicrotask(() => { while (true) {} });")]
    [InlineData("Promise.resolve().then(function f() { Promise.resolve().then(f); });")]
    [InlineData("const t = new EventTarget(); t.addEventListener('x', () => { while (true) {} }); t.dispatchEvent(new Event('x'));")]
    [InlineData("document.documentElement.addEventListener('x', function f() { while (true) {} }); document.documentElement.dispatchEvent(new Event('x'));")]
    public void Runaway_script_is_stopped_and_the_next_task_runs_normally(string runaway)
    {
        var env = Page();
        env.Script(runaway);
        Assert.True(env.Page.Loop.ScriptStops == 1, string.Join(" / ", System.Linq.Enumerable.Select(env.Console.Messages, m => m.Text)));
        Assert.Contains(env.Console.Messages, m => m.Text.StartsWith("Script stopped", StringComparison.Ordinal));
        env.Script("log('next'); Promise.resolve().then(() => log('microtask')); setTimeout(() => log('timer'), 0);");
        env.Tick(1);
        Assert.Equal(["next", "microtask", "timer"], env.Log);
        Assert.Equal(1, env.Page.Loop.ScriptStops);
    }

    [Fact]
    public void A_run_that_ends_in_time_leaves_no_interrupt_behind()
    {
        var env = Page();
        env.Script("log('quick')");
        // Past the timeout: a tick that came late must not stop the task after it.
        Thread.Sleep(450);
        env.Script("let n = 0; for (let i = 0; i < 1000; i++) { n += i; } log('second', n);");
        Assert.Equal(["quick", "second 499500"], env.Log);
        Assert.Equal(0, env.Page.Loop.ScriptStops);
    }

    [Fact]
    public void Without_a_timeout_the_watchdog_is_off()
    {
        var env = new Env();
        Assert.Equal(TimeSpan.Zero, env.Page.Loop.ScriptTimeout);
        env.Script("log('ok')");
        Assert.Equal(["ok"], env.Log);
    }
}
