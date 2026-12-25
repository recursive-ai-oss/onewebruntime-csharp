using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Parsing;
using RecursiveAI.OneWebRuntime.Csp;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>
/// A top-level traversable navigable (HTML §7.3): the thing a tab or an app window is. It shows one document at a time, keeps the session history
/// of every document it has shown, and navigates between them itself: it fetches through <see cref="WebHost.Resolver"/>, builds the new document and
/// its script environment, runs the unload and load steps in their spec order, and keeps <see cref="WindowProxy"/> the same object throughout.
/// </summary>
/// <remarks>
/// <para><b>What starts a navigation.</b> <c>location</c> assignments, <c>location.replace</c> and <c>reload()</c>, a click on <c>a</c> or <c>area</c>,
/// <c>history.go</c> and its relatives when the target entry belongs to another document, a <c>javascript:</c> URL, and the C# methods
/// <see cref="NavigateAsync(Uri, NavigationKind)"/>, <see cref="ReloadAsync"/> and <see cref="TraverseAsync"/>. A navigation that started later replaces one that is still
/// loading (HTML §7.4.2.2 step "set the ongoing navigation"), except that one a page starts without a user's act is dropped
/// (<see cref="NavigationOutcome.Cancelled"/>) while one the C# methods asked for is being fetched. <see cref="WebHost.NavigationPolicy"/> may veto or take over any of them first.</para>
/// <para><b>Event order</b> when the response arrives: in the old document <c>pagehide</c> then <c>unload</c> (after <c>beforeunload</c>, which fires when the
/// navigation starts); in the new one <c>DOMContentLoaded</c>, <c>load</c> and <c>pageshow</c>. There is no back/forward cache: going back loads the
/// entry's URL again and <c>pageshow.persisted</c> is always false.</para>
/// <para>Without a navigable, a document hands navigations to <see cref="WebHost.Navigation"/> and stays as it is until the host acts.</para>
/// <para>Threading: create it on the host's event-loop thread and call everything there; the returned tasks complete on that thread.</para>
/// </remarks>
public sealed partial class Navigable
{
    private readonly WebHost _host;
    private readonly WindowProxy _proxy;
    private ScriptingContext _active;
    private Pending? _pending;
    private long _navigationIds;
    private Pending? _loading;
    private bool _unloading;

    // window.print() is running for this top-level window or a frame of it.
    internal bool Printing { get; set; }
    private ScriptingContext? _stopped;

    // One session storage per top-level traversable: its frames share it.
    internal string SessionId => Parent?.SessionId ?? _sessionId;

    private readonly string _sessionId = DocumentStorage.NewSessionId();
    private bool _initialBlank;

    private Navigable(WebHost host, ScriptingContext? existing)
    {
        _host = host;
        _proxy = new WindowProxy(this);
        _group = [this];
        History = new TraversableHistory();
        // The initial document (HTML §7.3.1 "create a new top-level traversable"): an empty about:blank with its own opaque origin, or the
        // document the host already built.
        ScriptingContext context = existing ?? new ScriptingContext(host, new Uri("about:blank"), MutableDocument.Parse(string.Empty), null, replaceable: true);
        context.Navigable = this;
        _initialBlank = existing is null;
        context.PageShowing = existing is not null;
        History.Entries.Add(new SessionHistoryEntry(UrlParser.Parse(context.DocumentUrl.AbsoluteUri, null) ?? UrlParser.Parse("about:blank", null)!, null, ScrollRestoration.Auto, context.DocumentId) { Owner = this, Origin = context.OriginString });
        History.SetInitial(this, History.Entries[0]);
        _active = context;
        _proxies[context.Agent] = (context.Realm.Js, context.WindowProxyObject!, false);
    }

    /// <summary>Creates a top-level navigable showing an empty <c>about:blank</c> document.</summary>
    /// <param name="host">The host seams; <see cref="WebHost.SynchronizationContext"/> (or the current context) is the event-loop thread.</param>
    /// <exception cref="InvalidOperationException">There is no synchronization context for the event loop.</exception>
    public static Navigable Create(WebHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new Navigable(host, null);
    }

    /// <summary>
    /// Makes a navigable of a document the host built itself (a headless page parses its first document with its own steps): the document becomes
    /// the first entry of a new session history and from now on navigates through the returned navigable. Call it before any script of the
    /// document uses <c>history</c> or <c>location</c>.
    /// </summary>
    /// <param name="document">The environment of the document; its <see cref="ScriptingContext.Navigable"/> must not be taken.</param>
    /// <exception cref="InvalidOperationException">The document already belongs to a navigable or already used its session history.</exception>
    public static Navigable Adopt(ScriptingContext document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Navigable is not null || document.HasSessionHistory)
        {
            throw new InvalidOperationException("The document already belongs to a navigable or has used its own session history.");
        }

        return new Navigable(document.HostAsGiven, document);
    }

    internal TraversableHistory History { get; }

    /// <summary>The host seams this navigable and every document it shows use.</summary>
    public WebHost Host => _host;

    /// <summary>The proxy for the active document's window; the same object for the life of the navigable.</summary>
    public WindowProxy WindowProxy => _proxy;

    /// <summary>The script environment of the active document: its event loop, realm and window.</summary>
    public ScriptingContext ActiveContext => _active;

    /// <summary>The window of the active document.</summary>
    public Window ActiveWindow => _active.WindowObject;

    /// <summary>True from the start of a navigation until it ends: its response is being fetched, or the new document is loading.</summary>
    public bool IsNavigating => _pending is not null || _loading is not null;

    /// <summary>
    /// Classic scripts that run in every document this navigable shows from now on, in order, before any script of the document: what a
    /// host or an automation tool injects. They run once the document is the active one, so <c>window</c>, <c>history</c> and storage are
    /// the page's own. A document the host built and gave to <see cref="Adopt"/> is the host's to run them in.
    /// </summary>
    public IList<string> InitScripts { get; } = new List<string>();

    /// <summary>The number of entries in the session history (<c>history.length</c>), counting every document.</summary>
    public int HistoryLength => History.Entries.Count;

    /// <summary>The index of the active entry, from 0.</summary>
    public int HistoryIndex => History.Index;

    /// <summary>For each session history entry, oldest first, the URL the top-level window shows at it: a frame's entry has its page's URL.</summary>
    public IReadOnlyList<Uri> HistoryUrls
    {
        get
        {
            var urls = new List<Uri>(History.Entries.Count);
            Navigable top = Top;
            for (int i = 0; i < History.Entries.Count; i++)
            {
                urls.Add(SessionHistory.AsUri(History.At(top, i).Url));
            }

            return urls;
        }
    }

    /// <summary>
    /// Raised when the environment of a new document exists and nothing has run in it yet: the place for a host to attach what it keeps per
    /// document (an error observer, a layout provider, a console). The document is not active yet; it becomes active in the same task, right after
    /// the old one was unloaded.
    /// </summary>
    public event Action<ScriptingContext>? DocumentCreated;

    /// <summary>Raised when a new document became the active one, after the old one was unloaded and before it starts parsing.</summary>
    public event Action<ScriptingContext>? DocumentActivated;

    /// <summary>Raised after a new document's <c>DOMContentLoaded</c> event.</summary>
    public event Action<ScriptingContext>? DocumentContentLoaded;

    /// <summary>
    /// Raised when the active document's URL or history entry changed without a new document, with the new URL and what changed it.
    /// </summary>
    public event Action<Uri, SameDocumentNavigationKind>? SameDocumentNavigated;

    internal void OnSameDocumentNavigation(ScriptingContext source, Uri url, SameDocumentNavigationKind kind)
    {
        if (ReferenceEquals(source, _active))
        {
            SameDocumentNavigated?.Invoke(url, kind);
        }
    }

    /// <summary>
    /// Raised when a navigation of this window or frame is refused by a rule of the pages around it or of the response (Content Security Policy,
    /// <c>X-Frame-Options</c>, mixed content), with the address asked for and the reason. A refused frame then shows an empty document.
    /// </summary>
    public event Action<Uri, string>? NavigationRefused;

    // A navigation that ended in 204 or 205 stays the ongoing one (HTML "navigate"), which document.open stops.
    private bool _endedWithoutContent;

    // HTML §8.4.2 document open: with a navigation under way, the document stops loading what it was loading.
    internal void OnDocumentOpened(ScriptingContext source)
    {
        if (!ReferenceEquals(source, _active) || (_pending is null && !_endedWithoutContent))
        {
            return;
        }

        _endedWithoutContent = false;
        if (_pending is { } pending)
        {
            pending.Cancel.Cancel();
            Finish(pending, NavigationOutcome.Cancelled, _active.DocumentUrl);
        }

        source.Dom?.Images?.Abort();
    }

    /// <summary>Raised after the new document's <c>load</c> event and <c>pageshow</c>, just before the navigation's task completes.</summary>
    public event Action<ScriptingContext>? DocumentLoaded;

    // ---- starting a navigation ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Navigates to <paramref name="url"/> (HTML §7.4.2.2 "navigate") as if a link to it was followed: fetch, unload the document, show the new one.
    /// The task completes after the new document's <c>load</c> event and <c>pageshow</c>, or when the navigation ends otherwise.
    /// </summary>
    /// <param name="url">An absolute URL; <c>about:blank</c>, <c>data:</c> and <c>javascript:</c> URLs are handled here, the rest through the resolver.</param>
    /// <param name="kind"><see cref="NavigationKind.Push"/> adds a history entry, <see cref="NavigationKind.Replace"/> replaces the active one.</param>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not absolute, or <paramref name="kind"/> is not Push or Replace.</exception>
    public Task<NavigationResult> NavigateAsync(Uri url, NavigationKind kind = NavigationKind.Push)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri)
        {
            throw new ArgumentException("The URL must be absolute.", nameof(url));
        }

        if (kind is not (NavigationKind.Push or NavigationKind.Replace))
        {
            throw new ArgumentException("Use ReloadAsync or TraverseAsync.", nameof(kind));
        }

        return NavigateAsync(new NavigationRequest(url, kind));
    }

    /// <summary>
    /// Performs <paramref name="request"/>, which may carry a method, a body and a referrer: what a form submission, or a host replaying a
    /// request, needs. A GET of the active URL with a different fragment scrolls within the document and loads nothing.
    /// </summary>
    /// <param name="request">The navigation: an absolute URL and <see cref="NavigationKind.Push"/> or <see cref="NavigationKind.Replace"/>.</param>
    /// <exception cref="ArgumentException">The URL is not absolute, or the kind is not Push or Replace.</exception>
    public Task<NavigationResult> NavigateAsync(NavigationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Url.IsAbsoluteUri)
        {
            throw new ArgumentException("The URL must be absolute.", nameof(request));
        }

        if (request.Kind is not (NavigationKind.Push or NavigationKind.Replace))
        {
            throw new ArgumentException("Use ReloadAsync or TraverseAsync.", nameof(request));
        }

        if (IsClosed)
        {
            return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, _active.DocumentUrl));
        }

        if (TryScrollToFragment(request))
        {
            return Task.FromResult(new NavigationResult(NavigationOutcome.Completed, _active.DocumentUrl));
        }

        return Start(null, request, byHost: true);
    }

    /// <summary>Loads the active document's URL again (HTML §7.4.2.? "reload"); the history entry and its state stay.</summary>
    public Task<NavigationResult> ReloadAsync() => Start(null, new NavigationRequest(_active.DocumentUrl, NavigationKind.Reload), byHost: true);

    // A reload or traversal to a document that came from a POST makes the same request again.
    private NavigationRequest Again(NavigationRequest request, int target)
    {
        return History.At(this, target < 0 ? History.Index : target).Resource is { } made
            ? request with { Method = made.Method, Body = made.Body, ContentType = made.ContentType, Referrer = made.Referrer, SourceDocument = made.SourceDocument }
            : request;
    }

    /// <summary>
    /// Moves through the session history by <paramref name="delta"/> entries (HTML §7.4.6.1 "traverse the history by a delta"), like <c>history.go</c>.
    /// A target outside the history ends as <see cref="NavigationOutcome.Cancelled"/>; a target in the same document is traversed in place.
    /// </summary>
    /// <param name="delta">Entries to move; negative is back, 0 reloads.</param>
    public Task<NavigationResult> TraverseAsync(int delta)
    {
        if (delta == 0)
        {
            return ReloadAsync();
        }

        int target = History.Index + delta;
        if (target < 0 || target >= History.Entries.Count)
        {
            return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, _active.DocumentUrl));
        }

        var done = new TaskCompletionSource<NavigationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _active.Loop.QueueTask(TaskSource.HistoryTraversal, () =>
        {
            // The same steps history.go takes: the entry's document decides whether this is an in-place move or a load.
            int now = History.Index + delta;
            if (now < 0 || now >= History.Entries.Count)
            {
                done.TrySetResult(new NavigationResult(NavigationOutcome.Cancelled, _active.DocumentUrl));
            }
            else
            {
                ApplyStep(now).ContinueWith(t => done.TrySetResult(t.Result), TaskContinuationOptions.ExecuteSynchronously);
            }
        });
        return done.Task;
    }

    // HTML "apply the history step": every navigable in the tree goes to the entry it had at that step, in its document or by loading it.
    internal Task<NavigationResult> ApplyStep(int target, ScriptingContext? initiator = null)
    {
        var changes = new List<(Navigable Navigable, SessionHistoryEntry Previous, SessionHistoryEntry Next)>();
        bool refused = false;
        void Collect(Navigable n)
        {
            SessionHistoryEntry previous = History.At(n, History.Index);
            SessionHistoryEntry next = History.At(n, target);
            if (!ReferenceEquals(previous, next) && initiator is not null && !n.MayBeTraversedBy(initiator))
            {
                refused = true;
            }
            else if (!ReferenceEquals(previous, next))
            {
                changes.Add((n, previous, next));
                // A navigable that loads another document makes its frames again.
                if (previous.DocumentId != next.DocumentId)
                {
                    return;
                }
            }

            foreach (Navigable child in n._children)
            {
                Collect(child);
            }
        }

        Collect(this);
        var result = Task.FromResult(new NavigationResult(NavigationOutcome.Completed, _active.DocumentUrl));
        bool loads = false;
        bool intercepted = false;
        foreach ((Navigable n, SessionHistoryEntry previous, SessionHistoryEntry next) in changes)
        {
            ScriptingContext document = n._active;
            bool sameDocument = previous.DocumentId == next.DocumentId;
            void Apply()
            {
                History.Index = target;
                document.SessionHistory.TraverseInDocument(target, previous);
            }

            // A traversal to another origin fires no navigate event, and still ends what the page had under way.
            if (!sameDocument && !next.SameOriginAs(previous))
            {
                document.NavigationApi?.AbortAll();
            }

            NavigateDecision decision = document.NavigationApi is null ? NavigateDecision.Proceed
                : document.SessionHistory.FireTraversal(previous, next, byScript: initiator is not null, sameDocument ? Apply : static () => { });
            if (decision == NavigateDecision.Canceled)
            {
                if (n.Parent is null)
                {
                    // A traversal the top page refuses moves nothing.
                    return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, _active.DocumentUrl));
                }

                continue;
            }

            if (decision == NavigateDecision.Intercepted)
            {
                // The event applies it, now or when its precommit handlers are done.
                intercepted = true;
                result = Task.FromResult(new NavigationResult(NavigationOutcome.Completed, n._active.DocumentUrl));
            }
            else if (sameDocument)
            {
                Apply();
                result = Task.FromResult(new NavigationResult(NavigationOutcome.Completed, n._active.DocumentUrl));
            }
            else
            {
                loads = true;
                result = n.Start(null, new NavigationRequest(SessionHistory.AsUri(next.Url), NavigationKind.Traverse), target, byHost: initiator is null);
            }
        }

        // A step the asker may not move any of does not move the history either.
        if (!loads && !intercepted && !(refused && changes.Count == 0))
        {
            History.Index = target;
        }

        return result;
    }

    // Gives up the navigation that is under way, without stopping the document that is shown.
    internal void CancelNavigation()
    {
        if (_pending is { } pending)
        {
            pending.Cancel.Cancel();
            Finish(pending, NavigationOutcome.Cancelled, _active.DocumentUrl);
        }
    }

    internal bool ShowsInitialBlank(ScriptingContext document) => _initialBlank && ReferenceEquals(document, _active);

    // The unload counter is raised: a document is being unloaded, or its beforeunload is being asked.
    internal bool IsUnloading => _unloading || _askingToUnload;

    private bool _askingToUnload;

    /// <summary>
    /// Gives up the navigation that is being fetched, if any (it ends as <see cref="NavigationOutcome.Cancelled"/>); the active document stays.
    /// This is also how a host ends a page that keeps navigating.
    /// </summary>
    public void Stop()
    {
        _active.NavigationApi?.AbortAll();
        // Scripts of a document that is still loading have not all run; what they ask for is given up too.
        _stopped = _loading is null ? null : _active;
        _active.Refresh?.Cancel();
        if (_pending is { } pending)
        {
            pending.Cancel.Cancel();
            Finish(pending, NavigationOutcome.Cancelled, _active.DocumentUrl);
        }
    }

    // Called by the document: a navigation it asked for (HTML §7.4.2.2).
    internal void Navigate(ScriptingContext source, NavigationRequest request)
    {
        // A document that is no longer active cannot navigate (HTML "fully active").
        if (ReferenceEquals(source, _active) && !source.IsDiscarded && !(_loading is not null && ReferenceEquals(source, _stopped)))
        {
            ScriptingContext initiator = ScriptingContext.Current ?? source;
            if (!MayBeNavigatedBy(initiator))
            {
                throw WebErrors.Dom("The current document may not navigate that frame.", "SecurityError");
            }

            // A javascript: URL runs in the document it replaces, so only that document's origin may ask.
            if (request.Url.Scheme == "javascript" && !OriginAccess.SameOrigin(initiator, _active))
            {
                return;
            }

            // HTML "navigate": a URL that differs only by having a fragment is reached in the document, whoever asks (window.open, a target).
            if (request.Method == "GET" && request.Download is null && request.Kind is NavigationKind.Push or NavigationKind.Replace
                && UrlParser.Parse(request.Url.AbsoluteUri, null) is { Fragment: not null } to
                && to.Serialize(excludeFragment: true) == _active.SessionHistory.Url.Serialize(excludeFragment: true))
            {
                _active.SessionHistory.Navigate(to, request.Kind == NavigationKind.Replace,
                    source: OriginAccess.SameOrigin(initiator, _active) ? request.SourceElement : null, userInitiated: request.UserInitiated);
                return;
            }

            _ = Start(source, request);
        }
    }

    private sealed class Pending(long id, ScriptingContext? source, NavigationRequest request, int target, ScriptingContext? initiator)
    {
        internal long Id { get; } = id;

        /// <summary>Whether the host asked for it, through the C# methods.</summary>
        internal bool ByHost { get; init; }

        /// <summary>The document that asked, until the response is committed.</summary>
        internal ScriptingContext? Source { get; set; } = source;

        /// <summary>The document whose script or element asked: whose origin an about: document takes.</summary>
        internal ScriptingContext? Initiator { get; set; } = initiator ?? ScriptingContext.Current ?? source;

        internal NavigationRequest Request { get; } = request;

        /// <summary>Whether the user's act started it (<see cref="ResourceRequest.IsUserActivated"/>).</summary>
        internal bool UserActivated { get; set; }

        /// <summary>The HTTP status of the response once there is one.</summary>
        internal int Status { get; set; }

        /// <summary>The history index a traversal goes to, else -1.</summary>
        internal int Target { get; } = target;

        internal CancellationTokenSource Cancel { get; } = new();

        internal TaskCompletionSource<NavigationResult> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // HTML §7.4.2.2 "navigate", with the steps that apply to a top-level traversable and no form data.
    private Task<NavigationResult> Start(ScriptingContext? source, NavigationRequest request, int target = -1, ScriptingContext? initiator = null, bool byHost = false)
    {
        ScriptingContext active = _active;
        Uri stay = active.DocumentUrl;
        // HTML "navigate": a document that is being unloaded cannot navigate, and neither can a closed window or a removed frame.
        if (_unloading || IsClosed)
        {
            return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, stay));
        }

        // A page that keeps navigating on its own must not take the place of what the host is loading, or the host could never leave it.
        // Browsers likewise drop a navigation a script starts without a user's act while one of the browser's own is under way; the standard
        // lets the latest one win.
        if (_pending is { ByHost: true } && !byHost && !request.UserInitiated && !request.Activated
            && (initiator ?? ScriptingContext.Current ?? source)?.HasUserActivation != true)
        {
            return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, stay));
        }

        if (request.Kind is NavigationKind.Reload or NavigationKind.Traverse)
        {
            request = Again(request, target);
        }
        else if (_initialBlank)
        {
            // HTML "the navigation must be a replace": nothing is kept of the initial about:blank.
            request = request with { Kind = NavigationKind.Replace };
        }

        request = request with { Frame = Parent is null ? null : this };

        // A page cannot take a top-level window to a data: URL (HTML "navigate a top-level traversable"); the host can.
        if (Parent is null && source is not null && request.Url.Scheme == "data" && request.Download is null && request.Kind is NavigationKind.Push or NavigationKind.Replace)
        {
            return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, stay));
        }

        if (_host.NavigationPolicy is { } policy)
        {
            switch (policy.Decide(request))
            {
                case NavigationDecision.Cancel:
                    return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, stay));
                case NavigationDecision.Handled:
                    return Task.FromResult(new NavigationResult(NavigationOutcome.Handled, stay));
            }
        }

        // The page hears of its own navigation first, and can cancel it or take it over; one the host starts just ends what the page had under way.
        if (request.Kind != NavigationKind.Traverse && active.NavigationApi is { } api)
        {
            if (source is null)
            {
                api.AbortAll();
            }
            else if (!ReferenceEquals(source, active))
            {
                if (request.Url.Scheme != "javascript")
                {
                    // Another document navigates this one: it hears no navigate event, but what it had under way ends.
                    api.AbortAll();
                }
            }
            else if (request.Url.Scheme != "javascript")
            {
                switch (api.FireRequest(initiator ?? ScriptingContext.Current ?? source, ref request))
                {
                    case NavigateDecision.Canceled:
                        return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, stay));
                    case NavigateDecision.Intercepted:
                        return Task.FromResult(new NavigationResult(NavigationOutcome.Completed, active.DocumentUrl));
                }
            }
        }

        // Step "set navigable's ongoing navigation to navigationId": whatever was loading ends here, so the latest navigation wins.
        _pending?.Cancel.Cancel();
        _pending?.Done.TrySetResult(new NavigationResult(NavigationOutcome.Superseded, stay));
        var pending = new Pending(++_navigationIds, source, request, target, initiator) { ByHost = byHost };

        // A navigation no document asked for is the host's own: HTML's browser UI.
        pending.UserActivated = request.Activated || (!request.FromElement && request.Kind != NavigationKind.Traverse
            && (source is null && initiator is null || pending.Initiator?.HasUserActivation == true));
        _pending = pending;
        _endedWithoutContent = false;
        Sandbox = CurrentSandbox();
        if (Parent is { } parent && parent._active.DocumentObject!.ReadyState != DocumentReadyState.Complete)
        {
            _delaysParent = true;
        }

        if (request.Url.Scheme == "javascript")
        {
            // Step "If url's scheme is javascript": queue the evaluation; no beforeunload and no fetch.
            active.Loop.QueueTask(TaskSource.DomManipulation, () => RunJavascriptUrl(pending));
            return pending.Done.Task;
        }

        // Step "check if unloading is user-canceled": beforeunload fires now, in the task that navigates. The host's prompt decides what a
        // listener that asks to stay gets (without a policy there is no prompt and the document is left).
        if (!ConfirmUnload(active, request))
        {
            Finish(pending, NavigationOutcome.Cancelled, stay);
            return pending.Done.Task;
        }

        if (request.Kind == NavigationKind.Traverse && Parent is null && KeptFor(target) is not null)
        {
            active.Loop.QueueTask(TaskSource.HistoryTraversal, () => Restore(pending));
            return pending.Done.Task;
        }

        _ = LoadAsync(pending);
        return pending.Done.Task;
    }

    private bool ConfirmUnload(ScriptingContext active, NavigationRequest request)
    {
        // HTML "checking if unloading is canceled": the document and then those of its frames, every one asked; one prompt for all.
        ScriptingContext? canceler = null;
        bool asking = _askingToUnload;
        _askingToUnload = true;
        try
        {
            AskBeforeUnload(this, active, ref canceler);
        }
        finally
        {
            _askingToUnload = asking;
        }

        if (canceler is null)
        {
            return true;
        }

        if (_host.Dialogs is null)
        {
            return _host.NavigationPolicy?.ConfirmLeave(request) ?? true;
        }

        // The prompt is for a page the user has interacted with (HTML "prompt to unload a document"); another is left without asking.
        return canceler.Dom?.Activation.HasSticky != true || canceler.ShowDialog(ScriptDialogKind.BeforeUnload, string.Empty, string.Empty).Accepted;
    }

    private static void AskBeforeUnload(Navigable navigable, ScriptingContext document, ref ScriptingContext? canceler)
    {
        // Listed first: a handler may add or remove frames.
        Navigable[] children = [.. navigable._children];
        BeforeUnloadEvent e = BeforeUnloadEvent.Create();
        document.DialogsBlocked++;
        try
        {
            using (document.MakeCurrent())
            {
                document.WindowObject.DispatchEventReportingErrors(e, document.Loop);
            }
        }
        finally
        {
            document.DialogsBlocked--;
        }

        if (e.DefaultPrevented || e.ReturnValue.Length > 0)
        {
            canceler ??= document;
        }

        foreach (Navigable child in children)
        {
            if (!child.IsDetached)
            {
                AskBeforeUnload(child, child._active, ref canceler);
            }
        }
    }

    private void Finish(Pending pending, NavigationOutcome outcome, Uri url, int status = 0, Exception? error = null)
    {
        if (ReferenceEquals(_pending, pending))
        {
            _pending = null;
            if (outcome == NavigationOutcome.Cancelled)
            {
                // HTML "inform the navigation API about aborting navigation": it was told of this one and it will not happen.
                _active.NavigationApi?.AbortAll();
            }
        }

        // A frame that could not be loaded stops holding its parent, and fires load as for an error page.
        if (Parent is not null)
        {
            if (outcome == NavigationOutcome.Failed)
            {
                FireElementLoad();
            }

            if (_loading is null && _pending is null)
            {
                StopDelaying();
            }
        }

        pending.Done.TrySetResult(new NavigationResult(outcome, url, status) { Error = error });
    }

    private bool IsLive(Pending pending) => ReferenceEquals(_pending, pending);

    // ---- javascript: URLs (HTML §7.4.2.? "navigate to a javascript: URL") ---------------------------------------------------

    private void RunJavascriptUrl(Pending pending)
    {
        if (!IsLive(pending))
        {
            return;
        }

        ScriptingContext active = _active;
        // A javascript: URL is script in the target's document: only its own origin may ask for it.
        if (pending.Source is { } asker && !OriginAccess.SameOrigin(asker, active))
        {
            Finish(pending, NavigationOutcome.Cancelled, active.DocumentUrl);
            return;
        }

        UrlRecord? record = UrlParser.Parse(pending.Request.Url.AbsoluteUri, null);
        string text = record?.Serialize() ?? pending.Request.Url.AbsoluteUri;
        string source = PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.Decode(text["javascript:".Length..]));
        if (active.ScriptingDisabled || !active.Csp.AllowsInline(Csp.InlineKind.ScriptNavigation, text))
        {
            Finish(pending, NavigationOutcome.NoDocument, active.DocumentUrl);
            return;
        }

        if (!active.TryEvaluateClassic(source, active.DocumentUrl.AbsoluteUri, out JsValue result) || !result.IsString || !IsLive(pending))
        {
            // An exception is reported; a result that is not a string leaves the document as it is.
            Finish(pending, NavigationOutcome.NoDocument, active.DocumentUrl);
            return;
        }

        // The string is the new document's markup, served as text/html at the document's own URL, replacing the active entry.
        string html = active.Realm.Js.ToDisplayString(result);
        // The new document keeps the policies of the one the URL ran in.
        var response = new Response(System.Text.Encoding.UTF8.GetBytes(html), "text/html", active.DocumentUrl) { ContentType = "text/html; charset=utf-8", Headers = active.PolicyHeaders() };
        Commit(pending, response, NavigationKind.Replace, active);
    }

    // ---- the fetch and what its response becomes ---------------------------------------------------------------------------

    private sealed record Response(byte[] Bytes, string MimeType, Uri Url, int Status = 200)
    {
        /// <summary>The request a reload has to make again, or null when a GET of the URL is enough.</summary>
        internal NavigationRequest? Resource { get; init; }

        /// <summary>The whole <c>Content-Type</c>, whose charset says how to read <see cref="Bytes"/>.</summary>
        internal string? ContentType { get; init; }

        /// <summary>The <c>Refresh</c> header.</summary>
        internal string? Refresh { get; init; }

        /// <summary>The response headers, for the document's policies.</summary>
        internal IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

        /// <summary>How the fetch of the document went; null when nothing was fetched over HTTP.</summary>
        internal Timing.FetchRecord? Timing { get; init; }

        /// <summary>The referrer that was sent, which <c>document.referrer</c> reports.</summary>
        internal Uri? Referrer { get; init; }

        /// <summary>Set when the response is not a document to show (and <see cref="Unshown"/> is null).</summary>
        internal NavigationOutcome? Outcome { get; init; }

        /// <summary>A navigation that was refused and shows an empty document of an opaque origin.</summary>
        internal bool ErrorDocument { get; init; }

        /// <summary>Why the navigation was refused.</summary>
        internal string? Refusal { get; init; }

        /// <summary>A response the engine does not show, unread: the host is offered it.</summary>
        internal ResourceResponse? Unshown { get; init; }
    }

    private async Task LoadAsync(Pending pending)
    {
        ScriptingContext active = _active;
        try
        {
            Task<Response?> fetch = FetchAsync(pending, pending.Cancel.Token);
            Response? response;
            // The continuation runs as a task of the document that is still active, so ordering against its timers and messages is the event loop's.
            // An answer that is already there takes its place in the loop's queue now; OnLoop would send it through the thread pool first,
            // behind whatever the host queues next.
            if (fetch.IsCompleted)
            {
                await active.Environment.SwitchToLoopAsync();
                response = await fetch.ConfigureAwait(false);
            }
            else
            {
                response = await active.Environment.OnLoop(fetch).ConfigureAwait(false);
            }
            if (!IsLive(pending))
            {
                response?.Unshown?.Dispose();
                return;
            }

            if (response is null)
            {
                Finish(pending, NavigationOutcome.Failed, active.DocumentUrl);
                return;
            }

            if (response.Unshown is { } unshown)
            {
                bool taken = false;
                try
                {
                    taken = (Sandbox & SandboxFlags.Downloads) == 0 && (_host.NavigationPolicy?.TakeResponse(pending.Request, unshown) ?? false);
                }
                finally
                {
                    if (!taken)
                    {
                        unshown.Dispose();
                    }
                }

                Finish(pending, taken ? NavigationOutcome.Handled : NavigationOutcome.Unsupported, active.DocumentUrl, response.Status);
                return;
            }

            if (response.Refusal is { } refusal)
            {
                NavigationRefused?.Invoke(response.Url, refusal);
                // The host may have answered by navigating.
                if (!IsLive(pending))
                {
                    return;
                }
            }

            if (response.Outcome is { } outcome)
            {
                _endedWithoutContent = outcome == NavigationOutcome.NoContent;
                Finish(pending, outcome, active.DocumentUrl, response.Status,
                    response.Refusal is { } why ? new ResourceResolverException("Refused by " + why + ": " + response.Url) : null);
                return;
            }

            Commit(pending, response, pending.Request.Kind, pending.Initiator ?? active);
        }
        catch (Exception e) when (e is ResourceResolverException or OperationCanceledException or IOException or UriFormatException)
        {
            if (IsLive(pending))
            {
                Finish(pending, NavigationOutcome.Failed, active.DocumentUrl, error: e);
            }
        }
    }

    private async Task<Response?> FetchAsync(Pending pending, CancellationToken token)
    {
        NavigationRequest navigation = pending.Request;
        Uri url = navigation.Url;
        // upgrade-insecure-requests: what a page sends from or into a frame, its forms, and its top-level navigations to its own host.
        bool upgrade = Parent?._active.UpgradesInsecureRequests == true
            || (pending.Source is { UpgradesInsecureRequests: true } asking
                && (Parent is not null || navigation.FormPolicy is not null || asking.DocumentUrl.Host == url.Host));
        if (upgrade)
        {
            url = PolicyResolver.UpgradeInsecure(url);
        }

        // frame-src of the page the frame is in, for every address on the way; form-action of the page whose form this is, for redirects
        // (the first address was checked when the form was submitted).
        CspList? framing = Parent?._active.Csp;
        CspList? form = navigation.FormPolicy;
        Uri? judged = null;
        string? Judge(Uri to, bool redirected)
        {
            judged = to;
            bool framed = framing?.AllowsUrl(Destinations.Frame, to, redirected: redirected, requested: url) ?? true;
            bool sent = !redirected || (form?.AllowsUrl(Destinations.FormAction, to, redirected: true, requested: url) ?? true);
            return framed && sent ? null : "Content Security Policy";
        }

        if (url.Scheme != "about" && Judge(url, redirected: false) is not null)
        {
            return Refused(url, "Content Security Policy");
        }

        switch (url.Scheme)
        {
            case "about":
                // about:blank is an empty HTML document; any other about: URL is not something to load (HTML §7.4.2.? "about:blank" special case).
                if (url.AbsoluteUri == "about:srcdoc" && pending.Request.SourceDocument is { } srcdoc)
                {
                    return new Response(System.Text.Encoding.UTF8.GetBytes(srcdoc), "text/html", url) { ContentType = "text/html; charset=utf-8", Resource = pending.Request };
                }

                return url.AbsoluteUri.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) ? new Response([], "text/html", url) : null;
            case "data":
                {
                    UrlRecord? record = UrlParser.Parse(url.AbsoluteUri, null);
                    DataUrl.Result? data = record is null ? null : DataUrl.Process(record);
                    if (data is null)
                    {
                        return null;
                    }

                    if (pending.Request.Download is null)
                    {
                        return new Response(data.Body, EssenceOf(data.MimeType), url) { ContentType = data.MimeType };
                    }

                    var download = new ResourceResponse(200, new MemoryStream(data.Body)) { FinalUrl = url, Headers = [new("Content-Type", data.MimeType)] };
                    return new Response([], EssenceOf(data.MimeType), url) { Unshown = download };
                }
        }

        // The fragment is not part of what is requested (Fetch "fetch" step: the request URL's fragment is not sent).
        Uri requested = url.Fragment.Length > 0 ? new UriBuilder(url) { Fragment = string.Empty }.Uri : url;
        string? policy = navigation.ReferrerPolicy ?? pending.Source?.ReferrerPolicy;
        Uri? referrer = Referrers.Determine(navigation.Referrer, requested, policy);
        var request = new ResourceRequest(requested, ResourceKind.Document)
        {
            Mode = "navigate",
            // Who asked, which for a frame is often not the document it replaces: the network service judges private addresses by it.
            InitiatorOrigin = (pending.Initiator ?? pending.Source ?? Parent?._active)?.OriginString,
            Method = navigation.Method,
            Body = navigation.Body,
            Headers = NavigationHeaders(navigation, pending.Source),
            Referrer = referrer,
            ReferrerPolicy = policy,
            Credentials = "include",
            IsFrame = Parent is not null,
            Destination = Parent is null ? "document" : _element.LocalName,
            IsUserActivated = pending.UserActivated,
        };
        // Through the cookie store, as a document's own requests go; a top-level navigation is first-party to where it goes, a frame's
        // to the page it is in.
        // Mixed Content: a frame of a secure page never sends an insecure request, the first or a redirected one.
        bool secureFrame = Parent?.ActiveContext.ProhibitsMixedContent == true;
        if (secureFrame && !Referrers.IsTrustworthy(requested))
        {
            _active.Console.Warn("A frame was left empty: a secure page may not frame " + requested.GetLeftPart(UriPartial.Path) + ".");
            return Refused(requested, "mixed content rules");
        }

        string? refused = null;
        // Navigation Timing: what goes to the host, redirect by redirect, is timed below the cookie store.
        request.TimingRecord = new Timing.FetchRecord { FollowsRedirects = true };
        // A frame's document makes no resource entry in its parent, also when the renderer asks the host for that address as a picture.
        Parent?._active.AskedFor(requested);
        var timed = new Timing.TimingResolver(_host.Resolver, _host.Clock, static _ => { });
        var cookies = new CookieResolver(timed, _host.Cookies, _host.CookieHandling, _host.Clock, () => Parent?._active.CookieSiteUrl(requested) ?? requested, (to, redirected) =>
            {
                string? refusal = secureFrame && !Referrers.IsTrustworthy(to) ? "Mixed content" : redirected ? Judge(to, true) : null;
                refused ??= refusal;
                return refusal;
            },
            upgrade ? PolicyResolver.UpgradeInsecure : null);
        ResourceResponse response;
        try
        {
            response = await cookies.FetchAsync(request, token).ConfigureAwait(false);
        }
        catch (ResourceResolverException e) when (refused is not null)
        {
            if (Parent is not null)
            {
                _active.Console.Warn("A frame was left empty. " + e.Message);
            }

            return Refused(requested, refused == "Mixed content" ? "mixed content rules" : refused);
        }

        bool handedOn = false;
        try
        {
            string type = "text/html";
            string? contentType = null;
            string? refresh = null;
            bool attachment = navigation.Download is not null;
            foreach (KeyValuePair<string, string> h in response.Headers)
            {
                if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    type = EssenceOf(h.Value);
                    contentType = h.Value;
                }
                else if (string.Equals(h.Key, "Refresh", StringComparison.OrdinalIgnoreCase))
                {
                    refresh ??= h.Value;
                }
                else if (string.Equals(h.Key, "Content-Disposition", StringComparison.OrdinalIgnoreCase))
                {
                    attachment |= h.Value.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase);
                }
            }

            if (response.Status is 204 or 205)
            {
                return new Response([], type, requested, response.Status) { Outcome = NavigationOutcome.NoContent };
            }

            // A redirect keeps the fragment of the URL it started from (URL Standard / Fetch "HTTP-redirect fetch").
            Uri final = response.FinalUrl ?? requested;
            // A frame inside a secure page does not show an insecure one, wherever the redirects led.
            if (!attachment && Parent is { } around && around.ActiveContext.ProhibitsMixedContent && !Referrers.IsTrustworthy(final))
            {
                _active.Console.Warn("A frame was left empty: a secure page may not frame " + final.GetLeftPart(UriPartial.Path) + ".");
                return Refused(requested, "mixed content rules", response.Status);
            }

            // A resolver that followed redirects itself: the address it arrived at.
            if (response.FinalUrl is { } arrived && arrived.GetLeftPart(UriPartial.Query) != judged?.GetLeftPart(UriPartial.Query) && Judge(arrived, redirected: true) is not null)
            {
                return Refused(requested, "Content Security Policy", response.Status);
            }

            // A page that may not be framed here shows nothing, as a network error does.
            if (Parent is not null && !attachment && FramingRefusal(response, final, referrer) is { } unframable)
            {
                _active.Console.Warn("A frame was left empty: " + final.GetLeftPart(UriPartial.Path) + " may not be framed here.");
                return Refused(requested, unframable, response.Status);
            }

            bool redirected = final != requested;
            if (final.Fragment.Length == 0 && url.Fragment.Length > 0)
            {
                final = new UriBuilder(final) { Fragment = url.Fragment[1..] }.Uri;
            }

            if (attachment || !IsShown(type))
            {
                // Unread, so that a download can stream; the host is asked on the event-loop thread.
                handedOn = true;
                return new Response([], type, final, response.Status) { Unshown = response };
            }

            using var buffer = new MemoryStream();
            await response.Body.CopyToAsync(buffer, token).ConfigureAwait(false);

            // After a redirect the last request was a GET (or cannot be told from one), so a reload asks for the final URL.
            NavigationRequest? resource = !redirected && navigation.Method != "GET" ? navigation : null;
            Uri? shownReferrer = redirected ? Referrers.Determine(referrer, final, policy) : referrer;
            return new Response(buffer.ToArray(), type, final, response.Status) { ContentType = contentType, Refresh = refresh, Resource = resource, Referrer = shownReferrer, Headers = response.Headers, Timing = request.TimingRecord };
        }
        finally
        {
            if (!handedOn)
            {
                response.Dispose();
            }
        }
    }

    // A frame that may not show what it was sent to gets an error document (HTML "navigation errors"): empty, of an opaque origin, and the
    // element still fires load. A top-level window stays where it is.
    private Response Refused(Uri url, string refusal, int status = 200) =>
        new([], "text/html", url, status) { Outcome = Parent is null ? NavigationOutcome.Failed : null, ErrorDocument = Parent is not null, Refusal = refusal };

    // Content-Type for a body, and the Origin a request that is not a GET or HEAD names (Fetch "append a request Origin header").
    private static List<KeyValuePair<string, string>> NavigationHeaders(NavigationRequest navigation, ScriptingContext? source)
    {
        var headers = new List<KeyValuePair<string, string>>();
        if (navigation.ContentType is { } contentType)
        {
            headers.Add(new("Content-Type", contentType));
        }

        if (source is not null && navigation.Method is not ("GET" or "HEAD"))
        {
            bool hidden = navigation.NoReferrer || Referrers.HidesOrigin(source.OriginString, navigation.Url, navigation.ReferrerPolicy ?? source.ReferrerPolicy);
            headers.Add(new("Origin", hidden ? "null" : source.OriginString));
        }

        return headers;
    }

    // The Content Security Policies a response carries, before there is a document to hold them.
    private static CspList PoliciesOf(IReadOnlyList<KeyValuePair<string, string>> headers, Uri url)
    {
        var policies = new CspList();
        foreach (KeyValuePair<string, string> header in headers)
        {
            bool enforced = header.Key.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase);
            if (enforced || header.Key.Equals("Content-Security-Policy-Report-Only", StringComparison.OrdinalIgnoreCase))
            {
                policies.Add(header.Value, !enforced, url);
            }
        }

        return policies;
    }

    // The types a document can show (HTML "loading a document"): markup, XML, text (with JSON and script) and images.
    private static bool IsShown(string type) =>
        type is "text/html" or "application/xhtml+xml" || IsXml(type) || IsText(type) || type.StartsWith("image/", StringComparison.Ordinal);

    private static bool IsXml(string type) => type is "text/xml" or "application/xml" or "application/xhtml+xml" or "image/svg+xml";

    private static bool IsText(string type) =>
        type is "text/plain" or "text/css" or "text/javascript" or "application/javascript" or "application/json" or "text/vtt"
        || type.EndsWith("+json", StringComparison.Ordinal);

    private static string EssenceOf(string contentType)
    {
        int semicolon = contentType.IndexOf(';', StringComparison.Ordinal);
        string essence = (semicolon < 0 ? contentType : contentType[..semicolon]).Trim().ToLowerInvariant();
        return essence.Length == 0 ? "text/html" : essence;
    }

    // ---- committing the new document (HTML §7.4.2.? "attempt to populate the history entry's document", "finalize a cross-document navigation") --

    private void Commit(Pending pending, Response response, NavigationKind kind, ScriptingContext creator)
    {
        ScriptingContext old = _active;
        string? xml = null;
        string markup;
        DocumentDecoding.Result decoded = DocumentDecoding.Decode(response.Bytes, response.ContentType, response.MimeType);
        string text = decoded.Text;
        if (response.MimeType == "text/html")
        {
            markup = text;
        }
        else if (IsXml(response.MimeType))
        {
            xml = response.MimeType;
            markup = text;
        }
        else if (IsText(response.MimeType))
        {
            // A text document (HTML "loading a text document"): the text in a <pre>.
            markup = "<!DOCTYPE html><html><head><meta name=\"color-scheme\" content=\"light dark\"></head><body><pre style=\"word-wrap: break-word; white-space: pre-wrap;\">" + System.Net.WebUtility.HtmlEncode(text) + "</pre></body></html>";
        }
        else
        {
            // An image document (HTML "loading a media document"): the image in an <img>, loaded from the same URL.
            markup = "<!DOCTYPE html><html><head><meta name=\"viewport\" content=\"width=device-width\"></head><body><img src=\"" + System.Net.WebUtility.HtmlEncode(response.Url.AbsoluteUri) + "\"></body></html>";
        }

        // A frame's sandbox gives its documents an origin of their own, whatever their URL.
        CspList arriving = PoliciesOf(response.Headers, response.Url);
        bool opaque = response.ErrorDocument || ((Sandbox | arriving.Sandbox) & SandboxFlags.Origin) != 0;
        bool inherits = !opaque && response.Url.Scheme == "about";
        ScriptAgent? agent = opaque ? null : inherits ? creator?.Agent : AgentFor(WebContext.OriginOf(response.Url));
        // A frame that does nothing but load again (a document that reloads itself) is stopped for a while.
        if (Parent is not null && !CountFrameLoad())
        {
            Finish(pending, NavigationOutcome.Failed, old.DocumentUrl, response.Status);
            return;
        }

        MutableDocument document;
        IncrementalParser? parser = null;
        if (xml is null)
        {
            parser = new IncrementalParser(new IncrementalParserOptions { ContentType = "text/html; charset=utf-8", ScriptingEnabled = _host.Settings.ScriptingEnabled });
            document = parser.Document;
        }
        else
        {
            document = MutableDocument.ParseXml(markup, xml);
        }

        // A window that goes to another origin loses its name (HTML "update the session history with the new entry").
        // about:blank takes its creator's origin (HTML §7.1.1); every other URL has its own.
        var context = new ScriptingContext(_host, response.Url, document, inherits ? creator : null, agent, this);
        context.NavigatedBy(response.Timing, kind switch
        {
            NavigationKind.Reload => Timing.NavigationTimingType.Reload,
            NavigationKind.Traverse => Timing.NavigationTimingType.BackForward,
            _ => Timing.NavigationTimingType.Navigate,
        });
        if (response.Url.Scheme == "about" && creator?.DocumentObject is { } creating)
        {
            context.FallbackBaseUrl = creating.BaseUrl;
        }

        old.LeftName = Name;

        // A top-level window that goes to another origin loses its name (HTML "update the session history with the new entry").
        if (Parent is null && !_initialBlank && !OriginAccess.SameOrigin(context, old))
        {
            Name = string.Empty;
        }

        if (response.ErrorDocument)
        {
            context.MakeOpaque();
        }

        context.ResponseStatus = response.Url.Scheme is "http" or "https" ? response.Status : 0;
        context.DocumentObject!.ReferrerOverride = response.Referrer?.AbsoluteUri ?? string.Empty;
        // A data: or blob: document, and an about: one of another origin, keeps the policies of whoever made it.
        ScriptingContext? policies = response.Url.AbsoluteUri == "about:srcdoc" ? Parent?._active
            : response.Url.Scheme is "about" or "data" or "blob" ? pending.Source : null;
        if (!inherits && !response.ErrorDocument && policies is not null)
        {
            context.InheritPolicy(policies);
        }

        context.ApplyResponseHeaders(response.Headers);
        FullscreenPolicy.ApplyContainer(context, this);
        context.DocumentObject.EncodingName = response.MimeType.StartsWith("image/", StringComparison.Ordinal) && !IsXml(response.MimeType) ? "UTF-8" : decoded.Encoding;
        DocumentCreated?.Invoke(context);
        if (response.Refresh is { } refresh)
        {
            context.Refresh?.Declare(refresh);
        }

        // A document replaced while it was still loading never fires load: whoever waits for it is told.
        _loading?.Done.TrySetResult(new NavigationResult(NavigationOutcome.Superseded, old.DocumentUrl, _loading.Status));
        _loading = null;

        // HTML "create and initialize a Document object": the initial about:blank gives its Window to a document of its own origin. The markup
        // a javascript: URL returns keeps the window too.
        bool sameWindow = pending.Request.Url.Scheme == "javascript" || (_initialBlank && OriginAccess.SameOrigin(old, context));

        // A document that is left for another in a new entry, or by going back or forward, may be kept to come back to.
        SessionHistoryEntry leaving = History.At(this, History.Index);
        bool keep = kind is NavigationKind.Push or NavigationKind.Traverse && MayKeep(old);

        // Unload the old document (HTML §7.4.? "unload a document"): pagehide, then unload, then its loop and timers end.
        _unloading = true;
        try
        {
            if (keep)
            {
                keep = Keep(old, leaving, context);
            }
            else
            {
                UnloadDocument(old);
            }
        }
        finally
        {
            _unloading = false;
        }

        bool fromInitialBlank = _initialBlank;
        _initialBlank = false;

        // The history step (HTML §7.4.6.2 "update the session history with the new entry").
        UrlRecord entryUrl = UrlParser.Parse(response.Url.AbsoluteUri, null) ?? throw new InvalidOperationException("The response URL is not a URL.");
        SessionHistoryEntry current = History.At(this, History.Index);
        if (old.ReferrerPolicy is "no-referrer" or "origin")
        {
            foreach (SessionHistoryEntry entry in History.Of(this))
            {
                entry.HidesUrl |= entry.DocumentId == old.DocumentId;
            }
        }

        Html.SerializedValue? apiState = pending.Request.NavigationState;
        string origin = context.OriginString;
        switch (kind)
        {
            case NavigationKind.Replace:
                History.Replace(this, History.Index, new SessionHistoryEntry(entryUrl, null, current.ScrollRestoration, context.DocumentId) { Origin = origin, NavigationState = apiState });
                break;
            case NavigationKind.Reload:
                History.Repopulate(current.DocumentId, context.DocumentId);
                var reloaded = new SessionHistoryEntry(entryUrl, current.State, current.ScrollRestoration, context.DocumentId) { Resource = current.Resource, Origin = origin, NavigationState = apiState };
                reloaded.Continue(current);
                History.Replace(this, History.Index, reloaded);
                break;
            case NavigationKind.Traverse:
                History.Index = Math.Min(pending.Target, History.Entries.Count - 1);
                SessionHistoryEntry target = History.At(this, History.Index);
                History.Repopulate(target.DocumentId, context.DocumentId);
                var returned = new SessionHistoryEntry(entryUrl, target.State, target.ScrollRestoration, context.DocumentId) { Resource = target.Resource, Origin = origin };
                returned.Continue(target);
                History.Replace(this, History.Index, returned);
                break;
            default:
                History.Push(this, new SessionHistoryEntry(entryUrl, null, ScrollRestoration.Auto, context.DocumentId) { Origin = origin, NavigationState = apiState });
                break;
        }

        context.ActivatedBy = (current, fromInitialBlank, kind switch
        {
            NavigationKind.Reload => Html.NavigationType.Reload,
            NavigationKind.Traverse => Html.NavigationType.Traverse,
            NavigationKind.Replace => Html.NavigationType.Replace,
            _ => Html.NavigationType.Push,
        }, History.At(this, History.Index));

        // A reload or traversal keeps what its entry had; a new or replaced entry takes this response's request.
        if (response.Resource is { } resource)
        {
            // A history entry outlives the document that started the navigation, which the policy it was checked against holds.
            History.At(this, History.Index).Resource = resource with { FormPolicy = null };
        }

        _active = context;
        Retarget(context, old, sameWindow);
        if (keep)
        {
            DocumentKept?.Invoke(old);
        }

        PruneKept();
        context.NoStore = response.Headers.Any(h => h.Key.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase) && h.Value.Contains("no-store", StringComparison.OrdinalIgnoreCase));

        _pending = null;
        pending.Status = response.Status;
        pending.Source = null;
        pending.Initiator = null;
        _loading = pending;
        bool failed = response.ErrorDocument;
        // This task belongs to the old document's loop: what the host and the init scripts run is the new document's.
        using IDisposable scope = context.MakeCurrent();
        DocumentActivated?.Invoke(context);
        context.ContentLoadedDispatched = () =>
        {
            context.ScrollToFragment();
            DocumentContentLoaded?.Invoke(context);
        };

        // The load (HTML §13.2.? "the end"): the parser's own steps fire DOMContentLoaded and load; pageshow follows load (§7.4.? "completely finish loading").
        context.LoadEventDispatched = () =>
        {
            context.LoadEventDispatched = null;
            if (ReferenceEquals(_loading, pending))
            {
                _loading = null;
            }

            context.PageShowing = true;
            FireElementLoad();
            StopDelaying();
            var shown = new PageTransitionEvent("pageshow", new PageTransitionEventInit { Persisted = false });
            context.WindowObject.DispatchEventReportingErrors(shown, context.Loop);
            DocumentLoaded?.Invoke(context);
            pending.Done.TrySetResult(new NavigationResult(failed ? NavigationOutcome.Failed : NavigationOutcome.Completed, context.DocumentUrl, response.Status));
        };
        RunInitScripts(context);

        DocumentParser loader = context.Parser!;
        if (parser is null)
        {
            loader.AttachParsed();
        }
        else
        {
            loader.Attach(parser);
            loader.Feed(markup);
            loader.End();
        }
    }

    // HTML "unload a document" and, for its frames, "destroy": pagehide (persisted false), visibility hidden, unload, then it is discarded.
    private void UnloadDocument(ScriptingContext old)
    {
        Html.Fullscreen.Unloading(old);
        // A stopped engine runs no handler and takes no event: the document and its frames are discarded without them.
        if (!old.Engine.IsTerminated)
        {
            Window window = old.WindowObject;
            old.DialogsBlocked++;
            if (old.PageShowing)
            {
                old.PageShowing = false;
                window.DispatchEventReportingErrors(new PageTransitionEvent("pagehide", new PageTransitionEventInit { Persisted = false }), old.Loop);
                old.HideDocument();
            }

            window.DispatchEventReportingErrors(new Dom.Event("unload"), old.Loop);
        }

        DestroyChildren();
        old.Discard();
    }
}
