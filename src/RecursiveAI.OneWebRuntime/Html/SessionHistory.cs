using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>One entry of the document's session history (HTML §7.4.1 "session history entry"): its URL, the serialized state of the History API and the scroll restoration mode.</summary>
internal sealed class SessionHistoryEntry(UrlRecord url, SerializedValue? state, ScrollRestoration scrollRestoration, long documentId = 0)
{
    /// <summary>The document this entry belongs to (HTML "session history entry" document): entries with the same id are traversed without loading anything.</summary>
    internal long DocumentId { get; set; } = documentId;

    /// <summary>The navigable whose entry this is.</summary>
    internal global::RecursiveAI.OneWebRuntime.Navigation.Navigable? Owner { get; set; }

    /// <summary>The request that has to be made again to load this entry, or null when a GET of the URL is enough.</summary>
    internal NavigationRequest? Resource { get; set; }

    internal UrlRecord Url { get; } = url;

    /// <summary>The classic history API state, serialized (StructuredSerializeForStorage).</summary>
    internal SerializedValue? State { get; } = state;

    internal ScrollRestoration ScrollRestoration { get; set; } = scrollRestoration;

    // What the navigation API shows of the entry (HTML: navigation API key, ID and state), and its document state's origin.
    private string? _key;
    private string? _id;

    internal string Key
    {
        get => _key ??= Guid.NewGuid().ToString("D");
        set => _key = value;
    }

    internal string Id
    {
        get => _id ??= Guid.NewGuid().ToString("D");
        set => _id = value;
    }

    /// <summary>Null is undefined.</summary>
    internal SerializedValue? NavigationState { get; set; }

    internal string Origin { get; init; } = "null";

    // The document asked for no referrer to be shown, so its address is not given to the documents after it.
    internal bool HidesUrl { get; set; }

    internal bool SameOriginAs(SessionHistoryEntry other) => Origin != "null" && Origin == other.Origin;

    // The same entry, its document loaded again or its URL changed.
    internal void Continue(SessionHistoryEntry old)
    {
        if (SameOriginAs(old))
        {
            Key = old.Key;
            Id = old.Id;
            NavigationState ??= old.NavigationState;
        }
    }
}

/// <summary>
/// The session history of a top-level traversable (HTML §7.4.1 "session history"): the entries of every document it has shown, in order, and the
/// index of the active one. A document that is not in a <see cref="global::RecursiveAI.OneWebRuntime.Navigation.Navigable"/> has one of its own with only its entries.
/// </summary>
internal sealed class TraversableHistory
{
    /// <summary>Forgets every entry but the active one, and what it takes to request it again: a closed window keeps nothing.</summary>
    internal void KeepOnlyCurrent()
    {
        SessionHistoryEntry current = Entries[Index];
        current.Resource = null;
        Entries.Clear();
        Entries.Add(current);
        Index = 0;
    }

    // The steps of the traversable (HTML §7.4.1): at each, one navigable's entry changed.
    internal List<SessionHistoryEntry> Entries { get; } = [];

    internal int Index { get; set; }

    // What a navigable showed before its first step: a frame's first document is not one.
    private readonly Dictionary<object, SessionHistoryEntry> _initial = [];

    // Browsers keep at most this many, so a page that pushes forever stays bounded.
    private const int Limit = 50;

    private static readonly object Alone = new();

    internal void SetInitial(global::RecursiveAI.OneWebRuntime.Navigation.Navigable? owner, SessionHistoryEntry entry)
    {
        entry.Owner = owner;
        _initial[(object?)owner ?? Alone] = entry;
    }

    private int IndexAt(global::RecursiveAI.OneWebRuntime.Navigation.Navigable? owner, int step)
    {
        for (int i = step; i >= 0; i--)
        {
            if (ReferenceEquals(Entries[i].Owner, owner))
            {
                return i;
            }
        }

        return -1;
    }

    // One navigable's entries in order, each once.
    internal IEnumerable<SessionHistoryEntry> Of(global::RecursiveAI.OneWebRuntime.Navigation.Navigable? owner)
    {
        if (IndexAt(owner, 0) < 0 && _initial.TryGetValue((object?)owner ?? Alone, out SessionHistoryEntry? first))
        {
            yield return first;
        }

        foreach (SessionHistoryEntry entry in Entries)
        {
            if (ReferenceEquals(entry.Owner, owner))
            {
                yield return entry;
            }
        }
    }

    /// <summary>The entry <paramref name="owner"/> is at when the traversable is at <paramref name="step"/>.</summary>
    internal SessionHistoryEntry At(global::RecursiveAI.OneWebRuntime.Navigation.Navigable? owner, int step) =>
        IndexAt(owner, step) is var i && i >= 0 ? Entries[i] : _initial[(object?)owner ?? Alone];

    /// <summary>Puts <paramref name="entry"/> in place of the one <paramref name="owner"/> is at.</summary>
    internal void Replace(global::RecursiveAI.OneWebRuntime.Navigation.Navigable? owner, int step, SessionHistoryEntry entry)
    {
        entry.Owner = owner;
        int i = IndexAt(owner, step);
        SessionHistoryEntry? old = i >= 0 ? Entries[i] : _initial.GetValueOrDefault((object?)owner ?? Alone);
        if (old is not null && entry.SameOriginAs(old))
        {
            entry.Key = old.Key;
        }

        if (i >= 0)
        {
            Entries[i] = entry;
        }
        else
        {
            _initial[(object?)owner ?? Alone] = entry;
        }
    }

    // A push drops the forward entries, then adds this one.
    internal void Push(global::RecursiveAI.OneWebRuntime.Navigation.Navigable? owner, SessionHistoryEntry entry)
    {
        entry.Owner = owner;
        Entries.RemoveRange(Index + 1, Entries.Count - Index - 1);
        Entries.Add(entry);
        if (Entries.Count > Limit)
        {
            _initial[(object?)Entries[0].Owner ?? Alone] = Entries[0];
            Entries.RemoveAt(0);
        }

        Index = Entries.Count - 1;
    }

    // Entries that shared a document share the one that was loaded for any of them again (HTML: they share a document state).
    internal void Repopulate(long from, long to)
    {
        foreach (SessionHistoryEntry entry in Entries)
        {
            if (entry.DocumentId == from)
            {
                entry.DocumentId = to;
            }
        }

        foreach (SessionHistoryEntry entry in _initial.Values)
        {
            if (entry.DocumentId == from)
            {
                entry.DocumentId = to;
            }
        }
    }

    /// <summary>Takes a removed frame's entries out of the history.</summary>
    internal void Remove(global::RecursiveAI.OneWebRuntime.Navigation.Navigable owner)
    {
        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(Entries[i].Owner, owner))
            {
                Entries.RemoveAt(i);
                if (i <= Index)
                {
                    Index--;
                }
            }
        }

        _initial.Remove(owner);
    }
}

internal sealed class SessionHistory
{
    private readonly ScriptingContext _context;
    private readonly TraversableHistory _history;
    private object? _stateValue;

    private readonly global::RecursiveAI.OneWebRuntime.Navigation.Navigable? _owner;

    private int _index
    {
        get => _history.Index;
        set => _history.Index = value;
    }

    internal SessionHistory(ScriptingContext context, Uri documentUrl)
    {
        _context = context;
        _history = new TraversableHistory();
        UrlRecord url = UrlParser.Parse(documentUrl.AbsoluteUri, null) ?? throw new ArgumentException("The document URL is not a valid URL.", nameof(documentUrl));
        _history.Entries.Add(new SessionHistoryEntry(url, null, ScrollRestoration.Auto, context.DocumentId) { Origin = context.OriginString });
    }

    /// <summary>The history of a document shown by a navigable: the traversable's list, whose active entry already belongs to this document.</summary>
    internal SessionHistory(ScriptingContext context, TraversableHistory shared)
    {
        _context = context;
        _history = shared;
        _owner = context.Navigable;
        RestoreState(Active);
    }

    /// <summary>The traversable's history, for the navigable that owns it.</summary>
    internal TraversableHistory Traversable => _history;

    /// <summary>The document's URL (HTML "document's URL").</summary>
    internal UrlRecord Url => Active.Url;

    internal int Length => _history.Entries.Count;

    internal SessionHistoryEntry Active => _history.At(_owner, _index);

    /// <summary>The value <c>history.state</c> returns: the deserialized state of the active entry, the same object until the entry changes.</summary>
    internal object? State => _stateValue;

    // ---- the History API (HTML §7.2.2) ------------------------------------------------------------------------------------

    /// <summary>The shared history push/replace state steps (§7.2.2.1).</summary>
    internal void PushOrReplaceState(object? data, string? url, bool replace)
    {
        // Step 3: StructuredSerializeForStorage(data), rethrowing DataCloneError.
        SerializedValue serialized = new StructuredSerializer(_context.Messaging.CloneHost(null), null) { ForStorage = true }.Serialize(data);
        UrlRecord newUrl = Url;
        if (!string.IsNullOrEmpty(url))
        {
            UrlRecord? parsed = UrlParser.Parse(url, Url, _context.DocumentObject?.UrlEncoding);
            if (parsed is null)
            {
                throw WebErrors.Dom("Failed to parse the URL '" + url + "'.", "SecurityError");
            }

            if (!CanHaveUrlRewritten(parsed))
            {
                throw WebErrors.Dom("A history state object with URL '" + parsed.Serialize() + "' cannot be created in a document with URL '" + Url.Serialize() + "'.", "SecurityError");
            }

            newUrl = parsed;
        }

        if (Api?.FireNavigate(new NavigateInfo(replace ? NavigationType.Replace : NavigationType.Push, newUrl) { SameDocument = true, ClassicState = serialized })
            is NavigateDecision.Canceled or NavigateDecision.Intercepted)
        {
            return;
        }

        UpdateUrl(newUrl, serialized, replace);
    }

    // §7.4.4 the URL and history update steps: no popstate, no hashchange, even when only the fragment differs.
    internal void UpdateUrl(UrlRecord url, SerializedValue? state, bool replace)
    {
        var entry = new SessionHistoryEntry(url, state, Active.ScrollRestoration, _context.DocumentId) { Origin = _context.OriginString };
        if (replace)
        {
            _history.Replace(_owner, _index, entry);
        }
        else
        {
            _history.Push(_owner, entry);
        }

        // An intercepted navigate() or link brings no history.state.
        RestoreState(entry);

        PublishUrl(global::RecursiveAI.OneWebRuntime.Navigation.SameDocumentNavigationKind.HistoryUpdate);
        Api?.Updated(replace ? NavigationType.Replace : NavigationType.Push);
    }

    private Navigation? Api => _context.NavigationApi;

    // HTML "get session history entries for the navigation API": those around the current one that are contiguous and of its origin.
    internal List<SessionHistoryEntry> NavigationEntries(out SessionHistoryEntry current)
    {
        current = Active;
        List<SessionHistoryEntry> all = [.. _history.Of(_owner)];
        int at = all.IndexOf(current);
        if (at < 0)
        {
            return [current];
        }

        int first = at;
        int last = at;
        while (first > 0 && all[first - 1].SameOriginAs(current))
        {
            first--;
        }

        while (last < all.Count - 1 && all[last + 1].SameOriginAs(current))
        {
            last++;
        }

        return all.GetRange(first, last - first + 1);
    }

    // The navigation API's traversal to a key: to the step, nearest the current one, at which this navigable shows that entry.
    internal bool TraverseToKey(string key, Action<global::RecursiveAI.OneWebRuntime.Dom.DomException> failed)
    {
        int target = -1;
        for (int step = 0; step < _history.Entries.Count; step++)
        {
            if (_history.At(_owner, step).Key == key && (target < 0 || Math.Abs(step - _index) < Math.Abs(target - _index)))
            {
                target = step;
            }
        }

        if (target < 0 || ReferenceEquals(_history.At(_owner, target), Active))
        {
            return false;
        }

        if (_context.Navigable is { } navigable)
        {
            _ = navigable.Top.ApplyStep(target, _context).ContinueWith(
                t =>
                {
                    if (t.Result.Outcome == global::RecursiveAI.OneWebRuntime.Navigation.NavigationOutcome.Cancelled)
                    {
                        _context.Loop.QueueTask(TaskSource.HistoryTraversal, () => failed(new global::RecursiveAI.OneWebRuntime.Dom.DomException("The traversal was canceled.", "AbortError")));
                    }
                },
                System.Threading.Tasks.TaskScheduler.Default);
        }
        else
        {
            TraverseWithin(target);
        }

        return true;
    }

    // HTML §8.4.2 document open, "URL and history update steps": the active entry takes another URL and keeps its state.
    internal void ReplaceUrl(UrlRecord url)
    {
        var entry = new SessionHistoryEntry(url, Active.State, Active.ScrollRestoration, _context.DocumentId) { Origin = _context.OriginString };
        entry.Continue(Active);
        _history.Replace(_owner, _index, entry);
        PublishUrl(global::RecursiveAI.OneWebRuntime.Navigation.SameDocumentNavigationKind.HistoryUpdate);
        Api?.Updated(NavigationType.Replace);
    }

    /// <summary>"Can have its URL rewritten" (§7.2.2.1).</summary>
    internal bool CanHaveUrlRewritten(UrlRecord target)
    {
        UrlRecord doc = Url;
        if (target.Scheme != doc.Scheme || target.Username != doc.Username || target.Password != doc.Password
            || target.Host != doc.Host || target.Port != doc.Port)
        {
            return false;
        }

        if (target.Scheme is "http" or "https")
        {
            return true;
        }

        if (target.Scheme == "file")
        {
            return SamePath(target, doc);
        }

        return SamePath(target, doc) && target.Query == doc.Query;
    }

    private static bool SamePath(UrlRecord a, UrlRecord b) => a.SerializePath() == b.SerializePath();

    /// <summary>The steps of <c>history.go(delta)</c> (§7.2.2): zero reloads; anything else queues a traversal on the history traversal task source.</summary>
    internal void Go(int delta)
    {
        if (delta == 0)
        {
            _context.RequestNavigation(new NavigationRequest(AsUri(Url), NavigationKind.Reload));
            return;
        }

        // §7.4.6.1 traverse the history by a delta: the steps run later, on the traversal queue, and an out-of-range target does nothing.
        _context.Loop.QueueTask(TaskSource.HistoryTraversal, () => Traverse(delta));
    }

    private void Traverse(int delta)
    {
        int target = _index + delta;
        if (target < 0 || target >= _history.Entries.Count)
        {
            // A navigable owns the whole list: a target outside it does nothing (HTML §7.4.6.1 step: no entry at that step). Without one the
            // document only knows its own entries, and the host may know more.
            if (_context.Navigable is null)
            {
                _context.NavigationHost.Traverse(target < 0 ? target : target - (_history.Entries.Count - 1));
            }

            return;
        }

        if (_context.Navigable is { } navigable)
        {
            // Every navigable whose entry differs at that step goes to it, this one's frames and parents among them.
            _ = navigable.Top.ApplyStep(target, _context);
            return;
        }

        TraverseWithin(target);
    }

    private void TraverseWithin(int target)
    {
        SessionHistoryEntry previous = Active;
        SessionHistoryEntry next = _history.At(_owner, target);
        void Apply() => ApplyHistoryStep(target, previous);
        if (!ReferenceEquals(previous, next) && FireTraversal(previous, next, byScript: true, Apply) != NavigateDecision.Proceed)
        {
            return;
        }

        Apply();
    }

    // HTML "fire a traverse navigate event", for a traversal to an entry of the same origin.
    internal NavigateDecision FireTraversal(SessionHistoryEntry previous, SessionHistoryEntry next, bool byScript, Action apply)
    {
        if (Api is not { } api || !next.SameOriginAs(previous))
        {
            return NavigateDecision.Proceed;
        }

        // Only a top-level traversal within the document can be refused, and one from the browser only after the user acted on the page.
        bool sameDocument = next.DocumentId == _context.DocumentId;
        return api.FireNavigate(new NavigateInfo(NavigationType.Traverse, next.Url)
        {
            Destination = next,
            SameDocument = sameDocument,
            UserInitiated = !byScript,
            CancelableTraversal = sameDocument && _context.Navigable?.Parent is null && (byScript || _context.HasUserActivation),
            Traverse = apply,
        });
    }

    // ---- navigation (HTML §7.4.2) ------------------------------------------------------------------------------------------

    /// <summary>
    /// The part of "navigate" a Location or link performs (§7.4.2.2): a URL that differs from the document's only in a non-null fragment is a
    /// fragment navigation, done here; anything else goes to the host.
    /// </summary>
    /// <param name="url">The destination.</param>
    /// <param name="replace">True for <c>location.replace</c>.</param>
    /// <param name="download">A link's <c>download</c> name: the response is not shown.</param>
    /// <param name="noReferrer">A link's <c>noreferrer</c>.</param>
    /// <param name="referrerPolicy">A link's <c>referrerpolicy</c>.</param>
    /// <param name="source">The element the navigation comes from.</param>
    /// <param name="userInitiated">Whether the user's act on it started it.</param>
    /// <param name="push">True when <c>navigation.navigate()</c> asked for a new entry, the same URL or not.</param>
    internal void Navigate(UrlRecord url, bool replace, string? download = null, bool noReferrer = false, string? referrerPolicy = null,
        Element? source = null, bool userInitiated = false, bool push = false)
    {
        // A fragment would add an entry to the history the page now shown shares.
        if (_context.LeftBehind)
        {
            return;
        }

        UrlRecord current = Url;
        string destination = url.Serialize();
        if (url.Scheme == "javascript")
        {
            // javascript: URLs run script in the document; a navigable does that, and without one the host gets the request.
            Request(url, replace ? NavigationKind.Replace : NavigationKind.Push);
            return;
        }

        // Step "If url equals navigable's active document's URL, and its fragment is non-null": a fragment navigation replaces when nothing changes.
        bool same = destination == current.Serialize();
        if (download is null && url.Fragment is not null && url.Serialize(excludeFragment: true) == current.Serialize(excludeFragment: true))
        {
            NavigateToFragment(url, replace || (same && !push), source, userInitiated);
            return;
        }

        NavigationKind kind = replace || (same && !push) ? NavigationKind.Replace : NavigationKind.Push;
        Request(url, kind, noReferrer ? null : AsUri(current), download, referrerPolicy, source, userInitiated);
    }

    // A URL that System.Uri cannot hold cannot be requested: nothing happens, as for a network error.
    private void Request(UrlRecord url, NavigationKind kind, Uri? referrer = null, string? download = null, string? referrerPolicy = null,
        Element? source = null, bool userInitiated = false)
    {
        if (Uri.TryCreate(url.Serialize(), UriKind.Absolute, out Uri? uri))
        {
            _context.RequestNavigation(new NavigationRequest(uri, kind) { Referrer = referrer, Download = download, ReferrerPolicy = referrerPolicy, SourceElement = source, UserInitiated = userInitiated });
        }
    }

    /// <summary>"Navigate to a fragment" (§7.4.2.3): the synchronous half, including the popstate it fires and the hashchange it queues.</summary>
    private void NavigateToFragment(UrlRecord url, bool replace, Element? source, bool userInitiated)
    {
        // The navigation API state goes along to the new entry unless navigate() brings its own.
        SerializedValue? carried = Api is { } navigation && navigation.TryCalledState(out SerializedValue? called) ? called : Active.NavigationState;
        NavigationType type = replace ? NavigationType.Replace : NavigationType.Push;
        if (Api?.FireNavigate(new NavigateInfo(type, url) { SameDocument = true, State = carried, SourceElement = source, UserInitiated = userInitiated })
            is NavigateDecision.Canceled or NavigateDecision.Intercepted)
        {
            return;
        }

        UrlRecord oldUrl = Url;
        var entry = new SessionHistoryEntry(url, null, Active.ScrollRestoration, _context.DocumentId) { Origin = _context.OriginString, NavigationState = carried };
        if (replace)
        {
            _history.Replace(_owner, _index, entry);
        }
        else
        {
            _history.Push(_owner, entry);
        }

        _stateValue = null;
        PublishUrl(global::RecursiveAI.OneWebRuntime.Navigation.SameDocumentNavigationKind.Fragment);
        Api?.Updated(type);
        _context.ScrollToFragment();
        FireTraversalEvents(oldUrl, entry);
    }

    /// <summary>Moves to an entry of this document (HTML §7.4.6.2 "update document for history step application"), firing popstate and hashchange as they apply.</summary>
    internal void TraverseInDocument(int target, SessionHistoryEntry previous) => ApplyHistoryStep(target, previous);

    /// <summary>"Update document for history step application" (§7.4.6.2) for a same-document traversal.</summary>
    private void ApplyHistoryStep(int target, SessionHistoryEntry previous)
    {
        UrlRecord oldUrl = previous.Url;
        SessionHistoryEntry entry = _history.At(_owner, target);
        bool changed = !ReferenceEquals(entry, previous);
        _index = target;
        if (!changed)
        {
            return;
        }

        RestoreState(entry);
        PublishUrl(global::RecursiveAI.OneWebRuntime.Navigation.SameDocumentNavigationKind.Traversal);
        // An intercepted traversal scrolls when the event says so.
        bool intercepted = Api?.Intercepting == true;
        Api?.Updated(NavigationType.Traverse);
        if (!intercepted && oldUrl.Fragment != entry.Url.Fragment)
        {
            _context.ScrollToFragment();
        }

        FireTraversalEvents(oldUrl, entry);
    }

    private void FireTraversalEvents(UrlRecord oldUrl, SessionHistoryEntry entry)
    {
        Window window = _context.WindowObject;
        var popstate = new PopStateEvent("popstate", new PopStateEventInit { State = _stateValue });
        window.DispatchEventReportingErrors(popstate, _context.Loop);

        // The hashchange is a separate task on the DOM manipulation task source.
        if (oldUrl.Fragment != entry.Url.Fragment)
        {
            string oldHref = oldUrl.Serialize();
            string newHref = entry.Url.Serialize();
            _context.Loop.QueueTask(TaskSource.DomManipulation, () =>
                window.DispatchEventReportingErrors(new HashChangeEvent("hashchange", new HashChangeEventInit { OldURL = oldHref, NewURL = newHref }), _context.Loop));
        }
    }

    /// <summary>"Restore the history object state" (§7.4.6.2): deserialize the entry's state once; a failure leaves <c>history.state</c> null.</summary>
    private void RestoreState(SessionHistoryEntry entry)
    {
        try
        {
            _stateValue = entry.State is null ? null : StructuredClone.Deserialize(entry.State, _context.Messaging.CloneHost(null));
        }
        catch (Exception e) when (e is DomException or InvalidOperationException)
        {
            _stateValue = null;
        }
    }

    /// <summary>Makes the active entry's URL the document's URL everywhere the environment keeps one.</summary>
    private void PublishUrl(global::RecursiveAI.OneWebRuntime.Navigation.SameDocumentNavigationKind kind) => _context.OnDocumentUrlChanged(Url, kind);

    internal static Uri AsUri(UrlRecord url) => Uri.TryCreate(url.Serialize(), UriKind.Absolute, out Uri? uri) ? uri : new Uri("about:blank");
}
