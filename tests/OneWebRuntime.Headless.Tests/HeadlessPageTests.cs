using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class HeadlessPageTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    [Fact]
    public void A_script_page_loads_and_runs_to_idle()
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body><script>console.log('a'); setTimeout(() => console.log('t'), 50);</script>");
        Assert.Equal("a", Log(page));
        RunResult r = page.RunUntilIdle();
        Assert.Equal(StopReason.Idle, r.Reason);
        Assert.Equal("a,t", Log(page));
        Assert.True(r.ElapsedMilliseconds >= 50);
    }

    [Fact]
    public void Interact_drives_input_as_a_user_task_on_the_loop()
    {
        const string html = "<button id=b style='position:absolute;left:10px;top:10px;width:80px;height:30px'>x</button>" +
            "<script>document.getElementById('b').addEventListener('click', e => console.log('click:' + e.isTrusted + ',' + e.constructor.name + ',' + (e instanceof MouseEvent) + ',' + e.clientX)); document.addEventListener('keydown', e => console.log('key:' + e.key));</script>";
        using HeadlessPage page = Pages.Open(html);
        page.Interact(i => i.ClickAt(20, 20));
        page.Interact(i => i.PressKey("a"));
        Assert.Equal("click:true,PointerEvent,true,20,key:a", Log(page));
        Assert.Same(page.Input, page.Input);
    }

    [Fact]
    public void ArrowRight_steps_a_focused_range_input_plain_and_in_a_shadow_root()
    {
        const string html = "<input id=r type=range min=0 max=100 step=1 value=30 style='position:absolute;left:10px;top:10px;width:200px'>" +
            "<div id=h style='position:absolute;left:10px;top:60px;width:220px;height:30px'></div><script>" +
            "const log = e => console.log(e.type + ':' + e.target.value);" +
            "const r = document.getElementById('r'); r.addEventListener('input', log); r.addEventListener('change', log);" +
            "const root = document.getElementById('h').attachShadow({mode: 'open'});" +
            "root.innerHTML = '<input id=s type=range min=0 max=100 step=1 value=30 style=\\'width:200px\\'>';" +
            "const s = root.getElementById('s'); s.addEventListener('input', log); s.addEventListener('change', log);" +
            "r.focus(); console.log('focus:' + (document.activeElement === r));</script>";
        using HeadlessPage page = Pages.Open(html);
        page.Interact(i => i.PressKey("ArrowRight"));
        Assert.Equal("focus:true,input:31,change:31", Log(page));
        page.Interact(i => i.PressKey("ArrowRight"));
        page.Interact(i => { });
        Assert.Contains("input:32", Log(page));
        page.Interact(i => i.PressKey("Tab"));
        page.Interact(i => i.PressKey("ArrowRight"));
        Assert.EndsWith("input:31,change:31", Log(page));
    }

    [Fact]
    public void A_click_on_a_range_input_sets_its_value_plain_and_in_a_shadow_root()
    {
        const string html = "<input id=r type=range min=0 max=100 step=1 value=30 style='position:absolute;left:10px;top:10px;width:200px;margin:0'>" +
            "<div id=h style='position:absolute;left:10px;top:60px;width:220px;height:30px'></div><script>" +
            "const root = document.getElementById('h').attachShadow({mode: 'open'});" +
            "root.innerHTML = '<input id=s type=range min=0 max=100 step=1 value=30 style=\\'width:200px;margin:0\\'>';" +
            "const log = e => console.log(e.type + ':' + (e.target.id) + ':' + Math.round(e.composedPath()[0].value / 10));" +
            "document.addEventListener('input', log); document.addEventListener('change', log);</script>";
        using HeadlessPage page = Pages.Open(html);
        page.Interact(i => i.ClickAt(110, 20));
        Assert.Equal("input:r:5,change:r:5", Log(page));
        page.Interact(i => i.ClickAt(110, 68));
        Assert.EndsWith("input:h:5", Log(page));
    }

    [Fact]
    public void A_click_on_a_range_input_whose_value_script_set_steps_from_that_value()
    {
        // The shape Material's slider gives its native input: invisible, unstyled, filling a positioned container.
        const string html = "<div id=h style='position:absolute;left:10px;top:60px;width:220px;height:40px'></div><script>" +
            "const root = document.getElementById('h').attachShadow({mode: 'open'});" +
            "root.innerHTML = '<style>:host{display:inline-flex;position:relative}.c{position:relative;width:100%;height:100%}input{opacity:0;position:absolute;box-sizing:border-box;height:100%;width:100%;margin:0;background:transparent;appearance:none;-webkit-appearance:none}::-webkit-slider-runnable-track{-webkit-appearance:none}::-webkit-slider-thumb{-webkit-appearance:none;appearance:none;block-size:20px;inline-size:20px;opacity:0;z-index:2}</style><div class=c><input id=s type=range min=0 max=100 step=1></div>'; root.getElementById('s').value = '30';" +
            "document.addEventListener('input', e => console.log('input:' + Math.round(e.composedPath()[0].value)));</script>";
        using HeadlessPage page = Pages.Open(html);
        page.Interact(i => i.ClickAt(120, 80));
        Assert.Equal("input:50", Log(page));
    }

    [Fact]
    public void During_blur_and_focusout_the_old_element_no_longer_matches_focus_after_a_key_move()
    {
        // Material's text field decides it is focused by asking its input whether it matches :focus when focusin or focusout arrives.
        const string html = "<input id=a style='position:absolute;left:10px;top:10px'><input id=b style='position:absolute;left:10px;top:50px'><script>" +
            "const a = document.getElementById('a'), b = document.getElementById('b');" +
            "for (const t of ['blur', 'focusout']) a.addEventListener(t, () => console.log(t + ':' + a.matches(':focus') + ':' + (document.activeElement === a)));" +
            "a.focus();</script>";
        using HeadlessPage page = Pages.Open(html);
        page.Interact(i => i.PressKey("Tab"));
        Assert.Equal("blur:false:false,focusout:false:false", Log(page));
    }

    [Fact]
    public void During_blur_and_focusout_the_old_element_no_longer_matches_focus_after_a_script_move()
    {
        const string html = "<input id=a><input id=b><script>" +
            "const a = document.getElementById('a'), b = document.getElementById('b');" +
            "for (const t of ['blur', 'focusout']) a.addEventListener(t, () => console.log(t + ':' + a.matches(':focus') + ':' + (document.activeElement === a)));" +
            "a.focus(); setTimeout(() => b.focus(), 0);</script>";
        using HeadlessPage page = Pages.Open(html);
        page.RunUntilIdle();
        Assert.Equal("blur:false:false,focusout:false:false", Log(page));
    }

    [Fact]
    public void Script_focus_after_a_pointer_press_and_after_a_key_follow_the_focus_visible_heuristic()
    {
        const string html = "<button id=a style='position:absolute;left:10px;top:10px;width:80px;height:30px'>a</button><button id=b style='position:absolute;left:10px;top:60px;width:80px;height:30px'>b</button><dialog id=d style='margin:0'><button id=c>c</button></dialog><script>" +
            "const q = id => document.getElementById(id);" +
            "q('a').addEventListener('focus', () => console.log('a focus:' + q('a').matches(':focus-visible')));q('a').addEventListener('click', () => { console.log('a click:' + q('a').matches(':focus-visible') + q('a').matches(':focus')); setTimeout(() => console.log('a later:' + q('a').matches(':focus-visible')), 0); q('b').focus(); console.log('after pointer:' + q('b').matches(':focus-visible')); });" +
            "q('b').addEventListener('keydown', e => { if (e.key === 'x') { q('d').showModal(); console.log('dialog after key:' + document.activeElement.id + ':' + q('c').matches(':focus-visible')); } });</script>";
        using HeadlessPage page = Pages.Open(html);
        page.Interact(i => i.ClickAt(20, 20));
        page.RunUntilIdle(0);
        Assert.Equal("a focus:false,a click:falsetrue,after pointer:false,a later:false", Log(page));
    }

    [Fact]
    public void A_range_created_and_given_a_value_after_the_first_frame_steps_from_that_value_on_click()
    {
        // A component builds its input, sets .value while it is not yet in the tree, then inserts it (as Lit does).
        const string html = "<div id=h style='position:absolute;left:10px;top:60px;width:220px;height:30px'></div><script>" +
            "document.addEventListener('input', e => console.log('input:' + Math.round(e.composedPath()[0].value)));" +
            "requestAnimationFrame(() => requestAnimationFrame(() => { const root = document.getElementById('h').attachShadow({mode: 'open'});" +
            "const r = document.createElement('input'); r.type = 'range'; r.style.cssText = 'width:200px;margin:0'; r.min = '0'; r.max = '100'; r.step = '1'; r.value = '30'; root.append(r); }));</script>";
        using HeadlessPage page = Pages.Open(html);
        for (int i = 0; i < 4; i++)
        {
            page.AdvanceTime(16);
            page.RenderingUpdate();
        }
        page.Interact(i => i.ClickAt(110, 68));
        Assert.Equal("input:50", Log(page));
    }

    [Fact]
    public void Unforgeable_members_of_a_base_interface_are_own_properties_of_derived_instances()
    {
        using HeadlessPage page = Pages.Open("<script>const m = new MouseEvent('y'); console.log([m.isTrusted, Object.getOwnPropertyNames(m).join('|')].join(' ; '))</script>");
        Assert.Equal("false ; isTrusted", Log(page));
    }

    [Fact]
    public void A_runaway_page_ends_on_the_step_budget()
    {
        using HeadlessPage page = Pages.Open("<script>function f(){ Promise.resolve().then(() => setTimeout(f, 0)); } f();</script>", stepBudget: 500);
        RunResult r = page.RunUntilIdle();
        Assert.Equal(StopReason.StepBudget, r.Reason);
    }

    [Fact]
    public void A_chain_of_tasks_that_starts_during_load_does_not_keep_the_page_from_loading()
    {
        // Each message queues the next, so the queue is never empty and the clock, which moves only when it is, never reaches the timer.
        // Loading must still return, and the run that follows must end on the step budget.
        using HeadlessPage page = Pages.Open("<script>const c = new MessageChannel(); c.port1.onmessage = () => c.port2.postMessage(0); c.port2.postMessage(0); setTimeout(() => console.log('timer'), 0);</script>", stepBudget: 500);
        RunResult r = page.RunUntilIdle();
        Assert.Equal(StopReason.StepBudget, r.Reason);
    }

    [Fact]
    public void An_endless_interval_ends_on_the_time_limit()
    {
        using HeadlessPage page = Pages.Open("<script>setInterval(() => {}, 100);</script>");
        RunResult r = page.RunUntilIdle(1000);
        Assert.Equal(StopReason.TimeLimit, r.Reason);
    }

    [Fact]
    public void Load_events_come_in_order()
    {
        var log = new System.Collections.Generic.List<string>();
        const string html = "<script>console.log('script')</script><script defer>console.log('defer')</script>";
        using HeadlessPage page = Pages.Open(html, before: p =>
        {
            RecursiveAI.OneWebRuntime.Dom.Document d = p.DomDocument;
            d.AddEventListener("readystatechange", new Listener(_ => log.Add("rsc:" + d.ReadyState)));
            d.AddEventListener("DOMContentLoaded", new Listener(_ => log.Add("dcl")));
            p.Script.GlobalEventTarget.AddEventListener("load", _ => log.Add("load"));
        });
        Assert.Equal("rsc:Interactive,dcl,rsc:Complete,load", string.Join(",", log));
        // The deferred script ran after the interactive change and before DOMContentLoaded; the console has the order of the scripts.
        Assert.Equal("script,defer", Log(page));
    }

    [Fact]
    public void Animation_frames_run_after_timers_and_microtasks_on_the_clock()
    {
        const string html = "<script>" +
            "requestAnimationFrame(t => console.log('raf'));" +
            "setTimeout(() => console.log('timeout0'), 0);" +
            "setTimeout(() => { console.log('t10'); Promise.resolve().then(() => console.log('m10')); }, 10);" +
            "setTimeout(() => console.log('t30'), 30);" +
            "Promise.resolve().then(() => console.log('micro'));" +
            "</script>";
        using HeadlessPage page = Pages.Open(html);
        page.RunUntilIdle();
        Assert.Equal("micro,timeout0,t10,m10,raf,t30", Log(page));
    }

    [Fact]
    public void A_frame_callback_gets_the_frame_time_and_the_next_frame_is_one_interval_later()
    {
        using HeadlessPage page = Pages.Open("<script>var ts=[];function f(t){ts.push(Math.round(t)); if(ts.length<3) requestAnimationFrame(f);} requestAnimationFrame(f);</script>");
        page.RunUntilIdle();
        page.Script.Realm.Js.Evaluate("console.log(ts.join(','))", "t.js");
        Assert.Equal("17,33,50", Log(page));
    }

    [Fact]
    public void Reftest_wait_holds_until_the_class_is_removed()
    {
        using HeadlessPage page = Pages.Open("<html class=\"reftest-wait\"><body><div id=a>x</div>");
        Assert.True(page.ReftestWaiting);
        // The page's own script would do this from a timer; the test plays that part on the page's loop at 200 ms.
        _ = page.Clock.Schedule(System.TimeSpan.FromMilliseconds(200), () =>
            page.Script.Loop.QueueTask(RecursiveAI.OneWebRuntime.Hosting.TaskSource.DomManipulation,
                () => page.Document.DocumentElement.RemoveAttribute("class")));
        RunResult r = page.RunUntilReftestReady();
        Assert.Equal(StopReason.Condition, r.Reason);
        Assert.False(page.ReftestWaiting);
        Assert.True(page.Clock.MonotonicMilliseconds >= 200);
    }

    [Fact]
    public void A_parser_blocking_script_is_fetched_through_the_resolver()
    {
        var files = new MapResolver().Add("/a.js", "console.log('external')", "text/javascript");
        using HeadlessPage page = Pages.Open(files, "<script src=a.js></script><script>console.log('inline')</script>");
        Assert.Equal("external,inline", Log(page));
    }

    [Fact]
    public async Task Load_waits_for_an_async_script_the_resolver_holds()
    {
        var files = new MapResolver().Add("/a.js", "console.log('async')", "text/javascript");
        TaskCompletionSource gate = files.Hold("/a.js");
        files.Add("/index.html", "<script async src=a.js></script>");
        var loading = System.Threading.Tasks.Task.Run(() => HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, BeforeScripts = p => p.Script.GlobalEventTarget.AddEventListener("load", _ => p.Script.Console.Log("load")) }));
        await Task.Delay(50);
        Assert.False(loading.IsCompleted); // the page waits for the resolver; its clock does not move meanwhile
        gate.SetResult();
        using HeadlessPage page = await loading;
        Assert.Equal("async,load", Log(page));
    }

    [Fact]
    public void A_missing_document_is_an_error()
    {
        var files = new MapResolver();
        Assert.Throws<RecursiveAI.OneWebRuntime.Host.ResourceResolverException>(() =>
            HeadlessPage.Load(new System.Uri(Pages.Root, "nope.html"), new HeadlessOptions { Resolver = files }));
    }
}
