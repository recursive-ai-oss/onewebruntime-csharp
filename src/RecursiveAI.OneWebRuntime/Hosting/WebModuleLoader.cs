using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The module loader of one document: module map, import map, resolved module set, and the engine's asynchronous module host hook
/// (ECMA-262 §16.2.1.10 HostLoadImportedModule) over HTML's "fetch a single module script".
/// </summary>
/// <remarks>
/// <para><b>Identity.</b> A module's id is its URL without the fragment, so every import that resolves to one URL shares one module.
/// An inline module script gets the id <c>&lt;document URL&gt;#inline-module-N</c>, and <c>import.meta.url</c> shows the document URL.</para>
/// <para><b>Entry points</b> (a <c>&lt;script type="module"&gt;</c>, <see cref="ScriptingContext.ImportModuleAsync"/>) name their module by
/// absolute URL with the engine's host referrer, and skip the import map as the specification does.</para>
/// <para><b>MIME types.</b> A JavaScript module must be served with a JavaScript MIME type, a JSON module with a JSON one and a CSS
/// module as <c>text/css</c> (HTML "fetch a single module script" steps 12–13); a response with no <c>Content-Type</c> is accepted as the
/// type asked for, which suits resolvers that serve files without headers.</para>
/// <para>Event-loop thread only; fetches complete on any thread and finish engine requests in a loop task.</para>
/// </remarks>
public sealed class WebModuleLoader : IModuleLoader
{
    /// <summary>The referrer name the engine gives a module requested by the host itself (<see cref="ScriptEngine.ImportModule"/>).</summary>
    internal const string HostReferrer = "<host>";

    private readonly IResourceResolver _resolver;
    private readonly HtmlEventLoop _loop;
    private readonly Dictionary<(string Url, ModuleType Type), Task<ModuleScript>> _map = [];
    private readonly Dictionary<string, string> _inline = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleFetchOptions> _entryOptions = new(StringComparer.Ordinal);
    private readonly HashSet<(string Referrer, string Specifier)> _resolved = [];
    private ImportMap? _importMap;
    private int _inlineCount;
    // The nonce a script was trusted with, which what it imports carries too.
    private readonly Dictionary<string, string> _nonces = new(StringComparer.Ordinal);

    internal void SetNonce(string url, string? nonce)
    {
        if (!string.IsNullOrEmpty(nonce))
        {
            _nonces[url] = nonce;
        }
    }
    private int _fetchFailures;
    private int _inFlight;
    private int _staticInFlight;

    /// <summary>Creates the loader for a document.</summary>
    /// <param name="resolver">The host resolver every module request goes through.</param>
    /// <param name="loop">The loop that finishes engine requests.</param>
    /// <param name="documentUrl">The document's URL: the base for specifiers from scripts that have no URL of their own.</param>
    public WebModuleLoader(IResourceResolver resolver, HtmlEventLoop loop, Uri documentUrl)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(documentUrl);
        _resolver = resolver;
        _loop = loop;
        DocumentUrl = documentUrl;
    }

    /// <summary>The document's URL.</summary>
    public Uri DocumentUrl { get; internal set; }

    internal PreparedScriptCache? PreparedScripts { get; init; }

    /// <summary>The engine whose requests this loader finishes. Set once, when the document gets script.</summary>
    public ScriptEngine? Engine { get; set; }

    // The realm of the document the loader belongs to; it is not the engine's main realm when documents share the engine.
    internal JsRealm? Realm { get; set; }

    // The engine imports for its main realm; a script of another realm gets its own by asking itself.
    internal JsValue Import(string id) => Realm is null || ReferenceEquals(Realm, Engine!.MainRealm)
        ? Engine!.ImportModule(id)
        : Realm.IsReleased ? JsValue.Undefined
        : Realm.Evaluate("import(\"" + System.Text.Json.JsonEncodedText.Encode(id) + "\")", DocumentUrl.AbsoluteUri);

    /// <summary>
    /// Makes the value of a CSS module (<c>import sheet from "x.css" with { type: "css" }</c>). The default is a plain object with
    /// <c>cssText</c>; the CSSOM replaces it with a constructable <c>CSSStyleSheet</c>.
    /// </summary>
    public Func<JsRealm, string, Uri, JsValue> CssModuleFactory { get; set; } = DefaultCssModule;

    /// <summary>
    /// The number of module fetches that failed so far (network error, status, MIME type, integrity). A script runner compares it before
    /// and after a graph to tell a failed fetch (an <c>error</c> event) from a module that threw (a reported exception).
    /// </summary>
    public int FetchFailureCount => _fetchFailures;

    /// <summary>True when no module the engine asked for is still being fetched.</summary>
    public bool IsQuiescent => _inFlight == 0;

    /// <summary>Raised on the loop after the last outstanding module request has been finished and the engine has continued.</summary>
    public event Action? Quiesced;

    // Raised in the task that brought the last module a static graph was waiting for: the graph has then been linked and evaluated as far
    // as its first await. Modules asked for with import() are not waited for.
    internal event Action? GraphRun;

    internal const string FetchFailurePrefix = "Failed to fetch module ";

    /// <summary>
    /// Whether a module graph's rejection reason is a failed fetch (a <c>TypeError</c> the loader made), as opposed to an error a module
    /// threw or a syntax error: HTML fires <c>error</c> at the script element for the first and reports the second.
    /// </summary>
    /// <param name="realm">The realm of the reason.</param>
    /// <param name="reason">The rejection reason.</param>
    public static bool IsFetchFailure(JsRealm realm, JsValue reason)
    {
        ArgumentNullException.ThrowIfNull(realm);
        if (!reason.IsObject)
        {
            return false;
        }
        JsValue message = realm.Get(reason.AsObject!, "message");
        return message.IsString && message.AsString.StartsWith(FetchFailurePrefix, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public IImportMap? ImportMap => _importMap;

    private static JsValue DefaultCssModule(JsRealm realm, string text, Uri url)
    {
        JsObject sheet = realm.NewObject();
        realm.DefineData(sheet, "cssText", JsValue.FromString(text));
        return JsValue.FromObject(sheet);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> RegisterImportMap(string json, Uri baseUrl)
    {
        var warnings = new List<string>();
        ImportMap parsed = Hosting.ImportMap.Parse(json, baseUrl, warnings);
        _importMap = _importMap is null ? parsed : _importMap.Merge(parsed, _resolved, warnings);
        return warnings;
    }

    /// <inheritdoc />
    public Uri ResolveModuleSpecifier(string specifier, Uri referrer)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        ArgumentNullException.ThrowIfNull(referrer);
        Uri url = (_importMap ?? Hosting.ImportMap.Empty).Resolve(specifier, referrer);
        // HTML "resolve a module specifier" step "add to the resolved module set": remembered so a later import map cannot change it.
        if (_resolved.Count < 100_000)
        {
            Uri? asUrl = Uri.TryCreate(referrer, specifier, out Uri? u) && (specifier.StartsWith('/') || specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal) || Uri.TryCreate(specifier, UriKind.Absolute, out _)) ? u : null;
            _resolved.Add((referrer.AbsoluteUri, asUrl?.AbsoluteUri ?? specifier));
        }
        return url;
    }

    /// <summary>Registers the source of an inline module script and returns its id (HTML "fetch an inline module script graph").</summary>
    /// <param name="source">The module text.</param>
    /// <param name="baseUrl">The document base URL its imports resolve against.</param>
    /// <returns>The module id to import.</returns>
    public string RegisterInlineModule(string source, Uri baseUrl)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(baseUrl);
        string id = WithoutFragment(baseUrl).AbsoluteUri + "#inline-module-" + (++_inlineCount);
        _inline[id] = source;
        return id;
    }

    /// <summary>Sets the fetch options (integrity, crossorigin) of an entry module script by URL, before it is imported.</summary>
    /// <param name="url">The module's URL.</param>
    /// <param name="options">The options.</param>
    public void SetEntryOptions(Uri url, ModuleFetchOptions options)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(options);
        _entryOptions[WithoutFragment(url).AbsoluteUri] = options;
    }

    /// <summary>Begins the fetch of an entry module script ahead of its import, which shares it through the module map.</summary>
    internal void StartEntryFetch(Uri url) => _ = FetchModuleAsync(new ModuleRequest(WithoutFragment(url), ModuleType.JavaScript, []),
        ModuleDestination.Script, DocumentUrl, _entryOptions.GetValueOrDefault(WithoutFragment(url).AbsoluteUri)).AsTask();

    internal static Uri WithoutFragment(Uri url) => url.Fragment.Length == 0 ? url : new Uri(url.GetLeftPart(UriPartial.Query), UriKind.Absolute);

    /// <inheritdoc />
    public ValueTask<ModuleScript> FetchModuleAsync(ModuleRequest request, ModuleDestination destination, Uri referrer, ModuleFetchOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(referrer);
        var key = (WithoutFragment(request.Url).AbsoluteUri, request.Type);
        if (!_map.TryGetValue(key, out Task<ModuleScript>? task))
        {
            task = FetchCoreAsync(request, referrer, options ?? new ModuleFetchOptions());
            _map[key] = task;
        }
        return new ValueTask<ModuleScript>(task.WaitAsync(cancellationToken));
    }

    /// <summary>
    /// Puts a module of the given type in the module map when it is not there yet and returns its fetch (HTML "fetch a single module script").
    /// Used by <c>modulepreload</c> and by declarative adopted style sheets; a later import of the same URL and type shares the result.
    /// </summary>
    /// <param name="url">The module's URL.</param>
    /// <param name="type">The module type.</param>
    /// <param name="referrer">The referrer of the request.</param>
    /// <param name="started">True when this call began the fetch, false when the module map already had it.</param>
    /// <param name="nonce">The nonce of the element that asks; empty for none.</param>
    internal Task<ModuleScript> StartFetch(Uri url, ModuleType type, Uri referrer, out bool started, string nonce)
    {
        Uri bare = WithoutFragment(url);
        var key = (bare.AbsoluteUri, type);
        started = false;
        if (!_map.TryGetValue(key, out Task<ModuleScript>? task))
        {
            started = true;
            var attributes = new List<KeyValuePair<string, string>>();
            if (type == ModuleType.Css)
            {
                attributes.Add(new KeyValuePair<string, string>("type", "css"));
            }
            task = FetchCoreAsync(new ModuleRequest(bare, type, attributes), referrer, new ModuleFetchOptions { Nonce = nonce });
            _map[key] = task;
        }
        return task;
    }

    private async Task<ModuleScript> FetchCoreAsync(ModuleRequest request, Uri referrer, ModuleFetchOptions options)
    {
        try
        {
            var resourceRequest = new ResourceRequest(request.Url, ResourceKind.Script)
            {
                Referrer = referrer,
                ReferrerPolicy = options.ReferrerPolicy,
                Nonce = options.Nonce ?? _nonces.GetValueOrDefault(referrer.AbsoluteUri),
                ParserInserted = options.ParserInserted,
                InitiatorOrigin = _loop.Environment?.InitiatorOrigin,
                Integrity = options.Integrity,
                // HTML "fetch a single module script": a module is always a cors request.
                Mode = "cors",
                Credentials = options.CrossOrigin == "use-credentials" ? "include" : "same-origin",
            };
            SetNonce(request.Url.AbsoluteUri, resourceRequest.Nonce);
            if ((_loop.Owner as ScriptingContext)?.PolicyRefuses(resourceRequest) == true)
            {
                throw new ResourceResolverException("Content Security Policy does not allow the module " + request.Url.Scheme + ": URL.");
            }

            FetchedText fetched = await ScriptFetcher.FetchTextAsync(_resolver, resourceRequest, CancellationToken.None).ConfigureAwait(false);
            bool typeOk = request.Type switch
            {
                ModuleType.JavaScript => fetched.MimeEssence.Length == 0 || ScriptFetcher.IsJavaScriptMimeType(fetched.MimeEssence),
                ModuleType.Json => fetched.MimeEssence.Length == 0 || ScriptFetcher.IsJsonMimeType(fetched.MimeEssence),
                _ => fetched.MimeEssence.Length == 0 || fetched.MimeEssence == "text/css",
            };
            if (!typeOk)
            {
                throw new ResourceResolverException("Expected a " + request.Type + " module but the server responded with the MIME type \"" + fetched.MimeEssence + "\": " + request.Url);
            }
            return new ModuleScript(request, fetched.Text, null)
            {
                Parse = request.Type == ModuleType.JavaScript ? PreparedScripts?.Load(request.Url.AbsoluteUri, fetched.Text, isModule: true) : null,
            };
        }
        catch (Exception e) when (e is ResourceResolverException or OperationCanceledException or System.IO.IOException)
        {
            Interlocked.Increment(ref _fetchFailures);
            return new ModuleScript(request, null, e);
        }
    }

    // ---- the engine's hook ----

    /// <summary>
    /// HostLoadImportedModule: resolves the specifier, fetches the module, and finishes <paramref name="request"/> in a loop task.
    /// A module the engine already has under the same id is not asked for again, so this runs once per URL and type.
    /// </summary>
    /// <param name="request">The engine's request.</param>
    internal void Load(ModuleLoadRequest request)
    {
        bool entry = request.ReferrerName == HostReferrer && request.ReferrerId is null;
        Uri url;
        try
        {
            if (entry)
            {
                url = new Uri(request.Specifier, UriKind.Absolute);
            }
            else
            {
                Uri baseUrl = request.ReferrerKind == ModuleReferrerKind.Module && request.ReferrerId is not null && Uri.TryCreate(request.ReferrerId, UriKind.Absolute, out Uri? m)
                    ? m
                    : Uri.TryCreate(request.ReferrerName, UriKind.Absolute, out Uri? s) ? s : DocumentUrl;
                url = ResolveModuleSpecifier(request.Specifier, baseUrl);
            }
        }
        catch (Exception e) when (e is ModuleResolutionException or UriFormatException)
        {
            request.Fail("TypeError", e.Message);
            return;
        }

        string? typeAttribute = request.Attributes.TryGetValue("type", out string? t) ? t : null;
        ModuleType type;
        switch (typeAttribute)
        {
            case null:
                type = ModuleType.JavaScript;
                break;
            case "json":
                type = ModuleType.Json;
                break;
            case "css":
                type = ModuleType.Css;
                break;
            default:
                request.Fail("TypeError", "\"" + typeAttribute + "\" is not a valid module type.");
                return;
        }

        string id = WithoutFragment(url).AbsoluteUri;
        if (url.Fragment.StartsWith("#inline-module-", StringComparison.Ordinal))
        {
            id = url.AbsoluteUri;
            if (_inline.TryGetValue(id, out string? inlineSource) && type == ModuleType.JavaScript)
            {
                request.Complete(new HostModule(id, inlineSource));
                return;
            }
        }

        // The module map is keyed by URL and type (HTML "fetch a single module script"), and the engine caches by id: a JSON or CSS import of a
        // URL that is also imported as JavaScript must not be answered with the JavaScript module, so the id carries the type.
        if (type != ModuleType.JavaScript && !id.Contains('#', StringComparison.Ordinal))
        {
            id += type == ModuleType.Json ? "#module-type=json" : "#module-type=css";
        }

        var moduleRequest = new ModuleRequest(WithoutFragment(url), type, [.. request.Attributes]);
        ModuleFetchOptions? options = _entryOptions.GetValueOrDefault(WithoutFragment(url).AbsoluteUri);
        Uri referrer = Uri.TryCreate(request.ReferrerId ?? request.ReferrerName, UriKind.Absolute, out Uri? r) ? r : DocumentUrl;
        _inFlight++;
        bool isStatic = entry || !request.IsDynamic;
        if (isStatic)
        {
            _staticInFlight++;
        }

        Task<ModuleScript> pending = FetchModuleAsync(moduleRequest, ModuleDestination.Script, referrer, options).AsTask();
        _ = pending.ContinueWith(
            (task, _) => _loop.QueueTaskAfterParse(task.IsCompletedSuccessfully ? task.Result.Parse : null, TaskSource.Networking, () => Finish(request, moduleRequest, id, task, isStatic)),
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void Finish(ModuleLoadRequest request, ModuleRequest moduleRequest, string id, Task<ModuleScript> task, bool isStatic)
    {
        try
        {
            if (request.IsFinished)
            {
                return;
            }
            if (!task.IsCompletedSuccessfully || task.Result.Error is not null || task.Result.Source is null)
            {
                string reason = task.IsCompletedSuccessfully ? task.Result.Error?.Message ?? "unknown error" : task.Exception?.GetBaseException().Message ?? "cancelled";
                request.Fail("TypeError", FetchFailurePrefix + moduleRequest.Url + ": " + reason);
                return;
            }
            string source = task.Result.Source;
            switch (moduleRequest.Type)
            {
                case ModuleType.JavaScript:
                    // A parse is used only under the name it was made with.
                    request.Complete(task.Result.Parse?.Value is { } parsed && parsed.Source.Name == id ? new HostModule(parsed) : new HostModule(id, source));
                    break;
                case ModuleType.Json:
                    request.CompleteJson(id, source);
                    break;
                default:
                    Uri cssUrl = moduleRequest.Url;
                    request.CompleteSynthetic(id, realm => CssModuleFactory(realm, source, cssUrl));
                    break;
            }
        }
        finally
        {
            // The engine continues with the module that arrived when it is pumped: do it now, inside this task.
            // The module that arrived is a job in the microtask queue: run it now, so the graph's next requests exist before we decide
            // whether anything is still in flight.
            Engine?.RunHostCompletions();
            _loop.Microtasks.PerformCheckpoint();
            if (isStatic && --_staticInFlight == 0)
            {
                GraphRun?.Invoke();
            }
            if (--_inFlight == 0)
            {
                Quiesced?.Invoke();
            }
        }
    }
}

/// <summary>
/// The engine's host (<see cref="IJsHost"/>) for a document: the host clock for <c>Date</c>, console printing, the promise job and
/// rejection hooks, the module hooks of <see cref="WebModuleLoader"/>, and <c>import.meta</c>.
/// </summary>
public sealed class WebScriptHost : DefaultHost, IJsJobQueueHost
{
    private WebHost _host;
    private HtmlEventLoop _loop;
    private WebModuleLoader _modules;

    // A weak-reference collection point is a full blocking collection, so its price grows with the live heap. The engine's default of
    // 8 MiB of new allocation between two of them made a script-heavy page that holds a WeakRef collect after nearly every task. When a
    // weak target dies is unspecified (ECMA-262 §9.9), so wait for growth in proportion to the heap: the cost per allocated byte stays bounded.
    /// <inheritdoc/>
    protected override long WeakCollectionGrowthBytes => Math.Max(64L << 20, GC.GetTotalMemory(forceFullCollection: false) / 2);

    /// <summary>Creates the host.</summary>
    /// <param name="host">The web host seams (clock, console).</param>
    /// <param name="loop">The document's event loop.</param>
    /// <param name="modules">The document's module loader.</param>
    public WebScriptHost(WebHost host, HtmlEventLoop loop, WebModuleLoader modules)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(modules);
        _host = host;
        _loop = loop;
        _modules = modules;
    }

    /// <inheritdoc/>
    public override string DefaultLocale => _host.Navigator.Locale ?? _host.Navigator.Language;

    /// <summary>Called when script calls the engine's <c>print</c>; the document wires it to <c>console.log</c>.</summary>
    public Action<string>? PrintSink { get; set; }

    // Set when the engine serves documents: a hook then works for whichever of them is running.
    internal ScriptAgent? Agent { get; init; }

    internal ScriptingContext? Document { get; set; }

    // Takes the settings of another document of the agent, letting go of those of the one it had.
    internal void Follow(ScriptingContext document, WebHost host, HtmlEventLoop loop, WebModuleLoader modules) =>
        (Document, _host, _loop, _modules) = (document, host, loop, modules);

    internal ScriptingContext? Worker { get; init; }

    /// <inheritdoc />
    public override string? EnsureCanCompileStrings(CompileStringsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ScriptingContext? context = Document is { } first ? Agent!.Running(first) : Worker;
        return context is null || context.AllowsCodeGeneration(request.Code) ? null : "Content Security Policy";
    }

    private WebModuleLoader Modules => Document is { } first ? Agent!.Running(first).Modules : _modules;

    /// <inheritdoc />
    public override double CurrentTimeMs() => (double)_host.Clock.UtcNow.ToUnixTimeMilliseconds();

    /// <inheritdoc />
    public override double MonotonicMs() => _host.Clock.MonotonicMilliseconds;

    /// <inheritdoc />
    public override string TimeZoneId => _host.Clock.TimeZoneId;

    /// <inheritdoc />
    public override void Print(string text)
    {
        if (Document is { } first)
        {
            Agent!.Running(first).Console.Log(text);
        }
        else
        {
            PrintSink?.Invoke(text);
        }
    }

    // The engine's host-owned job queue (ECMA-262 9.5): promise jobs share the loop's microtask queue.

    /// <inheritdoc />
    public void EnqueuePromiseJob(HostJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _loop.EnqueueJob(job, DocumentOf(job));
    }

    // Null in a worker, which has one environment.
    private ScriptingContext? DocumentOf(HostJob job) => job.Realm is { } realm ? Agent?.DocumentOf(realm) : null;

    /// <inheritdoc />
    public void EnqueueFinalizationRegistryCleanupJob(HostJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        // A cleanup callback is a macrotask, not a microtask.
        _loop.QueueTask(TaskSource.Miscellaneous, () => job.Run());
    }

    /// <inheritdoc />
    public void EnqueueModuleLoadJob(HostJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _loop.EnqueueJob(job, DocumentOf(job));
    }

    /// <inheritdoc />
    public object? MakeJobCallback(JsObject callback, JsRealm realm) => realm;

    /// <inheritdoc />
    public JsValue CallJobCallback(HostJobCallback callback, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (callback.HostDefined is JsRealm realm && Agent?.DocumentOf(realm) is { } document && !document.IsAtWork)
        {
            // A job runs in the settings of its own realm, and not at all once the document of the function it calls is gone (HTML
            // "HostEnqueuePromiseJob"): a live document's function still hears of a promise it asked through a removed frame's then().
            if (document.IsDiscarded)
            {
                if (Agent.DocumentOfFunction(callback.Callback) is not { IsDiscarded: false } own)
                {
                    return JsValue.Undefined;
                }

                document = own;
            }

            using IDisposable scope = document.MakeCurrent();
            using IDisposable settings = WebContext.Enter(document.Environment);
            return callback.Invoke(thisValue, args);
        }

        return callback.Invoke(thisValue, args);
    }

    /// <inheritdoc />
    public bool TracksRejections => true;

    /// <inheritdoc />
    public override void PromiseRejectionTracker(JsObject promise, bool handled)
    {
        WebModuleLoader modules = Modules;
        ScriptEngine? engine = modules.Engine;
        if (engine is null)
        {
            return;
        }
        JsRealm realm = modules.Realm ?? engine.MainRealm;
        JsValue reason = default;
        Func<string> describe = static () => "";
        if (!handled)
        {
            JsPromise? p = realm.AsPromise(JsValue.FromObject(promise));
            reason = p?.Result ?? default;
            JsValue captured = reason;
            describe = () => realm.ToDisplayString(captured);
        }
        _loop.TrackRejection(promise, handled, reason, describe, handled ? null : Agent?.DocumentOfPromise(realm, promise, Document));
    }

    /// <inheritdoc />
    public override void HostLoadImportedModule(ModuleLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Modules.Load(request);
    }

    /// <inheritdoc />
    public override IReadOnlyList<string>? SupportedImportAttributes { get; } = ["type"];

    /// <inheritdoc />
    public override IReadOnlyList<KeyValuePair<string, JsValue>> GetImportMetaProperties(string moduleId)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        int hash = moduleId.IndexOf("#inline-module-", StringComparison.Ordinal);
        string url = hash < 0 ? moduleId : moduleId[..hash];
        return [new KeyValuePair<string, JsValue>("url", JsValue.FromString(url))];
    }

    /// <inheritdoc />
    public override void InitializeImportMeta(string moduleId, JsObject meta)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        ArgumentNullException.ThrowIfNull(meta);
        WebModuleLoader modules = Modules;
        ScriptEngine? engine = modules.Engine;
        if (engine is null)
        {
            return;
        }
        JsRealm realm = modules.Realm ?? engine.MainRealm;
        // import.meta.resolve (HTML §8.1.5 "import.meta.resolve(specifier)"): the URL the specifier would load, or a TypeError.
        JsObject resolve = realm.NewFunction("resolve", 1, (_, args) =>
        {
            string specifier = args.Length > 0 ? realm.ToDisplayString(args[0]) : "undefined";
            try
            {
                Uri.TryCreate(moduleId, UriKind.Absolute, out Uri? baseUrl);
                return JsValue.FromString(modules.ResolveModuleSpecifier(specifier, baseUrl ?? modules.DocumentUrl).AbsoluteUri);
            }
            catch (ModuleResolutionException e)
            {
                throw realm.NewException("TypeError", e.Message);
            }
        });
        realm.DefineData(meta, "resolve", JsValue.FromObject(resolve));
    }
}
