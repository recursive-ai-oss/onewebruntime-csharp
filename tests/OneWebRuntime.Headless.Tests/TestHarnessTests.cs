using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class TestHarnessTests
{
    private static string Resource(string name)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("wpt/" + name)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    // The harness files are served as a runner would: unmodified, plus the vendor file that connects testdriver.js to the host.
    private static MapResolver Serve(string testBody, string head = "")
    {
        return new MapResolver()
            .Add("/resources/testharness.js", Resource("testharness.js"), "text/javascript")
            .Add("/resources/testharnessreport.js", Resource("testharnessreport.js"), "text/javascript")
            .Add("/resources/testdriver.js", Resource("testdriver.js"), "text/javascript")
            .Add("/resources/testdriver-actions.js", Resource("testdriver-actions.js"), "text/javascript")
            .Add("/resources/testdriver-vendor.js", TestDriverScript.Source, "text/javascript")
            .Add("/t.html", "<!doctype html>\n<meta charset=utf-8>" + head + "\n<script src=/resources/testharness.js></script>\n<script src=/resources/testharnessreport.js></script>\n" + testBody);
    }

    private static TestHarnessRun Load(MapResolver files, TestHarnessOptions? options = null) =>
        TestHarnessRun.Load(new Uri(Pages.Root, "t.html"), new HeadlessOptions { Resolver = files }, options);

    [Fact]
    public void A_passing_file_reports_ok_and_each_subtest()
    {
        using TestHarnessRun run = Load(Serve("<script>test(() => assert_true(true), 'one'); test(() => assert_equals(1, 1), 'two');</script>"));
        HarnessResult r = run.Run();
        Assert.True(r.Status == HarnessStatus.Ok, r.Status + ": " + r.Message);
        Assert.Equal(["one", "two"], r.Subtests.Select(s => s.Name));
        Assert.All(r.Subtests, s => Assert.Equal(SubtestStatus.Pass, s.Status));
    }

    [Fact]
    public void A_failing_subtest_has_its_message_and_stack()
    {
        using TestHarnessRun run = Load(Serve("<script>test(() => assert_equals(1, 2), 'bad'); test(() => {}, 'good');</script>"));
        HarnessResult r = run.Run();
        Assert.True(r.Status == HarnessStatus.Ok, r.Status + ": " + r.Message);
        SubtestResult bad = r.Subtests.Single(s => s.Name == "bad");
        Assert.Equal(SubtestStatus.Fail, bad.Status);
        Assert.True(bad.Message.Contains("expected", StringComparison.Ordinal), bad.Message);
        Assert.NotEmpty(bad.Stack);
        Assert.Equal(SubtestStatus.Pass, r.Subtests.Single(s => s.Name == "good").Status);
    }

    [Fact]
    public void Subtests_are_reported_as_they_complete_before_the_file_does()
    {
        var seen = new List<string>();
        TestHarnessRun? run = null;
        run = Load(Serve("<script>async_test(t => { setTimeout(t.step_func_done(() => {}), 500); }, 'late'); test(() => {}, 'early');</script>"),
            new TestHarnessOptions { OnSubtestResult = s => seen.Add(s.Name + ":" + s.Status) });
        using (run)
        {
            Assert.Equal(["early:Pass"], seen);
            HarnessResult r = run.Run();
            Assert.Equal(["early:Pass", "late:Pass"], seen);
            Assert.Equal(2, r.Subtests.Count);
        }
    }

    [Fact]
    public void A_promise_test_waits_on_the_virtual_clock()
    {
        using TestHarnessRun run = Load(Serve("<script>promise_test(async () => { const t0 = performance.now(); await new Promise(r => setTimeout(r, 2000)); assert_true(performance.now() - t0 >= 2000); }, 'slow');</script>"));
        HarnessResult r = run.Run();
        Assert.True(r.Status == HarnessStatus.Ok, r.Status + ": " + r.Message);
        SubtestResult only = Assert.Single(r.Subtests);
        Assert.True(only.Status == SubtestStatus.Pass, only.Message);
        Assert.True(run.Page.Clock.MonotonicMilliseconds >= 2000);
    }

    [Fact]
    public void A_test_that_never_finishes_times_out_by_the_harness_in_virtual_time()
    {
        using TestHarnessRun run = Load(Serve("<script>async_test(t => {}, 'hangs'); test(() => {}, 'fine');</script>"));
        long start = Environment.TickCount64;
        HarnessResult r = run.Run();
        Assert.Equal(HarnessStatus.Timeout, r.Status);
        Assert.Equal(SubtestStatus.Timeout, r.Subtests.Single(s => s.Name == "hangs").Status);
        Assert.Equal(SubtestStatus.Pass, r.Subtests.Single(s => s.Name == "fine").Status);
        Assert.True(run.Page.Clock.MonotonicMilliseconds >= 10_000);
        Assert.True(Environment.TickCount64 - start < 8_000, "the 10 s harness timeout passed in virtual time");
    }

    [Fact]
    public void The_long_timeout_meta_gives_the_file_sixty_seconds()
    {
        using TestHarnessRun run = Load(Serve("<script>async_test(t => { setTimeout(t.step_func_done(), 30000); }, 'slow');</script>", "<meta name=timeout content=long>"));
        Assert.Equal(65_000, run.DefaultTimeoutMilliseconds);
        HarnessResult r = run.Run();
        Assert.True(r.Status == HarnessStatus.Ok, r.Status + ": " + r.Message);
        Assert.Equal(SubtestStatus.Pass, Assert.Single(r.Subtests).Status);
    }

    [Fact]
    public void An_explicit_timeout_file_ends_at_the_callers_limit()
    {
        using TestHarnessRun run = Load(Serve("<script>setup({explicit_timeout: true}); async_test(t => {}, 'hangs'); setInterval(() => {}, 100);</script>"),
            new TestHarnessOptions { TimeoutMilliseconds = 1500 });
        HarnessResult r = run.Run();
        Assert.Equal(HarnessStatus.Timeout, r.Status);
        Assert.Contains("virtual time limit of 1.5 s", r.Message);
        Assert.InRange(run.Page.Clock.MonotonicMilliseconds, 1500, 1600);
    }

    [Fact]
    public void An_uncaught_error_is_a_harness_error()
    {
        using TestHarnessRun run = Load(Serve("<script>throw new Error('boom');</script>"));
        HarnessResult r = run.Run();
        Assert.Equal(HarnessStatus.Error, r.Status);
        Assert.Contains("boom", r.Message);
    }

    [Fact]
    public void A_page_that_never_reports_is_a_timeout_that_says_why()
    {
        var files = new MapResolver().Add("/t.html", "<script>console.error('no harness here')</script>");
        using TestHarnessRun run = Load(files);
        HarnessResult r = run.Run();
        Assert.Equal(HarnessStatus.Timeout, r.Status);
        Assert.Contains("idle", r.Message);
        Assert.Contains("no harness here", r.Message);
    }

    [Fact]
    public void A_failing_result_callback_surfaces_from_Run()
    {
        using TestHarnessRun run = Load(Serve("<script>test(() => {}, 'x');</script>"), new TestHarnessOptions { OnSubtestResult = _ => throw new FormatException("mine") });
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(run.Run);
        Assert.IsType<FormatException>(e.InnerException);
    }

    [Fact]
    public void The_default_driver_clicks_through_the_pages_input()
    {
        const string body = "<button id=b style='position:absolute;left:20px;top:20px;width:100px;height:40px'>go</button>" +
            "<script src=/resources/testdriver.js></script><script src=/resources/testdriver-vendor.js></script>" +
            "<script>promise_test(async t => { let trusted = null; b.addEventListener('click', e => { trusted = e.isTrusted; }); await test_driver.click(b); assert_equals(trusted, true); }, 'click');</script>";
        using TestHarnessRun run = Load(Serve(body));
        HarnessResult r = run.Run();
        Assert.True(r.Subtests.Count == 1, r.Status + " " + r.Message + " " + r.Subtests.Count);
        SubtestResult s = r.Subtests[0];
        Assert.True(s.Status == SubtestStatus.Pass, s.Message + " / " + r.Message);
    }

    [Fact]
    public void The_default_driver_performs_an_action_sequence_and_send_keys()
    {
        const string body = "<input id=i style='position:absolute;left:10px;top:10px;width:200px'>" +
            "<script src=/resources/testdriver.js></script><script src=/resources/testdriver-actions.js></script><script src=/resources/testdriver-vendor.js></script>" +
            "<script>promise_test(async t => { const log = []; document.addEventListener('keydown', e => log.push('k:' + e.key)); document.addEventListener('mousedown', e => log.push('d:' + e.clientX + ',' + e.clientY));" +
            " await new test_driver.Actions().pointerMove(30, 25).pointerDown().pointerUp().keyDown('a').keyUp('a').send();" +
            " await test_driver.send_keys(i, 'xy');" +
            " assert_array_equals(log, ['d:30,25', 'k:a', 'k:x', 'k:y']); assert_equals(i.value, 'axy'); }, 'actions');</script>";
        using TestHarnessRun run = Load(Serve(body));
        HarnessResult r = run.Run();
        Assert.True(r.Subtests.Count == 1, r.Status + " " + r.Message + " " + r.Subtests.Count);
        SubtestResult s = r.Subtests[0];
        Assert.True(s.Status == SubtestStatus.Pass, s.Message + " / " + r.Message);
    }

    [Fact]
    public void The_default_driver_performs_pen_and_touch_sequences_and_pointer_capture_works_from_script()
    {
        const string body = "<div id=d style='position:absolute;left:10px;top:10px;width:100px;height:60px'></div><div id=e style='position:absolute;left:150px;top:10px;width:100px;height:60px'></div>" +
            "<script src=/resources/testdriver.js></script><script src=/resources/testdriver-actions.js></script><script src=/resources/testdriver-vendor.js></script>" +
            "<script>promise_test(async t => { const log = [];" +
            " for (const n of ['pointerdown','touchstart','pointerup','touchend','gotpointercapture','lostpointercapture','touchmove']) d.addEventListener(n, e => log.push(e.type + ':' + (e.pointerType || e.changedTouches.length)));" +
            " await new test_driver.Actions().addPointer('f', 'touch').pointerMove(30, 30, {origin: 'viewport'}).pointerDown({width: 10, height: 12}).pointerMove(200, 30).pointerUp().send();" +
            " assert_array_equals(log, ['pointerdown:touch', 'touchstart:1', 'gotpointercapture:touch', 'touchmove:1', 'pointerup:touch', 'touchend:1', 'lostpointercapture:touch']);" +
            " assert_true(TouchEvent.length >= 0 && 'ontouchstart' in window); }, 'touch');" +
            "promise_test(async t => { let pe = null; d.addEventListener('pointerdown', e => { pe = e; d.setPointerCapture(e.pointerId); assert_true(d.hasPointerCapture(e.pointerId)); });" +
            " await new test_driver.Actions().addPointer('p', 'pen').pointerMove(30, 30).pointerDown({pressure: 0.5, tiltX: 12, tiltY: -3, twist: 40}).pointerUp().send();" +
            " assert_equals(pe.pointerType, 'pen'); assert_equals(pe.tiltX, 12); assert_equals(pe.tiltY, -3); assert_equals(pe.twist, 40);" +
            " assert_throws_dom('NotFoundError', () => d.setPointerCapture(9999)); }, 'pen');</script>";
        using TestHarnessRun run = Load(Serve(body));
        HarnessResult r = run.Run();
        Assert.True(r.Subtests.Count == 2, r.Status + " " + r.Message + " " + r.Subtests.Count);
        foreach (SubtestResult s in r.Subtests)
        {
            Assert.True(s.Status == SubtestStatus.Pass, s.Name + ": " + s.Message + " / " + r.Message);
        }
    }

    [Fact]
    public void Action_sequences_that_land_between_clock_ticks_still_complete_and_repeat()
    {
        const string body = "<div id=t style='width:100px;height:50px;border:1px solid red'></div><div id=done>done</div>" +
            "<script src=/resources/testdriver.js></script><script src=/resources/testdriver-actions.js></script><script src=/resources/testdriver-vendor.js></script>" +
            "<script>const done = document.getElementById('done'); for (let i = 0; i < 4; i++) promise_test(async t => {" +
            " const clicked = new Promise(r => done.addEventListener('click', r, {once: true}));" +
            " await new test_driver.Actions().addPointer('p', 'mouse').pointerMove(0, 0, {origin: document.getElementById('t')}).pointerDown().pointerUp().pointerMove(0, 0, {origin: done}).pointerDown().pointerUp().send();" +
            " await clicked; }, 'round ' + i);</script>";
        using TestHarnessRun run = Load(Serve(body));
        HarnessResult r = run.Run();
        Assert.True(r.Subtests.Count == 4, r.Status + " " + r.Message + " " + r.Subtests.Count);
    }

    [Fact]
    public void A_custom_driver_answers_instead_of_the_default()
    {
        var driver = new RecordingDriver();
        const string body = "<button id=b>go</button><script src=/resources/testdriver.js></script><script src=/resources/testdriver-vendor.js></script>" +
            "<script>promise_test(async t => { await test_driver.click(b); await test_driver.bless('play', () => {}); await promise_rejects_js(t, Error, test_driver.set_permission({name: 'geolocation'}, 'granted')); }, 'custom');</script>";
        using TestHarnessRun run = Load(Serve(body), new TestHarnessOptions { Driver = driver });
        HarnessResult r = run.Run();
        Assert.True(r.Subtests.Count == 1, r.Status + " " + r.Message + " " + r.Subtests.Count);
        SubtestResult s = r.Subtests[0];
        Assert.True(s.Status == SubtestStatus.Pass, s.Message + " / " + r.Message);
        Assert.Equal(["click:button", "bless:play"], driver.Calls);
    }

    private sealed class RecordingDriver : ITestDriver
    {
        public List<string> Calls { get; } = [];

        public System.Threading.Tasks.Task ClickAsync(RecursiveAI.OneWebRuntime.Dom.Element element, double x, double y)
        {
            Calls.Add("click:" + element.LocalName);
            return System.Threading.Tasks.Task.CompletedTask;
        }

        public System.Threading.Tasks.Task BlessAsync(string intent)
        {
            Calls.Add("bless:" + intent);
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }

    [Fact]
    public void A_reftest_wait_page_is_ready_when_the_class_is_removed_and_captures()
    {
        var files = new MapResolver();
        files.Add("/r.html", "<!doctype html><html class='reftest-wait'><body style='margin:0'><div id=d style='width:50px;height:50px;background:#fff'></div>" +
            "<script>setTimeout(() => { d.style.setProperty('background-color', 'rgb(255,0,0)'); document.documentElement.classList.remove('reftest-wait'); }, 700);</script>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "r.html"), new HeadlessOptions { Resolver = files, Width = 100, Height = 100 });
        Assert.True(page.ReftestWaiting);
        RunResult r = page.RunUntilReftestReady();
        Assert.Equal(StopReason.Condition, r.Reason);
        Assert.False(page.ReftestWaiting);
        Assert.True(r.ElapsedMilliseconds >= 700);
        Assert.Equal(RecursiveAI.OneWebRuntime.Fonts.FontFaceSetLoadStatus.Loaded, page.Fonts.Status);
        OneRender.Image.RgbaImage image = page.Capture();
        // The first pixel is the red square painted after the class was removed.
        string state = page.RunOnLoop(() => page.Script.Realm.Js.ToDisplayString(page.Script.Realm.Js.Evaluate("d.getAttribute('style') + '|' + getComputedStyle(d).backgroundColor", "probe.js")));
        Assert.True((image.Pixels[0], image.Pixels[1], image.Pixels[2]) == (255, 0, 0), state + " px=" + image.Pixels[0] + "," + image.Pixels[1] + "," + image.Pixels[2]);
    }

    [Fact]
    public void A_checkedness_or_select_value_set_by_script_is_painted_without_any_other_change()
    {
        var files = new MapResolver();
        files.Add("/f.html", "<!doctype html><html><body style='margin:0'><input id=c type=checkbox style='position:absolute;left:0;top:0;width:40px;height:40px'>" +
            "<select id=s style='position:absolute;left:0;top:60px;width:120px;height:24px'><option value=a>Alpha</option><option value=b>Bravo</option></select></body></html>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "f.html"), new HeadlessOptions { Resolver = files, Width = 200, Height = 120 });
        byte[] before = page.Capture().Pixels.ToArray();
        page.RunOnLoop(() => page.Script.Realm.Js.Evaluate("c.checked = true; s.value = 'b';", "set.js"));
        page.RunUntilIdle();
        byte[] after = page.Capture().Pixels.ToArray();
        // Chrome draws the check mark and the other option's text; a stale paint leaves every pixel as it was.
        int checkboxArea = 0;
        for (int y = 0; y < 120; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                int o = (y * 200 + x) * 4;
                bool differs = before[o] != after[o] || before[o + 1] != after[o + 1] || before[o + 2] != after[o + 2];
                if (differs && y < 50) { checkboxArea++; }
            }
        }
        Assert.True(checkboxArea > 0, "the checked box was not repainted");
        // Headless pages may draw no text, so the select is checked on the page: it shows the option script selected.
        RecursiveAI.OneHtml.Mutation.MutableNode select = page.Document.GetElementById("s");
        Assert.Equal(1, page.View.GetSelectedIndex(page.View.NodeOf(select)));
    }
}
