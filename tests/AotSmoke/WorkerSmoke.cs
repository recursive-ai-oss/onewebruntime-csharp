using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// A dedicated worker and a shared worker with scripts served by an in-memory resolver: threads, a realm per worker, message passing with
/// structured clone, a transferred port and terminate, so a NativeAOT publish checks the worker machinery and a run proves it.
/// </summary>
internal static class WorkerSmoke
{
    private sealed class Resolver : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string body = request.Url.AbsolutePath switch
            {
                "/echo.js" => "onmessage = e => { if (e.ports.length) { e.ports[0].postMessage('port:' + e.data.a); } else { postMessage({ a: e.data.a + 1, scope: self.constructor.name }); } };",
                "/shared.js" => "onconnect = e => { e.source.postMessage('connected ' + (e.ports[0] === e.source)); };",
                _ => "",
            };
            return new ValueTask<ResourceResponse>(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)))
            {
                Headers = [new KeyValuePair<string, string>("Content-Type", "text/javascript")],
            });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    internal static string? Run()
    {
        var sync = new ManualSynchronizationContext();
        var host = new WebHost { SynchronizationContext = sync, Resolver = new Resolver() };
        var page = new ScriptingContext(host, new Uri("https://app.test/index.html"));
        var log = new List<string>();
        using (page.MakeCurrent())
        {
            page.Realm.Js.DefineData(page.Realm.Js.Global, "log", RecursiveAI.OneEcma.JsValue.FromObject(page.Realm.Js.NewFunction("log", 1, (_, a) =>
            {
                lock (log)
                {
                    log.Add(page.Realm.Js.ToDisplayString(a[0]));
                }

                return RecursiveAI.OneEcma.JsValue.Undefined;
            })), RecursiveAI.OneEcma.JsAttributes.Method);
        }

        page.Loop.QueueTask(TaskSource.DomManipulation, () => page.RunClassicScript("""
            const w = new Worker('echo.js');
            const c = new MessageChannel();
            w.onmessage = e => log('dedicated ' + e.data.a + ' ' + e.data.scope);
            w.postMessage({ a: 1 });
            c.port1.onmessage = e => log(e.data);
            w.postMessage({ a: 7 }, [c.port2]);
            const s = new SharedWorker('shared.js');
            s.port.onmessage = e => log('shared ' + e.data);
            """, "smoke.js"));
        var clock = Stopwatch.StartNew();
        while (true)
        {
            sync.RunUntilEmpty();
            lock (log)
            {
                if (log.Count >= 3)
                {
                    break;
                }
            }

            if (clock.Elapsed > TimeSpan.FromSeconds(30))
            {
                return "timed out: " + string.Join(" | ", log);
            }

            Thread.Sleep(2);
        }

        page.TerminateWorkers();
        lock (log)
        {
            log.Sort(StringComparer.Ordinal);
            string all = string.Join("|", log);
            return all == "dedicated 2 DedicatedWorkerGlobalScope|port:7|shared connected true" ? null : "unexpected: " + all;
        }
    }
}
