using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;
using RecursiveAI.OneWebRuntime.Workers;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The members every worker global scope has (HTML §10.2.1 "The WorkerGlobalScope common interface", §8.6 timers, §8.7 microtasks): the
/// worker's own <c>self</c>, <c>location</c>, <c>navigator</c>, <c>importScripts</c>, timers and error reporting, over the worker's
/// <see cref="ScriptingContext"/>.
/// </summary>
/// <remarks>Threading: a worker global scope belongs to its worker's thread; use it only from the worker's event loop.</remarks>
public partial class WorkerGlobalScope
{
    private ScriptingContext? _scripting;
    private WorkerLocation? _location;
    private WorkerNavigator? _navigator;
    private Timing.Performance? _performance;
    private Crypto.Crypto? _crypto;
    private Fonts.FontHost? _fonts;

    internal WorkerGlobalScope(ScriptingContext scripting)
        : this()
    {
        _scripting = scripting;
    }

    /// <summary>The script environment behind this global scope.</summary>
    /// <exception cref="InvalidOperationException">The scope was made without one.</exception>
    public ScriptingContext Scripting => _scripting ?? throw new InvalidOperationException("This WorkerGlobalScope has no script environment.");

    // The global scope is the worker loop's global event target, so the loop's error and rejection events reach its listeners.
    internal override HostEventTarget CreateHostTarget() => _scripting?.GlobalEventTarget ?? base.CreateHostTarget();

    internal Fonts.FontHost FontHost => _fonts ??= new(Scripting);

    /// <summary>
    /// Implements <c>fonts</c> (CSS Font Loading 3 §3): the faces the worker's script made and added, used by text drawn on the worker's
    /// canvases. The page's fonts are not in it.
    /// </summary>
    public virtual partial Fonts.FontFaceSet Fonts => FontHost.Set;

    /// <summary>Implements <c>self</c>: the scope itself.</summary>
    public virtual partial WorkerGlobalScope Self => this;

    /// <summary>Implements <c>location</c>: the worker script's URL (HTML §10.2.1 "WorkerLocation").</summary>
    public virtual partial WorkerLocation Location => _location ??= new WorkerLocation(Scripting);

    /// <summary>Implements <c>navigator</c>.</summary>
    public virtual partial WorkerNavigator Navigator => _navigator ??= new WorkerNavigator(Scripting);

    /// <summary>Implements <c>origin</c>: the serialized origin of the worker script's URL, <c>null</c> when it is opaque.</summary>
    public virtual partial string Origin => Scripting.OriginString;

    /// <summary>Implements <c>isSecureContext</c>: true, as for a window.</summary>
    public virtual partial bool IsSecureContext => true;

    /// <summary>Implements <c>crossOriginIsolated</c>: false for now; cross-origin isolation belongs to the website tier.</summary>
    public virtual partial bool CrossOriginIsolated => Scripting.CrossOriginIsolated;

    /// <summary>Implements <c>indexedDB</c>: the factory of the origin's databases.</summary>
    /// <exception cref="DomException"><c>SecurityError</c> for an opaque origin or when the host provides no storage.</exception>
    public virtual partial IndexedDb.IDBFactory IndexedDB => Scripting.DocumentStorage.IndexedDb;

    /// <summary>Implements <c>caches</c>: the origin's named request and response stores.</summary>
    public virtual partial CacheStorage Caches => Scripting.DocumentStorage.Caches;

    /// <summary>Implements <c>performance</c>.</summary>
    public virtual partial Timing.Performance Performance => _performance ??= new Timing.Performance(Scripting);

    /// <summary>Implements <c>crypto</c>.</summary>
    public virtual partial Crypto.Crypto Crypto => _crypto ??= new Crypto.Crypto(Scripting);

    /// <summary>The structured clone of the value (HTML §2.7 <c>structuredClone</c>); buffers and ports in <c>options.Transfer</c> move rather than copy.</summary>
    public virtual partial object? StructuredClone(object? value, StructuredSerializeOptions? options) =>
        Scripting.Messaging.Clone(value, options?.Transfer);

    /// <summary><c>setTimeout</c> with a C# callback (HTML §8.6): runs <paramref name="handler"/> once after <paramref name="timeout"/> milliseconds.</summary>
    /// <param name="handler">What to run, on the worker's thread, as a timer task.</param>
    /// <param name="timeout">The delay in milliseconds; negative counts as zero.</param>
    /// <returns>The handle for <see cref="ClearTimeout(int)"/>.</returns>
    public int SetTimeout(Action handler, int timeout = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Scripting.Timers.SetTimeout(handler, timeout);
    }

    /// <summary><c>setInterval</c> with a C# callback (HTML §8.6).</summary>
    /// <param name="handler">What to run each time.</param>
    /// <param name="timeout">The delay between runs in milliseconds; negative counts as zero.</param>
    /// <returns>The handle for <see cref="ClearInterval(int)"/>.</returns>
    public int SetInterval(Action handler, int timeout = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Scripting.Timers.SetInterval(handler, timeout);
    }

    /// <summary>Implements <c>setTimeout(handler, timeout, ...arguments)</c> (§8.6): a function is called with the arguments, a string is run as a classic script.</summary>
    public virtual partial int SetTimeout(Union<string, Function> handler, int timeout, params IReadOnlyList<object?> arguments) =>
        Scripting.Timers.SetTimeout(TimerCallback(handler, arguments), timeout);

    /// <summary>Implements <c>setInterval(handler, timeout, ...arguments)</c> (§8.6).</summary>
    public virtual partial int SetInterval(Union<string, Function> handler, int timeout, params IReadOnlyList<object?> arguments) =>
        Scripting.Timers.SetInterval(TimerCallback(handler, arguments), timeout);

    /// <summary>Cancels a timer set by <c>setTimeout</c> (HTML §8.6). An unknown handle does nothing.</summary>
    /// <param name="id">The handle.</param>
    public virtual partial void ClearTimeout(int id) => Scripting.Timers.Clear(id);

    /// <summary>Cancels a timer set by <c>setInterval</c>. An unknown handle does nothing.</summary>
    /// <param name="id">The handle.</param>
    public virtual partial void ClearInterval(int id) => Scripting.Timers.Clear(id);

    /// <summary>HTML §8.7 <c>queueMicrotask</c>: queues <paramref name="callback"/> on the worker loop's one microtask queue; an exception it throws is reported.</summary>
    /// <param name="callback">The callback.</param>
    public virtual partial void QueueMicrotask(VoidFunction callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Scripting.Loop.QueueMicrotask(() => callback());
    }

    /// <summary>HTML §8.1.4.6 <c>reportError</c>: reports <paramref name="e"/> as an uncaught exception without throwing it.</summary>
    /// <param name="e">The error: an <see cref="Exception"/> or any value.</param>
    public virtual partial void ReportError(object? e)
    {
        JsValue? thrown = e switch { JsValue v => v, JsObject o => JsValue.FromObject(o), _ => null };
        Scripting.Loop.ReportException(e is Exception ex
            ? ErrorReport.FromException(ex)
            : thrown is { } value
                ? ErrorReport.FromValue(Scripting.Realm.Js, value)
                : new ErrorReport(Convert.ToString(e, System.Globalization.CultureInfo.InvariantCulture) ?? "null"));
    }

    /// <summary>
    /// Implements <c>importScripts(...urls)</c> (HTML §10.2.4 "importScripts"): parses every URL first, then fetches and runs each classic script in
    /// order, blocking the worker's thread while a script is fetched.
    /// </summary>
    /// <param name="urls">Script URLs, resolved against the worker script's URL.</param>
    /// <exception cref="ArgumentException">A module worker has no <c>importScripts</c>; script sees a <c>TypeError</c>.</exception>
    /// <exception cref="DomException"><c>SyntaxError</c> for a URL that does not parse; <c>NetworkError</c> when a script cannot be fetched or is not served as JavaScript.</exception>
    public virtual partial void ImportScripts(params IReadOnlyList<string> urls)
    {
        ArgumentNullException.ThrowIfNull(urls);
        ScriptingContext scripting = Scripting;
        // Step 1-2 (HTML §10.2.4 importScripts): a module worker has no importScripts; it is a TypeError to call it.
        if (scripting.WorkerIsModule)
        {
            throw WebErrors.TypeError("Module scripts don't support importScripts().");
        }

        UrlRecord? baseRecord = UrlParser.Parse(scripting.DocumentUrl.AbsoluteUri, null);
        var parsed = new List<Uri>(urls.Count);
        foreach (string text in urls)
        {
            UrlRecord? record = UrlParser.Parse(text, baseRecord);
            if (record is null || !Uri.TryCreate(record.Serialize(), UriKind.Absolute, out Uri? uri))
            {
                throw WebErrors.Dom("Failed to execute 'importScripts' on 'WorkerGlobalScope': The URL '" + text + "' is invalid.", "SyntaxError");
            }

            parsed.Add(uri);
        }

        foreach (Uri uri in parsed)
        {
            FetchedText fetched = FetchBlocking(scripting, uri);
            // HTML "fetch a classic worker-imported script": anything but a JavaScript MIME type is a network error.
            if (!ScriptFetcher.IsJavaScriptMimeType(fetched.MimeEssence))
            {
                throw WebErrors.Dom("Failed to execute 'importScripts' on 'WorkerGlobalScope': The script at '" + uri + "' is not served with a JavaScript MIME type.", "NetworkError");
            }

            // Looked up only now that the load has passed its checks; the page or another worker may have parsed it already.
            string name = fetched.Url.AbsoluteUri;
            if (scripting.PreparedScripts?.Load(name, fetched.Text, isModule: false, ahead: false).Value is { } prepared)
            {
                scripting.Realm.Js.Evaluate(prepared);
            }
            else
            {
                scripting.Realm.Js.Evaluate(fetched.Text, name);
            }
        }
    }

    // "Fetch a classic worker-imported script": synchronous from the script's point of view, so the thread waits. The wait ends early when the
    // worker is terminated. The synchronization context is cleared while the fetch starts so that nothing it awaits resumes on this blocked thread.
    private static FetchedText FetchBlocking(ScriptingContext scripting, Uri uri)
    {
        var request = new ResourceRequest(uri, ResourceKind.Worker)
        {
            Destination = "script",
            Directives = Csp.Destinations.ScriptElement,
            Referrer = scripting.DocumentUrl,
            // HTML "fetch a classic worker-imported script": a script request, so another origin's script loads.
            Mode = "no-cors",
            Credentials = "same-origin",
            InitiatorOrigin = scripting.OriginString == "null" ? null : scripting.OriginString,
        };
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            // A blob: URL is answered from the store of the worker's origin and never reaches the resolver, which holds the other loads to
            // the policy: it is asked here.
            Task<FetchedText> fetch = uri.Scheme == "blob" && scripting.PolicyRefuses(request)
                ? Task.FromException<FetchedText>(new ResourceResolverException("Content Security Policy does not allow the script."))
                : ScriptFetcher.FetchTextAsync(new Files.BlobUrlResolver(scripting.Environment.BlobUrls, scripting.Environment.Resolver!), request, scripting.StopToken).AsTask();
            fetch.Wait(scripting.StopToken);
            return fetch.Result;
        }
        catch (Exception e) when (e is ResourceResolverException or AggregateException)
        {
            Exception inner = e is AggregateException a ? a.GetBaseException() : e;
            if (inner is OperationCanceledException)
            {
                throw inner;
            }

            throw WebErrors.Dom("Failed to execute 'importScripts' on 'WorkerGlobalScope': The script at '" + uri + "' failed to load: " + inner.Message, "NetworkError");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private Action TimerCallback(Union<string, Function> handler, IReadOnlyList<object?> arguments)
    {
        if (handler.Is2)
        {
            Function f = handler.As2();
            object?[] saved = [.. arguments];
            return () => f(saved);
        }

        // HTML §8.6 step 7.2: a string handler is compiled and run as a script.
        string text = handler.As1();
        return () => Scripting.Realm.Js.Evaluate(text, "timer handler");
    }
}

/// <summary>
/// <c>DedicatedWorkerGlobalScope</c> (HTML §10.2.1.1): the global object of a dedicated worker. <c>postMessage</c> and <c>onmessage</c> go
/// through the worker's implicit port, which is entangled with the <see cref="Worker"/> object's.
/// </summary>
public partial class DedicatedWorkerGlobalScope
{
    private readonly string _name = "";

    internal DedicatedWorkerGlobalScope(ScriptingContext scripting, string name)
        : base(scripting)
    {
        _name = name;
    }

    /// <summary>The implicit port inside the worker: <c>message</c> events fire at this scope, not at the port.</summary>
    internal MessagePort? InsidePort { get; set; }

    internal WorkerAgent? Agent { get; set; }

    /// <summary>Implements <c>name</c>: the <c>name</c> option the worker was made with.</summary>
    public virtual partial string Name => _name;

    /// <summary>Implements <c>postMessage(message, transfer)</c> (HTML §10.2.1.1): clones <paramref name="message"/> and queues it on the <see cref="Worker"/> object.</summary>
    /// <param name="message">The value to clone.</param>
    /// <param name="transfer">Objects to move instead of copy: ports and buffers.</param>
    /// <exception cref="DomException"><c>DataCloneError</c> when the value or the transfer list cannot be cloned.</exception>
    public virtual partial void PostMessage(object? message, IReadOnlyList<object> transfer)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        (InsidePort ?? throw new InvalidOperationException("The worker has no implicit port yet.")).PostMessage(message, transfer);
    }

    /// <summary>Implements <c>postMessage(message, options)</c>.</summary>
    public virtual partial void PostMessage(object? message, StructuredSerializeOptions? options) => PostMessage(message, options?.Transfer ?? []);

    /// <summary>Implements <c>close()</c> (HTML §10.2.6 "closing workers"): discards the tasks still queued and stops the worker's loop when the current task ends.</summary>
    public virtual partial void Close() => Agent?.RequestClose();

    /// <summary>Implements <c>requestAnimationFrame</c>: runs the callback on the next frame of the worker's scheduler, in request order.</summary>
    public virtual partial uint RequestAnimationFrame(FrameRequestCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return (uint)Scripting.Frames.Request(t => callback(t));
    }

    /// <summary>Implements <c>cancelAnimationFrame</c>. An unknown handle does nothing.</summary>
    public virtual partial void CancelAnimationFrame(uint handle) => Scripting.Frames.Cancel((int)Math.Min(handle, int.MaxValue));
}

/// <summary>
/// <c>SharedWorkerGlobalScope</c> (HTML §10.2.1.2): the global object of a shared worker. Each client that connects fires a <c>connect</c>
/// event whose <c>ports</c> holds the client's port.
/// </summary>
public partial class SharedWorkerGlobalScope
{
    private readonly string _name = "";

    internal SharedWorkerGlobalScope(ScriptingContext scripting, string name)
        : base(scripting)
    {
        _name = name;
    }

    internal WorkerAgent? Agent { get; set; }

    /// <summary>Implements <c>name</c>: the name the worker was made with.</summary>
    public virtual partial string Name => _name;

    /// <summary>Implements <c>close()</c>: no more clients may connect; the worker stops when the current task ends.</summary>
    public virtual partial void Close() => Agent?.RequestClose();
}

/// <summary><c>WorkerLocation</c> (HTML §10.2.1 "WorkerLocation"): the worker script's final URL, read only.</summary>
public partial class WorkerLocation
{
    private ScriptingContext? _scripting;

    internal WorkerLocation(ScriptingContext scripting)
        : this()
    {
        _scripting = scripting;
    }

    private UrlObject Parsed => UrlObject.Create((_scripting ?? throw new InvalidOperationException("This WorkerLocation has no worker.")).DocumentUrl.AbsoluteUri);

    /// <summary>Implements <c>href</c>.</summary>
    public virtual partial string Href => Parsed.Href;

    /// <summary>Implements <c>origin</c>: <c>null</c> for an opaque origin.</summary>
    public virtual partial string Origin => Parsed.Origin;

    /// <summary>Implements <c>protocol</c>: the scheme and a colon.</summary>
    public virtual partial string Protocol => Parsed.Protocol;

    /// <summary>Implements <c>host</c>.</summary>
    public virtual partial string Host => Parsed.Host;

    /// <summary>Implements <c>hostname</c>.</summary>
    public virtual partial string Hostname => Parsed.Hostname;

    /// <summary>Implements <c>port</c>.</summary>
    public virtual partial string Port => Parsed.Port;

    /// <summary>Implements <c>pathname</c>.</summary>
    public virtual partial string Pathname => Parsed.Pathname;

    /// <summary>Implements <c>search</c>.</summary>
    public virtual partial string Search => Parsed.Search;

    /// <summary>Implements <c>hash</c>.</summary>
    public virtual partial string Hash => Parsed.Hash;
}

/// <summary><c>WorkerNavigator</c> (HTML §8.9.1): the identification, language and concurrency values of the host's <see cref="NavigatorInfo"/>, as <c>navigator</c> reports them in a window.</summary>
public partial class WorkerNavigator
{
    private ScriptingContext? _context;
    private IReadOnlyList<string>? _languages;

    internal WorkerNavigator(ScriptingContext context)
        : this()
    {
        _context = context;
    }

    private ScriptingContext Context => _context ?? throw new InvalidOperationException("This WorkerNavigator has no worker.");

    private NavigatorInfo Info => Context.Host.Navigator;

    /// <summary>Implements <c>storage</c>: persistence and quota of the origin's storage.</summary>
    public virtual partial global::RecursiveAI.OneWebRuntime.Storage.StorageManager Storage => Context.DocumentStorage.Manager;

    /// <summary>Implements <c>appCodeName</c>: always <c>Mozilla</c>.</summary>
    public virtual partial string AppCodeName => "Mozilla";

    /// <summary>Implements <c>appName</c>: always <c>Netscape</c>.</summary>
    public virtual partial string AppName => "Netscape";

    /// <summary>Implements <c>appVersion</c>.</summary>
    public virtual partial string AppVersion => Info.EffectiveAppVersion;

    /// <summary>Implements <c>platform</c>.</summary>
    public virtual partial string Platform => Info.EffectivePlatform;

    /// <summary>Implements <c>product</c>: always <c>Gecko</c>.</summary>
    public virtual partial string Product => "Gecko";

    /// <summary>Implements <c>productSub</c>: always <c>20030107</c>.</summary>
    public virtual partial string ProductSub => "20030107";

    /// <summary><c>navigator.userAgentData</c>, as in a window.</summary>
    public virtual partial UaClientHints.NavigatorUAData UserAgentData => new(Context);

    /// <summary>Implements <c>userAgent</c>.</summary>
    public virtual partial string UserAgent => Info.UserAgent;

    /// <summary>Implements <c>vendor</c>: the empty string.</summary>
    public virtual partial string Vendor => "";

    /// <summary>Implements <c>vendorSub</c>: the empty string.</summary>
    public virtual partial string VendorSub => "";

    /// <summary>Implements <c>oscpu</c>: the empty string.</summary>
    public virtual partial string Oscpu => "";

    /// <summary>Implements <c>language</c>.</summary>
    public virtual partial string Language => Info.Language;

    /// <summary>Implements <c>languages</c>: the same list on every read.</summary>
    public virtual partial IReadOnlyList<string> Languages =>
        _languages is { } known && known.SequenceEqual(Info.EffectiveLanguages) ? known : _languages = [.. Info.EffectiveLanguages];

    /// <summary>Implements <c>onLine</c>.</summary>
    public virtual partial bool OnLine => Context.OnLine;

    /// <summary>Implements <c>hardwareConcurrency</c>.</summary>
    public virtual partial ulong HardwareConcurrency => (ulong)Math.Max(1, Info.HardwareConcurrency);

    /// <summary>Implements <c>taintEnabled()</c>: always false.</summary>
    public virtual partial bool TaintEnabled() => false;
}
