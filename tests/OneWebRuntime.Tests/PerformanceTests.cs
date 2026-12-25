using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Timing;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>High Resolution Time, User Timing, the Performance Timeline observer and requestIdleCallback, on a manual clock.</summary>
public sealed class PerformanceTests
{
    private sealed class Page
    {
        public Page()
        {
            Sync = new ManualSynchronizationContext();
            Clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Context = new ScriptingContext(new WebHost { Clock = Clock, Scheduler = Clock, SynchronizationContext = Sync }, new Uri("https://app.test/"));
            Window = Context.WindowObject;
        }

        public ManualSynchronizationContext Sync { get; }

        public ManualClock Clock { get; }

        public ScriptingContext Context { get; }

        public Window Window { get; }

        public List<string> Log { get; } = [];

        public void Task(Action steps)
        {
            Context.Loop.QueueTask(TaskSource.Miscellaneous, steps);
            Sync.RunUntilEmpty();
        }
    }

    private static string[] Names(IReadOnlyList<PerformanceEntry> entries) => [.. entries.Select(e => e.Name)];

    [Fact]
    public void Now_and_TimeOrigin_follow_the_host_clock()
    {
        var p = new Page();
        Performance perf = p.Window.Performance;
        Assert.Same(perf, p.Window.Performance);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), perf.TimeOrigin);
        Assert.Equal(0, perf.Now());
        p.Clock.Advance(TimeSpan.FromMilliseconds(12.5));
        Assert.Equal(12.5, perf.Now());
        var json = (Dictionary<string, object?>)perf.ToJSON();
        Assert.Equal(perf.TimeOrigin, json["timeOrigin"]);
    }

    [Fact]
    public void The_time_origin_is_the_creation_of_the_environment_not_the_first_read_of_performance()
    {
        var p = new Page();
        p.Clock.Advance(TimeSpan.FromMilliseconds(250));
        Performance perf = p.Window.Performance; // first read, 250 ms after the document was created
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), perf.TimeOrigin);
        Assert.Equal(250, perf.Now());
    }

    [Fact]
    public void Event_timeStamp_and_animation_frame_time_agree_with_performance_now_in_one_task()
    {
        var p = new Page();
        p.Clock.Advance(TimeSpan.FromMilliseconds(40));
        double eventStamp = -1;
        double now = -1;
        double frame = -1;
        double mark = -1;
        p.Task(() =>
        {
            now = p.Window.Performance.Now();
            eventStamp = new Event("x").TimeStamp;
            mark = p.Window.Performance.Mark("m").StartTime;
            p.Window.RequestAnimationFrame(t => frame = t);
        });
        Assert.Equal(40, now);
        Assert.Equal(now, eventStamp);
        Assert.Equal(now, mark);
        p.Clock.Advance(TimeSpan.FromMilliseconds(16));
        p.Clock.RunFrame();
        p.Sync.RunUntilEmpty();
        Assert.Equal(56, frame);
        Assert.Equal(p.Window.Performance.Now(), frame);
    }

    [Fact]
    public void Marks_and_measures_are_buffered_in_start_time_order()
    {
        var p = new Page();
        Performance perf = p.Window.Performance;
        p.Task(() =>
        {
            p.Clock.Advance(TimeSpan.FromMilliseconds(10));
            PerformanceMark a = perf.Mark("a");
            p.Clock.Advance(TimeSpan.FromMilliseconds(5));
            PerformanceMark b = perf.Mark("b", new PerformanceMarkOptions { Detail = new Dictionary<string, object?> { ["k"] = "v" } });
            Assert.Equal("mark", a.EntryType);
            Assert.Equal(10, a.StartTime);
            Assert.Equal(0, a.Duration);
            Assert.Null(a.Detail);
            Assert.NotNull(b.Detail);
            Assert.Equal("v", ((Dictionary<string, object?>)b.Detail!)["k"]);

            PerformanceMeasure m1 = perf.Measure("a-to-b", new Union<string, PerformanceMeasureOptions>("a"), "b");
            Assert.Equal((10.0, 5.0), (m1.StartTime, m1.Duration));
            Assert.Equal("measure", m1.EntryType);
            PerformanceMeasure m2 = perf.Measure("since-a", new Union<string, PerformanceMeasureOptions>("a"));
            Assert.Equal((10.0, 5.0), (m2.StartTime, m2.Duration));
            PerformanceMeasure m3 = perf.Measure("since-origin");
            Assert.Equal((0.0, 15.0), (m3.StartTime, m3.Duration));
            PerformanceMeasure m4 = perf.Measure("opts", new Union<string, PerformanceMeasureOptions>(new PerformanceMeasureOptions { Start = new Union<string, double>(2.0), Duration = 3.0 }));
            Assert.Equal((2.0, 3.0), (m4.StartTime, m4.Duration));
            PerformanceMeasure m5 = perf.Measure("end-only", new Union<string, PerformanceMeasureOptions>(new PerformanceMeasureOptions { End = new Union<string, double>("b"), Duration = 4.0 }));
            Assert.Equal((11.0, 4.0), (m5.StartTime, m5.Duration));

            Assert.Equal(["a"], Names(perf.GetEntriesByName("a")));
            Assert.Empty(perf.GetEntriesByName("a", "measure"));
            Assert.Equal(["since-origin", "opts", "a", "end-only", "a-to-b", "since-a", "b"], Names(perf.GetEntries()));

            perf.ClearMarks("a");
            Assert.Empty(perf.GetEntriesByName("a"));
            perf.ClearMeasures();
            Assert.Equal(["b"], Names(perf.GetEntries()));
            perf.ClearMarks();
            Assert.Empty(perf.GetEntries());
        });
    }

    [Fact]
    public void Invalid_marks_and_measures_throw_the_specified_errors()
    {
        var p = new Page();
        Performance perf = p.Window.Performance;
        p.Task(() =>
        {
            Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => perf.Mark("navigationStart")).Name);
            Assert.Throws<ArgumentException>(() => perf.Mark("neg", new PerformanceMarkOptions { StartTime = -1 }));
            Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => perf.Measure("m", new Union<string, PerformanceMeasureOptions>("missing"))).Name);
            Assert.Throws<ArgumentException>(() => perf.Measure("m", new Union<string, PerformanceMeasureOptions>(new PerformanceMeasureOptions { Duration = 1 })));
            Assert.Throws<ArgumentException>(() => perf.Measure("m", new Union<string, PerformanceMeasureOptions>(new PerformanceMeasureOptions { Start = new Union<string, double>(1.0) }), "x"));
            Assert.Throws<ArgumentException>(() => perf.Measure("m", new Union<string, PerformanceMeasureOptions>(new PerformanceMeasureOptions
            {
                Start = new Union<string, double>(1.0),
                End = new Union<string, double>(2.0),
                Duration = 1,
            })));
            Assert.Equal("DataCloneError", Assert.Throws<DomException>(() => perf.Mark("c", new PerformanceMarkOptions { Detail = (Action)(() => { }) })).Name);
            Assert.Equal(0, perf.Measure("navigationStartMeasure").StartTime);
            Assert.Equal(0, perf.Measure("fromNav", new Union<string, PerformanceMeasureOptions>("navigationStart")).StartTime);
            Assert.Equal("InvalidAccessError", Assert.Throws<DomException>(() => perf.Measure("m", new Union<string, PerformanceMeasureOptions>("fetchStart"))).Name);
        });
    }

    [Fact]
    public void PerformanceMark_constructor_records_in_the_running_environments_timeline()
    {
        var p = new Page();
        p.Task(() =>
        {
            var m = new PerformanceMark("ctor");
            Assert.Same(m.Name, m.Name);
            Assert.Equal("ctor", Assert.Single(p.Window.Performance.GetEntriesByType("mark")).Name);
        });
    }

    [Fact]
    public void Observers_get_entries_in_a_later_task_and_buffered_entries_when_asked()
    {
        var p = new Page();
        Performance perf = p.Window.Performance;
        PerformanceObserver? multi = null, single = null;
        p.Task(() =>
        {
            perf.Mark("old");
            multi = new PerformanceObserver((list, o, opts) => p.Log.Add("multi " + string.Join(",", list.GetEntries().Select(e => e.EntryType + ":" + e.Name))));
            multi.Observe(new PerformanceObserverInit { EntryTypes = ["mark", "measure", "paint"] });
            single = new PerformanceObserver((list, o, opts) => p.Log.Add("single " + string.Join(",", list.GetEntries().Select(e => e.Name)) + " dropped=" + opts!.DroppedEntriesCount));
            single.Observe(new PerformanceObserverInit { Type = "mark", Buffered = true });
        });
        p.Log.Clear();
        p.Task(() =>
        {
            perf.Mark("a");
            perf.Measure("m", new Union<string, PerformanceMeasureOptions>("a"));
            p.Log.Add("sync");
        });
        Assert.Equal(["sync", "multi mark:a,measure:m", "single a dropped=0"], p.Log);

        p.Log.Clear();
        p.Task(() =>
        {
            multi!.Disconnect();
            perf.Mark("b");
            Assert.Equal(["b"], Names(single!.TakeRecords()));
        });
        Assert.Empty(p.Log);
        Assert.Equal(["largest-contentful-paint", "layout-shift", "longtask", "mark", "measure", "navigation", "paint", "resource"], PerformanceObserver.SupportedEntryTypes);
        p.Task(() =>
        {
            Assert.Throws<ArgumentException>(() => single!.Observe(new PerformanceObserverInit()));
            Assert.Equal("InvalidModificationError", Assert.Throws<DomException>(() => single!.Observe(new PerformanceObserverInit { EntryTypes = ["mark"] })).Name);
        });
    }

    // ---- requestIdleCallback ----------------------------------------------------------------------------------------------

    [Fact]
    public void IdleCallbacks_run_only_when_the_loop_has_nothing_else_and_report_the_remaining_time()
    {
        var p = new Page();
        p.Task(() =>
        {
            p.Window.RequestIdleCallback(d =>
            {
                p.Log.Add("idle timeout=" + d.DidTimeout + " remaining=" + d.TimeRemaining());
                p.Clock.Advance(TimeSpan.FromMilliseconds(20));
                p.Log.Add("remaining=" + d.TimeRemaining());
                p.Clock.Advance(TimeSpan.FromMilliseconds(100));
                p.Log.Add("remaining=" + d.TimeRemaining());
            });
            p.Window.SetTimeout(() => p.Log.Add("timer"), 0);
            p.Context.Loop.QueueTask(TaskSource.Miscellaneous, () => p.Log.Add("other task"));
            p.Log.Add("sync");
        });
        Assert.Equal(["sync", "other task", "idle timeout=False remaining=50", "remaining=30", "remaining=0"], p.Log.GetRange(0, 5));
    }

    [Fact]
    public void An_idle_callback_with_a_timeout_runs_as_a_timer_task_when_the_loop_stays_busy()
    {
        var p = new Page();
        uint cancelled = 0;
        p.Task(() =>
        {
            p.Window.RequestIdleCallback(d => p.Log.Add("timed out=" + d.DidTimeout), new IdleRequestOptions { Timeout = 30 });
            cancelled = p.Window.RequestIdleCallback(d => p.Log.Add("cancelled ran"), null);
            p.Window.CancelIdleCallback(cancelled);
        });
        Assert.Contains("timed out=False", p.Log);
        Assert.DoesNotContain("cancelled ran", p.Log);
    }
}
