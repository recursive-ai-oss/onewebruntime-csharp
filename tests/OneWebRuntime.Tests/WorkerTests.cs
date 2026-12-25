using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Workers;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Dedicated and shared workers on real threads: the page is driven by hand through a manual host context, the workers run on their own
/// threads with the real clock, and the tests wait (bounded) for what crosses between them.
/// </summary>
[Collection("Workers")] // the live worker count is process-wide
public sealed class WorkerTests
{
    private const string PageUrl = "https://app.test/dir/index.html";

    private sealed class Page
    {
        public Page(TimeSpan scriptTimeout = default, IClock? clock = null, RecursiveAI.OneEcma.EngineLimits? limits = null, PreparedScriptCache? scripts = null, bool parseAhead = true)
        {
            Sync = new ManualSynchronizationContext();
            Resolver = new TestResolver();
            Console = new RecordingConsole();
            Host = new WebHost { Resolver = Resolver, Console = Console, SynchronizationContext = Sync, ScriptTimeout = scriptTimeout, Clock = clock ?? SystemClock.Instance, ScriptLimits = limits, PreparedScripts = parseAhead ? scripts ?? new PreparedScriptCache() : null };
            Context = new ScriptingContext(Host, new Uri(PageUrl));
            JsRealm js = Context.Realm.Js;
            js.DefineData(js.Global, "log", JsValue.FromObject(js.NewFunction("log", 1, (_, a) =>
            {
                var parts = new List<string>();
                foreach (JsValue v in a)
                {
                    parts.Add(js.ToDisplayString(v));
                }

                lock (Log)
                {
                    Log.Add(string.Join(' ', parts));
                }

                return JsValue.Undefined;
            })), JsAttributes.Method);
        }

        public ManualSynchronizationContext Sync { get; }

        public TestResolver Resolver { get; }

        public RecordingConsole Console { get; }

        public WebHost Host { get; }

        public ScriptingContext Context { get; }

        public List<string> Log { get; } = [];

        public string[] Lines
        {
            get
            {
                lock (Log)
                {
                    return [.. Log];
                }
            }
        }

        public Page Worker(string path, string source)
        {
            Resolver.Add("https://app.test/dir/" + path, source);
            return this;
        }

        /// <summary>Runs the page script as a task and the loop until it is quiet.</summary>
        public void Script(string source)
        {
            Context.Loop.QueueTask(TaskSource.DomManipulation, () => Context.RunClassicScript(source, "page.js"));
            Sync.RunUntilEmpty();
        }

        /// <summary>Pumps the page's loop until <paramref name="done"/> holds; fails after a bound.</summary>
        public void Until(Func<bool> done, int seconds = 15)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(seconds), "timed out; log: " + string.Join(" | ", Lines) + "; console: " + string.Join(" | ", Console.Messages.Select(m => m.Text)));
                Sync.RunUntilEmpty();
                Thread.Sleep(2);
            }
        }

        public void UntilLog(int count, int seconds = 15) => Until(() => Lines.Length >= count, seconds);
    }

    // Posts to whoever asks what the worker's own code made of the URL it was sent.
    private const string BlobReader = """
        self.reader = true;
        const make = text => URL.createObjectURL(new Blob([text], { type: 'text/javascript' }));
        const serve = async (data, port) => {
          const url = data.url ?? make("self.got = 'own'");
          if (data.revoke) URL.revokeObjectURL(url);
          const outcome = async run => { try { return await run(); } catch (e) { return e.name; } };
          const xhr = async => new Promise((done, fail) => {
            const x = new XMLHttpRequest(); x.open('GET', url, async);
            x.onload = () => done(x.responseText); x.onerror = () => fail(new DOMException('', 'NetworkError'));
            x.send(); if (!async) done(x.responseText);
          });
          const nested = () => new Promise(done => { const w = new Worker(url); w.onmessage = e => done(e.data); w.onerror = () => done('error'); });
          port.postMessage({
            imported: await outcome(() => { self.got = 'nothing'; importScripts(url); return self.got; }),
            fetched: await outcome(async () => { const r = await fetch(url); return await r.text() ? 'read' : 'empty'; }),
            xhr: await outcome(async () => await xhr(true) ? 'read' : 'empty'),
            syncXhr: await outcome(async () => await xhr(false) ? 'read' : 'empty'),
            nested: data.worker ? await nested() : '-',
            url: make("self.got = 'from a worker'"),
          });
        };
        if (self.SharedWorkerGlobalScope) onconnect = c => { const port = c.ports[0]; port.onmessage = e => serve(e.data, port); };
        else onmessage = e => serve(e.data, self);
        """;

    private static string Ask(bool shared, string name, string message) =>
        (shared ? $"var {name} = new SharedWorker('r.js', '{name}').port;" : $"var {name} = new Worker('r.js');")
        + $"{name}.onmessage = e => {{ const d = e.data; self.{name}url = d.url; log([d.imported, d.fetched, d.xhr, d.syncXhr, d.nested].join()); }}; {name}.postMessage({message});";

    private const string PageBlob = "URL.createObjectURL(new Blob([\"self.got = 'from the page'; if (!self.reader && self.postMessage) postMessage('nested ran')\"], { type: 'text/javascript' }))";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_worker_reads_blob_URLs_of_its_origin_whoever_made_them(bool shared)
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("r.js", BlobReader);
        // A shared worker makes no workers here.
        string worker = shared ? "false" : "true";
        string nested = shared ? "-" : "nested ran";
        p.Script("var blob = " + PageBlob + ";" + Ask(shared, "a", $"{{ url: blob, worker: {worker} }}"));
        p.UntilLog(1);
        p.Script(Ask(shared, "b", "{ url: self.aurl }"));
        p.UntilLog(2);
        p.Script(Ask(shared, "c", "{}"));
        p.UntilLog(3);
        p.Script(Ask(shared, "d", $"{{ url: blob, revoke: true, worker: {worker} }}"));
        p.UntilLog(4);
        Assert.Equal(
            [
                "from the page,read,read,read," + nested,
                "from a worker,read,read,read,-",
                "own,read,read,read,-",
                "NetworkError,TypeError,NetworkError,NetworkError," + (shared ? "-" : "error"),
            ],
            p.Lines);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_worker_does_not_read_blob_URLs_of_another_origin(bool shared)
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("r.js", BlobReader);
        var other = new ScriptingContext(p.Host, new Uri("https://other.test/"));
        var made = "";
        other.Loop.QueueTask(TaskSource.DomManipulation, () =>
            made = other.Realm.Js.ToDisplayString(other.Realm.Js.Evaluate(PageBlob)));
        p.Sync.RunUntilEmpty();
        Assert.StartsWith("blob:https://other.test/", made, StringComparison.Ordinal);
        p.Script(Ask(shared, "a", $"{{ url: '{made}' }}"));
        p.UntilLog(1);
        Assert.Equal(["NetworkError,TypeError,NetworkError,NetworkError,-"], p.Lines);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
        GC.KeepAlive(other);
    }

    [Theory]
    [InlineData(false, "script-src 'self'", "NetworkError,read,read,read,error")]
    [InlineData(false, "script-src 'self'; worker-src blob:", "NetworkError,read,read,read,nested")]
    [InlineData(true, "script-src 'self'", "NetworkError,read,read,read,-")]
    [InlineData(false, "script-src 'self' blob:", "from the page,read,read,read,nested")]
    [InlineData(true, "script-src 'self' blob:", "from the page,read,read,read,-")]
    [InlineData(false, "worker-src 'self'", "from the page,read,read,read,error")]
    [InlineData(false, "connect-src 'self'", "from the page,TypeError,NetworkError,NetworkError,nested")]
    [InlineData(false, "default-src 'self'", "NetworkError,TypeError,NetworkError,NetworkError,error")]
    public void A_workers_policy_decides_what_it_does_with_a_blob_URL(bool shared, string policy, string expected)
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("r.js", BlobReader);
        p.Resolver.Headers("https://app.test/dir/r.js", new("Content-Security-Policy", policy));
        p.Script("var blob = " + PageBlob + ";" + Ask(shared, "a", $"{{ url: blob, worker: {(shared ? "false" : "true")} }}"));
        p.UntilLog(1);
        Assert.Equal(expected.Replace("nested", "nested ran", StringComparison.Ordinal), p.Lines[0]);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_workers_policy_reports_a_refused_blob_import_once()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("v.js", """
            const seen = [];
            addEventListener('securitypolicyviolation', e => seen.push(e.violatedDirective + ' ' + e.blockedURI));
            try { importScripts(URL.createObjectURL(new Blob([''], { type: 'text/javascript' }))); } catch (e) { seen.push(e.name); }
            setTimeout(() => postMessage(seen.join()), 20);
            """);
        p.Resolver.Headers("https://app.test/dir/v.js", new("Content-Security-Policy", "script-src 'self'"));
        p.Script("new Worker('v.js').onmessage = e => log(e.data);");
        p.UntilLog(1);
        Assert.Equal("NetworkError,script-src-elem blob", p.Lines[0]);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_workers_script_and_its_imports_are_parsed_once_however_many_workers_run_them()
    {
        int baseline = WorkerAgent.LiveCount;
        var cache = new PreparedScriptCache();
        const string Lib = "self.lib = 'lib';";
        // As a page that has loaded the library already would have left it.
        cache.Prepare("https://app.test/dir/lib.js", Lib);
        Assert.NotNull(cache.Load("https://app.test/dir/lib.js", Lib, isModule: false).Value);
        var p = new Page(scripts: cache)
            .Worker("lib.js", Lib)
            .Worker("w.js", "importScripts('lib.js'); postMessage(lib);")
            .Worker("s.js", "importScripts('lib.js'); onconnect = e => e.ports[0].postMessage(lib);");
        p.Script("for (let i = 0; i < 2; i++) new Worker('w.js').onmessage = e => log(e.data); new SharedWorker('s.js').port.onmessage = e => log(e.data);");
        p.UntilLog(3);
        Assert.Equal(["lib", "lib", "lib"], p.Lines);
        Assert.Equal(3, cache.Parses);
        Assert.Equal(3, cache.Count);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_blob_workers_script_is_not_kept_and_what_it_imports_is()
    {
        int baseline = WorkerAgent.LiveCount;
        var cache = new PreparedScriptCache();
        var p = new Page(scripts: cache).Worker("lib.js", "self.lib = 'lib';");
        p.Script("""
            const text = "importScripts('https://app.test/dir/lib.js'); postMessage(lib);";
            new Worker(URL.createObjectURL(new Blob([text], { type: 'text/javascript' }))).onmessage = e => log(e.data);
            """);
        p.UntilLog(1);
        Assert.Equal(["lib"], p.Lines);
        Assert.Equal(2, cache.Parses);
        Assert.Equal(1, cache.Count);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Syntax_errors_in_a_workers_script_and_in_an_import_are_reported_where_they_were(bool parseAhead)
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page(parseAhead: parseAhead)
            .Worker("bad.js", "let = ;")
            .Worker("badlib.js", "self.ran = true;\nlet = ;")
            .Worker("w.js", "try { importScripts('badlib.js'); } catch (e) { postMessage(e.name + ' ' + (self.ran === true) + ' ' + e.stack.includes('badlib.js')); }")
            .Worker("ok.js", "importScripts('lib.js');")
            .Worker("lib.js", "postMessage(new Error().stack.split('\\n')[1].trim());");
        // Twice each: the second run finds what the first one left.
        for (int run = 1; run <= 2; run++)
        {
            p.Script("new Worker('bad.js').onerror = e => log('bad', e.type, e instanceof ErrorEvent);");
            p.UntilLog(run * 3 - 2);
            p.Script("new Worker('w.js').onmessage = e => log(e.data);");
            p.UntilLog(run * 3 - 1);
            p.Script("new Worker('ok.js').onmessage = e => log(e.data);");
            p.UntilLog(run * 3);
        }

        Assert.Equal(p.Lines[..3], p.Lines[3..]);
        Assert.Equal("bad error false", p.Lines[0]);
        Assert.Equal("SyntaxError false ", p.Lines[1][..18]);
        Assert.Contains("https://app.test/dir/lib.js:1:", p.Lines[2], StringComparison.Ordinal);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_worker_recurses_through_native_callbacks_to_the_hosts_depth_and_endless_recursion_ends_only_that_script()
    {
        var limits = new RecursiveAI.OneEcma.EngineLimits { Fuel = 1L << 62, MaxAllocatedBytes = 1L << 62, MaxNativeDepth = 1000 };
        var p = new Page(limits: limits)
            .Worker("w.js", """
                let depth = 0;
                const walk = n => { depth++; return n ? [n - 1].map(walk)[0] + 1 : 0; };
                const target = new EventTarget();
                const endless = {
                  map: () => { const f = () => [0].map(f); f(); },
                  getter: () => { const o = { get x() { return o.x; } }; o.x; },
                  toJSON: () => { const o = { toJSON() { return JSON.stringify(o); } }; JSON.stringify(o); },
                  event: () => { target.addEventListener('x', () => target.dispatchEvent(new Event('x'))); target.dispatchEvent(new Event('x')); },
                };
                onmessage = e => { if (e.data === 'walk') postMessage(walk(900)); else { setTimeout(() => postMessage(e.data + ' ended')); endless[e.data](); postMessage('returned'); } };
                """);
        p.Script("var w = new Worker('w.js'); w.onmessage = e => log(e.data); w.postMessage('walk');");
        p.UntilLog(1);
        foreach (string way in (string[])["map", "getter", "toJSON", "event"])
        {
            int before = p.Lines.Length;
            p.Script($"w.postMessage('{way}')");
            p.Until(() => p.Lines.Contains(way + " ended"));
            Assert.True(p.Lines.Length > before);
        }

        p.Script("w.postMessage('walk')");
        p.Until(() => p.Lines.Count(l => l == "900") == 2);
        p.Context.TerminateWorkers();
    }

    [Fact]
    public void A_thrown_value_that_cannot_be_converted_to_a_string_is_still_the_one_reported()
    {
        var p = new Page();
        p.Script("""
            var thrown = { toString() { throw new Error('no'); } };
            addEventListener('error', e => { log(e.error === thrown, e.message); e.preventDefault(); });
            reportError(thrown);
            log('after');
            """);
        Assert.Equal(["true Uncaught exception", "after"], p.Lines);
        var reason = p.Context.Engine.Evaluate("({ get stack() { throw new Error('no'); } })");
        Assert.Same(reason.AsObject, Assert.IsType<JsRejectedException>(TaskPromiseBridge.ToDotNetException(p.Context.Realm.Js, reason)).Reason.AsObject);
    }

    private static void UntilWorkersGone(int baseline, int seconds = 15)
    {
        var clock = Stopwatch.StartNew();
        while (WorkerAgent.LiveCount > baseline)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(seconds), "worker threads still alive: " + (WorkerAgent.LiveCount - baseline));
            Thread.Sleep(5);
        }
    }

    [Fact]
    public void A_worker_time_origin_is_when_its_scope_was_set_up()
    {
        int baseline = WorkerAgent.LiveCount;
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var p = new Page(clock: clock).Worker("origin.js", """
            postMessage('ready');
            onmessage = e => postMessage({ now: performance.now(), origin: performance.timeOrigin, stamp: new Event('x').timeStamp });
            """);
        p.Script("const w = new Worker('origin.js'); w.onmessage = e => { if (e.data === 'ready') { log('ready'); } else { log(JSON.stringify(e.data)); w.terminate(); } }; globalThis.w = w;");
        p.UntilLog(1);
        clock.Advance(TimeSpan.FromMilliseconds(75)); // the worker has not read performance yet
        p.Script("w.postMessage(1);");
        p.UntilLog(2);
        Assert.Equal("{\"now\":75,\"origin\":" + new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() + ",\"stamp\":75}", p.Lines[1]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_dedicated_worker_echoes_a_cloned_message_and_knows_its_scope()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("echo.js", """
            onmessage = e => postMessage({ echo: e.data, scope: self.constructor.name, same: self === globalThis, name: self.name, href: location.href, doc: typeof document, win: typeof window });
            """);
        p.Script("const w = new Worker('echo.js', { name: 'n1' }); w.onmessage = e => { log(JSON.stringify(e.data)); w.terminate(); }; w.postMessage({ a: [1, 2, { b: 'c' }] });");
        p.UntilLog(1);
        Assert.Equal("{\"echo\":{\"a\":[1,2,{\"b\":\"c\"}]},\"scope\":\"DedicatedWorkerGlobalScope\",\"same\":true,\"name\":\"n1\",\"href\":\"https://app.test/dir/echo.js\",\"doc\":\"undefined\",\"win\":\"undefined\"}", p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_worker_global_has_only_worker_exposed_interfaces()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("expo.js", """
            const names = ['Worker', 'MessageChannel', 'MessagePort', 'BroadcastChannel', 'Event', 'EventTarget', 'ErrorEvent', 'MessageEvent', 'URL', 'TextEncoder', 'Blob',
                           'WorkerGlobalScope', 'DedicatedWorkerGlobalScope', 'WorkerLocation', 'WorkerNavigator', 'DOMException', 'Headers', 'Request', 'Response',
                           'Window', 'Document', 'HTMLElement', 'Element', 'Node', 'SharedWorkerGlobalScope', 'XMLHttpRequest', 'CSSStyleSheet', 'MutationObserver',
                           'SharedWorker', 'OffscreenCanvas'];
            postMessage(names.map(n => n + ':' + typeof self[n]).join(','));
            """);
        p.Script("const w = new Worker('expo.js'); w.onmessage = e => { log(e.data); w.terminate(); };");
        p.UntilLog(1);
        string[] entries = p.Lines[0].Split(',');
        string Type(string name) => Array.Find(entries, e => e.StartsWith(name + ":", StringComparison.Ordinal))!.Split(':')[1];
        foreach (string present in new[] { "Worker", "MessageChannel", "MessagePort", "BroadcastChannel", "Event", "EventTarget", "ErrorEvent", "MessageEvent", "URL", "TextEncoder", "Blob", "WorkerGlobalScope", "DedicatedWorkerGlobalScope", "WorkerLocation", "WorkerNavigator", "DOMException", "Headers", "Request", "Response", "XMLHttpRequest", "OffscreenCanvas" })
        {
            Assert.True(Type(present) == "function", present + " should be exposed to a dedicated worker, was " + Type(present));
        }

        foreach (string absent in new[] { "Window", "Document", "HTMLElement", "Element", "Node", "SharedWorkerGlobalScope", "SharedWorker", "CSSStyleSheet", "MutationObserver" })
        {
            Assert.True(Type(absent) == "undefined", absent + " should not be exposed to a dedicated worker, was " + Type(absent));
        }

        UntilWorkersGone(baseline);
    }

    [Fact]
    public void Timers_microtasks_and_base64_run_on_the_workers_own_loop()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("loop.js", """
            const order = [];
            setTimeout(() => { order.push('timeout'); postMessage(order.join() + '|' + btoa('hi') + '|' + atob('aGk=')); }, 5);
            queueMicrotask(() => order.push('micro'));
            Promise.resolve().then(() => order.push('promise'));
            order.push('sync');
            """);
        p.Script("const w = new Worker('loop.js'); w.onmessage = e => { log(e.data); w.terminate(); };");
        p.UntilLog(1);
        Assert.Equal("sync,micro,promise,timeout|aGk=|hi", p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void ImportScripts_runs_scripts_in_order_relative_to_the_worker_url_and_fails_with_a_network_error()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page()
            .Worker("main.js", """
                var seen = [];
                importScripts('lib/a.js', 'lib/b.js');
                var err;
                try { importScripts('lib/missing.js'); } catch (e) { err = e.name; }
                var typed;
                try { importScripts('lib/a.txt'); } catch (e) { typed = e.name; }
                var bad;
                try { importScripts('http://['); } catch (e) { bad = e.name; }
                postMessage(seen.join() + '|' + err + '|' + typed + '|' + bad);
                """)
            .Worker("lib/a.js", "seen.push('a:' + location.pathname);")
            .Worker("lib/b.js", "seen.push('b');");
        p.Resolver.Add("https://app.test/dir/lib/a.txt", "seen.push('text')", "text/plain");
        p.Script("const w = new Worker('main.js'); w.onmessage = e => { log(e.data); w.terminate(); };");
        p.UntilLog(1);
        Assert.Equal("a:/dir/lib/a.js,b|NetworkError|NetworkError|SyntaxError".Replace("a:/dir/lib/a.js", "a:/dir/main.js"), p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void An_uncaught_error_in_a_worker_fires_error_at_the_Worker_object_and_a_cancelling_handler_inside_stops_it()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page()
            .Worker("boom.js", "throw new Error('kaboom');")
            .Worker("quiet.js", "addEventListener('error', e => { e.preventDefault(); postMessage('handled:' + e.message); }); throw new Error('quiet');");
        p.Script("""
            const w = new Worker('boom.js');
            w.onerror = e => { log(e.constructor.name + ' ' + e.message + ' ' + e.filename + ' ' + (e.lineno > 0)); w.terminate(); };
            const q = new Worker('quiet.js');
            q.onerror = e => log('unexpected error event');
            q.onmessage = e => log(e.data);
            """);
        p.UntilLog(2);
        Assert.Contains("ErrorEvent Error: kaboom https://app.test/dir/boom.js true", p.Lines);
        Assert.Contains("handled:Error: quiet", p.Lines);
        Assert.DoesNotContain("unexpected error event", p.Lines);
        p.Script("");
        UntilWorkersGone(baseline + 1);
    }

    [Fact]
    public void A_script_that_cannot_be_fetched_fires_a_plain_error_event()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page();
        p.Script("const w = new Worker('nope.js'); w.onerror = e => log('error ' + e.constructor.name);");
        p.UntilLog(1);
        Assert.Equal("error Event", p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_cross_origin_script_is_a_network_error_and_a_bad_url_throws_SyntaxError()
    {
        var p = new Page();
        p.Resolver.Add("https://other.test/w.js", "postMessage('hi')");
        p.Script("""
            const w = new Worker('https://other.test/w.js'); w.onerror = e => log('error'); w.onmessage = e => log('message');
            try { new Worker('http://['); } catch (e) { log(e.name); }
            """);
        p.UntilLog(2);
        Assert.Equal(["SyntaxError", "error"], p.Lines);
        Assert.DoesNotContain("https://other.test/w.js", p.Resolver.Requests);
    }

    [Fact]
    public void Terminate_stops_a_worker_that_never_returns_promptly()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("spin.js", "postMessage('started'); while (true) {}");
        p.Script("globalThis.w = new Worker('spin.js'); w.onmessage = e => log(e.data);");
        p.UntilLog(1);
        var clock = Stopwatch.StartNew();
        p.Script("w.terminate();");
        UntilWorkersGone(baseline, 10);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), "terminate took " + clock.Elapsed);
        Assert.DoesNotContain(p.Console.Messages, m => m.Text.Contains("Script stopped", StringComparison.Ordinal));
    }

    [Fact]
    public void Close_ends_the_worker_after_the_current_task_and_drops_what_was_queued()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("closer.js", "setTimeout(() => postMessage('late'), 10); postMessage('before'); close(); postMessage('after-close-same-task');");
        p.Script("const w = new Worker('closer.js'); w.onmessage = e => log(e.data);");
        UntilWorkersGone(baseline);
        p.Until(() => p.Lines.Length >= 2);
        Thread.Sleep(60);
        p.Sync.RunUntilEmpty();
        Assert.Equal(["before", "after-close-same-task"], p.Lines);
    }

    [Fact]
    public void An_ArrayBuffer_in_the_transfer_list_moves_and_a_MessagePort_reaches_the_worker()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("xfer.js", """
            onmessage = e => {
              if (e.data instanceof ArrayBuffer) { postMessage({ len: e.data.byteLength, first: new Uint8Array(e.data)[0] }); return; }
              const port = e.ports[0];
              port.onmessage = m => { port.postMessage('pong:' + m.data); };
            };
            """);
        p.Script("""
            const w = new Worker('xfer.js');
            w.onmessage = e => { log(JSON.stringify(e.data)); };
            const buf = new Uint8Array([7, 8, 9]).buffer;
            w.postMessage(buf, [buf]);
            log('detached ' + buf.byteLength);
            const ch = new MessageChannel();
            ch.port1.onmessage = e => { log(e.data); w.terminate(); };
            w.postMessage('port', [ch.port2]);
            ch.port1.postMessage('ping');
            """);
        p.UntilLog(3);
        Assert.Equal("detached 0", p.Lines[0]);
        Assert.Contains("{\"len\":3,\"first\":7}", p.Lines);
        Assert.Contains("pong:ping", p.Lines);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_message_that_cannot_be_cloned_throws_DataCloneError_in_the_sender()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("idle.js", "onmessage = e => postMessage('got');");
        p.Script("const w = new Worker('idle.js'); try { w.postMessage(() => 1); } catch (e) { log(e.name); } w.terminate();");
        Assert.Equal(["DataCloneError"], p.Lines);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void ImportScripts_loads_another_origins_script_and_an_uncaught_DOMException_is_named()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("main.js", "importScripts('https://cdn.test/a.js'); postMessage(seen); throw new DOMException('gone', 'NetworkError');");
        p.Resolver.Add("https://cdn.test/a.js", "var seen = 'a';", "text/javascript");
        p.Script("const w = new Worker('main.js'); w.onmessage = e => log(e.data); w.onerror = e => { e.preventDefault(); log(e.message); w.terminate(); };");
        p.UntilLog(2);
        Assert.Equal(["a", "NetworkError: gone"], p.Lines);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_module_worker_imports_modules_through_the_resolver_and_has_no_importScripts()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page()
            .Worker("mod.js", "import { twice } from './util.js'; let r; try { importScripts('x.js'); } catch (e) { r = e.name; } postMessage(twice(21) + ':' + r + ':' + import.meta.url);")
            .Worker("util.js", "export const twice = n => n * 2;");
        p.Script("const w = new Worker('mod.js', { type: 'module' }); w.onmessage = e => { log(e.data); w.terminate(); };");
        p.UntilLog(1);
        Assert.Equal("42:TypeError:https://app.test/dir/mod.js", p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_module_worker_whose_import_is_missing_fires_error_at_the_Worker()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("badmod.js", "import './gone.js';");
        p.Script("const w = new Worker('badmod.js', { type: 'module' }); w.onerror = e => log('error ' + e.constructor.name);");
        p.UntilLog(1);
        Assert.Equal("error Event", p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_blob_URL_worker_runs_the_blobs_text()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page();
        p.Script("const url = URL.createObjectURL(new Blob(['postMessage(\"from blob \" + (typeof importScripts))'], { type: 'text/javascript' })); const w = new Worker(url); w.onmessage = e => { log(e.data); w.terminate(); };");
        p.UntilLog(1);
        Assert.Equal("from blob function", p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_nested_worker_talks_to_its_parent_worker()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page()
            .Worker("outer.js", "const inner = new Worker('inner.js'); inner.onmessage = e => { postMessage('outer got ' + e.data); inner.terminate(); };")
            .Worker("inner.js", "postMessage('hello from inner');");
        p.Script("const w = new Worker('outer.js'); w.onmessage = e => { log(e.data); w.terminate(); };");
        p.UntilLog(1);
        Assert.Equal("outer got hello from inner", p.Lines[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void Two_pages_share_one_SharedWorker_by_URL_and_name_and_each_gets_a_connect()
    {
        int baseline = WorkerAgent.LiveCount;
        var host = new WebHost { Resolver = new TestResolver().Add("https://app.test/dir/shared.js", """
            let count = 0;
            onconnect = e => {
              const port = e.ports[0];
              const id = ++count;
              port.onmessage = m => port.postMessage('client ' + id + ' said ' + m.data + ' in ' + self.name + ' ' + (self.constructor.name));
              port.postMessage('connected ' + id);
            };
            """), Console = new RecordingConsole(), SynchronizationContext = new ManualSynchronizationContext() };
        var syncA = (ManualSynchronizationContext)host.SynchronizationContext!;
        var a = new ScriptingContext(host, new Uri(PageUrl));
        var syncB = new ManualSynchronizationContext();
        var hostB = new WebHost { Resolver = host.Resolver, Console = host.Console, Storage = host.Storage, SynchronizationContext = syncB };
        var b = new ScriptingContext(hostB, new Uri("https://app.test/other/page.html"));
        var logA = new List<string>();
        var logB = new List<string>();
        Hook(a, logA);
        Hook(b, logB);
        Run(a, syncA, "const w = new SharedWorker('/dir/shared.js', 'team'); w.port.onmessage = e => log(e.data); w.port.postMessage('a');");
        Until(() => logA.Count >= 2, syncA, syncB);
        // The second page connects to the running worker (the first has the same host storage, so they are one sharing domain).
        Run(b, syncB, "const w = new SharedWorker('/dir/shared.js', 'team'); w.port.onmessage = e => log(e.data); w.port.postMessage('b');");
        Until(() => logB.Count >= 2, syncA, syncB);
        Assert.Equal(["client 1 said a in team SharedWorkerGlobalScope", "connected 1"], logA.Order());
        Assert.Equal(["client 2 said b in team SharedWorkerGlobalScope", "connected 2"], logB.Order());
        Assert.Equal(1, WorkerAgent.LiveCount - baseline);
        Run(a, syncA, "w.port.close();");

        static void Hook(ScriptingContext c, List<string> log)
        {
            JsRealm js = c.Realm.Js;
            js.DefineData(js.Global, "log", JsValue.FromObject(js.NewFunction("log", 1, (_, a) =>
            {
                lock (log)
                {
                    log.Add(js.ToDisplayString(a[0]));
                }

                return JsValue.Undefined;
            })), JsAttributes.Method);
        }

        static void Run(ScriptingContext c, ManualSynchronizationContext sync, string source)
        {
            c.Loop.QueueTask(TaskSource.DomManipulation, () => c.RunClassicScript(source, "page.js"));
            sync.RunUntilEmpty();
        }

        static void Until(Func<bool> done, ManualSynchronizationContext one, ManualSynchronizationContext two)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "timed out");
                one.RunUntilEmpty();
                two.RunUntilEmpty();
                Thread.Sleep(2);
            }
        }
    }

    [Fact]
    public void A_BroadcastChannel_reaches_a_worker_and_back()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("bc.js", "const c = new BroadcastChannel('room'); c.onmessage = e => { c.postMessage('worker heard ' + e.data); }; postMessage('ready');");
        p.Script("""
            globalThis.c = new BroadcastChannel('room');
            c.onmessage = e => { log(e.data); w.terminate(); };
            globalThis.w = new Worker('bc.js');
            w.onmessage = e => c.postMessage('hello');
            """);
        p.UntilLog(1);
        Assert.Equal("worker heard hello", p.Lines[0]);
        p.Script("c.close();");
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void Fifty_workers_can_be_created_and_terminated_without_leaving_threads_or_memory_behind()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("tiny.js", "onmessage = e => postMessage(e.data + 1);");
        p.Script("""
            globalThis.round = () => {
              let done = 0, total = 0;
              for (let i = 0; i < 25; i++) {
                const w = new Worker('tiny.js');
                w.onmessage = e => { total += e.data; w.terminate(); if (++done === 25) log('round ' + total); };
                w.postMessage(i);
              }
            };
            round();
            """);
        p.UntilLog(1, 60);
        UntilWorkersGone(baseline, 30);
        // A leak is a worker realm that stays reachable after terminate(), so count the realms that survive a full collection instead of bytes:
        // the managed heap also holds whatever other tests of the process allocate meanwhile, and how much a runtime keeps around on another OS.
        // A retained worker keeps its whole realm (about a megabyte), so a bound of a few realms is far below what 100 retained workers show.
        const int rounds = 4;
        for (int r = 1; r <= rounds; r++)
        {
            p.Script("round();");
            p.UntilLog(r + 1, 60);
            UntilWorkersGone(baseline, 30);
        }

        Assert.Equal(Enumerable.Repeat("round 325", rounds + 1).ToArray(), p.Lines);
        Assert.Equal(baseline, WorkerAgent.LiveCount);
        int reachable = int.MaxValue;
        for (int i = 0; i < 10 && reachable > 5; i++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            reachable = WorkerAgent.ReachableRealmCount;
            Thread.Sleep(20);
        }

        Assert.True(reachable <= 5, reachable + " of the 125 worker realms are still reachable after terminate()");
    }

    [Fact]
    public void The_C_sharp_API_creates_a_worker_posts_and_receives_messages()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("cs.js", "onmessage = e => postMessage('sum=' + (e.data.a + e.data.b));");
        var received = new List<object?>();
        Worker? worker = null;
        p.Context.Loop.QueueTask(TaskSource.Miscellaneous, () =>
        {
            using IDisposable scope = p.Context.MakeCurrent();
            worker = new Worker("cs.js");
            worker.Message += e => received.Add(((MessageEvent)e).Data);
            worker.PostMessage(new Dictionary<string, object?> { ["a"] = 40.0, ["b"] = 2.0 });
        });
        p.Until(() => received.Count == 1);
        // A string is a string on the C# side; a script object would arrive as a script value of the page's realm.
        Assert.Equal("sum=42", received[0]);
        p.Context.Loop.QueueTask(TaskSource.Miscellaneous, () => worker!.Terminate());
        p.Sync.RunUntilEmpty();
        UntilWorkersGone(baseline);
    }

    [Fact]
    public async Task An_embedded_asset_says_how_long_it_is()
    {
        using var zip = new System.IO.MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string text) in new[] { ("_npm/importmap.json", "{}"), ("_npm/ding.wav", "12345") })
            {
                using var writer = new System.IO.StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        zip.Position = 0;
        using var assets = RecursiveAI.OneWebRuntime.Assets.EmbeddedAssetArchive.FromStream(zip);
        using ResourceResponse response = await new EmbeddedAssetResolver(assets).FetchAsync(
            new ResourceRequest(new Uri("https://assets.test/_npm/ding.wav"), ResourceKind.Media), TestContext.Current.CancellationToken);
        Assert.Contains(new KeyValuePair<string, string>("Content-Length", "5"), response.Headers);
    }

    [Fact]
    public void A_worker_script_can_come_from_the_hosts_own_assets()
    {
        int baseline = WorkerAgent.LiveCount;
        using var zip = new System.IO.MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string text) in new[] { ("_npm/importmap.json", "{}"), ("_npm/worker.js", "postMessage('hello from an embedded asset');") })
            {
                using var writer = new System.IO.StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        zip.Position = 0;
        using var assets = RecursiveAI.OneWebRuntime.Assets.EmbeddedAssetArchive.FromStream(zip);
        var sync = new ManualSynchronizationContext();
        var host = new WebHost { Resolver = new EmbeddedAssetResolver(assets, origin: new Uri("https://assets.test/")), SynchronizationContext = sync };
        var context = new ScriptingContext(host, new Uri("https://assets.test/index.html"));
        var received = new List<string>();
        context.Loop.QueueTask(TaskSource.Miscellaneous, () =>
        {
            using IDisposable scope = context.MakeCurrent();
            var worker = new Worker("/_npm/worker.js");
            worker.Message += e =>
            {
                received.Add((string)((MessageEvent)e).Data!);
                worker.Terminate();
            };
        });
        var clock = Stopwatch.StartNew();
        while (received.Count == 0)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "timed out");
            sync.RunUntilEmpty();
            Thread.Sleep(2);
        }

        Assert.Equal("hello from an embedded asset", received[0]);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_syntax_error_in_the_script_fires_a_plain_event_and_a_runtime_error_handler_gets_five_arguments()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page()
            .Worker("bad.js", "var = ;")
            .Worker("five.js", "onerror = function () { postMessage(arguments.length + ':' + typeof arguments[4] + ':' + arguments[4]); return true; }; throw 'hello';");
        p.Script("const b = new Worker('bad.js'); b.onerror = e => log('bad ' + e.constructor.name); const f = new Worker('five.js'); f.onmessage = e => { log(e.data); f.terminate(); };");
        p.UntilLog(2);
        Assert.Contains("bad Event", p.Lines);
        Assert.Contains("5:string:hello", p.Lines);
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void An_error_in_a_shared_worker_does_not_reach_the_SharedWorker_object_and_connect_carries_the_port_as_source()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("s.js", "onconnect = e => { e.source.postMessage(String(e.source === e.ports[0])); throw new Error('inside'); };");
        p.Script("const w = new SharedWorker('s.js'); w.onerror = e => log('error at SharedWorker'); w.port.onmessage = e => log('msg ' + e.data);");
        p.UntilLog(1);
        p.Script("");
        Thread.Sleep(100);
        p.Script("");
        Assert.Equal(["msg true"], p.Lines);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_transfer_list_with_a_plain_object_throws_DataCloneError_and_WorkerLocation_is_a_global_in_the_worker()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("l.js", "postMessage(typeof WorkerLocation + ' ' + typeof WorkerNavigator);");
        p.Script("const w = new Worker('l.js'); const c = new MessageChannel(); try { w.postMessage('x', [c.port1, {}, c.port2]); } catch (e) { log(e.name); } w.onmessage = e => log(e.data);");
        p.UntilLog(2);
        Assert.Contains("DataCloneError", p.Lines);
        Assert.Contains("function function", p.Lines);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }

    [Fact]
    public void A_worker_that_closes_still_posts_what_follows_but_its_new_channels_deliver_nothing_and_a_worker_can_run_a_blob_worker()
    {
        int baseline = WorkerAgent.LiveCount;
        var p = new Page().Worker("outer.js", """
            const code = "onmessage = () => { close(); const mc = new MessageChannel(); mc.port1.onmessage = () => postMessage('late'); mc.port2.postMessage(42); postMessage('done'); };";
            const w = new Worker(URL.createObjectURL(new Blob([code], { type: 'application/javascript' })));
            w.onmessage = e => postMessage('inner ' + e.data);
            w.postMessage('');
            """);
        p.Script("const w = new Worker('outer.js'); w.onmessage = e => log(e.data);");
        p.UntilLog(1);
        Thread.Sleep(200);
        p.Script("");
        Assert.Equal(["inner done"], p.Lines);
        p.Context.TerminateWorkers();
        UntilWorkersGone(baseline);
    }
}
