using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>The window-level platform state of an environment: the document's URL and session history, messaging, and the seams <c>navigator</c> and navigation read.</summary>
public sealed partial class ScriptingContext
{
    [ThreadStatic]
    private static ScriptingContext? s_current;

    private SessionHistory? _history;
    private MessagingHub? _messaging;
    private readonly string _opaqueKey = "null#" + Interlocked.Increment(ref s_environments).ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static int s_environments;

    /// <summary>
    /// The environment whose code is running on this thread: the one whose loop is running a task, or the one a caller made current with
    /// <see cref="MakeCurrent"/>. Platform constructors (<c>new MessageChannel()</c>, <c>new BroadcastChannel(name)</c>) read it.
    /// </summary>
    public static ScriptingContext? Current => s_current ?? HtmlEventLoop.Running?.Owner as ScriptingContext;

    /// <summary>Makes this environment the current one on this thread until the result is disposed, for C# code that creates platform objects outside a loop task.</summary>
    /// <returns>The scope; dispose it to restore the previous environment.</returns>
    public IDisposable MakeCurrent()
    {
        ScriptingContext? previous = s_current;
        s_current = this;
        return new CurrentScope(previous);
    }

    // True while this environment is the current one and its settings are those the platform's members read.
    internal bool IsAtWork => ReferenceEquals(Current, this) && WebContext.IsCurrent(Environment);

    // The checkpoint that runs a promise job is one for all documents of an agent: the job runs as its own document (HTML
    // "HostEnqueuePromiseJob", "prepare to run script" with the job's realm).
    internal void RunJob(HostJob job)
    {
        // A document that is gone is not put back to work: its job runs where the checkpoint runs, and what it calls of its own document
        // finds that document gone.
        if (IsDiscarded || IsAtWork)
        {
            job.Run();
            return;
        }

        using IDisposable current = MakeCurrent();
        using IDisposable settings = WebContext.Enter(Environment);
        job.Run();
    }

    // Around a member call from script of this document: it works with the settings of the realm the member belongs to (HTML "current
    // settings object"), whoever's task or checkpoint is running. ScriptingContext.Current stays: it stands for the incumbent.
    private IDisposable EnterMemberCall(Dom.DomHost dom)
    {
        IDisposable document = dom.MakeCurrent();
        // A function kept from a removed frame still works for its caller.
        return WebContext.IsCurrent(Environment) || IsDiscarded ? document : new MemberScope(WebContext.Enter(Environment), document);
    }

    private sealed class MemberScope(IDisposable settings, IDisposable document) : IDisposable
    {
        public void Dispose()
        {
            document.Dispose();
            settings.Dispose();
        }
    }

    private sealed class CurrentScope(ScriptingContext? previous) : IDisposable
    {
        public void Dispose() => s_current = previous;
    }

    internal WebHost Host => _host;

    // Permissions Policy "fullscreen": whether this document may use it, and the allowlist its own headers declare.
    internal bool FullscreenAllowed { get; set; } = true;

    internal System.Collections.Generic.IReadOnlyList<string>? FullscreenHeader { get; set; }

    // The host without this document's cookie resolver, which holds the document: what outlives it keeps this one.
    internal WebHost HostAsGiven { get; private set; } = null!;

    /// <summary>
    /// Tells the document that the user acted on it (HTML §6.4.3 "activation notification"): a host that feeds input to the page some other way than through
    /// the renderer calls this for the input that triggers activation (a press of a pointer button, a key other than Escape).
    /// </summary>
    public void NotifyUserActivation()
    {
        Dom?.Activation.Activate();
        if (Navigable is not { } navigable || !ReferenceEquals(navigable.ActiveContext, this))
        {
            return;
        }

        // HTML "activation notification": the documents around it too, and those of its frames that are of its origin.
        for (Navigation.Navigable? parent = navigable.Parent; parent is not null; parent = parent.Parent)
        {
            parent.ActiveContext.Dom?.Activation.Activate();
        }

        ActivateFrames(navigable);
    }

    private void ActivateFrames(Navigation.Navigable navigable)
    {
        foreach (Navigation.Navigable child in navigable.Children)
        {
            if (child.ActiveContext is { } frame && OriginAccess.SameOrigin(this, frame))
            {
                frame.Dom?.Activation.Activate();
            }

            ActivateFrames(child);
        }
    }

    /// <summary>
    /// Raised inside <c>document.open()</c>, once it has taken every listener off this window and its document (HTML §8.4.2) and before script
    /// can add one again: the place for a host to add its own again, ahead of the page's.
    /// </summary>
    public event Action? ListenersErased;

    internal void OnListenersErased() => ListenersErased?.Invoke();

    /// <summary>
    /// The user asked to copy (or cut) the selection, as the Ctrl+C or Ctrl+X shortcut does (Clipboard API §6.2): fires <c>copy</c> (<c>cut</c>) at the
    /// focused element, then writes the selection or what the page left in <c>clipboardData</c> to the host's clipboard.
    /// </summary>
    /// <param name="cut">True to cut: a text control's selection is also removed.</param>
    /// <returns>False when the host has no clipboard or its clipboard refused the data; nothing is removed then.</returns>
    public bool CopySelection(bool cut = false) => Dom is { } dom && Clipboard.ClipboardEvents.CopyOrCut(dom, cut);

    /// <summary>
    /// The user asked to paste, as Ctrl+V does: fires <c>paste</c> at the focused element with the clipboard's data and, when the page did not cancel it, inserts
    /// the text into a focused text control.
    /// </summary>
    /// <returns>False when the host has no clipboard.</returns>
    public Task<bool> PasteClipboard() => Dom is { } dom ? Clipboard.ClipboardEvents.PasteAsync(dom) : Task.FromResult(false);

    /// <summary>
    /// Files the user dropped on the page from outside it (HTML §6.11.5): <c>dragenter</c> and <c>dragover</c> at the element under the point, then
    /// <c>drop</c> when <c>dragover</c> was canceled, otherwise <c>dragleave</c>.
    /// </summary>
    /// <param name="x">Viewport x in CSS pixels.</param>
    /// <param name="y">Viewport y in CSS pixels.</param>
    /// <param name="files">The files.</param>
    /// <returns>True when the page accepted the drop by canceling <c>drop</c>.</returns>
    public bool DropFiles(double x, double y, IReadOnlyList<HostDroppedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return Dom?.DragDrop.DropFiles(x, y, files) ?? false;
    }

    /// <summary>
    /// Text or links the user dropped on the page from outside it (HTML §6.11.5), with the events of <see cref="DropFiles"/>: a page's <c>drop</c> listener reads
    /// them with <c>getData</c>. A text field or editable element is also offered <c>drop</c> for <c>text/plain</c> when the page did not cancel <c>dragover</c>.
    /// What a drop does by default (putting the text in the field, opening the link) is left to the host.
    /// </summary>
    /// <param name="x">Viewport x in CSS pixels.</param>
    /// <param name="y">Viewport y in CSS pixels.</param>
    /// <param name="items">The data, one item per type; a later item of a type already given is ignored.</param>
    /// <returns>True when the page canceled <c>drop</c>; otherwise the default is the host's to do.</returns>
    public bool DropStrings(double x, double y, IReadOnlyList<HostDroppedString> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Dom?.DragDrop.DropStrings(x, y, items) ?? false;
    }

    /// <summary>The global object as an event target: the window, or the worker global scope of a worker's environment.</summary>
    internal Dom.EventTarget GlobalObject => (Dom.EventTarget?)_window ?? _workerGlobal!;

    /// <summary><c>performance</c> of the global object (the window's or the worker global scope's).</summary>
    internal Timing.Performance GlobalPerformance => _window is { } w ? w.Performance : _workerGlobal!.Performance;

    /// <summary>Where navigations that leave the document go (<see cref="WebHost.Navigation"/>).</summary>
    internal INavigationHost NavigationHost => _host.Navigation;

    /// <summary>The session history of the document, made on first use: the traversable's when a navigable shows it, else its own.</summary>
    /// <summary><c>window.navigation</c>, once anything read it.</summary>
    internal Html.Navigation? NavigationApi { get; set; }

    // What navigation.activation tells: the entry navigated from and the one made for this document.
    internal (SessionHistoryEntry? Previous, bool FromInitialBlank, NavigationType Type, SessionHistoryEntry Current)? ActivatedBy { get; set; }

    internal SessionHistory SessionHistory => _history ??= Navigable is { } navigable ? new SessionHistory(this, navigable.History) : new SessionHistory(this, _documentUrl);

    /// <summary>True once the document used its session history (a navigable cannot adopt it then).</summary>
    internal bool HasSessionHistory => _history is not null;

    /// <summary>The navigable that shows this document, or null when it is a document on its own (the host then decides what a navigation does).</summary>
    public Navigation.Navigable? Navigable { get; internal set; }

    /// <summary>A number no other document of the process has: what session history entries use to say which document they belong to.</summary>
    internal long DocumentId { get; } = System.Threading.Interlocked.Increment(ref s_documents);

    private static long s_documents;

    /// <summary>
    /// A navigation the document cannot do itself (HTML §7.4.2 "navigate"): a navigable performs it, and a document without one hands it to
    /// <see cref="WebHost.Navigation"/>.
    /// </summary>
    internal void RequestNavigation(NavigationRequest request)
    {
        if (LeftBehind)
        {
            return;
        }

        if (Navigable is { } navigable)
        {
            navigable.Navigate(this, request);
        }
        else if (NavigationApi is null || request.Url.Scheme == "javascript"
            || NavigationApi.FireRequest(Current ?? this, ref request) == Html.NavigateDecision.Proceed)
        {
            NavigationHost.Navigate(request);
        }
    }

    /// <summary>The messaging state (ports, clone host), made on first use.</summary>
    internal MessagingHub Messaging => _messaging ??= new MessagingHub(this);

    /// <summary>
    /// The seam through which script values (objects of the realm) are structured-cloned for <c>postMessage</c>, <c>history.pushState</c> and
    /// <c>structuredClone</c>. The bindings set it; until then only C# values clone.
    /// </summary>
    internal IForeignCloneHost? ForeignCloneHost { get; set; }

    /// <summary>The document's URL as of now (HTML "document's URL"); changes with fragment navigations and the History API.</summary>
    public Uri DocumentUrl => _documentUrl;

    /// <summary>The document's origin serialized (HTML §7.5.1 "ASCII serialization of an origin"): <c>https://app.test</c>, or <c>null</c> for an opaque origin.</summary>
    internal string OriginString => _inheritedOrigin ?? DocumentStorage.OriginOf(_documentUrl);

    // The origin an about:blank document took from its creator (null when it has its own), and the storage key that goes with it.
    private string? _inheritedOrigin;
    private string? _inheritedKey;

    /// <summary>What "storage key" compares: the origin, or a key no other environment shares when the origin is opaque.</summary>
    internal string StorageKey => _inheritedKey ?? (OriginString == "null" ? _opaqueKey : OriginString);

    /// <summary>The steps that follow a change of the document's URL: relative URLs now resolve against it.</summary>
    internal void OnDocumentUrlChanged(UrlRecord url, Navigation.SameDocumentNavigationKind kind)
    {
        _documentUrl = SessionHistory.AsUri(url);
        Modules.DocumentUrl = _documentUrl;
        if (Dom is not null)
        {
            Dom.DocumentUrl = _documentUrl;
        }

        Navigable?.OnSameDocumentNavigation(this, _documentUrl, kind);
    }

    /// <summary>
    /// Holds this document's <c>load</c> event back until the returned value is disposed: for something the host is still fetching on the
    /// document's behalf and browsers wait for, such as a web font its renderer asked for. It has no effect once <c>load</c> has fired.
    /// Call it, and dispose of the result, on the event loop's thread.
    /// </summary>
    /// <remarks>
    /// There is no time limit: a host that never disposes of the result leaves <c>load</c> unfired, for this document and for one that has
    /// it in a frame, so it disposes when its fetch fails or times out too. Disposing after the document is gone does nothing.
    /// </remarks>
    public IDisposable DelayLoadEvent()
    {
        if (IsDiscarded || LoadFired)
        {
            return new LoadDelay(null);
        }

        _loadDelays++;
        // The page is not idle while something is still to come.
        Loop.BeginExternal();
        return new LoadDelay(this);
    }

    /// <summary>
    /// Called once a document's scripts, images and frames no longer hold <c>load</c> back, before <see cref="DelayLoadEvent"/> is looked at: a
    /// host that fetches what its layout asks for lays the document out here, so that what layout needs is asked for in time.
    /// </summary>
    public Action? LoadEventNearing { get; set; }

    /// <summary>
    /// Has <c>document.fonts</c> take in the state of the page's faces and fire its events, for a host that learns of a font's arrival or
    /// failure by itself. Call it on the event loop's thread.
    /// </summary>
    public void UpdateFontFaces()
    {
        if (!IsDiscarded)
        {
            Dom?.FontsIfCreated?.Sync();
        }
    }

    // Not the readiness: a document is "complete" before its parser opens it.
    internal bool LoadFired { get; set; }

    private int _loadDelays;
    private Action? _whenNoLoadDelays;

    internal bool HasLoadDelays => _loadDelays > 0;

    internal void WhenNoLoadDelays(Action then) => _whenNoLoadDelays = then;

    private sealed class LoadDelay(ScriptingContext? context) : IDisposable
    {
        private ScriptingContext? _context = context;

        public void Dispose()
        {
            if (_context is not { } held)
            {
                return;
            }

            _context = null;
            if (--held._loadDelays == 0 && held._whenNoLoadDelays is { } then)
            {
                held._whenNoLoadDelays = null;
                then();
            }

            held.Loop.EndExternal();
        }
    }

    /// <summary>
    /// Tells the environment that connectivity changed (HTML §8.9.1 "navigator.onLine"): updates <c>navigator.onLine</c> and fires <c>online</c> or
    /// <c>offline</c> at the window in a DOM manipulation task. Does nothing when the value is unchanged.
    /// </summary>
    /// <param name="online">The new state.</param>
    public void SetOnLine(bool online)
    {
        if (_onLine == online)
        {
            return;
        }

        _onLine = online;
        Loop.QueueTask(TaskSource.DomManipulation, () =>
            GlobalObject.DispatchEventReportingErrors(new Dom.Event(online ? "online" : "offline"), Loop));
    }

    private bool? _onLineState;

    private string _languagesTold = string.Empty;

    /// <summary>
    /// Call after <see cref="WebHost.Navigator"/> or <see cref="WebHost.Settings"/> changed while the document is open: fires
    /// <c>languagechange</c> and the screen orientation's <c>change</c> where they apply. The values themselves are read as they are asked for.
    /// </summary>
    public void HostSettingsChanged()
    {
        if (Dom is null)
        {
            return;
        }

        string languages = string.Join(',', _host.Navigator.EffectiveLanguages);
        if (languages != _languagesTold)
        {
            _languagesTold = languages;
            Loop.QueueTask(TaskSource.DomManipulation, () => GlobalObject.DispatchEventReportingErrors(new Dom.Event("languagechange"), Loop));
        }

        NetworkInformation?.HostSettingsChanged();
        BatteryManager?.HostSettingsChanged();

        if (WindowObject.Screen.ShownOrientation is { } orientation && orientation.Turned())
        {
            Loop.QueueTask(TaskSource.DomManipulation, () => orientation.DispatchEventReportingErrors(new Dom.Event("change"), Loop));
        }
    }

    private bool _onLine
    {
        get => _onLineState ?? _host.Navigator.OnLine;
        set => _onLineState = value;
    }

    internal bool OnLine => _onLine;

    /// <summary>True once the document was unloaded by its navigable and its loop discarded.</summary>
    internal bool IsDiscarded => Loop.IsDiscarded;

    /// <summary>
    /// True once the window has gone to another document with a WindowProxy of its own: script still run in this one reaches this document's
    /// window, and what it asks of the tab does nothing. False again if the document comes back.
    /// </summary>
    internal bool LeftBehind { get => _fate.Left; set => _fate.Left = value; }

    /// <summary>What <c>name</c> answers once <see cref="LeftBehind"/>: the name the window had when it was left.</summary>
    internal string LeftName { get => _fate.Name; set => _fate.Name = value; }

    /// <summary>For a document that takes over the Window of <paramref name="previous"/>: both are left, or come back, together.</summary>
    internal void ShareWindowWith(ScriptingContext previous) => _fate = previous._fate;

    // Apart from the documents, so that sharing it keeps none of them alive.
    private WindowState _fate = new();

    private sealed class WindowState
    {
        public bool Left;
        public string Name = string.Empty;
    }

    /// <summary>
    /// The unload steps that end a document's life (HTML §7.4.? "unload a document", "destroy a document"): its timers and workers stop and its
    /// loop accepts no more tasks. The events (<c>pagehide</c>, <c>unload</c>) are fired by the caller before this.
    /// </summary>
    internal void Discard()
    {
        // First: nothing below may lay the dying document out.
        StopLayout();
        if (_counted)
        {
            _counted = false;
            Agent.LiveDocuments--;
        }

        _siteAsLeft ??= CookieSiteUrl(_documentUrl);
        Refresh = null;
        ReleaseMedia();
        Geolocation?.Release();
        Timers.ClearAll();
        TerminateWorkers();
        _scheduler?.Close();
        _documentStorage?.Release();
        Disconnect();
        Environment.BlobUrls.Close();
        CookieStore?.Release();
        Locks.LockRegistry.Release(this);
        Dom?.Release();
        // These hold the navigation that made this document, and through it the document before: a chain of every one of them.
        LoadEventDispatched = null;
        (LoadEventNearing, _whenNoLoadDelays) = (null, null);
        ContentLoadedDispatched = null;
        Loop.Discard();
        // After the loop: what these waits resume has nowhere to run.
        Lifetime.End();
        // The engine's host answers with the settings of one of its documents, which it then keeps: a live one where there is one.
        if (ReferenceEquals(Agent.Host?.Document, this) && Agent.AnyLiveDocument() is { } other)
        {
            Agent.Host.Follow(other, other._host, other.Loop, other.Modules);
        }

        ForgetProxyHost();
        ReleaseRealms();
    }

    // The engine forgets the document's realms; what other documents still hold of them goes on working. The engine's first realm
    // stays as long as the engine does.
    private void ReleaseRealms()
    {
        if (Realm.Js.IsReleased)
        {
            return;
        }

        try
        {
            Navigation.Navigable.ForgetProxies(this);
            foreach (ScriptWorld world in _isolated)
            {
                ReleaseRealm(world.Realm);
            }

            ReleaseRealm(Realm);
        }
        catch (JsLimitException) when (Engine.IsTerminated)
        {
            // A stopped engine compiles nothing more, and takes its realms with it.
        }
    }

    private void ReleaseRealm(WebRealm realm)
    {
        if (ReferenceEquals(realm.Js, Engine.MainRealm))
        {
            return;
        }

        // What a surviving object may still ask for is compiled now: a released realm takes no new source.
        Bindings.ScriptValues.Prepare(realm);
        Navigation.CrossOriginWindow.Prepare(realm);
        Engine.ReleaseRealm(realm.Js);
    }

    private readonly DocumentScheduler? _scheduler;

    /// <summary>The script engine and microtask queue this document shares with the others of its origin that can reach it.</summary>
    internal ScriptAgent Agent { get; private set; } = null!;

    private bool _counted;

    internal Navigation.SandboxFlags Sandbox { get; private set; }

    // The sandbox directive of a Content Security Policy, which is known once the document's response headers are.
    private void ApplySandbox(Navigation.SandboxFlags flags)
    {
        if (flags == Navigation.SandboxFlags.None || Dom is null)
        {
            return;
        }

        Sandbox |= flags;
        if ((flags & Navigation.SandboxFlags.Origin) != 0)
        {
            _inheritedOrigin = "null";
            _inheritedKey = null;
            _documentStorage = null;
            Environment.Origin = "null";
        }
    }

    /// <summary>True in a sandboxed document without <c>allow-scripts</c>: its own scripts and handlers do not run.</summary>
    internal bool ScriptingDisabled => !_scriptingEnabled || (Sandbox & Navigation.SandboxFlags.Scripts) != 0;

    internal Html.FrameElements? FrameElements => _frameElements;

    /// <summary>What stands for <paramref name="target"/>'s window in this document: see <see cref="Navigation.Navigable.WindowProxyFor"/>.</summary>
    internal JsObject WindowProxyFor(Navigation.Navigable target) => target.WindowProxyFor(this);

    /// <summary>The base URL of an about: document: its creator's (HTML §2.4.1 "fallback base URL").</summary>
    internal string? FallbackBaseUrl
    {
        get;
        set
        {
            field = value;
            // It is the API base URL too: what script in an about: document fetches by a relative URL.
            if (_documentUrl.Scheme == "about" && Uri.TryCreate(value, UriKind.Absolute, out Uri? inherited))
            {
                Environment.BaseUrl = inherited;
            }
        }
    }

    internal bool HasUserActivation => Dom?.Activation.HasTransient ?? false;

    /// <summary>The script realm of this document. <see cref="Engine"/> may be shared with other documents of its origin.</summary>
    public JsRealm JsRealm => Realm.Js;

    // The "site for cookies" (RFC 6265bis §5.2): the top-level page's address, or that of the nearest ancestor of another site, so that a
    // page framed by another site inside its own is third-party too.
    internal Uri CookieSiteUrl(Uri url)
    {
        // A sandboxed document without an origin is same-site with nothing.
        if ((Sandbox & global::RecursiveAI.OneWebRuntime.Navigation.SandboxFlags.Origin) != 0)
        {
            return new Uri("https://sandboxed.invalid/");
        }

        if (Navigable is not { Parent: not null } navigable)
        {
            return url;
        }

        for (Navigation.Navigable? n = navigable.Parent; n is not null; n = n.Parent)
        {
            Uri ancestor = n.ActiveContext._documentUrl;
            if (ancestor.Scheme is "http" or "https" && Cookies.CookieJar.SiteOf(ancestor) != Cookies.CookieJar.SiteOf(url))
            {
                return ancestor;
            }
        }

        return navigable.Top.ActiveContext._documentUrl;
    }

    // The site a third-party frame's storage is kept under, apart from the same origin's own; null when first-party.
    internal string? PartitionSite =>
        Navigable is { Parent: not null } && Uri.TryCreate(OriginString, UriKind.Absolute, out Uri? origin)
            && CookieSiteUrl(origin) is var site && Cookies.CookieJar.SiteOf(site) != Cookies.CookieJar.SiteOf(origin)
            ? Cookies.CookieJar.SiteOf(site)
            : null;

    // window[i] and window[name] for the frames: own accessors of the global, made again when the frames change.
    internal void DefineFrameAccessors(System.Collections.Generic.IReadOnlyList<Navigation.Navigable> frames)
    {
        JsRealm js = Realm.Js;
        if (js.IsReleased)
        {
            return;
        }

        JsValue define = js.Evaluate(
            "(function (w, made, keys, get) { for (const k of made.splice(0)) delete w[k]; for (const k of keys) { if (k !== '' && !(k in w)) { Object.defineProperty(w, k, { configurable: true, get: () => get(k) }); made.push(k); } } })",
            "frame-accessors");
        _frameKeys ??= js.NewArray([]);
        var keys = new System.Collections.Generic.List<JsValue>();
        for (int i = 0; i < frames.Count; i++)
        {
            keys.Add(JsValue.FromString(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        foreach (Navigation.Navigable frame in frames)
        {
            keys.Add(JsValue.FromString(frame.Name));
        }

        JsObject get = js.NewFunction("frame", 1, (_, args) =>
        {
            string key = js.ToDisplayString(args[0]);
            Navigation.Navigable? found = null;
            for (int i = 0; i < Navigable!.Children.Count; i++)
            {
                Navigation.Navigable child = Navigable.Children[i];
                if (child.Name == key || (found is null && i.ToString(System.Globalization.CultureInfo.InvariantCulture) == key))
                {
                    found = child;
                }
            }

            return found is null ? JsValue.Undefined : JsValue.FromObject(found.WindowProxyFor(this));
        });
        js.Call(define, JsValue.Undefined, JsValue.FromObject(js.Global), JsValue.FromObject(_frameKeys), JsValue.FromObject(js.NewArray(keys.ToArray())), JsValue.FromObject(get));
    }

    private JsObject? _frameKeys;

    /// <summary>The pending <c>meta</c> or header refresh of the document; null without a document.</summary>
    internal DeclarativeRefresh? Refresh { get; private set; }

    /// <summary>HTML "scroll to the fragment": the element whose id (or <c>a</c> name) the URL's fragment names, or the top.</summary>
    // False when the document has no indicated part.
    internal bool ScrollToFragment()
    {
        if (DocumentObject is not { } document || SessionHistory.Url.Fragment is not { } fragment)
        {
            return false;
        }

        string decoded = PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.Decode(fragment));
        Dom.Element? target = Find(fragment) ?? Find(decoded);
        if (target is not null)
        {
            _ = target.ScrollIntoView(null);
        }
        else if (decoded.Length == 0 || decoded.Equals("top", StringComparison.OrdinalIgnoreCase))
        {
            Dom?.Services.ScrollViewport(null, 0);
        }
        else
        {
            return false;
        }

        return true;

        Dom.Element? Find(string name) => name.Length == 0 ? null
            : document.GetElementById(name) ?? document.QuerySelector("a[name=\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"]");
    }

    /// <summary>Called after the window's <c>load</c> event was dispatched (HTML §7.4.? "completely finish loading"), with its listeners done.</summary>
    internal Action? LoadEventDispatched { get; set; }

    /// <summary>Called after <c>DOMContentLoaded</c> was dispatched by the parser's last steps.</summary>
    internal Action? ContentLoadedDispatched { get; set; }

    /// <summary>HTML "page showing": true from <c>pageshow</c> until <c>pagehide</c>.</summary>
    internal bool PageShowing { get; set; }

    /// <summary>Makes the document hidden for good, firing <c>visibilitychange</c> (HTML "unload a document").</summary>
    internal void HideDocument() => DocumentObject?.Hide();

    internal void ShowDocument() => DocumentObject?.Unhide();

    // The response said Cache-Control: no-store, so the document is not kept after it is left.
    internal bool NoStore { get; set; }

    // What holds a connection open that brings news: WebSockets and event streams.
    private readonly List<IPageConnection> _connections = [];

    internal void TrackConnection(IPageConnection connection)
    {
        // Script of another document may still call into one that is gone; it gets no connection.
        if (IsDiscarded)
        {
            connection.Disappear();
            return;
        }

        // A page that reconnects must not keep every connection it ever had.
        _connections.RemoveAll(static other => !other.IsOpen);
        _connections.Add(connection);
    }

    // A request whose answer or body is still to come, other than an event stream's.
    internal bool HasPendingRequests => Lifetime.HasPending || Dom?.Media is { HasLiveRequest: true };

    // Set once the document is left or kept: what it still sends goes with the site it had, not that of the page that took its place.
    private Uri? _siteAsLeft;

    internal void SuspendConnections()
    {
        _siteAsLeft = CookieSiteUrl(_documentUrl);
        foreach (IPageConnection connection in _connections.ToArray())
        {
            connection.Suspend();
        }
    }

    internal void ResumeConnections()
    {
        _siteAsLeft = null;
        foreach (IPageConnection connection in _connections.ToArray())
        {
            connection.Resume();
        }
    }

    // HTML "unloading document cleanup steps": what other documents, the profile or a server can see of this environment ends.
    internal void Disconnect()
    {
        foreach (IPageConnection connection in _connections.ToArray())
        {
            if (connection.IsOpen)
            {
                connection.Disappear();
            }
        }

        _connections.Clear();
        BroadcastChannel.CloseAll(this);
        Messaging.ClosePorts();
    }

    // A lock held or asked for, or database work that is not finished.
    internal bool HoldsUpOthers => Locks.LockRegistry.Holds(this) || _documentStorage?.HasDatabaseWork == true;

    // Set while the document is kept: has it discarded, for a page that cannot go on while it lasts.
    internal Action? GiveUp { get; set; }

    internal void PauseMedia() => Dom?.Media?.PauseAll();

    internal void TakeEngineHost() => Agent.Host?.Follow(this, _host, Loop, Modules);

    /// <summary>
    /// Makes <paramref name="proxy"/>, the WindowProxy of the browsing context, this realm's <c>window</c>, <c>self</c> and global this value
    /// (HTML §7.2.2.1 "set the window of a WindowProxy"): script that kept the proxy from an earlier document now reaches this one.
    /// </summary>
    internal void AdoptWindowProxy(JsObject proxy)
    {
        JsRealm.SetWindowProxyTarget(proxy, Realm.Js.Global);
        Realm.Js.SetGlobalThisValue(proxy);
        Realm.GlobalProxy = proxy;
    }

    /// <summary>The realm's own WindowProxy.</summary>
    internal JsObject? WindowProxyObject => Realm.GlobalProxy;

    /// <summary>
    /// Runs a classic script and returns what it evaluated to (HTML §7.4.? "evaluate a javascript: URL"). An exception is reported like any
    /// script's and gives false.
    /// </summary>
    internal bool TryEvaluateClassic(string source, string name, out JsValue result)
    {
        JsValue value = default;
        if (Realm.Js.IsReleased)
        {
            result = value;
            return false;
        }

        try
        {
            Enter(() => value = Realm.Js.Evaluate(source, name));
            result = value;
            return true;
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            Loop.ReportException(ErrorReport.FromException(e));
            result = default;
            return false;
        }
    }
}
