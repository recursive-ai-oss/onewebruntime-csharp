using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.ConsoleApi;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Workers;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>The script environment of a worker (HTML §10.2): the same event loop, engine, realm and platform services as a document's, with a worker global scope instead of a window.</summary>
public sealed partial class ScriptingContext
{
    private readonly WorkerGlobalScope? _workerGlobal;

    /// <summary>
    /// Creates the environment of a worker: an event loop on <paramref name="loopContext"/> (the worker's own thread), a script engine and
    /// a realm whose global object is a <see cref="DedicatedWorkerGlobalScope"/> or a <see cref="SharedWorkerGlobalScope"/>.
    /// </summary>
    /// <param name="host">The host seams; the worker uses the same resolver, storage, clock, scheduler and console as the page that made it.</param>
    /// <param name="resolver">The resolver the worker fetches through: the host's, or one that also serves the worker's own <c>blob:</c> script.</param>
    /// <param name="scriptUrl">The worker script's URL: the worker's base URL and, with it, its origin.</param>
    /// <param name="kind"><see cref="Exposure.DedicatedWorker"/> or <see cref="Exposure.SharedWorker"/>.</param>
    /// <param name="name">The worker's name (<c>self.name</c>).</param>
    /// <param name="loopContext">The synchronization context of the thread the environment is created on and runs on.</param>
    internal ScriptingContext(WebHost host, IResourceResolver resolver, Uri scriptUrl, Exposure kind, string name, SynchronizationContext loopContext)
    {
        // A worker's own loads are judged by its own origin and policies.
        resolver = new Fetch.PolicyResolver(Lifetime = new Fetch.LifetimeResolver(resolver, this), () => Environment!.Origin, () => scriptUrl, () => ReferrerPolicy, () => ProhibitsMixedContent, () => Csp, () => UpgradesInsecureRequests);

        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(scriptUrl);
        ArgumentNullException.ThrowIfNull(loopContext);
        if (kind is not (Exposure.DedicatedWorker or Exposure.SharedWorker))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        // As for a document: whatever in this worker asks the host goes through the worker's own policies and lifetime.
        _hostForWorkers = host;
        host = host.WithResolver(resolver);
        _host = host;
        _documentUrl = scriptUrl;
        IScheduler scheduler = host.WorkerScheduler ?? new SystemScheduler(host.Clock);
        var sink = new SerializedConsoleSink(host.Console);
        Loop = new HtmlEventLoop(loopContext, sink) { Owner = this, ScriptTimeout = host.ScriptTimeout };
        Environment = new WebContext(Loop, WebContext.OriginOf(scriptUrl))
        {
            BaseUrl = scriptUrl,
            Resolver = resolver,
            Scheduler = scheduler,
            Clock = host.Clock,
            Seams = host,
            IsWorker = true,
        };
        Loop.Environment = Environment;
        // A worker made from a blob URL has the origin of the one who made the URL; an opaque one stays its own.
        string? blobOrigin = scriptUrl.Scheme == "blob" && WebContext.OriginOf(scriptUrl) is var made && made != "null" ? made : null;
        Environment.BlobUrls.Join(Files.BlobUrlPeers.Of(host.Storage), () => blobOrigin ?? StorageKey);
        using IDisposable environmentScope = WebContext.Enter(Environment);
        GlobalEventTarget = new WindowTarget();
        _workerGlobal = kind == Exposure.SharedWorker ? new SharedWorkerGlobalScope(this, name) : new DedicatedWorkerGlobalScope(this, name);
        _workerGlobal.AdoptHostTarget(GlobalEventTarget);
        Loop.GlobalTarget = GlobalEventTarget;
        PreparedScripts = host.PreparedScripts;
        Modules = new WebModuleLoader(new Files.BlobUrlResolver(Environment.BlobUrls, resolver), Loop, scriptUrl) { PreparedScripts = host.PreparedScripts };
        Agent = new ScriptAgent(Loop.MicrotaskQueue);
        _scriptHost = new WebScriptHost(host, Loop, Modules) { Worker = this };
        WebRealm? created = null;
        Engine = new ScriptEngine(new ScriptEngineOptions { Host = _scriptHost, ThrowOnUnhandledRejection = false, Limits = host.ScriptLimits ?? RealmLimits.ForApplicationScript(), CreateGlobal = r => CreateWorkerGlobal(r, host, kind, out created) });
        Realm = created!;
        foreach (BindingGroup group in WorkerGroups())
        {
            Realm.Install(group);
        }

        Modules.Engine = Engine;
        Loop.AttachEngine(Engine);
        Bridge = new TaskPromiseBridge(Loop);
        Timers = new TimerService(Loop, scheduler);
        Frames = new AnimationFrameService(Loop, scheduler);
        Idle = new IdleCallbackService(Loop, host.Clock, scheduler);
        Console = new WebConsole(sink, host.Clock);
        InstallConsoleHooks();
        _scriptHost!.PrintSink = text => Console.Log(text);
        InstallConsole(Realm.Js);
        HideSharedMemory(Realm.Js);
        InstallWebPlatform();
    }

    /// <summary>Records the worker script's final URL after redirects: the base URL of relative imports and <c>location</c> (HTML §10.2.5 "run a worker" step 22).</summary>
    internal void SetWorkerUrl(Uri url)
    {
        _documentUrl = url;
        Modules.DocumentUrl = url;
    }

    // Ends the requests of this environment when it goes away.
    internal Fetch.LifetimeResolver Lifetime { get; }

    // In a worker, the host it was made with.
    private readonly WebHost? _hostForWorkers;

    // The host a worker of this environment gets. A shared worker may outlive the document that made it, so nothing in it may refer to
    // the document.
    internal WebHost HostForWorkers()
    {
        if (_hostForWorkers is { } passedOn)
        {
            return passedOn;
        }

        WebHost given = HostAsGiven;
        Uri site = CookieSiteUrl(DocumentUrl);
        return given.WithResolver(new CookieResolver(given.Resolver, given.Cookies, given.CookieHandling, given.Clock, () => site));
    }

    /// <summary>True for a module worker (<c>type: "module"</c>), which has no <c>importScripts</c>.</summary>
    internal bool WorkerIsModule { get; set; }

    /// <summary>Cancelled when the worker is terminated or closed: waits inside the worker (<c>importScripts</c>) end with it.</summary>
    internal CancellationToken StopToken { get; set; }

    private readonly List<WorkerAgent> _workers = [];

    internal void RegisterWorker(WorkerAgent agent)
    {
        lock (_workers)
        {
            if (!_workers.Contains(agent))
            {
                _workers.Add(agent);
            }
        }
    }

    // A worker that has ended no longer needs its owner's attention. Keeping it listed would hold its agent, and through it the whole
    // worker realm, for as long as the owner lives.
    internal void UnregisterWorker(WorkerAgent agent)
    {
        lock (_workers)
        {
            _workers.Remove(agent);
        }
    }

    internal bool HasWorkers
    {
        get
        {
            lock (_workers)
            {
                return _workers.Count > 0;
            }
        }
    }

    /// <summary>
    /// Ends every worker this environment started (HTML §10.2.6 "terminate a worker" for the workers of a document that is discarded): a dedicated
    /// worker is terminated; a shared worker loses this environment as a client and is terminated when it has none left. Call it when the document
    /// goes away; an environment that is simply dropped leaves its workers' threads running until the process ends.
    /// </summary>
    /// <remarks>Safe from any thread. The environment can start new workers afterwards.</remarks>
    public void TerminateWorkers()
    {
        WorkerAgent[] agents;
        lock (_workers)
        {
            agents = [.. _workers];
            _workers.Clear();
        }

        foreach (WorkerAgent agent in agents)
        {
            agent.OwnerGone(Loop);
        }
    }

    /// <summary>The worker global scope when this is a worker's environment; null for a document's.</summary>
    public WorkerGlobalScope? WorkerGlobal => _workerGlobal;

    // The groups with interfaces exposed to workers ([Exposed=Worker] and the dedicated or shared sets); each interface installs only where its own exposure says so.
    private static List<BindingGroup> WorkerGroups()
    {
        List<BindingGroup> groups = [];
        groups.Add(global::RecursiveAI.OneWebRuntime.Dom.DomBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Events.EventsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Html.HtmlBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Device.DeviceBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Scheduling.SchedulingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Locks.LocksBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Reporting.ReportingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.TrustedTypes.TrustedTypesBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.UaClientHints.UaClientHintsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Timing.TimingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Geometry.GeometryBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Csp.CspBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Fonts.FontsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Permissions.PermissionsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Media.MediaBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Url.UrlBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Encoding.EncodingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Streams.StreamsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Files.FilesBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Fetch.FetchBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Storage.StorageBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Workers.WorkersBindings.Group);
        if (WebFeatures.IndexedDb)
        {
            groups.Add(global::RecursiveAI.OneWebRuntime.IndexedDb.IndexedDbBindings.Group);
        }

        if (WebFeatures.Crypto)
        {
            groups.Add(global::RecursiveAI.OneWebRuntime.Crypto.CryptoBindings.Group);
        }


        return groups;
    }

    // ECMA-262 9.6 InitializeHostDefinedRealm for a worker: the global object is the worker global scope itself (no WindowProxy, HTML §10.2.1.1).
    private JsObject CreateWorkerGlobal(JsRealm js, WebHost host, Exposure kind, out WebRealm web)
    {
        web = new WebRealm(js, kind, host, this);
        web.InstallInterface(kind == Exposure.SharedWorker ? SharedWorkerGlobalScopeJs.Binding : DedicatedWorkerGlobalScopeJs.Binding);
        return web.WrapGlobal(_workerGlobal!);
    }
}
