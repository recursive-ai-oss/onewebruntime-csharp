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

    // As MakeCurrent for the call of a script callback, without an allocation: null changes nothing.
    internal static CallbackScope EnterCallback(ScriptingContext? context)
    {
        ScriptingContext? previous = s_current;
        s_current = context ?? previous;
        return new CallbackScope(previous);
    }

    internal readonly struct CallbackScope(ScriptingContext? previous) : IDisposable
    {
        public void Dispose() => s_current = previous;
    }

    // Around a member call from script of this document: ScriptingContext.Current stays, for it stands for the incumbent, unless it
    // is a document of another engine. An engine holds one origin and its script can call the functions of that engine only, so such a
    // document did not make this call, however script came to run (a proxy trap, a getter, a custom element reaction): this one, whose
    // member it is, has the caller's origin.
    private IDisposable EnterMemberCall(Dom.DomHost dom)
    {
        IDisposable document = dom.MakeCurrent();
        return ReferenceEquals(Current?.Agent, Agent) ? document : new MemberScope(MakeCurrent(), document);
    }

    private sealed class MemberScope(IDisposable first, IDisposable then) : IDisposable
    {
        public void Dispose()
        {
            then.Dispose();
            first.Dispose();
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
    /// The user asked to copy (or cut) the selection, as the Ctrl+C or Ctrl+X shortcut does (Clipboard API §6.2): fires <c>copy</c> (<c>cut</c>) at the
    /// focused element, then writes the selection or what the page left in <c>clipboardData</c> to the host's clipboard.
    /// </summary>
    /// <param name="cut">True to cut: a text control's selection is also removed.</param>
    /// <returns>False when the host has no clipboard.</returns>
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
        if (Navigable is { } navigable)
        {
            navigable.Navigate(this, request);
        }
        else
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
    /// The unload steps that end a document's life (HTML §7.4.? "unload a document", "destroy a document"): its timers and workers stop and its
    /// loop accepts no more tasks. The events (<c>pagehide</c>, <c>unload</c>) are fired by the caller before this.
    /// </summary>
    internal void Discard()
    {
        if (_counted)
        {
            _counted = false;
            Agent.LiveDocuments--;
        }

        Refresh = null;
        ReleaseMedia();
        Geolocation?.Release();
        Timers.ClearAll();
        TerminateWorkers();
        _scheduler?.Close();
        _documentStorage?.Release();
        BroadcastChannel.CloseAll(this);
        Dom?.Release();
        // These hold the navigation that made this document, and through it the document before: a chain of every one of them.
        LoadEventDispatched = null;
        ContentLoadedDispatched = null;
        Loop.Discard();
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
    internal string? FallbackBaseUrl { get; set; }

    internal bool HasUserActivation => Dom?.Activation.HasTransient ?? false;

    /// <summary>The script realm of this document. <see cref="Engine"/> may be shared with other documents of its origin.</summary>
    public JsRealm JsRealm => Realm.Js;

    // The "site for cookies" (RFC 6265bis §5.2) of what this document asks for, its own address being url: the top-level page's address when
    // every document from here up is of that site, else one of another site, so that a page framed by another site inside its own is
    // third-party too. Documents are judged by their origins, not their addresses: an opaque one is of no site, and an about: one has its
    // creator's.
    internal Uri CookieSiteUrl(Uri url)
    {
        // A sandboxed document without an origin is same-site with nothing.
        if ((Sandbox & global::RecursiveAI.OneWebRuntime.Navigation.SandboxFlags.Origin) != 0)
        {
            return NoSite;
        }

        if (Navigable is not { Parent: not null })
        {
            return url;
        }

        // An about: or blob: address names no site; the document's origin does.
        return SiteFromHereUp(url.Scheme is "about" or "blob" && SiteAddress is { } own ? own : url);
    }

    // As CookieSiteUrl for the request that loads a frame of this document, which is one of the frame's ancestors, the top-level page too.
    internal Uri ChildCookieSiteUrl(Uri url) => Navigable is null ? url : SiteFromHereUp(url);

    private static Uri NoSite => new("https://sandboxed.invalid/");

    // The address that stands for this document when cookies compare sites: its own, or one of the origin it was given. Null when its
    // origin is opaque.
    private Uri? SiteAddress
    {
        get
        {
            string origin = OriginString;
            // A blob: address carries the origin of its maker.
            if (origin == "null" && _inheritedOrigin is null && _documentUrl.Scheme == "blob")
            {
                origin = _documentUrl.AbsoluteUri["blob:".Length..];
            }

            return Uri.TryCreate(origin, UriKind.Absolute, out Uri? parsed) && parsed.Scheme is "http" or "https"
                ? (_documentUrl.Scheme is "http" or "https" ? _documentUrl : parsed)
                : null;
        }
    }

    private Uri SiteFromHereUp(Uri url)
    {
        Uri? top = null;
        bool opaque = false;
        Navigation.Navigable? above = Navigable?.Parent;
        for (ScriptingContext? document = this; document is not null; document = above?.ActiveContext, above = above?.Parent)
        {
            if (document.SiteAddress is not { } address)
            {
                // Keep looking: an ancestor of another site also says what a third party's storage is kept under.
                opaque = true;
            }
            else if (Cookies.CookieJar.SiteOf(address) != Cookies.CookieJar.SiteOf(url))
            {
                return address;
            }
            else
            {
                top = address;
            }
        }

        return opaque || top is null ? NoSite : top;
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
    internal void ScrollToFragment()
    {
        if (DocumentObject is not { } document || SessionHistory.Url.Fragment is not { } fragment)
        {
            return;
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
