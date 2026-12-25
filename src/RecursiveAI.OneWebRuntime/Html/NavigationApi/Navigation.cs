using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>What became of a navigation the <c>navigate</c> event was fired for.</summary>
internal enum NavigateDecision
{
    /// <summary>Carry it out.</summary>
    Proceed,

    /// <summary>A listener canceled it, or started another one.</summary>
    Canceled,

    /// <summary>A listener intercepted it: the event commits it, now or after its precommit handlers.</summary>
    Intercepted,
}

/// <summary>A navigation as the <c>navigate</c> event describes it (HTML "fire a push/replace/reload navigate event").</summary>
internal sealed record NavigateInfo(NavigationType Type, UrlRecord Url)
{
    internal bool SameDocument { get; init; }

    internal bool UserInitiated { get; init; }

    internal Element? SourceElement { get; init; }

    internal Fetch.FormData? FormData { get; init; }

    /// <summary>The navigation API state the destination has; null is undefined.</summary>
    internal SerializedValue? State { get; init; }

    /// <summary>The <c>history.state</c> a same-document push or replace brings, else null.</summary>
    internal SerializedValue? ClassicState { get; init; }

    /// <summary>The entry a traversal goes to.</summary>
    internal SessionHistoryEntry? Destination { get; init; }

    internal string? DownloadRequest { get; init; }

    /// <summary>Whether a traversal may be canceled; other navigations always may.</summary>
    internal bool CancelableTraversal { get; init; }

    /// <summary>Carries out an intercepted traversal.</summary>
    internal Action? Traverse { get; init; }
}

public partial class Navigation
{
    // A listener that navigates from the event it was called for would otherwise recurse until the stack ends.
    private const int MaxNestedEvents = 16;

    private readonly ScriptingContext? _context;

    // NavigationHistoryEntry objects by their id, and the list as it was last made: what is missing from the next one is disposed.
    private readonly Dictionary<string, NavigationHistoryEntry> _objects = new(StringComparer.Ordinal);
    private List<NavigationHistoryEntry> _entries = [];
    private NavigationHistoryEntry? _current;

    private NavigateEvent? _ongoing;
    private Tracker? _tracker;
    private readonly Dictionary<string, Tracker> _upcoming = new(StringComparer.Ordinal);

    // The navigate() or reload() call under way, until its navigate event takes it.
    private Tracker? _calling;
    private NavigationTransition? _transition;
    private NavigationActivation? _activation;
    private int _firing;

    internal Navigation(ScriptingContext context)
        : this()
    {
        _context = context;
        Refresh();
    }

    private ScriptingContext Doc => _context ?? throw new InvalidOperationException("This Navigation has no document.");

    // HTML "fully active".
    internal bool FullyActive =>
        !Doc.IsDiscarded && Doc.DocumentObject is { } document && (Doc.Navigable is null || Fullscreen.IsFullyActive(document));

    // HTML "has entries and events disabled".
    private bool Disabled => !FullyActive || Doc.Navigable?.ShowsInitialBlank(Doc) == true || Doc.OriginString == "null";

    public virtual partial IReadOnlyList<NavigationHistoryEntry> Entries()
    {
        Refresh();
        return _entries.ToArray();
    }

    public virtual partial NavigationHistoryEntry? CurrentEntry
    {
        get
        {
            Refresh();
            return _current;
        }
    }

    public virtual partial NavigationTransition? Transition => _transition;

    public virtual partial NavigationActivation? Activation
    {
        get
        {
            if (_activation is not null || Disabled)
            {
                return _activation;
            }

            Refresh();
            if (_current is null)
            {
                return null;
            }

            // A document the host made itself was not navigated to: it is there as a first push would have left it.
            if (Doc.ActivatedBy is not { } by)
            {
                return _activation = new NavigationActivation(null, _current, NavigationType.Push);
            }

            NavigationHistoryEntry? from = null;
            if (by.Previous is { } previous && !by.FromInitialBlank && previous.Origin != "null" && previous.Origin == Doc.OriginString)
            {
                from = _objects.GetValueOrDefault(previous.Id);
                if (from is null && by.Type is NavigationType.Replace or NavigationType.Reload)
                {
                    from = new NavigationHistoryEntry(this, previous);
                }
            }

            return _activation = new NavigationActivation(from, ObjectFor(by.Current), by.Type);
        }
    }

    public virtual partial bool CanGoBack => IndexOf(CurrentEntry) > 0;

    public virtual partial bool CanGoForward => IndexOf(CurrentEntry) is var i && i >= 0 && i < _entries.Count - 1;

    internal long IndexOf(NavigationHistoryEntry? entry)
    {
        Refresh();
        return entry is null ? -1 : _entries.IndexOf(entry);
    }

    private NavigationHistoryEntry ObjectFor(SessionHistoryEntry entry)
    {
        if (!_objects.TryGetValue(entry.Id, out NavigationHistoryEntry? made))
        {
            _objects[entry.Id] = made = new NavigationHistoryEntry(this, entry);
        }

        made.Entry = entry;
        return made;
    }

    private void Refresh()
    {
        if (Disabled)
        {
            _entries = [];
            _current = null;
            return;
        }

        List<SessionHistoryEntry> entries = Doc.SessionHistory.NavigationEntries(out SessionHistoryEntry current);
        _entries = entries.ConvertAll(ObjectFor);
        _current = ObjectFor(current);
    }

    // ---- methods ------------------------------------------------------------------------------------------------------------

    public virtual partial void UpdateCurrentEntry(NavigationUpdateCurrentEntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        NavigationHistoryEntry current = CurrentEntry ?? throw WebErrors.Dom("The document has no current entry.", "InvalidStateError");
        current.Entry.NavigationState = Serialize(options.State ?? JsValue.Null);
        Dispatch(new NavigationCurrentEntryChangeEvent(null, current));
    }

    public virtual partial NavigationResult Navigate(string url, NavigationNavigateOptions? options)
    {
        ArgumentNullException.ThrowIfNull(url);
        UrlRecord? parsed = UrlParser.Parse(url, UrlParser.Parse(Doc.DocumentObject?.BaseUrl ?? Doc.DocumentUrl.AbsoluteUri, null), Doc.DocumentObject?.UrlEncoding);
        if (parsed is null)
        {
            return Failed(new DomException("The URL '" + url + "' is not valid.", "SyntaxError"));
        }

        NavigationHistoryBehavior behavior = options?.History ?? NavigationHistoryBehavior.Auto;
        if (parsed.Scheme == "javascript")
        {
            return Failed(new DomException("navigate() does not take javascript: URLs.", "NotSupportedError"));
        }

        if (behavior == NavigationHistoryBehavior.Push && Doc.Navigable?.ShowsInitialBlank(Doc) == true)
        {
            return Failed(new DomException("The initial about:blank document can only be replaced.", "NotSupportedError"));
        }

        SerializedValue? state;
        try
        {
            state = options?.State is { } value ? Serialize(value) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Failed(e);
        }

        if (Unavailable() is { } unavailable)
        {
            return Failed(unavailable);
        }

        Tracker tracker = NewTracker(null, options?.Info, state);
        _calling = tracker;
        try
        {
            Doc.SessionHistory.Navigate(parsed, behavior == NavigationHistoryBehavior.Replace, push: behavior == NavigationHistoryBehavior.Push);
        }
        finally
        {
            _calling = null;
        }

        return ResultOf(tracker);
    }

    public virtual partial NavigationResult Reload(NavigationReloadOptions? options)
    {
        SerializedValue? state;
        try
        {
            state = options?.State is { } value ? Serialize(value) : CurrentEntry?.Entry.NavigationState;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Failed(e);
        }

        if (Unavailable() is { } unavailable)
        {
            return Failed(unavailable);
        }

        Tracker tracker = NewTracker(null, options?.Info, state);
        _calling = tracker;
        try
        {
            Doc.RequestNavigation(new Host.NavigationRequest(SessionHistory.AsUri(Doc.SessionHistory.Url), Host.NavigationKind.Reload));
        }
        finally
        {
            _calling = null;
        }

        return ResultOf(tracker);
    }

    public virtual partial NavigationResult TraverseTo(string key, NavigationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(key);
        Refresh();
        if (_current is null || !_entries.Exists(e => e.Entry.Key == key))
        {
            return Failed(new DomException("No entry has the key '" + key + "'.", "InvalidStateError"));
        }

        return TraverseToKey(key, options?.Info);
    }

    public virtual partial NavigationResult Back(NavigationOptions? options) => Step(-1, options);

    public virtual partial NavigationResult Forward(NavigationOptions? options) => Step(1, options);

    private NavigationResult Step(int delta, NavigationOptions? options)
    {
        Refresh();
        int target = _current is null ? -1 : _entries.IndexOf(_current) + delta;
        if (_current is null || target < 0 || target >= _entries.Count)
        {
            return Failed(new DomException(delta < 0 ? "There is nothing to go back to." : "There is nothing to go forward to.", "InvalidStateError"));
        }

        return TraverseToKey(_entries[target].Entry.Key, options?.Info);
    }

    // HTML "perform a navigation API traversal".
    private NavigationResult TraverseToKey(string key, object? info)
    {
        if (Unavailable() is { } unavailable)
        {
            return Failed(unavailable);
        }

        if (_current is { } current && current.Entry.Key == key)
        {
            var committed = new TaskCompletionSource<NavigationHistoryEntry>(ImmediatePromiseState.Instance);
            var finished = new TaskCompletionSource<NavigationHistoryEntry>(ImmediatePromiseState.Instance);
            committed.SetResult(current);
            finished.SetResult(current);
            return new NavigationResult { Committed = committed.Task, Finished = finished.Task };
        }

        if (_upcoming.TryGetValue(key, out Tracker? under))
        {
            return ResultOf(under);
        }

        Tracker tracker = NewTracker(key, info, null);
        tracker.Pending = false;
        _upcoming[key] = tracker;
        Doc.Loop.QueueTask(TaskSource.HistoryTraversal, () =>
        {
            if (!Doc.SessionHistory.TraverseToKey(key, Ended))
            {
                Ended(new DomException("The entry is no longer in the history.", "AbortError"));
            }
        });
        return ResultOf(tracker);

        void Ended(DomException error)
        {
            if (!tracker.Finished.Task.IsCompleted)
            {
                Reject(tracker, ScriptError(error));
            }
        }
    }

    private DomException? Unavailable() =>
        !FullyActive || Doc.Navigable?.IsUnloading == true ? new DomException("The document cannot navigate now.", "InvalidStateError") : null;

    // HTML, the navigation API's state: StructuredSerializeForStorage, as for history.state.
    private SerializedValue Serialize(object? value) => new StructuredSerializer(Doc.Messaging.CloneHost(null), null) { ForStorage = true }.Serialize(value);

    internal object? Deserialize(SerializedValue? value)
    {
        if (value is null || _context is null)
        {
            return UndefinedValue.Instance;
        }

        try
        {
            return StructuredClone.Deserialize(value, _context.Messaging.CloneHost(null));
        }
        catch (Exception e) when (e is DomException or InvalidOperationException)
        {
            return UndefinedValue.Instance;
        }
    }

    // ---- promises -----------------------------------------------------------------------------------------------------------

    private sealed class Tracker(string? key, object? info, SerializedValue? state)
    {
        internal string? Key { get; } = key;

        internal object? Info { get; set; } = info;

        internal SerializedValue? State { get; set; } = state;

        internal NavigationHistoryEntry? CommittedTo { get; set; }

        internal TaskCompletionSource<NavigationHistoryEntry> Committed { get; } = new(ImmediatePromiseState.Instance);

        internal TaskCompletionSource<NavigationHistoryEntry> Finished { get; } = new(ImmediatePromiseState.Instance);

        internal bool Pending { get; set; }
    }

    private Tracker NewTracker(string? key, object? info, SerializedValue? state)
    {
        var tracker = new Tracker(key, info, state) { Pending = !Disabled };
        MarkHandled(tracker.Finished.Task, static task => task);
        return tracker;
    }

    // A rejection nobody listens for is no unhandled rejection: the script promise is made now and given a reaction.
    private void MarkHandled<T>(T task, Func<T, Task> asTask)
        where T : Task
    {
        _ = asTask(task).ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        JsRealm realm = Doc.Realm.Js;
        JsValue promise = task is Task<NavigationHistoryEntry> entry
            ? Out.Promise(Doc.Realm, entry, static (WebRealm r, NavigationHistoryEntry x) => Out.Platform(r, x))
            : Out.Promise(Doc.Realm, asTask(task));
        realm.AsPromise(promise)?.OnSettled(static (_, _) => { });
    }

    private NavigationResult ResultOf(Tracker tracker) => tracker.Pending
        ? Failed(new DomException("The navigation was aborted.", "AbortError"))
        : new NavigationResult { Committed = tracker.Committed.Task, Finished = tracker.Finished.Task };

    private NavigationResult Failed(Exception exception)
    {
        // Both promises reject with the same value.
        var error = new JsRejectedException(ScriptError(exception), exception.Message);
        var committed = new TaskCompletionSource<NavigationHistoryEntry>(ImmediatePromiseState.Instance);
        var finished = new TaskCompletionSource<NavigationHistoryEntry>(ImmediatePromiseState.Instance);
        committed.SetException(error);
        finished.SetException(error);
        return new NavigationResult { Committed = committed.Task, Finished = finished.Task };
    }

    private void CleanUp(Tracker tracker)
    {
        if (ReferenceEquals(_tracker, tracker))
        {
            _tracker = null;
        }
        else if (tracker.Key is { } key && _upcoming.GetValueOrDefault(key) == tracker)
        {
            _upcoming.Remove(key);
        }
    }

    private void Reject(Tracker tracker, JsValue reason)
    {
        var error = new JsRejectedException(reason, "The navigation was aborted or failed.");
        tracker.Committed.TrySetException(error);
        tracker.Finished.TrySetException(error);
        CleanUp(tracker);
    }

    private JsValue ScriptError(Exception exception) =>
        exception is DomException && ErrorMap.Map(Doc.Realm, exception) is { } mapped
            ? mapped.Value
            : TaskPromiseBridge.ToScriptError(Doc.Realm.Js, exception);

    private void Dispatch(Event e) => this.DispatchEventReportingErrors(e, Doc.Loop);

    internal long DocumentId => Doc.DocumentId;

    internal bool CanRewrite(UrlRecord url) => Doc.SessionHistory.CanHaveUrlRewritten(url);

    // NavigationPrecommitController.redirect() with a state.
    internal void SetState(NavigationDestination destination, object state)
    {
        destination.SerializedState = Serialize(state);
        if (_tracker is { } tracker)
        {
            tracker.State = destination.SerializedState;
        }
    }

    // ---- the navigate event -------------------------------------------------------------------------------------------------

    // HTML "inner navigate event firing algorithm".
    internal NavigateDecision FireNavigate(NavigateInfo info)
    {
        if (_firing >= MaxNestedEvents)
        {
            return NavigateDecision.Canceled;
        }

        Tracker? tracker = null;
        if (info.Destination is null)
        {
            tracker = _calling;
            _calling = null;
        }

        AbortAll();
        if (Disabled)
        {
            if (tracker is not null)
            {
                tracker.Pending = false;
            }

            return FullyActive ? NavigateDecision.Proceed : NavigateDecision.Canceled;
        }

        Refresh();
        NavigationHistoryEntry? entry = null;
        SerializedValue? state = info.State ?? tracker?.State;
        if (info.Destination is { } to)
        {
            entry = _entries.Find(e => e.Entry.Id == to.Id);
            state = entry is null ? null : to.NavigationState;
            if (entry is not null && _upcoming.Remove(to.Key, out Tracker? upcoming))
            {
                tracker = upcoming;
            }
        }

        _tracker = tracker;
        if (tracker is not null)
        {
            tracker.Pending = false;
        }

        UrlRecord current = Doc.SessionHistory.Url;
        bool canIntercept = Doc.SessionHistory.CanHaveUrlRewritten(info.Url) && (info.SameDocument || info.Type != NavigationType.Traverse);
        bool hashChange = info.ClassicState is null && info.SameDocument && info.Url.Fragment != current.Fragment
            && info.Url.Serialize(excludeFragment: true) == current.Serialize(excludeFragment: true);
        var abort = new AbortController();
        var e = new NavigateEvent(this, info, new NavigationDestination(this, info.Url.Serialize(), entry, state, info.SameDocument), abort, tracker?.Info, hashChange, canIntercept);
        e.Initialize("navigate", info.Type != NavigationType.Traverse || info.CancelableTraversal);
        _ongoing = e;
        e.FocusedAtStart = Doc.DocumentObject!.ActiveElement;
        bool proceed;
        _firing++;
        try
        {
            e.Dispatching = true;
            proceed = this.DispatchEventReportingErrors(e, Doc.Loop);
        }
        finally
        {
            e.Dispatching = false;
            _firing--;
        }

        if (!proceed)
        {
            if (!abort.Signal.Aborted)
            {
                AbortOngoing();
            }

            return NavigateDecision.Canceled;
        }

        if (abort.Signal.Aborted)
        {
            return NavigateDecision.Canceled;
        }

        if (e.State == InterceptionState.None)
        {
            return NavigateDecision.Proceed;
        }

        var transition = new NavigationTransition(e.NavigationType, _current!, e.Destination);
        _transition = transition;
        MarkHandled(transition.Committed, static task => task);
        MarkHandled(transition.Finished, static task => task);
        if (e.PrecommitHandlers.Count == 0)
        {
            Commit(e, tracker);
        }
        else
        {
            var controller = new NavigationPrecommitController(e);
            var running = new List<Task>(e.PrecommitHandlers.Count);
            foreach (NavigationPrecommitHandler handler in e.PrecommitHandlers)
            {
                running.Add(Invoke(() => handler(controller)));
            }

            WhenAll(running, () => Commit(e, tracker), failure => ProcessFailure(e, failure));
        }

        return NavigateDecision.Intercepted;
    }

    // HTML "commit a navigate event"; there is something to do only for an intercepted one.
    private void Commit(NavigateEvent e, Tracker? tracker)
    {
        if (!FullyActive || e.Signal.Aborted)
        {
            return;
        }

        // Handlers of the events fired here run their microtasks only after all of them ("prepare to run script").
        using IDisposable scope = Doc.EnterCallbackScope();
        e.State = InterceptionState.Committed;
        SessionHistory history = Doc.SessionHistory;
        switch (e.NavigationType)
        {
            case NavigationType.Push:
            case NavigationType.Replace:
                history.UpdateUrl(e.Url, e.ClassicState, e.NavigationType == NavigationType.Replace);
                break;
            case NavigationType.Reload:
                Updated(NavigationType.Reload);
                break;
            default:
                // HTML "resume applying the traverse history step": queued on the traversal queue.
                if (e.TraverseAction is { } traverse)
                {
                    Doc.Loop.QueueTask(TaskSource.HistoryTraversal, traverse);
                }

                break;
        }

        _transition?.CommittedSource.TrySetResult();
    }

    // The state a navigate() call under way brings to its own navigation, which nothing is carried over to.
    internal bool TryCalledState(out SerializedValue? state)
    {
        state = _calling?.State;
        return _calling is not null;
    }

    internal bool HasOngoing => _ongoing is not null;

    internal bool Intercepting => _ongoing is { State: InterceptionState.Committed };

    // HTML "update the navigation API entries for a same-document navigation".
    internal void Updated(NavigationType type)
    {
        if (Disabled)
        {
            return;
        }

        NavigationHistoryEntry? old = _current;
        List<NavigationHistoryEntry> before = _entries;
        Refresh();
        var disposed = new List<NavigationHistoryEntry>();
        var kept = new HashSet<NavigationHistoryEntry>(_entries);
        foreach (NavigationHistoryEntry entry in before)
        {
            if (!kept.Contains(entry))
            {
                disposed.Add(entry);
                if (_objects.GetValueOrDefault(entry.Entry.Id) == entry)
                {
                    _objects.Remove(entry.Entry.Id);
                }
            }
        }

        Tracker? tracker = _tracker;
        if (tracker is not null && _current is { } committed)
        {
            tracker.CommittedTo = committed;
            if (tracker.State is { } state)
            {
                committed.Entry.NavigationState = state;
            }

            tracker.Committed.TrySetResult(committed);
        }

        NavigateEvent? ongoing = _ongoing;
        using IDisposable scope = Doc.EnterCallbackScope();
        if (old is not null)
        {
            Dispatch(new NavigationCurrentEntryChangeEvent(type, old));
        }

        foreach (NavigationHistoryEntry entry in disposed)
        {
            entry.DispatchEventReportingErrors(new Event("dispose").Trust(), Doc.Loop);
        }

        if (ongoing is not null && ongoing == _ongoing && ongoing.State != InterceptionState.Intercepted)
        {
            RunHandlers(ongoing, tracker);
        }
    }

    // A document shown again: the navigation that took it away is over, without events, and its promises stay pending (as in Chrome).
    internal void ForgetNavigations()
    {
        _ongoing = null;
        _tracker = null;
        _upcoming.Clear();
    }

    // The entry list as script last could have seen it.
    internal IReadOnlyList<NavigationHistoryEntry> KnownEntries => _entries;

    // HTML "update the navigation API entries for reactivation", and the activation a traversal back to a kept document gives it.
    internal List<NavigationHistoryEntry> Reactivate(IReadOnlyList<NavigationHistoryEntry> before, SessionHistoryEntry leaving)
    {
        Refresh();
        var kept = new HashSet<NavigationHistoryEntry>(_entries);
        var gone = new List<NavigationHistoryEntry>();
        foreach (NavigationHistoryEntry entry in before)
        {
            // One that Updated() already disposed of is not in the objects any more.
            if (!kept.Contains(entry) && _objects.GetValueOrDefault(entry.Entry.Id) == entry)
            {
                gone.Add(entry);
                _objects.Remove(entry.Entry.Id);
            }
        }

        if (_activation is not null && _current is { } current)
        {
            NavigationHistoryEntry? from = leaving.Origin != "null" && leaving.Origin == Doc.OriginString ? _objects.GetValueOrDefault(leaving.Id) : null;
            _activation.Update(from, current, NavigationType.Traverse);
        }

        return gone;
    }

    internal void Dispose(List<NavigationHistoryEntry> gone)
    {
        using IDisposable scope = Doc.EnterCallbackScope();
        foreach (NavigationHistoryEntry entry in gone)
        {
            entry.DispatchEventReportingErrors(new Event("dispose").Trust(), Doc.Loop);
        }
    }

    // HTML "navigate event intercept commit handler steps".
    private void RunHandlers(NavigateEvent e, Tracker? tracker)
    {
        var running = new List<Task>(e.Handlers.Count);
        foreach (NavigationInterceptHandler handler in e.Handlers.ToArray())
        {
            running.Add(Invoke(handler.Invoke));
        }

        WhenAll(
            running,
            () =>
            {
                if (!FullyActive || e.Signal.Aborted || _ongoing != e)
                {
                    return;
                }

                _ongoing = null;
                Finish(e, fulfilled: true);
                if (tracker?.CommittedTo is { } committed)
                {
                    tracker.Finished.TrySetResult(committed);
                    CleanUp(tracker);
                }

                NavigationTransition? transition = _transition;
                Dispatch(new Event("navigatesuccess").Trust());
                if (transition is not null && _transition == transition)
                {
                    transition.FinishedSource.TrySetResult();
                    _transition = null;
                }
            },
            failure => ProcessFailure(e, failure));
    }

    private static Task Invoke(Func<Task> handler)
    {
        try
        {
            return handler() ?? Task.CompletedTask;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Task.FromException(e);
        }
    }

    // Web IDL "wait for all": the steps run as a microtask once every promise settled, or at the first rejection.
    private void WhenAll(List<Task> tasks, Action success, Action<Exception> failure)
    {
        int left = tasks.Count;
        bool failed = false;
        if (left == 0)
        {
            Doc.Loop.Microtasks.Enqueue(success);
            return;
        }

        foreach (Task task in tasks)
        {
            if (task.IsCompleted)
            {
                Doc.Loop.Microtasks.Enqueue(() => Settled(task));
                continue;
            }

            _ = task.ContinueWith(
                t =>
                {
                    // A script promise settles inside its reaction job; a C# task may end on any thread.
                    if (SynchronizationContext.Current == Doc.Loop.Context)
                    {
                        Settled(t);
                    }
                    else
                    {
                        Doc.Loop.Context.Post(_ => Settled(t), null);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        void Settled(Task task)
        {
            if (failed)
            {
                _ = task.Exception;
            }
            else if (task.Exception is { } error)
            {
                failed = true;
                failure(error.InnerException ?? error);
            }
            else if (task.IsCanceled)
            {
                failed = true;
                failure(new OperationCanceledException());
            }
            else if (--left == 0)
            {
                success();
            }
        }
    }

    // HTML "process navigate event handler failure".
    private void ProcessFailure(NavigateEvent e, Exception failure)
    {
        if (!FullyActive || e.Signal.Aborted || _ongoing != e)
        {
            return;
        }

        if (e.State != InterceptionState.Intercepted)
        {
            Finish(e, fulfilled: false);
        }

        // The exception knows where it was thrown, which the event is to tell.
        Abort(e, ScriptError(failure), ErrorReport.FromException(failure));
    }

    // HTML "inform the navigation API about aborting navigation".
    internal void AbortAll()
    {
        for (int i = 0; _ongoing is not null && i < MaxNestedEvents; i++)
        {
            AbortOngoing();
        }
    }

    private void AbortOngoing()
    {
        if (_ongoing is not { } e)
        {
            return;
        }

        if (e.Dispatching)
        {
            e.PreventDefault();
        }

        Abort(e, ScriptError(new DomException("The navigation was aborted.", "AbortError")));
    }

    // HTML "abort a NavigateEvent".
    private void Abort(NavigateEvent e, JsValue reason, ErrorReport? thrown = null)
    {
        _ongoing = null;
        Tracker? tracker = _tracker;
        NavigationTransition? transition = _transition;
        e.Controller!.Abort(reason);
        ErrorReport report = thrown ?? ErrorReport.FromValue(Doc.Realm.Js, reason);
        if (tracker is not null)
        {
            Reject(tracker, reason);
        }

        Dispatch(new ErrorEvent("navigateerror", new ErrorEventInit
        {
            Message = report.Message,
            Filename = report.Source.Length > 0 ? report.Source : Doc.DocumentUrl.AbsoluteUri,
            Lineno = (uint)Math.Max(0, report.Line),
            Colno = (uint)Math.Max(0, report.Column),
            Error = reason,
        }).Trust());
        if (transition is not null)
        {
            if (_transition == transition)
            {
                _transition = null;
            }

            var error = new JsRejectedException(reason, "The navigation was aborted or failed.");
            transition.CommittedSource.TrySetException(error);
            transition.FinishedSource.TrySetException(error);
        }
    }

    // HTML "inform the navigation API about child navigable destruction".
    internal void Destroyed()
    {
        AbortAll();
        foreach (Tracker tracker in new List<Tracker>(_upcoming.Values))
        {
            Reject(tracker, ScriptError(new DomException("The frame was removed.", "AbortError")));
        }
    }

    // HTML "finish a NavigateEvent".
    private void Finish(NavigateEvent e, bool fulfilled)
    {
        if (e.State == InterceptionState.Intercepted)
        {
            e.State = InterceptionState.Finished;
            return;
        }

        if (e.State is InterceptionState.None or InterceptionState.Finished)
        {
            return;
        }

        ResetFocus(e);
        if (fulfilled && e.State == InterceptionState.Committed && e.ScrollBehavior != NavigationScrollBehavior.Manual)
        {
            ProcessScroll(e);
        }

        e.State = InterceptionState.Finished;
    }

    // HTML "potentially reset the focus": not when the page moved it itself during the navigation.
    private void ResetFocus(NavigateEvent e)
    {
        if (e.FocusReset == NavigationFocusReset.Manual || Doc.DocumentObject is not { } document || document.ActiveElement != e.FocusedAtStart)
        {
            return;
        }

        NodeList autofocus = document.QuerySelectorAll("[autofocus]");
        for (uint i = 0; i < autofocus.Length; i++)
        {
            if (autofocus.Item(i) is HTMLElement target)
            {
                target.Focus(null);
                if (document.ActiveElement == target)
                {
                    return;
                }
            }
        }

        if (document.ActiveElement is HTMLElement focused && focused != document.Body)
        {
            focused.Blur();
        }
    }

    // HTML "process scroll behavior". No scroll position is kept per entry, so a traversal scrolls as a new navigation does.
    internal void ProcessScroll(NavigateEvent e)
    {
        e.State = InterceptionState.Scrolled;
        if (!Doc.ScrollToFragment())
        {
            Doc.Dom?.Services.ScrollViewport(null, 0);
        }
    }
}
