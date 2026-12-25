using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Workers;

/// <summary>What a worker was asked to be: the inputs of HTML's "run a worker" (§10.2.5).</summary>
/// <param name="Url">The worker script's absolute URL.</param>
/// <param name="Kind"><see cref="Exposure.DedicatedWorker"/> or <see cref="Exposure.SharedWorker"/>.</param>
/// <param name="Name">The worker's name.</param>
/// <param name="IsModule">True for <c>type: "module"</c>.</param>
/// <param name="Credentials">The <c>credentials</c> option: <c>omit</c>, <c>same-origin</c> or <c>include</c>.</param>
/// <param name="ParentBase">The URL of the environment that made the worker: the fetch's referrer.</param>
/// <param name="ParentOrigin">The serialized origin of that environment, or null when it is opaque.</param>
internal sealed record WorkerSpec(Uri Url, Exposure Kind, string Name, bool IsModule, string Credentials, Uri ParentBase, string? ParentOrigin)
{
    internal bool ParentSecure { get; init; }

    // The creator's policies, for a data: or blob: worker.
    internal Csp.CspList? ParentPolicy { get; init; }

    internal bool ParentUpgrades { get; init; }

    // worker-src refused it: the worker gets an error event.
    internal bool Refused { get; init; }
}

/// <summary>The body of a <c>blob:</c> worker script, read from the creating environment's blob URL store when the worker was constructed; <c>Bytes</c> is null when the URL named no blob.</summary>
/// <param name="Url">The blob URL.</param>
/// <param name="Bytes">The blob's bytes, or null.</param>
/// <param name="Type">The blob's MIME type.</param>
internal sealed record PreloadedBody(Uri Url, byte[]? Bytes, string Type);

/// <summary>Answers requests for one <c>blob:</c> URL from bytes taken earlier and passes everything else to the host's resolver.</summary>
internal sealed class PreloadedResolver(IResourceResolver inner, PreloadedBody body) : IResourceResolver
{
    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        if (request.Url.Scheme != "blob")
        {
            return inner.FetchAsync(request, cancellationToken);
        }

        if (body.Bytes is null || request.Url.GetLeftPart(UriPartial.Query) != body.Url.GetLeftPart(UriPartial.Query))
        {
            throw new ResourceResolverException("blob: URL is not available: " + request.Url.AbsoluteUri);
        }

        var response = new ResourceResponse(200, new System.IO.MemoryStream(body.Bytes, writable: false))
        {
            StatusText = "OK",
            FinalUrl = request.Url,
            Headers = [new KeyValuePair<string, string>("Content-Type", body.Type), new KeyValuePair<string, string>("Content-Length", body.Bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))],
        };
        return new ValueTask<ResourceResponse>(response);
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
}

/// <summary>
/// One worker agent (HTML §8.1.1 "agent", §10.2.5 "run a worker"): a thread with its own synchronization context, event loop, script engine
/// and realm. The agent fetches the worker script through the host resolver, runs it, and then runs its event loop until the worker is
/// closed or terminated.
/// </summary>
/// <remarks>
/// <para>Threading: the constructor, <see cref="Terminate"/> and <see cref="Connect"/> may be called from any thread; everything
/// else runs on the agent's own thread. Objects of the worker's realm never leave that thread: messages cross as serialized values through
/// entangled <see cref="PortState"/>s.</para>
/// <para>Lifetime: the thread ends when the worker closes itself (<see cref="RequestClose"/>), when <see cref="Terminate"/> is called, or when the
/// script fails to load. A terminated engine stops even a script in an endless loop.</para>
/// </remarks>
internal sealed class WorkerAgent : IDisposable
{
    // The platform's default is about 1 MB on Windows, too little for script that recurses through native callbacks under a raised
    // WebHost.ScriptLimits. Only the pages of the stack a worker reaches are committed.
    private const int StackBytes = 16 * 1024 * 1024;

    private static readonly List<Thread> s_threads = [];
    private static readonly List<WeakReference<ScriptingContext>> s_realms = [];
    private static readonly ConditionalWeakTable<IStorageResolver, SharedRegistry> Registries = new();

    private readonly WebHost _host;
    private readonly WorkerSpec _spec;
    private readonly IResourceResolver _contextResolver;
    // The creator's resolver, for the worker's own script only: it is let go once that is asked for, as it holds the creator.
    private IResourceResolver? _scriptResolver;
    private readonly Thread _thread;
    private readonly WorkerSynchronizationContext _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly List<Client> _clients = [];
    private readonly List<PortState> _pendingConnects = [];
    private readonly PortState? _insideState;
    private ScriptingContext? _context;
    private SharedRegistry? _registry;
    private (string StorageKey, string Url, string Name) _registryKey;
    private bool _scriptRan;
    private bool _terminated;
    private bool _closing;
    private bool _finished;

    /// <summary>One owner of the worker: the loop and the <c>Worker</c> or <c>SharedWorker</c> object that error events are fired at.</summary>
    private sealed record Client(HtmlEventLoop Loop, EventTarget Target);

    // What an owner's loop asks to learn whether this worker may still send it something: it is starting, running a task or has tasks queued.
    private bool IsBusy
    {
        get
        {
            ScriptingContext? context;
            lock (_gate)
            {
                if (_terminated || _finished)
                {
                    return false;
                }

                context = _context;
            }

            return context is null || context.Loop.IsRunningTask || context.Loop.PendingTasks > 0 || context.Loop.ExternalOperations > 0 || context.Loop.WorkerOperations > 0;
        }
    }

    private sealed class SharedRegistry
    {
        internal readonly Dictionary<(string StorageKey, string Url, string Name), WorkerAgent> Agents = [];
    }

    private WorkerAgent(WebHost host, IResourceResolver creator, WorkerSpec spec, PreloadedBody? preloaded, PortState? insideState)
    {
        _host = host;
        _scriptResolver = preloaded is null ? creator : new PreloadedResolver(creator, preloaded);
        // The worker's own loads are judged by its own policies, not by those of the document that made it.
        _contextResolver = preloaded is null ? host.Resolver : new PreloadedResolver(host.Resolver, preloaded);
        _spec = spec;
        _insideState = insideState;
        _thread = new Thread(Main, StackBytes) { IsBackground = true, Name = "OneWebRuntime worker " + spec.Name };
    }

    /// <summary>
    /// The number of worker threads that have started and not yet exited, across the process: a leak check for tests and hosts. A thread counts
    /// until the runtime reports it dead, not until its last task ends: it keeps its stack and thread-local state, and with them whatever the
    /// worker's realm left reachable, until then, so a caller that sees zero can collect garbage and expect the realms to be gone.
    /// </summary>
    internal static int LiveCount
    {
        get
        {
            lock (s_threads)
            {
                s_threads.RemoveAll(static t => !t.IsAlive);
                return s_threads.Count;
            }
        }
    }

    /// <summary>
    /// The number of worker realms that are still reachable, across the process: a retention check for tests and hosts that does not depend on how
    /// much else the process allocates. Call it after a full collection.
    /// </summary>
    internal static int ReachableRealmCount
    {
        get
        {
            lock (s_realms)
            {
                s_realms.RemoveAll(static r => !r.TryGetTarget(out _));
                return s_realms.Count;
            }
        }
    }

    /// <summary>Starts a dedicated worker. <paramref name="insideState"/> is the worker end of the implicit port pair.</summary>
    internal static WorkerAgent StartDedicated(WebHost host, IResourceResolver creator, WorkerSpec spec, PreloadedBody? preloaded, PortState insideState, HtmlEventLoop ownerLoop, EventTarget workerObject)
    {
        var agent = new WorkerAgent(host, creator, spec, preloaded, insideState);
        agent.AddClient(ownerLoop, workerObject);
        agent.Start();
        return agent;
    }

    /// <summary>
    /// The shared worker for (<paramref name="storageKey"/>, URL, name) that is still open, or a new one (HTML §10.2.4 SharedWorker constructor steps 10-13),
    /// and a connection from the client whose port end is <paramref name="clientPort"/>.
    /// </summary>
    internal static WorkerAgent ConnectShared(WebHost host, IResourceResolver creator, WorkerSpec spec, PreloadedBody? preloaded, string storageKey, PortState clientPort, HtmlEventLoop ownerLoop, EventTarget sharedWorkerObject)
    {
        SharedRegistry registry = Registries.GetValue(host.Storage, static _ => new SharedRegistry());
        (string, string, string) key = (storageKey, spec.Url.AbsoluteUri, spec.Name);
        WorkerAgent agent;
        bool created = false;
        lock (registry)
        {
            if (!registry.Agents.TryGetValue(key, out WorkerAgent? existing) || !existing.TryAddClient(ownerLoop, sharedWorkerObject))
            {
                existing = new WorkerAgent(host, creator, spec, preloaded, null) { _registry = registry, _registryKey = key };
                existing.AddClient(ownerLoop, sharedWorkerObject);
                registry.Agents[key] = existing;
                created = true;
            }

            agent = existing;
        }

        agent.Connect(clientPort);
        if (created)
        {
            agent.Start();
        }

        return agent;
    }

    private void AddClient(HtmlEventLoop loop, EventTarget target)
    {
        _clients.Add(new Client(loop, target));
        (loop.Owner as ScriptingContext)?.RegisterWorker(this);
        _probe ??= () => IsBusy;
        loop.AddExternalProbe(_probe);
    }

    private Func<bool>? _probe;

    private bool TryAddClient(HtmlEventLoop loop, EventTarget target)
    {
        lock (_gate)
        {
            if (_closing || _terminated)
            {
                return false;
            }

            AddClient(loop, target);
            return true;
        }
    }

    private void Start()
    {
        _thread.Start();
        lock (s_threads)
        {
            s_threads.Add(_thread);
        }
    }

    /// <summary>Hands a client's port to a shared worker: a <c>connect</c> event fires at its global scope once the script has run (HTML §10.2.5 step 12.2).</summary>
    internal void Connect(PortState clientPort)
    {
        ScriptingContext? context;
        lock (_gate)
        {
            if (!_scriptRan)
            {
                _pendingConnects.Add(clientPort);
                return;
            }

            context = _context;
        }

        QueueConnect(context!, clientPort);
    }

    private static void QueueConnect(ScriptingContext context, PortState state) =>
        context.Loop.QueueTask(TaskSource.PostedMessage, () => FireConnect(context, state));

    private static void FireConnect(ScriptingContext context, PortState state)
    {
        var port = new MessagePort(context.Messaging, state);
        // HTML §10.2.5 "run a worker" step 12.2: the connect event is a MessageEvent whose data is the empty string and whose source and ports are the new port.
        var e = new MessageEvent("connect", new MessageEventInit { Data = "", Source = port, Ports = [port] }).Trust();
        context.WorkerGlobal!.DispatchEventReportingErrors(e, context.Loop);
    }

    /// <summary>The environment whose loop is <paramref name="loop"/> is gone: it no longer owns this worker, which ends when no owner is left.</summary>
    internal void OwnerGone(HtmlEventLoop loop)
    {
        bool none;
        lock (_gate)
        {
            for (int i = _clients.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(_clients[i].Loop, loop))
                {
                    loop.RemoveExternalProbe(_probe!);
                    (loop.Owner as ScriptingContext)?.UnregisterWorker(this);
                    _clients.RemoveAt(i);
                }
            }

            none = _clients.Count == 0;
        }

        if (none)
        {
            Terminate();
        }
    }

    /// <summary>Ends the worker from any thread (<c>worker.terminate()</c>, HTML §10.2.6 "terminate a worker"): the running script stops at once and the thread ends.</summary>
    internal void Terminate()
    {
        ScriptingContext? context;
        lock (_gate)
        {
            if (_terminated || _finished)
            {
                return;
            }

            _terminated = true;
            context = _context;
        }

        Shutdown(context);
    }

    /// <summary>Closes the worker from inside (<c>self.close()</c>): the tasks still queued are dropped and the loop stops when the current task ends (HTML §10.2.6 "closing workers").</summary>
    internal void RequestClose()
    {
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            if (_registry is { } registry)
            {
                lock (registry)
                {
                    if (registry.Agents.TryGetValue(_registryKey, out WorkerAgent? found) && ReferenceEquals(found, this))
                    {
                        registry.Agents.Remove(_registryKey);
                    }
                }
            }
        }

        _sync.Complete();
    }

    private void Shutdown(ScriptingContext? context)
    {
        if (context is not null)
        {
            // The stop is the owner's doing, not the script's: nothing about it belongs in the console.
            context.Loop.Console = DiscardConsole.Instance;
            context.Loop.ExceptionObserver = null;
        }

        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The worker has already finished on its own.
        }

        context?.Engine.Terminate();
        _sync.Complete();
        RemoveFromRegistry();
    }

    private void RemoveFromRegistry()
    {
        if (_registry is { } registry)
        {
            lock (registry)
            {
                if (registry.Agents.TryGetValue(_registryKey, out WorkerAgent? found) && ReferenceEquals(found, this))
                {
                    registry.Agents.Remove(_registryKey);
                }
            }
        }
    }

    // ---- the agent's thread ----

    private void Main()
    {
        ScriptingContext? context = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(_sync);
            if (IsTerminated)
            {
                return;
            }

            context = new ScriptingContext(_host, _contextResolver, _spec.Url, _spec.Kind, _spec.Name, _sync)
            {
                WorkerIsModule = _spec.IsModule,
                StopToken = _stop.Token,
            };
            context.InheritWorkerPolicy(_spec.ParentSecure, _spec.ParentUpgrades, _spec.ParentPolicy);
            if (context.WorkerGlobal is DedicatedWorkerGlobalScope dedicated)
            {
                dedicated.Agent = this;
            }
            else if (context.WorkerGlobal is SharedWorkerGlobalScope shared)
            {
                shared.Agent = this;
            }

            context.Loop.UnhandledErrorHook = ReportToClients;
            lock (s_realms)
            {
                s_realms.Add(new WeakReference<ScriptingContext>(context));
            }

            lock (_gate)
            {
                _context = context;
                if (_terminated)
                {
                    Shutdown(context);
                    return;
                }
            }

            context.Loop.QueueTask(TaskSource.Networking, () => BeginFetch(context));
            _sync.Run();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The environment could not be made: the worker never ran. The owner sees an error event, as for a script that failed to load.
            FireClients(static () => new Event("error"));
        }
        finally
        {
            Cleanup(context);
        }
    }

    private bool IsTerminated
    {
        get
        {
            lock (_gate)
            {
                return _terminated;
            }
        }
    }

    private void Cleanup(ScriptingContext? context)
    {
        context?.ReleaseStorage();
        RemoveFromRegistry();
        lock (_gate)
        {
            _closing = true;
            _finished = true;
            foreach (Client client in _clients)
            {
                client.Loop.RemoveExternalProbe(_probe!);
                (client.Loop.Owner as ScriptingContext)?.UnregisterWorker(this);
            }

            _clients.Clear();
        }

        _sync.Complete();
        if (context?.WorkerGlobal is DedicatedWorkerGlobalScope { InsidePort: { } inside })
        {
            inside.Close();
        }

        context?.TerminateWorkers();
        context?.Timers.ClearAll();
        context?.Disconnect();
        context?.Lifetime.End();
        _stop.Cancel();
        Dispose();
    }

    /// <summary>Releases the cancellation source; the agent calls it when its thread ends.</summary>
    public void Dispose() => _stop.Dispose();

    // HTML §10.2.5 "run a worker" steps 12-14: fetch the script, then run it.
    private void BeginFetch(ScriptingContext context)
    {
        // Fetch mode "same-origin": a script from another origin is a network error (data: and blob: URLs carry their own).
        if (!IsSameOrigin(_spec.Url))
        {
            FailLoad();
            return;
        }

        if (_spec.IsModule && !_spec.Refused)
        {
            _scriptResolver = null;
            context.Modules.SetEntryOptions(_spec.Url, new ModuleFetchOptions { CrossOrigin = _spec.Credentials == "include" ? "use-credentials" : "anonymous" });
            RunWorker(context, null);
            return;
        }

        var request = new ResourceRequest(_spec.Url, ResourceKind.Worker)
        {
            Destination = _spec.Kind == Exposure.SharedWorker ? "sharedworker" : "worker",
            Referrer = _spec.ParentBase,
            Mode = "same-origin",
            Credentials = _spec.Credentials,
            InitiatorOrigin = _spec.ParentOrigin,
        };
        Task<FetchedText> fetch = _spec.Refused
            ? Task.FromException<FetchedText>(new ResourceResolverException("Content Security Policy does not allow the worker."))
            : ScriptFetcher.FetchTextAsync(_scriptResolver!, request, _stop.Token).AsTask();
        _scriptResolver = null;
        _ = fetch.ContinueWith(
            static (task, state) =>
            {
                var (agent, ctx) = ((WorkerAgent, ScriptingContext))state!;
                ctx.Loop.QueueTask(TaskSource.Networking, () => agent.OnFetched(ctx, task));
            },
            (this, context),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private bool IsSameOrigin(Uri url)
    {
        if (url.Scheme is "data" or "blob")
        {
            return true;
        }

        string origin = WebContext.OriginOf(url);
        string parent = _spec.ParentOrigin ?? "null";
        // Two opaque origins are alike only when the environment's own scheme and authority are the same (an app serving its pages and workers under one custom scheme).
        return origin == parent && (origin != "null" || (url.Scheme == _spec.ParentBase.Scheme && url.Authority == _spec.ParentBase.Authority));
    }

    private void OnFetched(ScriptingContext context, Task<FetchedText> fetch)
    {
        // A worker script is not held to a JavaScript MIME type (HTML §10.2.5 "fetch a classic worker script" checks only the status and the body).
        if (!fetch.IsCompletedSuccessfully)
        {
            // Step 14.1: the script could not be fetched: fire an event named error at the worker object and give up.
            FailLoad();
            return;
        }

        FetchedText text = fetch.Result;
        if (_spec.Url.Scheme is "http" or "https")
        {
            context.ResponseStatus = 200;
            context.ApplyResponseHeaders(text.Headers);
        }
        context.SetWorkerUrl(text.Url);
        RunWorker(context, text.Text);
    }

    private void FailLoad()
    {
        FireClients(static () => new Event("error"));
        RequestClose();
    }

    // Steps 18-24: create the implicit port's worker end, run the script, then let the worker's queue start delivering.
    private void RunWorker(ScriptingContext context, string? classicSource)
    {
        DedicatedWorkerGlobalScope? dedicated = context.WorkerGlobal as DedicatedWorkerGlobalScope;
        if (dedicated is not null && _insideState is not null)
        {
            var inside = new MessagePort(context.Messaging, _insideState) { DeliveryTarget = dedicated };
            dedicated.InsidePort = inside;
        }

        if (classicSource is not null)
        {
            // A script that does not parse never runs: the worker object gets a plain event named error, not an ErrorEvent (HTML §10.2.5 step 14.1
            // treats it as a failed fetch of a valid script; observed in Chrome).
            // One parse says whether it does and is what runs. Null when preparing failed: the text is then run as it is.
            string name = context.DocumentUrl.AbsoluteUri;
            PreparedSource? prepared = context.PreparedScripts is { } cache
                ? cache.Load(name, classicSource, isModule: false, ahead: false).Value
                : PreparedSource.Script(classicSource, name);
            if (prepared is { HasErrors: true })
            {
                FailLoad();
                return;
            }

            context.RunClassicScript(classicSource, name, prepared);
        }
        else
        {
            // A module's imports arrive later, and messages and connections wait for them: delivered now they would find no listener. The
            // queue starts once the graph has run as far as its first await (HTML "run a worker"), not when a top-level await ends.
            context.Modules.GraphRun += () => Release(context);
            StartModule(context);
            return;
        }

        Release(context);
    }

    // Lets the worker's queue start delivering, on the worker's thread. Calling it again changes nothing.
    private void Release(ScriptingContext context)
    {
        (context.WorkerGlobal as DedicatedWorkerGlobalScope)?.InsidePort?.Start();
        List<PortState> connects;
        lock (_gate)
        {
            _scriptRan = true;
            connects = [.. _pendingConnects];
            _pendingConnects.Clear();
        }

        foreach (PortState port in connects)
        {
            QueueConnect(context, port);
        }
    }

    private void StartModule(ScriptingContext context)
    {
        try
        {
            JsValue promise = context.StartModule(_spec.Url.AbsoluteUri);
            JsPromise? tracked = context.Realm.Js.AsPromise(promise);
            tracked?.OnSettled((state, value) =>
            {
                // A graph that had nothing to fetch, or could not be linked, is settled without GraphRun.
                Release(context);
                if (state != JsPromiseState.Rejected)
                {
                    return;
                }

                // A graph that failed to fetch fires error at the worker object (HTML "run a worker" step 14.1 for module workers); a module that
                // threw is a reported exception (the global's error event, then the worker object's).
                if (WebModuleLoader.IsFetchFailure(context.Realm.Js, value) || IsSyntaxError(context.Realm.Js, value))
                {
                    FailLoad();
                }
                else
                {
                    context.Loop.ReportException(ErrorReport.FromRejection(value, tracked));
                }
            });
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            context.Loop.ReportException(ErrorReport.FromException(e));
            Release(context);
        }
    }

    private static bool IsSyntaxError(JsRealm realm, JsValue reason) =>
        reason.IsObject && realm.Get(reason.AsObject!, "name") is { IsString: true } name && name.AsString == "SyntaxError";

    // HTML §10.2.5 "report an error" for a worker, step 4: an error event nobody cancelled in a dedicated worker is fired at the worker object of its owner.
    // A shared worker's errors stay in the worker (its console); only a script that fails to load reaches the SharedWorker object.
    private void ReportToClients(ErrorReport report)
    {
        if (_spec.Kind != Exposure.DedicatedWorker)
        {
            return;
        }

        // A listener at the worker object that does not cancel the event leaves the error unhandled there too: it is reported in the owner's own
        // environment (the window's error event, then the console), as for any uncaught exception (HTML §10.2.5 "report an error" step 4).
        FireClients(
            () => new ErrorEvent("error", new ErrorEventInit
            {
                Cancelable = true,
                Message = report.Message,
                Filename = report.Source,
                Lineno = (uint)Math.Max(0, report.Line),
                Colno = (uint)Math.Max(0, report.Column),
            }),
            (client, notCancelled) =>
            {
                if (notCancelled)
                {
                    client.Loop.ReportException(new ErrorReport(report.Message) { Source = report.Source, Line = report.Line, Column = report.Column });
                }
            });
    }

    private void FireClients(Func<Event> makeEvent, Action<Client, bool>? afterwards = null)
    {
        Client[] clients;
        lock (_gate)
        {
            if (_terminated)
            {
                return;
            }

            clients = [.. _clients];
        }

        foreach (Client client in clients)
        {
            Client c = client;
            // The event is made on the owner's thread, in a DOM manipulation task of the owner's loop.
            c.Loop.QueueTask(TaskSource.DomManipulation, () =>
            {
                if (!IsTerminated)
                {
                    bool notCancelled = c.Target.DispatchEventReportingErrors(makeEvent(), c.Loop);
                    afterwards?.Invoke(c, notCancelled);
                }
            });
        }
    }
}
