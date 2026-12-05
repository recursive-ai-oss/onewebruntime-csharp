using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using HostResolver = RecursiveAI.OneWebRuntime.Host.IResourceResolver;
using HostRequest = RecursiveAI.OneWebRuntime.Host.ResourceRequest;
using HostResponse = RecursiveAI.OneWebRuntime.Host.ResourceResponse;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>
/// Our engine behind the same two interfaces Chrome for Testing sits behind, so one trace or one web-platform-tests file runs on both.
/// A page is a document parsed from the resolver's bytes, a script environment on the event loop, and the page's own scripts run in
/// document order: init scripts first, then each <c>&lt;script&gt;</c> through the engine's script-element behaviour.
/// </summary>
/// <remarks>
/// <para><b>Threading.</b> One page is driven from one thread at a time. Every call pumps the page's event loop on the calling thread
/// until its own work is done; nothing runs between calls except what the clock and the resolver deliver, and that only runs inside a call.</para>
/// <para><b>Deviations.</b> The whole document is parsed before its first script runs, so an inline script sees the elements after it
/// (the incremental parser is not in the engine yet). <c>load</c> fires at the window once scripts, deferred scripts and the fetches they
/// started have settled, not waiting for timers. Pointer, key and wheel input and captures need onerender's hit testing and the image
/// backend on the mutable document; until those are wired they throw <see cref="NotSupportedException"/> naming what is missing.</para>
/// </remarks>
public sealed class OwrEngineAdapter : IEngineAdapter
{
    /// <summary>The origin pages are served from: the resolver sees only the path and query, so any host would do.</summary>
    public const string Origin = "https://oracle.test";

    /// <inheritdoc/>
    public string Name => "onewebruntime";

    /// <summary>How long one call may take before it gives up, covering script that never settles; the default is ten seconds.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Messages the page wrote to the console, in order, as <c>level: text</c>.</summary>
    public List<string> Console { get; } = [];

    /// <inheritdoc/>
    public async Task<IEnginePage> OpenPageAsync(PageSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var page = new OwrEnginePage(spec, CallTimeout, Console);
        await page.LoadAsync(cancellationToken).ConfigureAwait(false);
        return page;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A page of <see cref="OwrEngineAdapter"/>.</summary>
public sealed class OwrEnginePage : IEnginePage
{
    private readonly PageSpec _spec;
    private readonly TimeSpan _timeout;
    private readonly PumpContext _pump = new();
    private readonly List<string> _console;
    private ScriptingContext? _context;
    private MutableDocument? _document;

    internal OwrEnginePage(PageSpec spec, TimeSpan timeout, List<string> console)
    {
        _spec = spec;
        _timeout = timeout;
        _console = console;
    }

    /// <summary>The script environment, for tests that look inside.</summary>
    public ScriptingContext Context => _context ?? throw new InvalidOperationException("The page is not loaded.");

    internal async Task LoadAsync(CancellationToken cancellationToken)
    {
        var resolver = new ResolverAdapter(_spec.Resources);
        var host = new WebHost
        {
            Resolver = resolver,
            SynchronizationContext = _pump,
            Console = new ListConsole(_console),
        };
        ResourceResponse? first = await _spec.Resources.ResolveAsync(_spec.PathAndQuery, cancellationToken).ConfigureAwait(false);
        if (first is null || first.Status >= 400)
        {
            throw new PageScriptException("The page " + _spec.PathAndQuery + " was not found.");
        }
        _document = MutableDocument.Parse(Encoding.UTF8.GetString(first.Body));
        _context = new ScriptingContext(host, new Uri(OwrEngineAdapter.Origin + _spec.PathAndQuery), _document);
        ScriptingContext context = _context;
        int n = 0;
        foreach (string init in _spec.InitScripts)
        {
            string source = init;
            string name = "init-" + (++n).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".js";
            OnLoop(() => context.RunClassicScript(source, name));
        }
        RunScripts(context);
        Settle();
        OnLoop(() =>
        {
            EventDispatcher.Dispatch(new EventTargetRef(_document.Root), new DomEvent("DOMContentLoaded", bubbles: true), _document.EventHooks);
            context.GlobalEventTarget.DispatchEvent(new DomEvent("load"));
        });
        Settle();
    }

    // The document's scripts in tree order, each prepared as the parser would at its end tag (HTML §13.2.6.4.7 "script"): a classic
    // script with src blocks until it is fetched and has run; defer and module scripts wait for DocumentFinishedParsing.
    private void RunScripts(ScriptingContext context)
    {
        ScriptElements scripts = context.Scripts!;
        var list = new List<MutableNode>();
        Collect(_document!.Root, list);
        bool ready = false;
        scripts.ParsingBlockingScriptReady += _ => ready = true;
        foreach (MutableNode script in list)
        {
            scripts.MarkParserInserted(script);
            ready = false;
            OnLoop(() => scripts.Prepare(script));
            if (!scripts.PendingParsingBlockingScript.IsNull)
            {
                Pump(() => ready, "script fetch");
                OnLoop(scripts.ExecutePendingParsingBlockingScript);
            }
        }
        OnLoop(scripts.DocumentFinishedParsing);
    }

    private static void Collect(MutableNode node, List<MutableNode> into)
    {
        for (MutableNode c = node.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.LocalName == "script" && c.Namespace == ElementNamespace.Html)
            {
                into.Add(c);
            }
            Collect(c, into);
        }
    }

    /// <inheritdoc/>
    public Task<JsonNode?> EvaluateAsync(string expression, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ScriptingContext context = Context;
        Task<JsValue>? settled = null;
        Exception? thrown = null;
        OnLoop(() =>
        {
            try
            {
                JsValue value = context.Realm.Js.Evaluate(expression, "evaluate.js");
                settled = context.Bridge.ToTask(context.Realm, value);
            }
            catch (Exception e) when (e is JsException or JsLimitException)
            {
                thrown = e;
            }
        });
        if (thrown is not null)
        {
            throw new PageScriptException(thrown.Message);
        }
        Pump(() => settled!.IsCompleted, "evaluate");
        if (settled!.IsFaulted)
        {
            throw new PageScriptException(settled.Exception!.GetBaseException().Message);
        }
        JsonNode? result = null;
        OnLoop(() => result = ToJson(context.Realm.Js, settled.Result));
        return Task.FromResult(result);
    }

    // JSON.stringify of the value, as the DevTools protocol's returnByValue would hand it back; undefined and functions become null.
    private static JsonNode? ToJson(JsRealm js, JsValue value)
    {
        if (value.IsUndefined)
        {
            return null;
        }
        JsObject json = js.Get(js.Global, "JSON").AsObject!;
        JsValue text = js.Call(js.Get(json, "stringify"), JsValue.FromObject(json), value);
        return text.IsString ? JsonNode.Parse(text.AsString) : null;
    }

    /// <inheritdoc/>
    public Task DispatchAsync(MouseInput input, CancellationToken cancellationToken) => throw InputNotReady();

    /// <inheritdoc/>
    public Task DispatchAsync(KeyInput input, CancellationToken cancellationToken) => throw InputNotReady();

    /// <inheritdoc/>
    public Task DispatchAsync(WheelInput input, CancellationToken cancellationToken) => throw InputNotReady();

    /// <inheritdoc/>
    public Task<PixelBuffer> CaptureAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException("Captures need onerender's image backend over the mutable document, which the page does not use yet.");

    private static NotSupportedException InputNotReady() =>
        new("Input needs onerender's hit testing and focus over the mutable document, which the page does not use yet.");

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _pump.Dispose();
        return ValueTask.CompletedTask;
    }

    // ---- driving the loop ----

    // Queues steps as a DOM manipulation task and runs the loop until it has run and everything it queued has settled.
    private void OnLoop(Action steps)
    {
        bool ran = false;
        Context.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            try
            {
                steps();
            }
            finally
            {
                ran = true;
            }
        });
        Pump(() => ran, "loop task");
        _pump.RunUntilEmpty();
    }

    // Runs the loop until nothing is waiting and the resolver has had a moment to deliver what it was asked for.
    private void Settle()
    {
        for (int quiet = 0; quiet < 3; quiet++)
        {
            _pump.RunUntilEmpty();
            Thread.Sleep(1);
        }
        _pump.RunUntilEmpty();
    }

    private void Pump(Func<bool> done, string what)
    {
        if (!_pump.RunUntil(done, _timeout))
        {
            throw new PageScriptException("Timed out waiting for " + what + ".");
        }
    }

    private sealed class PumpContext : SynchronizationContext, IDisposable
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly SemaphoreSlim _signal = new(0);

        public override void Post(SendOrPostCallback d, object? state)
        {
            _queue.Enqueue((d, state));
            _signal.Release();
        }

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public void Dispose() => _signal.Dispose();

        public override SynchronizationContext CreateCopy() => this;

        public bool RunUntil(Func<bool> done, TimeSpan timeout)
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try
            {
                DateTime deadline = DateTime.UtcNow + timeout;
                while (true)
                {
                    RunUntilEmpty();
                    if (done())
                    {
                        return true;
                    }
                    TimeSpan left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                    {
                        return false;
                    }
                    _signal.Wait(left < TimeSpan.FromMilliseconds(20) ? left : TimeSpan.FromMilliseconds(20));
                }
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void RunUntilEmpty()
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try
            {
                while (_queue.TryDequeue(out var item))
                {
                    _signal.Wait(0);
                    item.Callback(item.State);
                }
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    private sealed class ListConsole(List<string> into) : IConsoleSink
    {
        public void Write(ConsoleMessage message) => into.Add(message.Level.ToString().ToLowerInvariant() + ": " + message.Text);
    }

    // The host resolver over the oracle's: the page loads what the fixture server would have served, by path and query.
    private sealed class ResolverAdapter(IResourceResolver inner) : HostResolver
    {
        public async ValueTask<HostResponse> FetchAsync(HostRequest request, CancellationToken cancellationToken)
        {
            ResourceResponse? found = await inner.ResolveAsync(request.Url.PathAndQuery, cancellationToken).ConfigureAwait(false);
            if (found is null)
            {
                return new HostResponse(404) { FinalUrl = request.Url };
            }
            return new HostResponse(found.Status, new MemoryStream(found.Body))
            {
                FinalUrl = request.Url,
                Headers = [new KeyValuePair<string, string>("Content-Type", found.ContentType)],
            };
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("Sockets are not served to pages under test.");
    }
}
