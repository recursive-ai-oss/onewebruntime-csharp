using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class EventLoopTests
{
    [Fact]
    public void Promise_jobs_queueMicrotask_and_mutation_observer_share_one_fifo()
    {
        var doc = MutableDocument.Parse("<div id=a></div>");
        var env = new Env(doc);
        JsRealm js = env.Page.Realm.Js;
        MutableNode a = doc.Root.GetElementById("a");
        var observer = new MutationObserver((_, _) => env.Log.Add("observer"));
        observer.Observe(a, new MutationObserverInit { Attributes = true });
        js.DefineData(js.Global, "mutate", JsValue.FromObject(js.NewFunction("mutate", 0, (_, _) =>
        {
            a.SetAttribute("x", "1");
            return JsValue.Undefined;
        })), JsAttributes.Method);

        env.Script("""
            log('start');
            Promise.resolve().then(() => log('p1'));
            mutate();
            queueMicrotask(() => log('qm'));
            Promise.resolve().then(() => log('p2'));
            setTimeout(() => log('timeout'), 0);
            log('end');
            """);
        env.Tick(1);
        Assert.Equal(["start", "end", "p1", "observer", "qm", "p2", "timeout"], env.Log);
    }

    [Fact]
    public void A_microtask_queued_by_a_microtask_runs_before_the_next_task()
    {
        var env = new Env();
        env.Script("""
            setTimeout(() => log('task2'), 0);
            Promise.resolve().then(() => { log('m1'); queueMicrotask(() => { log('m2'); Promise.resolve().then(() => log('m3')); }); });
            """);
        env.Tick(1);
        Assert.Equal(["m1", "m2", "m3", "task2"], env.Log);
    }

    [Fact]
    public void Opportunities_reported_while_an_update_waits_are_one_update_at_the_latest_time()
    {
        var loop = new HtmlEventLoop(new CollectingContext());
        var times = new List<double>();
        loop.AddRenderingStep(new TimedStep(times.Add));
        loop.RenderingOpportunity(1);
        loop.RenderingOpportunity(3);
        loop.RenderingOpportunity(2);
        Assert.Equal(1, loop.PendingTasks);
        while (loop.RunNextTask()) { }
        // A late report of an earlier time still updates, but time does not go back.
        loop.RenderingOpportunity(2);
        while (loop.RunNextTask()) { }
        Assert.Equal([3.0, 3.0], times);
    }

    [Fact]
    public void Timers_and_frame_callbacks_take_turns_when_every_update_takes_longer_than_a_frame()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var loop = new HtmlEventLoop(new CollectingContext());
        var frames = new AnimationFrameService(loop, clock);
        var timers = new TimerService(loop, clock);
        var log = new List<string>();
        var times = new List<double>();
        // The update takes three frames, and the host reports each of them: the one asked for by script and ones of its own.
        loop.AddRenderingStep(new TimedStep(_ =>
        {
            for (int i = 0; i < 3; i++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(16));
                clock.RunFrame();
                loop.RenderingOpportunity(clock.MonotonicMilliseconds);
            }
        }));
        void Frame(double time)
        {
            log.Add("frame");
            times.Add(time);
            frames.Request(Frame);
        }
        frames.Request(Frame);
        timers.SetInterval(() => log.Add("timer"), 10);
        clock.Advance(TimeSpan.FromMilliseconds(10));
        clock.RunFrame();

        int most = 0;
        for (int turn = 0; turn < 20; turn++)
        {
            Assert.True(loop.RunNextTask());
            most = Math.Max(most, loop.PendingTasks);
        }

        // One update and one timer task, never a backlog.
        Assert.Equal(2, most);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? "timer" : "frame"), log);
        Assert.Equal(times.Order().Distinct(), times);
    }

    private sealed class CollectingContext : SynchronizationContext
    {
        // The test takes the loop's turns itself.
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    private sealed class TimedStep(Action<double> run) : IRenderingStep
    {
        public RenderingStepKind Kind => RenderingStepKind.Paint;

        public void Run(double timestamp) => run(timestamp);
    }

    [Fact]
    public void Tasks_of_different_sources_run_in_queuing_order_user_interaction_first_idle_last()
    {
        var env = new Env();
        var order = new List<string>();
        HtmlEventLoop loop = env.Page.Loop;
        loop.QueueTask(TaskSource.Idle, () => order.Add("idle"));
        loop.QueueTask(TaskSource.Networking, () => order.Add("net1"));
        loop.QueueTask(TaskSource.Timer, () => order.Add("timer"));
        loop.QueueTask(TaskSource.UserInteraction, () => order.Add("ui"));
        loop.QueueTask(TaskSource.Networking, () => order.Add("net2"));
        env.Run();
        Assert.Equal(["ui", "net1", "timer", "net2", "idle"], order);
    }

    [Fact]
    public void Each_task_commits_once_however_many_microtasks_it_runs_and_a_checkpoint_outside_a_task_commits_once()
    {
        var doc = MutableDocument.Parse("<p></p>");
        var env = new Env(doc);
        int before = env.Commits.Count;
        env.Page.Loop.QueueTask(TaskSource.Miscellaneous, () => { });
        env.Page.Loop.QueueTask(TaskSource.Miscellaneous, () =>
        {
            for (int i = 0; i < 50; i++)
            {
                env.Page.Loop.QueueMicrotask(() => { });
            }
        });
        env.Page.Loop.QueueTask(TaskSource.Networking, () => { });
        env.Run();
        Assert.Equal(3, env.Commits.Count - before);

        // A promise settled from C# on the host thread, outside any task: one checkpoint, one commit.
        before = env.Commits.Count;
        JsPromise p = env.Page.Realm.Js.NewPromise();
        env.Page.Realm.Js.Evaluate("globalThis.pr = null;");
        p.OnSettled((_, _) => env.Log.Add("settled"));
        p.Resolve(JsValue.Undefined);
        env.Run();
        Assert.Equal(["settled"], env.Log);
        Assert.Equal(1, env.Commits.Count - before);
    }

    [Fact]
    public void The_document_commits_once_per_task_even_when_script_edits_the_tree_many_times()
    {
        var doc = MutableDocument.Parse("<div id=a></div>");
        var env = new Env(doc);
        MutableNode a = doc.Root.GetElementById("a");
        int commits = 0;
        using IDisposable sub = doc.Observe(_ => commits++);
        env.Page.Loop.QueueTask(TaskSource.Miscellaneous, () =>
        {
            for (int i = 0; i < 20; i++)
            {
                a.SetAttribute("n", i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            env.Page.Loop.QueueMicrotask(() => a.SetAttribute("m", "x"));
        });
        env.Run();
        Assert.Equal(1, commits);
        Assert.Equal("x", a.GetAttribute("m"));
    }

    [Fact]
    public void Timers_nest_and_are_clamped_to_4ms_from_the_sixth_nesting_level()
    {
        var env = new Env();
        env.Script("""
            let n = 0;
            function f() { log(now()); if (++n < 10) setTimeout(f, 0); }
            setTimeout(f, 0);
            """);
        for (int i = 0; i < 10; i++)
        {
            env.Clock.Advance(TimeSpan.Zero);
            env.Run();
        }
        env.Tick(30);
        // Timers 1-6 see nesting levels 0-5 and are not clamped; from the seventh (level 6) each waits 4 ms.
        Assert.Equal(["0", "0", "0", "0", "0", "0", "4", "8", "12", "16"], env.Log);
    }

    [Fact]
    public void Intervals_repeat_clear_themselves_and_clearTimeout_cancels()
    {
        var env = new Env();
        env.Script("""
            let n = 0;
            const id = setInterval(() => { log('i' + now()); if (++n == 3) clearInterval(id); }, 10);
            const t = setTimeout(() => log('never'), 15);
            clearTimeout(t);
            setTimeout((a, b) => log('args', a, b), 5, 'x', 'y');
            """);
        env.Tick(50);
        Assert.Equal(["args x y", "i10", "i20", "i30"], env.Log);
        Assert.Equal(0, env.Page.Timers.ActiveCount);
    }

    [Fact]
    public void Animation_frames_run_in_the_rendering_step_in_order_with_a_checkpoint_after_each()
    {
        var env = new Env();
        var steps = new List<string>();
        env.Page.Loop.AddRenderingStep(new Step(RenderingStepKind.Paint, () => steps.Add("paint")));
        env.Page.Loop.AddRenderingStep(new Step(RenderingStepKind.IntersectionObservers, () => steps.Add("io")));
        env.Page.Loop.AddRenderingStep(new Step(RenderingStepKind.StyleAndLayout, () => steps.Add("layout")));
        env.Script("""
            const id = requestAnimationFrame(t => { log('raf1'); Promise.resolve().then(() => log('micro1')); requestAnimationFrame(() => log('next')); });
            requestAnimationFrame(t => log('raf2'));
            const c = requestAnimationFrame(() => log('cancelled'));
            cancelAnimationFrame(c);
            setTimeout(() => log('timeout'), 0);
            """);
        env.Tick(1);
        Assert.Equal(["timeout"], env.Log);
        env.Clock.RunFrame();
        env.Run();
        Assert.Equal(["timeout", "raf1", "micro1", "raf2"], env.Log);
        Assert.Equal(["layout", "io", "paint"], steps);
        env.Clock.RunFrame();
        env.Run();
        Assert.Equal("next", env.Log[^1]);
    }

    [Fact]
    public void Idle_callbacks_run_only_when_no_other_task_waits()
    {
        var env = new Env();
        env.Script("""
            requestIdleCallback(d => log('idle', d.didTimeout, d.timeRemaining() > 0));
            setTimeout(() => log('t'), 0);
            Promise.resolve().then(() => log('m'));
            """);
        env.Tick(1);
        Assert.Equal(["m", "idle false true", "t"], env.Log);
    }

    [Fact]
    public void An_uncaught_exception_fires_error_at_the_window_and_logs_unless_cancelled()
    {
        var env = new Env();
        var seen = new List<string>();
        env.Page.GlobalEventTarget.AddEventListener("error", e =>
        {
            var r = (RecursiveAI.OneWebRuntime.Html.ErrorEvent)e.HostData!;
            seen.Add(r.Message + "@" + r.Filename + ":" + r.Lineno);
        });
        env.Script("\n\nthrow new Error('boom');", "thrower.js");
        Assert.Single(seen);
        Assert.Contains("boom", seen[0], StringComparison.Ordinal);
        Assert.Contains("thrower.js:3", seen[0], StringComparison.Ordinal);
        Assert.Contains(env.Console.Messages, m => m.Level == ConsoleLevel.Error && m.Text.Contains("boom", StringComparison.Ordinal));

        // A listener that cancels the event keeps the console quiet.
        var quiet = new Env();
        quiet.Page.GlobalEventTarget.AddEventListener("error", e => e.PreventDefault());
        quiet.Script("throw new Error('hidden')");
        Assert.Empty(quiet.Console.Messages);
    }

    [Fact]
    public void An_exception_in_a_timer_or_microtask_is_reported_and_the_loop_goes_on()
    {
        var env = new Env();
        env.Script("""
            Promise.resolve().then(() => { throw new Error('in-promise'); }).catch(() => log('caught'));
            queueMicrotask(() => { throw new Error('in-micro'); });
            setTimeout(() => { throw new Error('in-timer'); }, 0);
            setTimeout(() => log('after'), 0);
            """);
        env.Tick(1);
        Assert.Equal(["caught", "after"], env.Log);
        Assert.Contains(env.Console.Messages, m => m.Text.Contains("in-micro", StringComparison.Ordinal));
        Assert.Contains(env.Console.Messages, m => m.Text.Contains("in-timer", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unhandled_rejection_fires_unhandledrejection_after_the_checkpoint_and_a_late_handler_fires_rejectionhandled()
    {
        var env = new Env();
        var events = new List<string>();
        env.Page.GlobalEventTarget.AddEventListener("unhandledrejection", e =>
        {
            events.Add("unhandled");
            e.PreventDefault();
        });
        env.Page.GlobalEventTarget.AddEventListener("rejectionhandled", _ => events.Add("handled"));
        env.Script("""
            globalThis.p = Promise.reject(new Error('nope'));
            Promise.reject(new Error('caught-in-time')).catch(() => {});
            """);
        Assert.Equal(["unhandled"], events);
        Assert.Empty(env.Console.Messages);
        env.Script("p.catch(() => log('late'))");
        Assert.Equal(["unhandled", "handled"], events);

        // Not cancelled: the console says so.
        var loud = new Env();
        loud.Script("Promise.reject(new Error('shout'))");
        Assert.Contains(loud.Console.Messages, m => m.Text.StartsWith("Uncaught (in promise)", StringComparison.Ordinal) && m.Text.Contains("shout", StringComparison.Ordinal));
    }

    [Fact]
    public void Window_exposes_timers_microtasks_frames_and_reportError_to_C_sharp()
    {
        var env = new Env();
        Html.Window w = env.Page.WindowObject;
        var log = new List<string>();
        w.SetTimeout(() => log.Add("timeout"), 5);
        int cancelled = w.SetTimeout(() => log.Add("cancelled"), 5);
        w.ClearTimeout(cancelled);
        w.QueueMicrotask(() => log.Add("microtask"));
        w.RequestAnimationFrame(t => log.Add("frame"));
        env.Run();
        Assert.Equal(["microtask"], log);
        env.Tick(5);
        env.Clock.RunFrame();
        env.Run();
        Assert.Equal(["microtask", "timeout", "frame"], log);
        w.ReportError(new InvalidOperationException("reported"));
        Assert.Contains(env.Console.Messages, m => m.Text.Contains("reported", StringComparison.Ordinal));
    }

    private sealed class Step(RenderingStepKind kind, Action run) : IRenderingStep
    {
        public RenderingStepKind Kind { get; } = kind;

        public void Run(double timestamp) => run();
    }
}
