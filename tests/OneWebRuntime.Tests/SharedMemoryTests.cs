using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// An environment that is not cross-origin isolated cannot share memory (HTML §2.7 StructuredSerializeInternal): no way of cloning or
/// sending a value takes a shared buffer, and its globals have no <c>SharedArrayBuffer</c>.
/// </summary>
[Collection("Workers")] // the live worker count is process-wide
public sealed class SharedMemoryTests
{
    // attempt(name, f) logs "name DataCloneError" when f throws that DOMException, and what happened otherwise.
    private const string Attempt = """
        const attempt = (name, f) => {
          try { f(); log(name + ' accepted'); }
          catch (e) { log(name + ' ' + (e instanceof DOMException ? e.name : 'not a DOMException: ' + e)); }
        };
        """;

    // A worker's realm is out of the host's reach from outside; its console call runs on the worker's thread, where the host can put a
    // shared buffer into it.
    private sealed class GiveSharedBuffer : IConsoleSink
    {
        public void Write(ConsoleMessage message)
        {
            JsRealm js = ScriptingContext.Current!.Realm.Js;
            js.DefineData(js.Global, "sab", JsValue.FromObject(js.NewSharedArrayBuffer(8)), JsAttributes.All);
        }
    }

    private sealed class Page
    {
        private readonly ManualSynchronizationContext _sync = new();

        public Page()
        {
            Resolver = new TestResolver();
            Context = new ScriptingContext(
                new WebHost { Resolver = Resolver, Console = new GiveSharedBuffer(), SynchronizationContext = _sync },
                new Uri("https://app.test/index.html"),
                MutableDocument.Parse("<body></body>"));
            JsRealm js = Context.Realm.Js;
            js.DefineData(js.Global, "log", JsValue.FromObject(js.NewFunction("log", 1, (_, a) =>
            {
                Log.Add(js.ToDisplayString(a[0]));
                return JsValue.Undefined;
            })), JsAttributes.Method);

            // The host's own shared buffer: the constructor is not the only way one gets into a realm.
            js.DefineData(js.Global, "sab", JsValue.FromObject(js.NewSharedArrayBuffer(8)), JsAttributes.All);
        }

        public TestResolver Resolver { get; }

        public ScriptingContext Context { get; }

        public List<string> Log { get; } = [];

        public void Script(string source)
        {
            Context.Loop.QueueTask(TaskSource.DomManipulation, () => Context.RunClassicScript(source, "page.js"));
            _sync.RunUntilEmpty();
        }

        public void UntilLog(int count)
        {
            var clock = Stopwatch.StartNew();
            while (Log.Count < count)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "timed out; log: " + string.Join(" | ", Log));
                _sync.RunUntilEmpty();
                Thread.Sleep(2);
            }
        }
    }

    [Theory]
    [InlineData("sab")]
    [InlineData("({ inside: [new Int32Array(sab)] })")]
    [InlineData("new Map([[1, new sab.constructor(8)]])")]
    public void No_way_out_takes_shared_memory(string value)
    {
        var p = new Page();
        p.Resolver.Add("https://app.test/w.js", "");
        p.Script(Attempt + $$"""
            const v = {{value}};
            const w = new Worker('w.js'), s = new SharedWorker('w.js');
            attempt('structuredClone', () => structuredClone(v));
            attempt('window', () => postMessage(v, '*'));
            attempt('port', () => new MessageChannel().port1.postMessage(v));
            attempt('broadcast', () => new BroadcastChannel('c').postMessage(v));
            attempt('worker', () => w.postMessage(v));
            attempt('shared worker', () => s.port.postMessage(v));
            attempt('pushState', () => history.pushState(v, ''));
            attempt('replaceState', () => history.replaceState(v, ''));
            attempt('mark', () => performance.mark('m', { detail: v }));
            const open = indexedDB.open('db');
            open.onupgradeneeded = () => attempt('indexedDB', () => open.result.createObjectStore('s').put(v, 1));
            """);
        p.UntilLog(10);
        string[] ways = ["structuredClone", "window", "port", "broadcast", "worker", "shared worker", "pushState", "replaceState", "mark", "indexedDB"];
        Assert.Equal(ways.Select(w => w + " DataCloneError"), p.Log);
        p.Context.TerminateWorkers();
    }

    [Fact]
    public void A_frame_takes_no_shared_memory_and_has_no_constructor()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Page("/blank", "<p>");
        rig.Start("<iframe id=f src=/blank></iframe>");
        JsRealm js = rig.Main.ActiveContext.Realm.Js;
        js.DefineData(js.Global, "sab", JsValue.FromObject(js.NewSharedArrayBuffer(8)), JsAttributes.All);
        rig.Script("""
            var frame = document.getElementById('f').contentWindow, out = [typeof SharedArrayBuffer, typeof frame.SharedArrayBuffer];
            for (const f of [() => frame.postMessage(sab, '*'), () => frame.structuredClone(sab), () => frame.history.pushState(sab, '')]) {
              try { f(); out.push('accepted'); } catch (e) { out.push(e.name); }
            }
            """);
        Assert.Equal("undefined,undefined,DataCloneError,DataCloneError,DataCloneError", rig.Eval("out.join()"));
    }

    [Fact]
    public void Messages_from_the_host_take_no_shared_memory()
    {
        var p = new Page();
        JsRealm js = p.Context.Realm.Js;
        var buffer = JsValue.FromObject(js.NewSharedArrayBuffer(8));
        var e = Assert.Throws<DomException>(() => p.Context.Enter(() => p.Context.WindowObject.StructuredClone(buffer, null)));
        Assert.Equal("DataCloneError", e.Name);
        e = Assert.Throws<DomException>(() => p.Context.Enter(() => { p.Context.WindowObject.PostMessage(new Dictionary<string, object?> { ["b"] = buffer }, "*", []); return 0; }));
        Assert.Equal("DataCloneError", e.Name);
    }

    [Theory]
    [InlineData("Worker", "")]
    [InlineData("SharedWorker", "onconnect = c => { const port = c.ports[0];")]
    public void A_worker_takes_no_shared_memory_and_has_no_constructor(string kind, string connect)
    {
        var p = new Page();
        bool shared = connect.Length > 0;
        string body = """
            const out = [typeof SharedArrayBuffer];
            console.log('give');
            for (const f of [() => port.postMessage(sab), () => structuredClone({ v: new Uint8Array(sab) }), () => new BroadcastChannel('c').postMessage(sab)]) {
              try { f(); out.push('accepted'); } catch (e) { out.push(e instanceof DOMException ? e.name : 'other'); }
            }
            port.postMessage(out.join());
            """;
        p.Resolver.Add("https://app.test/w.js", shared ? connect + body + "};" : "const port = self;" + body);
        p.Script($"const w = new {kind}('w.js'); (w.port || w).onmessage = e => log(e.data);");
        p.UntilLog(1);
        Assert.Equal(["undefined,DataCloneError,DataCloneError,DataCloneError"], p.Log);
        p.Context.TerminateWorkers();
    }

    [Fact]
    public void An_isolated_world_is_given_no_shared_memory_and_has_no_constructor()
    {
        var p = new Page();
        var world = p.Context.GetOrCreateIsolatedWorld("other");
        var seen = new List<string>();
        world.AddFunction("seen", 1, (_, a) =>
        {
            seen.Add(world.Realm.Js.ToDisplayString(a[0]));
            return JsValue.Undefined;
        });
        p.Context.Enter(() => world.Evaluate("seen(typeof SharedArrayBuffer); addEventListener('x', e => seen(String(e.detail)));"));
        p.Script("dispatchEvent(new CustomEvent('x', { detail: sab }));");
        Assert.Equal(["undefined", "null"], seen);
    }

    [Fact]
    public void Ordinary_buffers_and_views_still_clone_and_transfer()
    {
        var p = new Page();
        p.Script("""
            const a = new Uint8Array([1, 2]), copy = structuredClone({ v: a }).v;
            const moved = structuredClone(a.buffer, { transfer: [a.buffer] });
            const channel = new MessageChannel(), sent = new Int16Array([3]);
            channel.port2.onmessage = e => log(e.data.join());
            channel.port1.postMessage(sent, [sent.buffer]);
            history.pushState(new Uint8Array([4]), '');
            log([copy.join(' '), new Uint8Array(moved).join(' '), a.length, sent.length, history.state.join()].join(';'));
            """);
        p.UntilLog(2);
        Assert.Equal(["1 2;1 2;0;0;4", "3"], p.Log);
    }
}
