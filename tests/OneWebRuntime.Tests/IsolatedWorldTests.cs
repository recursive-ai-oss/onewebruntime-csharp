using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;
using DocumentWorld = RecursiveAI.OneWebRuntime.Hosting.ScriptWorld;

namespace RecursiveAI.OneWebRuntime.Tests;

public class IsolatedWorldTests
{
    private const string Html = "<!doctype html><div id=a style='width:100px;height:20px;color:red' onclick='window.inline=1'>x</div>";

    /// <summary>A laid-out page with one isolated world; both worlds log into <see cref="Log"/>.</summary>
    private sealed class Page
    {
        public Page()
        {
            Env = new LayoutEnv(Html);
            Main = Env.Page.MainWorld;
            World = Env.Page.GetOrCreateIsolatedWorld("utility");
            Define(Main, "main");
            Define(World, "world");
        }

        public LayoutEnv Env { get; }

        public DocumentWorld Main { get; }

        public DocumentWorld World { get; }

        public List<string> Log { get; } = [];

        public void Define(DocumentWorld world, string tag) => world.AddFunction("log", 1, (_, a) =>
        {
            var parts = new List<string>();
            foreach (JsValue v in a)
            {
                parts.Add(world.Realm.Js.ToDisplayString(v));
            }

            Log.Add(tag + ": " + string.Join(' ', parts));
            return JsValue.Undefined;
        });

        public void Run(DocumentWorld world, string source)
        {
            Env.Task(() => world.Evaluate(source));
        }

        public string Eval(DocumentWorld world, string source)
        {
            string result = "";
            Env.Task(() => result = world.Realm.Js.ToDisplayString(world.Evaluate(source)));
            return result;
        }

        public void Frames(int count = 3)
        {
            for (int i = 0; i < count; i++)
            {
                Env.Frame();
            }
        }

        public string Lines() => string.Join('\n', Log);
    }

    private static void Lines(Page page, params string[] expected) => Assert.Equal(string.Join('\n', expected), page.Lines());

    [Fact]
    public void Worlds_share_the_document_and_its_layout()
    {
        var page = new Page();
        page.Run(page.World, "const a = document.querySelector('#a'); a.setAttribute('data-w', '1'); a.append('y')");
        Assert.Equal("1 xy", page.Eval(page.Main, "const e = document.getElementById('a'); e.dataset.w + ' ' + e.textContent"));
        page.Run(page.Main, "document.getElementById('a').style.width = '50px'");
        Assert.Equal(
            "true 50 20 rgb(255, 0, 0) true",
            page.Eval(page.World, "[a instanceof HTMLDivElement, a.getBoundingClientRect().width, a.offsetHeight, getComputedStyle(a).color, document.elementFromPoint(10, 15) === a].join(' ')"));
    }

    [Fact]
    public void Globals_prototypes_and_expandos_are_separate()
    {
        var page = new Page();
        page.Run(page.Main, "window.x = 1; var y = 2; document.getElementById('a').expando = 3; Array.prototype.map = () => 'hijacked'; document.querySelector = () => null; Node.prototype.z = 4");
        Assert.Equal(
            "undefined undefined undefined 2 a undefined true",
            page.Eval(page.World, "[typeof x, typeof y, typeof document.getElementById('a').expando, [2].map(v => v), document.querySelector('#a').id, String(document.body.z), window === globalThis && document.defaultView === window && self === this].map(String).join(' ')"));
        page.Run(page.World, "window.secret = 1; document.getElementById('a').mine = 1; Object.prototype.tampered = 1; Element.prototype.getAttribute = null");
        Assert.Equal(
            "undefined undefined undefined function",
            page.Eval(page.Main, "[typeof secret, typeof document.getElementById('a').mine, typeof ({}).tampered, typeof document.body.getAttribute].join(' ')"));
        Assert.Same(page.World, page.Env.Page.GetOrCreateIsolatedWorld("utility"));
        DocumentWorld second = page.Env.Page.GetOrCreateIsolatedWorld("second");
        Assert.Equal("undefined undefined", page.Eval(second, "typeof secret + ' ' + typeof ({}).tampered"));
        Assert.Equal(2, page.Env.Page.IsolatedWorlds.Count);
    }

    [Fact]
    public void An_event_reaches_listeners_in_both_worlds_with_their_own_objects()
    {
        var page = new Page();
        page.Run(page.World, "document.addEventListener('ping', e => log(e instanceof CustomEvent, e.target instanceof HTMLDivElement, Object.getPrototypeOf(e.detail) === Object.prototype, e.detail.k, e.detail === e.detail))");
        page.Run(page.Main, "document.addEventListener('ping', e => log(e instanceof CustomEvent, Object.getPrototypeOf(e.detail) === Object.prototype, e.detail.k))");
        page.Run(page.Main, "document.getElementById('a').dispatchEvent(new CustomEvent('ping', { bubbles: true, detail: { k: 1 } }))");
        page.Run(page.World, "document.getElementById('a').dispatchEvent(new CustomEvent('ping', { bubbles: true, detail: { k: 2 } }))");
        Lines(page, "world: true true true 1 true", "main: true true 1", "world: true true true 2 true", "main: true true 2");
    }

    [Fact]
    public void A_host_event_runs_microtasks_between_the_listeners_of_two_worlds()
    {
        var page = new Page();
        page.Run(page.Main, "document.getElementById('a').addEventListener('click', () => { Promise.resolve().then(() => log('micro')); log('click') })");
        page.Run(page.World, "document.getElementById('a').addEventListener('click', () => { Promise.resolve().then(() => log('micro')); log('click') })");
        page.Env.Task(() => ((Html.HTMLElement)page.Env.Id("a")).Click());
        Lines(page, "main: click", "main: micro", "world: click", "world: micro");
    }

    [Fact]
    public void Timers_frames_promises_and_observers_work_from_an_isolated_world()
    {
        var page = new Page();
        page.Run(page.World, """
            new MutationObserver(r => log('mutation', r[0] instanceof MutationRecord, r[0].target.id)).observe(document.body, { subtree: true, attributes: true });
            setTimeout(() => log('timeout', this === window), 0);
            setTimeout("log('string timer', typeof Object.prototype, typeof pageOnly)", 0);
            requestAnimationFrame(() => log('frame'));
            (async () => { await null; log('await') })();
            queueMicrotask(() => log('microtask'));
            """);
        page.Run(page.Main, "window.pageOnly = 1; document.getElementById('a').title = 't'");
        page.Frames();
        Lines(page, "world: await", "world: microtask", "world: mutation true a", "world: timeout true", "world: string timer object undefined", "world: frame");
    }

    [Fact]
    public void Each_world_has_its_own_event_handler_attributes()
    {
        var page = new Page();
        page.Run(page.World, "const a = document.getElementById('a'); log(String(a.onclick)); a.onclick = () => log('isolated handler'); window.onresize = () => {}");
        Assert.Equal("function null", page.Eval(page.Main, "const e = document.getElementById('a'); typeof e.onclick + ' ' + String(window.onresize)"));
        page.Run(page.Main, "e.click(); log(window.inline)");
        Lines(page, "world: null", "world: isolated handler", "main: 1");
    }

    [Fact]
    public void Stored_script_values_are_copied_into_the_reading_world()
    {
        var page = new Page();
        page.Run(page.Main, "history.pushState({ a: [1], node: 1 }, '')");
        Assert.Equal("true true true", page.Eval(page.World, "[history.state.a instanceof Array, history.state === history.state, Object.getPrototypeOf(history.state) === Object.prototype].join(' ')"));
        page.Run(page.World, "const c = new MessageChannel(); c.port1.onmessage = e => log(e.data.x instanceof Array); c.port2.postMessage({ x: [1] })");
        page.Run(page.World, "document.addEventListener('ping', e => log(e.detail.node === document.body, e.detail.list instanceof Array))");
        page.Run(page.Main, "document.dispatchEvent(new CustomEvent('ping', { detail: { node: document.body, list: [] } }))");
        page.Run(page.Main, "document.addEventListener('pong', e => log(String(e.detail)))");
        page.Run(page.World, "document.dispatchEvent(new CustomEvent('pong', { detail: () => 1 }))");
        page.Frames();
        Assert.Contains("world: true", page.Log);
        Assert.Contains("world: true true", page.Log);
        Assert.Contains("main: null", page.Log);
    }

    [Fact]
    public void The_page_does_not_see_errors_of_an_isolated_world()
    {
        var page = new Page();
        page.Run(page.Main, "addEventListener('error', () => log('error event')); addEventListener('unhandledrejection', () => log('rejection event'))");
        page.Run(page.World, "setTimeout(() => { throw new Error('boom') }, 0); Promise.reject(new Error('no'))");
        page.Frames();
        Assert.Empty(page.Log);
        Assert.Contains(page.Env.Console.Messages, m => m.Text.Contains("boom", StringComparison.Ordinal));
        Assert.Contains(page.Env.Console.Messages, m => m.Text.Contains("(in promise)", StringComparison.Ordinal));
    }

    [Fact]
    public void An_isolated_world_cannot_define_custom_elements()
    {
        var page = new Page();
        Assert.Equal("null NotSupportedError", page.Eval(page.World, "let n; try { new CustomElementRegistry().define('x-a', class extends HTMLElement {}) } catch (e) { n = e.name } String(customElements) + ' ' + n"));
        Assert.Equal("object", page.Eval(page.Main, "typeof customElements"));
    }

    [Fact]
    public void Each_world_has_its_own_promises_and_modules()
    {
        var page = new Page();
        Assert.Equal("true", page.Eval(page.Main, "String(document.fonts.ready instanceof Promise)"));
        Assert.Equal("true", page.Eval(page.World, "String(document.fonts.ready instanceof Promise)"));
        page.Run(page.World, "fetch('x').catch(e => log(e instanceof TypeError))");
        page.Run(page.Main, "window.p = 1; window.url = 'data:text/javascript,export const o = { p: typeof window.p }'; import(url).then(m => log(m.o.p))");
        page.Env.Host.RunUntilEmpty();
        SpinUntil(page, () => page.Log.Count == 2);
        page.Run(page.World, "import('data:text/javascript,export const o = { p: typeof window.p }').then(m => log(m.o.p, Object.getPrototypeOf(m.o) === Object.prototype))");
        SpinUntil(page, () => page.Log.Count == 3);
        Assert.Contains("world: true", page.Log);
        Assert.Contains("main: number", page.Log);
        Assert.Contains("world: undefined true", page.Log);
    }

    [Fact]
    public async System.Threading.Tasks.Task The_host_calls_awaits_and_holds_objects_in_a_world()
    {
        var page = new Page();
        DocumentWorld world = page.World;
        JsValue function = default, held = default, node = default;
        page.Env.Task(() =>
        {
            function = world.Evaluate("(function (el, n) { return { el, n, self: this } })");
            node = page.Main.Evaluate("document.getElementById('a')");
            held = world.Call(function, node, node, JsValue.FromNumber(2));
        });
        JsValue check = default;
        page.Env.Task(() => check = world.Call(world.Evaluate("(r => r.el instanceof HTMLDivElement && r.self === r.el && r.n === 2)"), JsValue.Undefined, held));
        Assert.True(check.AsBoolean);

        System.Threading.Tasks.Task<JsValue>? pending = null;
        page.Env.Task(() => pending = world.AwaitAsync(world.Evaluate("new Promise(r => setTimeout(() => r(7), 1))")));
        page.Frames();
        Assert.True(pending!.IsCompletedSuccessfully);
        Assert.Equal(7, (await pending).AsNumber);

        page.Env.Task(() =>
        {
            Assert.Same(world.Wrap(page.Env.Id("a")).AsObject, world.Adopt(node).AsObject);
            Assert.NotSame(node.AsObject, world.Adopt(node).AsObject);
            JsValue plain = page.Main.Evaluate("({})");
            Assert.Throws<ArgumentException>(() => world.Adopt(plain));
            Assert.Throws<ArgumentException>(() => world.Call(page.Main.Evaluate("(() => 1)"), JsValue.Undefined));
            Assert.Throws<JsException>(() => world.Evaluate("throw new Error('to the caller')"));
        });
        Assert.Empty(page.Env.Console.Messages);
    }

    [Fact]
    public void A_host_function_exists_in_its_world_only()
    {
        var page = new Page();
        var calls = new List<string>();
        page.World.AddFunction("report", 1, (_, a) =>
        {
            calls.Add(a[0].AsString);
            return JsValue.Undefined;
        });
        page.Run(page.World, "report('payload')");
        Assert.Equal("undefined", page.Eval(page.Main, "typeof report"));
        Assert.Equal(["payload"], calls);
    }

    [Fact]
    public void Worlds_are_collected_with_their_document()
    {
        // Its own thread, so no thread-static "current document" of the run outlives it.
        WeakReference? realm = null;
        var thread = new System.Threading.Thread(() => realm = MakeAndDrop());
        thread.Start();
        thread.Join();
        // The most recently created environment is referenced by the typed proxy seam.
        _ = new Env();
        for (int i = 0; i < 5 && realm!.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(realm!.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference MakeAndDrop()
    {
        var page = new Page();
        page.Run(page.World, "document.getElementById('a').onclick = () => {}; document.addEventListener('x', () => {}); setTimeout(() => {}, 100000)");
        return new WeakReference(page.World.Realm);
    }

    private static void SpinUntil(Page page, Func<bool> done)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            page.Env.Frame();
            System.Threading.Thread.Sleep(1);
        }
    }
}
