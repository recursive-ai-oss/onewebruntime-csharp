using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Navigation;

// Documents kept for going back and forward (HTML "salvageable"): a kept document is left as it was, with its frames, instead of
// being unloaded. Its event loop runs nothing until a traversal shows it again, and then it gets pageshow with persisted true.
public sealed partial class Navigable
{
    private sealed record Kept(ScriptingContext Document, List<Navigable> Frames, int ActiveIndex, SessionHistoryEntry Entry)
    {
        // Set when the document had to make way for another page: it is not shown again, and is about to be discarded.
        public bool GivenUp { get; set; }
    }

    private readonly List<Kept> _kept = [];

    /// <summary>
    /// The documents kept for going back and forward to, the one left longest ago first. One leaves the list by itself when another page
    /// wants to upgrade or delete an IndexedDB database it is connected to.
    /// </summary>
    public IReadOnlyList<ScriptingContext> KeptDocuments => _kept.ConvertAll(k => k.Document);

    /// <summary>A document was left and kept: <see cref="ActiveContext"/> is already the one that took its place.</summary>
    public event Action<ScriptingContext>? DocumentKept;

    /// <summary>A kept document is shown again, in place of the one that was active.</summary>
    public event Action<ScriptingContext>? DocumentRestored;

    /// <summary>A kept document is about to be given up.</summary>
    public event Action<ScriptingContext>? KeptDocumentDiscarded;

    /// <summary>Gives up a kept document, to free what it holds: going back to it loads it again.</summary>
    /// <param name="document">One of <see cref="KeptDocuments"/>; another is ignored.</param>
    public void DiscardKept(ScriptingContext document)
    {
        if (_kept.Find(k => ReferenceEquals(k.Document, document)) is not { } kept)
        {
            return;
        }

        _kept.Remove(kept);
        KeptDocumentDiscarded?.Invoke(document);
        foreach (Navigable frame in kept.Frames)
        {
            frame.Destroy();
        }

        document.Discard();
    }

    // Documents no entry of the history leads to any more: a push dropped the forward entries, or the oldest.
    private void PruneKept()
    {
        for (int i = _kept.Count - 1; i >= 0; i--)
        {
            long id = _kept[i].Document.DocumentId;
            if (!History.Entries.Exists(e => ReferenceEquals(e.Owner, this) && e.DocumentId == id))
            {
                DiscardKept(_kept[i].Document);
            }
        }
    }

    private void DiscardAllKept()
    {
        while (_kept.Count > 0)
        {
            DiscardKept(_kept[0].Document);
        }
    }

    // Whether HTML lets the active document be kept, as browsers that have a back/forward cache apply it, and whether the host wants it.
    private bool MayKeep(ScriptingContext document) =>
        Parent is null && !_initialBlank && _opener is null && _group.Count == 1 && document.DocumentUrl.Scheme is "http" or "https"
        && document.ResponseStatus is >= 200 and < 300 && !document.NoStore && document.PageShowing
        && Salvageable(this, document) && _host.KeepDocument?.Invoke(document) == true;

    private static bool Salvageable(Navigable navigable, ScriptingContext document) =>
        !document.Engine.IsTerminated && document.DocumentObject!.ReadyState == DocumentReadyState.Complete && !document.HasWorkers && !document.HasPendingRequests
        && !document.GlobalEventTarget.HasListeners("unload")
        && navigable._children.TrueForAll(frame => frame._pending is null && frame._loading is null && Salvageable(frame, frame._active));

    // HTML "unload a document" for one that stays: pagehide with persisted true and no unload. `next` has been made and not yet run.
    // False when the document could not stay after all and is gone.
    private bool Keep(ScriptingContext old, SessionHistoryEntry entry, ScriptingContext next)
    {
        Html.Fullscreen.Unloading(old);
        Leave(this, old);

        // A kept document runs nothing, so what others wait for would stall them: a Web Lock it has or has asked for, a transaction or a
        // request that is not finished. Asked after pagehide, where a page can let them go. Web Locks 2.6 ends the locks of a document that
        // is left; we give the document up instead, so that none comes back believing it holds one. An IndexedDB connection with nothing
        // under way stays, until another page wants to upgrade or delete its database.
        var documents = new List<ScriptingContext> { old };
        AddFrameDocuments(this, documents);
        if (documents.Exists(document => document.HoldsUpOthers))
        {
            FinishTransactions(documents);
            UnloadDocument(old);
            return false;
        }

        foreach (ScriptingContext document in documents)
        {
            document.SuspendConnections();
        }

        var frames = new List<Navigable>(_children);
        _children.Clear();
        _framesLoaded = null;
        var kept = new Kept(old, frames, History.Index, entry);
        _kept.Add(kept);
        Hold(old, frames, held: true, giveUp: () =>
        {
            // At once, so that no traversal shows it; discarding it waits its turn on the page's thread, which may not be this one.
            kept.GivenUp = true;
            old.Loop.PostToHost(() => DiscardKept(old));
        });
        // What the engine asks its host is answered from a document that runs.
        if (ReferenceEquals(old.Agent, next.Agent))
        {
            next.TakeEngineHost();
        }

        return true;
    }

    private static void AddFrameDocuments(Navigable navigable, List<ScriptingContext> into)
    {
        foreach (Navigable frame in navigable._children)
        {
            into.Add(frame._active);
            AddFrameDocuments(frame, into);
        }
    }

    // How long a navigation waits for the transactions of the page it leaves.
    private const long FinishTransactionsMilliseconds = 500;

    // Discarding a document rolls back what its transactions have not committed. These would have gone on in a kept document, so they
    // run to their end first: the database tasks, with the events a script places its next request from. The person is waiting for the
    // next page, so no task is started after the time is up, and each transaction still unfinished then is rolled back whole. A task that
    // is already running, such as one long event handler, is not cut short by this.
    private static void FinishTransactions(List<ScriptingContext> documents)
    {
        long until = Environment.TickCount64 + FinishTransactionsMilliseconds;
        bool ran;
        do
        {
            ran = false;
            // One task of each in turn, so that a document that never finishes leaves the others their time.
            foreach (ScriptingContext document in documents)
            {
                if (document.IsDiscarded || document.Engine.IsTerminated || Environment.TickCount64 >= until)
                {
                    continue;
                }

                document.DialogsBlocked++;
                using (document.MakeCurrent())
                {
                    ran |= document.Loop.RunDatabaseTask();
                }

                document.DialogsBlocked--;
            }
        }
        while (ran);
    }

    // The document and then those of its frames, as for unloading: each is hidden and its media paused.
    private static void Leave(Navigable navigable, ScriptingContext document)
    {
        document.DialogsBlocked++;
        try
        {
            using (document.MakeCurrent())
            {
                document.CookieStore?.Suspend();
                document.PageShowing = false;
                document.PauseMedia();
                document.WindowObject.DispatchEventReportingErrors(new PageTransitionEvent("pagehide", new PageTransitionEventInit { Persisted = true }), document.Loop);
                document.HideDocument();
            }
        }
        finally
        {
            document.DialogsBlocked--;
        }

        // Listed first: a handler may add or remove frames.
        foreach (Navigable frame in (Navigable[])[.. navigable._children])
        {
            if (!frame.IsDetached)
            {
                Leave(frame, frame._active);
            }
        }
    }

    private static void Show(ScriptingContext document)
    {
        using IDisposable scope = document.MakeCurrent();
        document.PageShowing = true;
        document.ShowDocument();
        document.WindowObject.DispatchEventReportingErrors(new PageTransitionEvent("pageshow", new PageTransitionEventInit { Persisted = true }), document.Loop);
        document.CookieStore?.Resume();
        document.ResumeConnections();
    }

    // Each frame's document is shown by a task of its own loop, after the one around it.
    private static void ShowFrames(Navigable navigable)
    {
        foreach (Navigable frame in navigable._children)
        {
            ScriptingContext document = frame._active;
            document.Loop.QueueTask(TaskSource.HistoryTraversal, () => Show(document));
            ShowFrames(frame);
        }
    }

    private static void Hold(ScriptingContext document, List<Navigable> frames, bool held, Action? giveUp = null)
    {
        document.GiveUp = giveUp;
        if (held)
        {
            document.Loop.Hold();
        }
        else
        {
            document.Loop.Release();
        }

        foreach (Navigable frame in frames)
        {
            Hold(frame._active, frame._children, held, giveUp);
        }
    }

    private Kept? KeptFor(int target)
    {
        if (target < 0 || target >= History.Entries.Count)
        {
            return null;
        }

        long id = History.At(this, target).DocumentId;
        return _kept.Find(k => k.Document.DocumentId == id);
    }

    // HTML "apply the history step" to a document that was kept: no request is made.
    private void Restore(Pending pending)
    {
        if (!IsLive(pending))
        {
            return;
        }

        if (KeptFor(pending.Target) is not { GivenUp: false } kept || kept.Document.Engine.IsTerminated)
        {
            _ = LoadAsync(pending);
            return;
        }

        ScriptingContext old = _active;
        ScriptingContext context = kept.Document;
        SessionHistoryEntry leaving = History.At(this, History.Index);
        _loading?.Done.TrySetResult(new NavigationResult(NavigationOutcome.Superseded, old.DocumentUrl, _loading.Status));
        _loading = null;
        _kept.Remove(kept);
        // No longer one to give up: what the page being left runs while it goes may upgrade or delete a database this one is connected to.
        Hold(context, kept.Frames, held: true);
        bool keepOld = MayKeep(old);
        _unloading = true;
        try
        {
            if (keepOld)
            {
                keepOld = Keep(old, leaving, context);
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

        History.Index = pending.Target;
        _active = context;
        _children.AddRange(kept.Frames);
        old.LeftName = Name;
        Retarget(context, old);
        FramesChanged();
        context.TakeEngineHost();
        Hold(context, _children, held: false);
        _pending = null;
        pending.Source = null;
        pending.Initiator = null;
        pending.Status = context.ResponseStatus;

        context.Loop.QueueTask(TaskSource.HistoryTraversal, () =>
        {
            using IDisposable scope = context.MakeCurrent();
            // The entry it was left at may be another of its own (pushState): that is a traversal within the document.
            SessionHistoryEntry shown = History.At(this, History.Index);
            Html.Navigation? api = context.NavigationApi;
            IReadOnlyList<Html.NavigationHistoryEntry> before = api?.KnownEntries ?? [];
            context.ActivatedBy = (leaving, false, Html.NavigationType.Traverse, shown);
            api?.ForgetNavigations();
            if (!ReferenceEquals(shown, kept.Entry))
            {
                context.SessionHistory.TraverseInDocument(History.Index, kept.Entry);
            }

            // Entries are up to date for pageshow; those that are gone hear of it after.
            List<Html.NavigationHistoryEntry> gone = api?.Reactivate(before, leaving) ?? [];
            Show(context);
            api?.Dispose(gone);
            ShowFrames(this);
            pending.Done.TrySetResult(new NavigationResult(NavigationOutcome.Completed, context.DocumentUrl, context.ResponseStatus));
        });
        if (keepOld)
        {
            DocumentKept?.Invoke(old);
        }

        DocumentRestored?.Invoke(context);

        PruneKept();
    }
}
