using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.ConsoleApi;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// Everything a document with script needs, created together when the document first gets script: the event loop, the script engine
/// and its realm, the timers, the module loader and the console, and (when a mutable document is given) the script element behaviour.
/// </summary>
/// <remarks>
/// <para>Threading: construct and use it on the thread of the host <see cref="SynchronizationContext"/>; that thread is the event-loop
/// thread and the engine's thread.</para>
/// <para>Globals installed in the realm: <c>window</c>, <c>self</c>, <c>setTimeout</c>, <c>setInterval</c>, <c>clearTimeout</c>,
/// <c>clearInterval</c>, <c>queueMicrotask</c>, <c>requestAnimationFrame</c>, <c>cancelAnimationFrame</c>, <c>requestIdleCallback</c>,
/// <c>cancelIdleCallback</c>, <c>reportError</c> and <c>console</c>. They are written by hand until the generated bindings for the
/// <c>Window</c> and <c>console</c> interfaces replace them; the C# objects behind them are the permanent implementation.</para>
/// </remarks>
public sealed partial class ScriptingContext
{
    private readonly WebHost _host;
    private readonly Window? _window;
    // A worker's; a window's engine host belongs to its agent.
    private readonly WebScriptHost? _scriptHost;
    private readonly Html.FrameElements? _frameElements;
    private Uri _documentUrl;
    private DocumentStorage? _documentStorage;

    /// <summary>Creates the script environment of a document.</summary>
    /// <param name="host">The host seams. <see cref="WebHost.SynchronizationContext"/> (or the current context) is the loop's thread;
    /// <see cref="WebHost.Scheduler"/> defaults to <see cref="SystemScheduler"/>.</param>
    /// <param name="documentUrl">The document's URL: the base of relative script URLs.</param>
    /// <param name="document">The document's mutable tree, or null for a script environment with no DOM (script element behaviour is then off).</param>
    public ScriptingContext(WebHost host, Uri documentUrl, MutableDocument? document = null)
        : this(host, documentUrl, document, null)
    {
    }

    private readonly bool _scriptingEnabled = true;

    internal Html.Geolocation? Geolocation { get; set; }

    /// <summary>
    /// Creates the environment of a document whose origin may be inherited (HTML §7.1.1 "origin", the "inherits origin" rule for
    /// <c>about:blank</c> and <c>about:srcdoc</c>): when <paramref name="creator"/> is given and the URL is <c>about:blank</c>, the
    /// document takes the creator's origin, and with it the creator's storage partition.
    /// </summary>
    internal ScriptingContext(WebHost host, Uri documentUrl, MutableDocument? document, ScriptingContext? creator, ScriptAgent? agent = null, Navigation.Navigable? navigable = null, bool replaceable = false)
    {
        // Set before anything reads it: the document's origin, cookies and storage depend on where it is.
        Navigable = navigable;
        if (navigable?.Parent?.ActiveContext is { } embedder)
        {
            StopLayoutWith(embedder);
        }

        _scriptingEnabled = host?.Settings.ScriptingEnabled ?? true;
        Sandbox = navigable?.Sandbox ?? Navigation.SandboxFlags.None;
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(documentUrl);
        // Everything this document loads goes through the host's resolver by way of the cookie store (cookies are sent and stored per request).
        HostAsGiven = host;
        _languagesTold = string.Join(',', host.Navigator.EffectiveLanguages);
        host = host.WithResolver(new Fetch.PolicyResolver(new Timing.TimingResolver(new CookieResolver(Lifetime = new Fetch.LifetimeResolver(host.Resolver, this), host.Cookies, host.CookieHandling, host.Clock, () => _siteAsLeft ?? CookieSiteUrl(_documentUrl!)), host.Clock, ResourceFinished, AskedFor), () => OriginString, () => _documentUrl!, () => ReferrerPolicy, () => ProhibitsMixedContent, () => Csp, () => UpgradesInsecureRequests));
        _host = host;
        _documentUrl = documentUrl;
        CreationUrl = documentUrl;
        if ((Sandbox & Navigation.SandboxFlags.Origin) != 0)
        {
            _inheritedOrigin = "null";
        }
        else if (creator is not null && documentUrl.Scheme == "about")
        {
            _inheritedOrigin = creator.OriginString;
            _inheritedKey = creator.StorageKey;
            InheritPolicy(creator);
        }
        SynchronizationContext context = host.SynchronizationContext
            ?? SynchronizationContext.Current
            ?? throw new InvalidOperationException("A document with script needs a SynchronizationContext: set WebHost.SynchronizationContext or create the environment on a thread that has one.");
        var scheduler = _scheduler = new DocumentScheduler(host.Scheduler ?? new SystemScheduler(host.Clock));
        var sink = new SerializedConsoleSink(host.Console);
        Loop = new HtmlEventLoop(context, sink, agent?.Microtasks) { Owner = this, ScriptTimeout = host.ScriptTimeout };
        Agent = agent ?? new ScriptAgent(Loop.MicrotaskQueue);
        Environment = new WebContext(Loop, _inheritedOrigin ?? WebContext.OriginOf(documentUrl))
        {
            BaseUrl = documentUrl,
            Resolver = host.Resolver,
            Scheduler = scheduler,
            Clock = host.Clock,
            Seams = host,
        };
        Loop.Environment = Environment;
        Environment.BlobUrls.Join(Files.BlobUrlPeers.Of(host.Storage), () => StorageKey);
        using IDisposable environmentScope = WebContext.Enter(Environment);
        GlobalEventTarget = new WindowTarget();
        _window = new Window(this);
        _window.AdoptHostTarget(GlobalEventTarget);
        Loop.GlobalTarget = GlobalEventTarget;
        Document = document;
        if (document is not null)
        {
            Dom = new Dom.DomHost(document, host) { DocumentUrl = documentUrl, DefaultView = WindowObject, Scripting = this };
            Dom.AttachLoop(Loop, () => _scriptDepth == 0);
            // Toggle events and "close" are tasks, and autofocus candidates are flushed in the rendering steps, of this document's loop.
            Dom.DocumentObject.AttachEventLoop(Loop);
        }
        PreparedScripts = host.PreparedScripts;
        Modules = new WebModuleLoader(new Files.BlobUrlResolver(Environment.BlobUrls, host.Resolver), Loop, documentUrl) { PreparedScripts = PreparedScripts };
        // HTML 7.2.2 and ECMA-262 9.6: the realm's global object is the Window platform object, made by the engine's global factory; script sees
        // it through a WindowProxy, which is also the realm's global this value. The first document of an agent makes the engine; a later one
        // is another realm in it.
        WebRealm? created = null;
        JsRealm realm;
        // An engine keeps its first realm, and all that realm's script made, for as long as it lives. A host that frees replaced documents
        // (see WebHost.FreesReplacedDocuments) has that realm be nobody's; a document the embedder made itself is always the first realm.
        if (agent is null)
        {
            var scriptHost = Agent.Host = new WebScriptHost(host, Loop, Modules) { Agent = Agent, Document = this };
            bool bare = host.FreesReplacedDocuments && (replaceable || navigable is not null);
            Engine = Agent.Engine = new ScriptEngine(new ScriptEngineOptions { Host = scriptHost, ThrowOnUnhandledRejection = false, Limits = host.ScriptLimits ?? RealmLimits.ForApplicationScript(), CreateGlobal = bare ? null : r => CreateWindowGlobal(r, host, out created) });
            realm = bare ? Engine.CreateRealm(r => CreateWindowGlobal(r, host, out created)) : Engine.MainRealm;
        }
        else
        {
            if (agent.Host!.Document is { IsDiscarded: true } or { Loop.IsHeld: true })
            {
                agent.Host.Follow(this, host, Loop, Modules);
            }

            Engine = agent.Engine;
            realm = Engine.CreateRealm(r => CreateWindowGlobal(r, host, out created));
        }

        Agent.Add(realm, this);
        _counted = true;
        Agent.LiveDocuments++;
        Realm = created!;
        foreach (BindingGroup group in WindowGroups())
        {
            Realm.Install(group);
        }
        // The Cookie Store API is for secure contexts; a page served over plain HTTP finds only document.cookie.
        if (documentUrl.Scheme == "http" && !Cookies.CookieJar.IsSecureUrl(documentUrl))
        {
            realm.Delete(realm.Global, "CookieStore");
            realm.Delete(realm.Global, "CookieChangeEvent");
            realm.Delete(realm.Global, "cookieStore");
        }
        Modules.Engine = Engine;
        Modules.Realm = realm;
        JsObject proxy = realm.NewWindowProxy(realm.Global);
        realm.SetGlobalThisValue(proxy);
        Realm.GlobalProxy = proxy;
        if (Dom is not null)
        {
            Modules.CssModuleFactory = MakeCssModule;
            document!.AdoptedSheetSpecifierResolver = ResolveAdoptedSheet;
            Dom!.ModulePreload = PreloadModule;
        }
        Loop.AttachEngine(Engine);
        Bridge = new TaskPromiseBridge(Loop);
        Timers = new TimerService(Loop, scheduler);
        Frames = new AnimationFrameService(Loop, scheduler);
        Idle = new IdleCallbackService(Loop, host.Clock, scheduler);
        Console = new WebConsole(sink, host.Clock);
        InstallConsoleHooks();
        InstallGlobals(Realm.Js);
        InstallConsole(Realm.Js);
        HideSharedMemory(Realm.Js);
        InstallWebPlatform();
        // Generated typed proxies reach script through this; the most recently created environment is the one they use.
        var proxyHost = _proxyHost = new ScriptProxyHost(this);
        Proxies.JsBridge.Host = proxyHost;
        ProxyHostsByRealm.AddOrUpdate(Realm, proxyHost);
        Proxies.JsBridge.HostResolver = HostOfTarget;
        if (DocumentObject is { } documentObject)
        {
            ProxyHostsByDocument.AddOrUpdate(documentObject, proxyHost);
            Proxies.JsBridge.HostResolver = HostOfTarget;
        }
        if (document is not null)
        {
            Loop.AddCommitParticipant(new DocumentCommitParticipant(document));
            document.EventWindow = GlobalEventTarget;
            document.EventHooks = new LoopEventHooks(Loop);
            document.MutationObserverMicrotaskRequested = () => Loop.QueueMicrotask(document.NotifyMutationObservers);
            document.MutationObserverExceptionReporter = e => Loop.ReportException(ErrorReport.FromException(e));
            // Policies of a document that was parsed before its script environment existed (XML, or one the host owns).
            ApplyParsedPolicies(document);
            Scripts = new ScriptElements(this, document);
            Refresh = new Html.DeclarativeRefresh(this, document);
            _frameElements = new Html.FrameElements(this, document);
            Dom!.CurrentScriptSource = () => Scripts.CurrentScript;
            Dom.ParserSource = () => NotShownAnyMore ? _detachedInput ??= new Html.DetachedDocumentInput(Dom) : Parser!;
            // Event handler content attributes already in the tree (a document parsed before its script environment) are activated now (HTML §8.1.8.1).
            Dom.ActivateHandlerAttributes();
        }
    }

    /// <summary>
    /// Disposes the media players of the document, with their decoders and audio devices. A host that attaches its own document calls it when the
    /// document goes away (closed or navigated from).
    /// </summary>
    public void ReleaseMedia() => Dom?.Media?.Dispose();

    // Every app-tier group exposed to a Window ([Exposed=Window]); each interface installs only where its own exposure says so.
    private static List<BindingGroup> WindowGroups()
    {
        List<BindingGroup> groups = [];
        groups.Add(global::RecursiveAI.OneWebRuntime.Dom.DomBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Events.EventsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Html.HtmlBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Device.DeviceBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Scheduling.SchedulingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Locks.LocksBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Reporting.ReportingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Speech.SpeechBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.TrustedTypes.TrustedTypesBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.ViewTransitions.ViewTransitionsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.UaClientHints.UaClientHintsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Timing.TimingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Geometry.GeometryBindings.Group);
        if (WebFeatures.Animations)
        {
            groups.Add(global::RecursiveAI.OneWebRuntime.Animations.AnimationsBindings.Group);
        }

        groups.Add(global::RecursiveAI.OneWebRuntime.Csp.CspBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.CookieStoreApi.CookieStoreApiBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Fonts.FontsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Cssom.CssomBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Observers.ObserversBindings.Group);
        if (WebFeatures.Svg)
        {
            groups.Add(global::RecursiveAI.OneWebRuntime.Svg.SvgBindings.Group);
        }

        if (WebFeatures.Clipboard)
        {
            groups.Add(global::RecursiveAI.OneWebRuntime.Clipboard.ClipboardBindings.Group);
        }

        groups.Add(global::RecursiveAI.OneWebRuntime.Permissions.PermissionsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Workers.WorkersBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Notifications.NotificationsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.CredentialManagement.CredentialManagementBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Webauthn.WebauthnBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Media.MediaBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Webvtt.WebvttBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Url.UrlBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Encoding.EncodingBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Streams.StreamsBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Files.FilesBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Fetch.FetchBindings.Group);
        groups.Add(global::RecursiveAI.OneWebRuntime.Storage.StorageBindings.Group);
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

    // The engine's global factory (ECMA-262 9.6 InitializeHostDefinedRealm): installs the DOM and HTML interfaces and returns the Window made for them.
    // Only the three prototypes exist while it runs, so it makes the interfaces and the one object and nothing else.
    private JsObject CreateWindowGlobal(JsRealm js, WebHost host, out WebRealm web)
    {
        web = new WebRealm(js, Exposure.Window, host, this);
        web.InstallInterface(WindowJs.Binding);
        return web.WrapGlobal(WindowObject);
    }

    /// <summary>The storage of the document (storage key, Web Storage, IndexedDB, <c>navigator.storage</c>), made on first use.</summary>
    internal DocumentStorage DocumentStorage => _documentStorage ??= new DocumentStorage(this, _host, _documentUrl, _inheritedOrigin);

    /// <summary>Lets go of what the context holds in storage that outlives it.</summary>
    internal void ReleaseStorage()
    {
        Environment.BlobUrls.Close();
        _documentStorage?.Release();
        Locks.LockRegistry.Release(this);
    }

    // HTML "fetch a single module script" for type css: the module's default export is one constructed style sheet made from the text.
    private JsValue MakeCssModule(JsRealm realm, string text, Uri url)
    {
        Cssom.CSSStyleSheet sheet = MakeCssModuleSheet(text, url);
        try
        {
            return Realm.Wrap(sheet);
        }
        catch (InvalidOperationException)
        {
            // The realm has no bindings for the CSSOM group installed: keep the plain object with the text, as before the CSSOM existed.
            JsObject placeholder = realm.NewObject();
            realm.DefineData(placeholder, "cssText", JsValue.FromString(text));
            return JsValue.FromObject(placeholder);
        }
    }

    // One style sheet object per CSS module URL: import(), a modulepreload and a declarative adopted style sheet all share it (HTML module map).
    private readonly Dictionary<string, Cssom.CSSStyleSheet> _cssModuleSheets = new(StringComparer.Ordinal);

    internal Cssom.CSSStyleSheet MakeCssModuleSheet(string text, Uri url)
    {
        string id = WebModuleLoader.WithoutFragment(url).AbsoluteUri;
        if (_cssModuleSheets.TryGetValue(id, out Cssom.CSSStyleSheet? known))
        {
            return known;
        }

        using (Dom!.MakeCurrent())
        {
            var sheet = new Cssom.CSSStyleSheet(new Cssom.CSSStyleSheetInit { BaseURL = url.AbsoluteUri });
            sheet.ReplaceSync(text);
            _cssModuleSheets[id] = sheet;
            return sheet;
        }
    }

    /// <summary>The settings object of the document: its origin, base URL and the host seams the network APIs use.</summary>
    internal WebContext Environment { get; }

    /// <summary>The document's event loop.</summary>
    public HtmlEventLoop Loop { get; }

    /// <summary>The global object's OneHtml event target (<c>window</c>): <c>error</c> and rejection events fire at it.</summary>
    public HostEventTarget GlobalEventTarget { get; }

    /// <summary>The <c>Window</c> platform object of the document: timers, microtasks, animation frames and error reporting.</summary>
    /// <exception cref="InvalidOperationException">The environment is a worker's, which has no window (see <see cref="WorkerGlobal"/>).</exception>
    public Window WindowObject => _window ?? throw new InvalidOperationException("A worker environment has no Window; its global object is WorkerGlobal.");

    /// <summary>The script engine of the document.</summary>
    public ScriptEngine Engine { get; }

    /// <summary>The document's realm.</summary>
    public WebRealm Realm { get; }

    /// <summary>The document's mutable tree, when it has one.</summary>
    public MutableDocument? Document { get; }

    /// <summary>The <c>Document</c> platform object of the tree, or null when there is none: the C# face of <c>document</c>, with the same identity script sees.</summary>
    public Dom.Document? DocumentObject => Dom?.Wrap(Document!.Root) as Dom.Document;

    /// <summary>The platform object of a node of the document's tree: the same object every time, and the one script sees (DOM §4.4).</summary>
    /// <param name="node">A node of <see cref="Document"/>'s tree.</param>
    /// <returns>The node's object, a typed element class when one is registered for its tag; null when the node is the null node or there is no tree.</returns>
    public Dom.Node? Wrap(MutableNode node) => Dom?.Wrap(node);

    /// <summary>The node of the document's tree that a platform object stands over.</summary>
    /// <remarks>
    /// The handle does not keep the node: once script or C# has removed it and no platform object of its tree is referenced, the
    /// event loop releases it and the handle is stale (<c>MutableNode.IsStale</c>). Keep the object to keep the node.
    /// </remarks>
    /// <param name="node">A platform node object.</param>
    /// <returns>The mutable node.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is null.</exception>
    public static MutableNode MutableNodeOf(Dom.Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.MNode;
    }

    /// <summary>The DOM behaviour of the document (node objects, custom elements), or null when there is no document tree.</summary>
    internal Dom.DomHost? Dom { get; }

    /// <summary>The module loader: import maps, module map, fetching.</summary>
    public WebModuleLoader Modules { get; }

    /// <summary>The Task and promise bridge on this loop.</summary>
    public TaskPromiseBridge Bridge { get; }

    /// <summary><c>setTimeout</c> and friends.</summary>
    public TimerService Timers { get; }

    /// <summary><c>requestAnimationFrame</c>.</summary>
    public AnimationFrameService Frames { get; }

    /// <summary><c>requestIdleCallback</c>.</summary>
    public IdleCallbackService Idle { get; }

    /// <summary>The <c>console</c> namespace.</summary>
    public WebConsole Console { get; }

    private Html.DocumentParser? _parser;
    private Html.DetachedDocumentInput? _detachedInput;

    // The document of a removed frame, or one its frame no longer shows, is written to like any document without a browsing context: no scripts
    // run and its history is not touched. A script of that document that is still being parsed keeps writing into its own parser.
    private bool NotShownAnyMore => Navigable is { } navigable && (navigable.IsDetached || !ReferenceEquals(navigable.ActiveContext, this))
        && _parser?.Input.ActiveParser is not { ScriptNestingLevel: > 0 };

    /// <summary>The parser driver of the document: feeds input on the loop, runs parser-inserted scripts and takes <c>document.write</c>; null when there is no document tree.</summary>
    public Html.DocumentParser? Parser => Scripts is null ? null : _parser ??= new Html.DocumentParser(this);

    // HTML §13.2.6.4.8: when the JavaScript execution context stack is empty, perform a microtask checkpoint before preparing a script.
    internal void PerformParserCheckpoint()
    {
        if (_scriptDepth == 0)
        {
            Loop.Microtasks.PerformCheckpoint();
        }
    }

    /// <summary>Script element behaviour (prepare and execute the script element), or null when there is no document tree.</summary>
    public ScriptElements? Scripts { get; }

    internal PreparedScriptCache? PreparedScripts { get; private init; }

    /// <summary>
    /// Runs a classic script (HTML "run a classic script"): evaluates <paramref name="source"/> in the realm. A script that throws is
    /// reported (HTML "report an exception") rather than thrown; promise jobs it queued run before the call returns.
    /// </summary>
    /// <param name="source">The script text.</param>
    /// <param name="name">The script's URL or a name for stack traces; relative <c>import()</c> in it resolves against this when it is a URL.</param>
    /// <returns>True when the script completed normally.</returns>
    public bool RunClassicScript(string source, string name) => RunClassicScript(source, name, null);

    // With the script's parse, made from the same source and name, the engine does not parse again.
    internal bool RunClassicScript(string source, string name, PreparedSource? prepared)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        // Scripting is over for a document that was unloaded, whoever still holds it.
        if (Realm.Js.IsReleased)
        {
            return false;
        }

        try
        {
            Enter(() => prepared is null ? Realm.Js.Evaluate(source, name) : Realm.Js.Evaluate(prepared));
            return true;
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            Loop.ReportException(ErrorReport.FromException(e));
            return false;
        }
    }

    private int _scriptDepth;

    // Typed proxies find the environment of the document their target belongs to, so several environments in a process do not take over each other.
    private ScriptProxyHost? _proxyHost;

    // An unloaded document is no longer the one typed proxies reach script through.
    private void ForgetProxyHost()
    {
        if (_proxyHost is not null && ReferenceEquals(Proxies.JsBridge.Host, _proxyHost))
        {
            Proxies.JsBridge.Host = Navigable?.Top.ActiveContext is { IsDiscarded: false } top ? top._proxyHost : null;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dom.Document, ScriptProxyHost> ProxyHostsByDocument = new();

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebRealm, ScriptProxyHost> ProxyHostsByRealm = new();

    private static ScriptProxyHost? HostOfTarget(object target)
    {
        WebRealm? realm = target switch
        {
            Proxies.JsProxy p => p.Handle.Realm,
            Proxies.JsHandle h => h.Realm,
            _ => null,
        };
        if (realm is not null)
        {
            return ProxyHostsByRealm.TryGetValue(realm, out ScriptProxyHost? byRealm) ? byRealm : null;
        }

        Dom.Document? document = target switch
        {
            Dom.Document d => d,
            Dom.Node n => n.OwnerDocument,
            Html.Window w => w.Document,
            _ => null,
        };
        return document is not null && ProxyHostsByDocument.TryGetValue(document, out ScriptProxyHost? host) ? host : null;
    }
    private ScriptEntryScope? _entryScope;

    // A callback the platform calls into script (HTML "call a user object's operation"): counted like any other entry, so the checkpoint
    // that "clean up after running script" asks for happens when the outermost one returns, not while script is running further up.
    internal IDisposable EnterCallbackScope()
    {
        _scriptDepth++;
        // The platform also calls script from input the host delivers on the UI thread, outside any entry of ours; the callback still runs in this
        // document's settings object (HTML "environment settings object"), so relative URLs, the resolver and the clock are the document's.
        return WebContext.IsCurrent(Environment) ? _entryScope ??= new ScriptEntryScope(this, null) : new ScriptEntryScope(this, WebContext.Enter(Environment));
    }

    private sealed class ScriptEntryScope(ScriptingContext context, IDisposable? environment) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                if (--context._scriptDepth == 0)
                {
                    context.Loop.Microtasks.PerformCheckpoint();
                }
            }
            finally
            {
                environment?.Dispose();
            }
        }
    }

    /// <summary>
    /// Runs C# code that enters script and, when the outermost such entry returns, performs a microtask checkpoint (HTML "clean up after
    /// running script": when the JavaScript execution context stack is empty). Nested entries, such as a script inserted by a script, leave
    /// the checkpoint to the outer one.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="entry">The call into the engine.</param>
    internal T Enter<T>(Func<T> entry)
    {
        _scriptDepth++;
        using IDisposable scope = WebContext.Enter(Environment);
        try
        {
            return entry();
        }
        finally
        {
            if (--_scriptDepth == 0)
            {
                Loop.Microtasks.PerformCheckpoint();
            }
        }
    }

    /// <summary>
    /// Fetches, links and evaluates the module script at <paramref name="url"/> and everything it imports (HTML "fetch a module script
    /// graph", then "run a module script"), skipping the import map for the entry as the specification does.
    /// </summary>
    /// <param name="url">The module's absolute URL.</param>
    /// <param name="options">Integrity and <c>crossorigin</c> of the entry fetch.</param>
    /// <returns>A task for the module namespace object, completing on the loop; it faults when a fetch or the evaluation fails.</returns>
    public Task<JsValue> ImportModuleAsync(Uri url, ModuleFetchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (options is not null)
        {
            Modules.SetEntryOptions(url, options);
        }
        JsValue promise = Enter(() => Modules.Import(url.AbsoluteUri));
        return Bridge.ToTask(Realm, promise);
    }

    /// <summary>True while C# code is inside a call into script (<see cref="Enter{T}"/>), where the loop must not be spun.</summary>
    internal bool InScriptEntry => _scriptDepth > 0;

    /// <summary>Starts an inline or fetched entry module by id and returns the engine's promise for its namespace.</summary>
    internal JsValue StartModule(string id) => Enter(() => Modules.Import(id));

    // ---- console and globals ----

    private void InstallConsoleHooks()
    {
        JsRealm js = Realm.Js;
        Console.ToText = v => v switch
        {
            JsValue j => j.IsString ? j.AsString : js.ToDisplayString(j),
            _ => WebConsole.DefaultText(v),
        };
        Console.InspectValue = v => v is JsValue j ? Inspect(js, j, 0, true) : WebConsole.DefaultText(v);
        Console.StackProvider = () => js.CaptureStack().Text;
    }

    private static string Inspect(JsRealm js, JsValue v, int depth, bool top)
    {
        if (v.IsString)
        {
            return top ? v.AsString : "'" + v.AsString + "'";
        }
        if (!v.IsObject)
        {
            return js.ToDisplayString(v);
        }
        JsObject o = v.AsObject!;
        if (JsRealm.IsCallable(v))
        {
            JsValue name = js.Get(o, "name");
            return "[Function: " + (name.IsString && name.AsString.Length > 0 ? name.AsString : "(anonymous)") + "]";
        }
        JsValue stack = js.Get(o, "stack");
        if (stack.IsString && js.Has(o, "message"))
        {
            return stack.AsString;
        }
        if (depth >= 3)
        {
            return js.IsArray(v) ? "[Array]" : "[Object]";
        }
        var sb = new StringBuilder();
        int count = 0;
        if (js.IsArray(v))
        {
            sb.Append("[ ");
            double length = js.ToNumber(js.Get(o, "length"));
            for (int i = 0; i < length && i < 100; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(Inspect(js, js.Get(o, i.ToString(System.Globalization.CultureInfo.InvariantCulture)), depth + 1, false));
            }
            if (length > 100)
            {
                sb.Append(", ... ").Append((length - 100).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" more items");
            }
            sb.Append(length == 0 ? "]" : " ]");
            return length == 0 ? "[]" : sb.ToString();
        }
        sb.Append("{ ");
        foreach (JsValue key in js.OwnKeys(o))
        {
            if (count++ >= 100)
            {
                sb.Append(", ...");
                break;
            }
            if (count > 1)
            {
                sb.Append(", ");
            }
            string name = js.ToDisplayString(key);
            sb.Append(name).Append(": ").Append(Inspect(js, js.Get(o, key), depth + 1, false));
        }
        return count == 0 ? "{}" : sb.Append(" }").ToString();
    }

    private static object? ToConsoleArg(JsValue v)
    {
        if (v.IsString)
        {
            return v.AsString;
        }
        if (v.IsNumber)
        {
            return v.AsNumber;
        }
        if (v.IsBoolean)
        {
            return v.AsBoolean;
        }
        return v.IsNull ? null : v;
    }

    private static object?[] ConsoleArgs(ReadOnlySpan<JsValue> args, int from = 0)
    {
        var list = new object?[Math.Max(0, args.Length - from)];
        for (int i = from; i < args.Length; i++)
        {
            list[i - from] = ToConsoleArg(args[i]);
        }
        return list;
    }

    // Joins the generated bindings to the document's behaviour: the DOM and HTML interfaces, the seams they call (task and promise bridge,
    // HTML element constructors, the ambient document of a call) and the document-level globals.
    private void InstallWebPlatform()
    {
        Realm.Promises = Bridge;
        Realm.EnterScript = EnterCallbackScope;
        ForeignCloneHost = new ScriptCloneHost(this);
        Environment.IdbValueModel = new ScriptIdbValueModel(this);
        if (Dom is not { } dom)
        {
            return;
        }

        Realm.EnterCall = _ => EnterMemberCall(dom);
        dom.ScriptRealm = Realm;
        Realm.HtmlConstructor = (realm, iface, newTarget) =>
            (dom.CustomElements ?? throw new InvalidOperationException("The document has no event loop."))
                .ConstructForScript(realm, newTarget, iface.Constructor, global::RecursiveAI.OneWebRuntime.Dom.HtmlInterfaceNames.LocalNamesOf(iface.Name));
    }

    // HTML "cross-origin isolated capability" of this environment. Never granted yet: isolating a page is what would set it.
    internal bool CrossOriginIsolated { get; }

    // As browsers do, a global that is not cross-origin isolated has no SharedArrayBuffer constructor. A shared buffer can still be made
    // (a shared WebAssembly memory), so cloning refuses one too (ScriptCloneHost).
    private void HideSharedMemory(JsRealm js)
    {
        if (!CrossOriginIsolated)
        {
            js.Delete(js.Global, "SharedArrayBuffer");
        }
    }

    private void InstallGlobals(JsRealm js)
    {
        JsObject global = js.Global;
        JsValue globalValue = JsValue.FromObject(global);

        void Fn(string name, int length, HostFunction f) => js.DefineData(global, name, JsValue.FromObject(js.NewFunction(name, length, f)), JsAttributes.Method);

        // HTML, the Window object: for historical reasons HTMLDocument is a second name of the Document interface object.
        if (_window is not null && js.Get(global, "Document") is { IsObject: true } documentInterface)
        {
            js.DefineData(global, "HTMLDocument", documentInterface, JsAttributes.Method);
        }

        Fn("requestIdleCallback", 1, (_, a) =>
        {
            JsValue cb = a.Length > 0 ? a[0] : default;
            if (!JsRealm.IsCallable(cb))
            {
                throw js.NewException("TypeError", "Failed to execute 'requestIdleCallback' on 'Window': The callback provided as parameter 1 is not a function.");
            }
            double timeout = 0;
            if (a.Length > 1 && a[1].IsObject)
            {
                JsValue t = js.Get(a[1].AsObject!, "timeout");
                timeout = t.IsUndefined ? 0 : js.ToNumber(t);
            }
            return JsValue.FromNumber(Idle.Request(deadline =>
            {
                JsObject d = js.NewObject();
                js.DefineData(d, "didTimeout", JsValue.FromBoolean(deadline.DidTimeout));
                js.DefineData(d, "timeRemaining", JsValue.FromObject(js.NewFunction("timeRemaining", 0, (_, _) => JsValue.FromNumber(deadline.TimeRemaining()))));
                js.Call(cb, globalValue, JsValue.FromObject(d));
            }, timeout));
        });
        Fn("cancelIdleCallback", 1, (_, a) =>
        {
            Idle.Cancel(a.Length > 0 ? (int)js.ToNumber(a[0]) : 0);
            return JsValue.Undefined;
        });
    }

    // The console namespace (Console Standard §2), installed in every kind of global.
    private void InstallConsole(JsRealm js)
    {
        JsObject global = js.Global;
        JsObject console = js.NewObject();
        void Method(string name, Action<object?[]> body) => js.DefineData(console, name, JsValue.FromObject(js.NewFunction(name, 0, (_, a) =>
        {
            body(ConsoleArgs(a));
            return JsValue.Undefined;
        })), JsAttributes.All);
        Method("log", Console.Log);
        Method("info", Console.Info);
        Method("warn", Console.Warn);
        Method("error", Console.Error);
        Method("debug", Console.Debug);
        Method("trace", Console.Trace);
        Method("dirxml", Console.DirXml);
        Method("dir", a => Console.Dir(a.Length > 0 ? a[0] : JsValue.Undefined));
        Method("group", Console.Group);
        Method("groupCollapsed", Console.GroupCollapsed);
        Method("groupEnd", _ => Console.GroupEnd());
        Method("clear", _ => Console.Clear());
        Method("assert", a => Console.Assert(a.Length > 0 && a[0] is not (null or false or 0.0 or ""), a.Length > 1 ? a[1..] : []));
        string Label(object?[] a) => a.Length > 0 && a[0] is not JsValue { IsUndefined: true } ? Console.ToText(a[0]) : "default";
        Method("count", a => Console.Count(Label(a)));
        Method("countReset", a => Console.CountReset(Label(a)));
        Method("time", a => Console.Time(Label(a)));
        Method("timeLog", a => Console.TimeLog(Label(a), a.Length > 1 ? a[1..] : []));
        Method("timeEnd", a => Console.TimeEnd(Label(a)));
        js.DefineData(console, "table", JsValue.FromObject(js.NewFunction("table", 1, (_, a) =>
        {
            ConsoleTable(js, a);
            return JsValue.Undefined;
        })), JsAttributes.All);
        js.DefineData(global, "console", JsValue.FromObject(console), JsAttributes.Method);
    }

    private void ConsoleTable(JsRealm js, ReadOnlySpan<JsValue> a)
    {
        if (a.Length == 0 || !a[0].IsObject)
        {
            Console.Log(ConsoleArgs(a));
            return;
        }
        JsObject data = a[0].AsObject!;
        var columns = new List<string>();
        var rows = new List<KeyValuePair<string, IReadOnlyDictionary<string, string>>>();
        bool hasValues = false;
        foreach (JsValue key in js.OwnKeys(data))
        {
            if (rows.Count >= 1000)
            {
                break;
            }
            var cells = new Dictionary<string, string>(StringComparer.Ordinal);
            JsValue row = js.Get(data, key);
            if (row.IsObject && !JsRealm.IsCallable(row))
            {
                foreach (JsValue column in js.OwnKeys(row.AsObject!))
                {
                    string name = js.ToDisplayString(column);
                    if (!columns.Contains(name))
                    {
                        columns.Add(name);
                    }
                    cells[name] = Inspect(js, js.Get(row.AsObject!, column), 2, false);
                }
            }
            else
            {
                hasValues = true;
                cells["Values"] = Inspect(js, row, 2, false);
            }
            rows.Add(new KeyValuePair<string, IReadOnlyDictionary<string, string>>(js.ToDisplayString(key), cells));
        }
        if (hasValues)
        {
            columns.Add("Values");
        }
        Console.Table(rows, columns);
    }

    private sealed class WindowTarget : HostEventTarget
    {
        public override bool IsGlobalObject => true;
    }

    private sealed class LoopEventHooks(HtmlEventLoop loop) : EventHostHooks
    {
        public override void ReportException(Exception exception, DomEvent e, EventTargetRef currentTarget) =>
            loop.ReportException(ErrorReport.FromException(exception));
    }

    private sealed class DocumentCommitParticipant(MutableDocument document) : ICommitParticipant
    {
        public void Commit() => document.Commit();
    }
}
