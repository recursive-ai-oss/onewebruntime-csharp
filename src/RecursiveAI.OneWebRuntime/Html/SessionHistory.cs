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

    /// <summary>The request that has to be made again to load this entry, or null when a GET of the URL is enough.</summary>
    internal NavigationRequest? Resource { get; set; }

    internal UrlRecord Url { get; } = url;

    /// <summary>The classic history API state, serialized (StructuredSerializeForStorage).</summary>
    internal SerializedValue? State { get; } = state;

    internal ScrollRestoration ScrollRestoration { get; set; } = scrollRestoration;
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

    internal List<SessionHistoryEntry> Entries { get; } = [];

    internal int Index { get; set; }

    // Browsers keep at most this many, so a page that pushes forever stays bounded.
    private const int Limit = 50;

    /// <summary>Adds an entry after the active one, dropping the forward entries and, past the limit, the oldest.</summary>
    internal void Push(SessionHistoryEntry entry)
    {
        Entries.RemoveRange(Index + 1, Entries.Count - Index - 1);
        Entries.Add(entry);
        if (Entries.Count > Limit)
        {
            Entries.RemoveAt(0);
        }

        Index = Entries.Count - 1;
    }
}

/// <summary>
/// The session history one document works through (HTML §7.4): the entries that fragment navigations, (HTML §7.4): the entries that fragment navigations,
/// <c>pushState</c> and <c>replaceState</c> create, the document's current URL, and the steps that move through them. Navigations that
/// would load another document go to the <see cref="global::RecursiveAI.OneWebRuntime.Navigation.Navigable"/> that shows the document, or to <see cref="INavigationHost"/> when it
/// has none.
/// </summary>
/// <remarks>
/// Threading: event-loop thread only. Without a navigable the list holds only this document's entries, so <c>history.length</c> counts them,
/// and an embedder with a larger session history answers <c>back()</c> past the first entry through <see cref="INavigationHost.Traverse"/>.
/// In a navigable the list is the traversable's, shared by every document it shows.
/// </remarks>
internal sealed class SessionHistory
{
    private readonly ScriptingContext _context;
    private readonly TraversableHistory _history;
    private object? _stateValue;

    private List<SessionHistoryEntry> _entries => _history.Entries;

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
        _entries.Add(new SessionHistoryEntry(url, null, ScrollRestoration.Auto, context.DocumentId));
    }

    /// <summary>The history of a document shown by a navigable: the traversable's list, whose active entry already belongs to this document.</summary>
    internal SessionHistory(ScriptingContext context, TraversableHistory shared)
    {
        _context = context;
        _history = shared;
        RestoreState(Active);
    }

    /// <summary>The traversable's history, for the navigable that owns it.</summary>
    internal TraversableHistory Traversable => _history;

    /// <summary>The document's URL (HTML "document's URL").</summary>
    internal UrlRecord Url => _entries[_index].Url;

    internal int Length => _entries.Count;

    internal SessionHistoryEntry Active => _entries[_index];

    /// <summary>The value <c>history.state</c> returns: the deserialized state of the active entry, the same object until the entry changes.</summary>
    internal object? State => _stateValue;

    // ---- the History API (HTML §7.2.2) ------------------------------------------------------------------------------------

    /// <summary>The shared history push/replace state steps (§7.2.2.1).</summary>
    internal void PushOrReplaceState(object? data, string? url, bool replace)
    {
        // Step 3: StructuredSerializeForStorage(data), rethrowing DataCloneError.
        SerializedValue serialized = StructuredClone.Serialize(data, null, _context.Messaging.CloneHost(null));
        UrlRecord newUrl = Url;
        if (!string.IsNullOrEmpty(url))
        {
            UrlRecord? parsed = UrlParser.Parse(url, Url);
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

        // §7.4.4 the URL and history update steps: no popstate, no hashchange, even when only the fragment differs.
        var entry = new SessionHistoryEntry(newUrl, serialized, Active.ScrollRestoration, _context.DocumentId);
        if (replace)
        {
            _entries[_index] = entry;
        }
        else
        {
            _history.Push(entry);
        }

        RestoreState(entry);
        PublishUrl();
    }

    /// <summary>"Can have its URL rewritten" (§7.2.2.1).</summary>
    private bool CanHaveUrlRewritten(UrlRecord target)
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
        if (target < 0 || target >= _entries.Count)
        {
            // A navigable owns the whole list: a target outside it does nothing (HTML §7.4.6.1 step: no entry at that step). Without one the
            // document only knows its own entries, and the host may know more.
            if (_context.Navigable is null)
            {
                _context.NavigationHost.Traverse(target < 0 ? target : target - (_entries.Count - 1));
            }

            return;
        }

        if (_context.Navigable is { } navigable && _entries[target].DocumentId != _context.DocumentId)
        {
            // The entry belongs to another document: a cross-document traversal, which loads it (there is no back/forward cache).
            navigable.TraverseTo(_context, target);
            return;
        }

        ApplyHistoryStep(target);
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
    internal void Navigate(UrlRecord url, bool replace, string? download = null, bool noReferrer = false, string? referrerPolicy = null)
    {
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
            NavigateToFragment(url, replace || same);
            return;
        }

        NavigationKind kind = replace || same ? NavigationKind.Replace : NavigationKind.Push;
        Request(url, kind, noReferrer ? null : AsUri(current), download, referrerPolicy);
    }

    // A URL that System.Uri cannot hold cannot be requested: nothing happens, as for a network error.
    private void Request(UrlRecord url, NavigationKind kind, Uri? referrer = null, string? download = null, string? referrerPolicy = null)
    {
        if (Uri.TryCreate(url.Serialize(), UriKind.Absolute, out Uri? uri))
        {
            _context.RequestNavigation(new NavigationRequest(uri, kind) { Referrer = referrer, Download = download, ReferrerPolicy = referrerPolicy });
        }
    }

    /// <summary>"Navigate to a fragment" (§7.4.2.3): the synchronous half, including the popstate it fires and the hashchange it queues.</summary>
    private void NavigateToFragment(UrlRecord url, bool replace)
    {
        UrlRecord oldUrl = Url;
        var entry = new SessionHistoryEntry(url, null, Active.ScrollRestoration, _context.DocumentId);
        if (replace)
        {
            _entries[_index] = entry;
        }
        else
        {
            _history.Push(entry);
        }

        _stateValue = null;
        PublishUrl();
        _context.ScrollToFragment();
        FireTraversalEvents(oldUrl, entry);
    }

    /// <summary>Moves to an entry of this document (HTML §7.4.6.2 "update document for history step application"), firing popstate and hashchange as they apply.</summary>
    internal void TraverseInDocument(int target) => ApplyHistoryStep(target);

    /// <summary>"Update document for history step application" (§7.4.6.2) for a same-document traversal.</summary>
    private void ApplyHistoryStep(int target)
    {
        UrlRecord oldUrl = Url;
        SessionHistoryEntry entry = _entries[target];
        bool changed = !ReferenceEquals(entry, Active);
        _index = target;
        if (!changed)
        {
            return;
        }

        RestoreState(entry);
        PublishUrl();
        if (oldUrl.Fragment != entry.Url.Fragment)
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
    private void PublishUrl() => _context.OnDocumentUrlChanged(Url);

    internal static Uri AsUri(UrlRecord url) => Uri.TryCreate(url.Serialize(), UriKind.Absolute, out Uri? uri) ? uri : new Uri("about:blank");
}
