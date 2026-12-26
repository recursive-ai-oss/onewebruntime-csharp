using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>
/// A transaction (IndexedDB §2.7): scope, mode, a state that moves with the event loop, an ordered request list, and an undo log that
/// makes an abort restore everything the transaction changed.
/// </summary>
/// <remarks>
/// <para>Threading: event-loop thread of its client.</para>
/// <para>How the specification's "in parallel" steps run here: a request is processed in a database task, and its result event is
/// fired in the same task; the next request is processed in a later task. Other transactions' tasks interleave in queue order. The
/// data is changed in place and the undo log restores it on abort; the scheduling rules of §2.7.2 keep transactions with overlapping
/// scope from ever running together, so nothing else can observe the half-written state.</para>
/// </remarks>
internal sealed class Transaction : IdbTarget
{
    private readonly List<Action> _undo = [];
    private readonly List<PersistOp> _ops = [];
    private readonly Dictionary<StoreState, StoreHandle> _handles = [];
    private readonly LinkedList<Request> _requests = new();
    private bool _pumpQueued;
    private bool _finalizing;

    internal Transaction(IdbConnection connection, TransactionMode mode, string durability, List<StoreState>? scope, OpenRequest? openRequest)
        : base(connection.Client)
    {
        Connection = connection;
        Mode = mode;
        Durability = durability;
        Scope = scope;
        OpenRequest = openRequest;
        State = TransactionState.Active;
        Sequence = connection.Backend.NextTransactionSequence();
    }

    /// <summary>The connection that made the transaction.</summary>
    public IdbConnection Connection { get; }

    /// <summary>The mode.</summary>
    public TransactionMode Mode { get; }

    /// <summary>The durability hint (<c>default</c>, <c>strict</c>, <c>relaxed</c>); the engine writes every commit through the host and treats the hint as advice only.</summary>
    public string Durability { get; }

    /// <summary>The stores the transaction may use; null for an upgrade transaction (all stores of the database).</summary>
    public List<StoreState>? Scope { get; }

    /// <summary>The open request that caused this upgrade transaction.</summary>
    public OpenRequest? OpenRequest { get; }

    /// <summary>The lifecycle state.</summary>
    public TransactionState State { get; internal set; }

    /// <summary>The error the transaction aborted with, or null.</summary>
    public DomError? Error { get; private set; }

    /// <summary>True once the transaction aborted.</summary>
    public bool Aborted { get; private set; }

    /// <summary>True when the scheduling constraints let the transaction run.</summary>
    public bool Started { get; internal set; }

    /// <summary>Creation order, for the scheduling rules.</summary>
    public long Sequence { get; }

    /// <summary>True for an upgrade transaction.</summary>
    public bool IsUpgrade => Mode == TransactionMode.VersionChange;

    /// <summary>The database.</summary>
    public DatabaseState Db => Connection.Db;

    /// <summary>True while what it wrote is stored and its <c>complete</c> event is on its way: too late to abort.</summary>
    internal bool IsStored => _finalizing;

    /// <summary>Requests placed and not yet delivered.</summary>
    public int PendingRequests => _requests.Count;

    /// <summary>Runs when the transaction is finished (after its <c>complete</c> or <c>abort</c> event).</summary>
    internal Action<Transaction>? FinishedCallback { get; set; }

    /// <inheritdoc />
    public override IdbTarget? GetTheParent() => Connection;

    /// <summary>IDBTransaction.objectStoreNames: the sorted names of the stores in scope.</summary>
    public IReadOnlyList<string> ObjectStoreNames
    {
        get
        {
            if (Scope is null)
            {
                return Connection.ObjectStoreNames;
            }
            var names = new List<string>();
            foreach (var s in Scope)
            {
                if (!s.Deleted)
                {
                    names.Add(s.Name);
                }
            }
            names.Sort(string.CompareOrdinal);
            return names;
        }
    }

    /// <summary>True when the store is in the transaction's scope.</summary>
    public bool InScope(StoreState store) => Scope is null || Scope.Contains(store);

    /// <summary>Records how to reverse a change.</summary>
    internal void AddUndo(Action undo) => _undo.Add(undo);

    /// <summary>Records a change to write at commit.</summary>
    internal void AddOp(PersistOp op) => _ops.Add(op);

    internal (int Undo, int Ops) Mark() => (_undo.Count, _ops.Count);

    internal void RollbackTo((int Undo, int Ops) mark)
    {
        for (int i = _undo.Count - 1; i >= mark.Undo; i--)
        {
            _undo[i]();
        }
        _undo.RemoveRange(mark.Undo, _undo.Count - mark.Undo);
        _ops.RemoveRange(mark.Ops, _ops.Count - mark.Ops);
    }

    /// <summary>IDBTransaction.objectStore(name) (IndexedDB §4.10): the one handle per store of this transaction.</summary>
    public StoreHandle ObjectStore(string name)
    {
        if (State == TransactionState.Finished)
        {
            throw new DomError("InvalidStateError", "The transaction has finished.");
        }
        StoreState? store = null;
        if (Scope is null)
        {
            store = Db.FindStore(name);
        }
        else
        {
            foreach (var s in Scope)
            {
                if (!s.Deleted && string.Equals(s.Name, name, StringComparison.Ordinal))
                {
                    store = s;
                    break;
                }
            }
        }
        return GetStoreHandle(store ?? throw new DomError("NotFoundError", "The specified object store was not found in this transaction."));
    }

    internal IEnumerable<StoreHandle> HandlesForSync() => _handles.Values;

    internal StoreHandle GetStoreHandle(StoreState store)
    {
        if (!_handles.TryGetValue(store, out var h))
        {
            _handles[store] = h = new StoreHandle(this, store);
        }
        return h;
    }

    /// <summary>IDBTransaction.abort(): IndexedDB §4.10.</summary>
    public void AbortByScript()
    {
        lock (Connection.Backend.Gate)
        {
            if (State is TransactionState.Committing or TransactionState.Finished)
            {
                throw new DomError("InvalidStateError", "The transaction is already committing or finished.");
            }
            Abort(null);
        }
    }

    /// <summary>IDBTransaction.commit(): IndexedDB §4.10.</summary>
    public void CommitByScript()
    {
        lock (Connection.Backend.Gate)
        {
            if (State != TransactionState.Active)
            {
                throw new DomError("InvalidStateError", "The transaction is not active.");
            }
            Commit();
        }
    }

    /// <summary>IndexedDB §5.6 "asynchronously execute a request". The caller has checked that the transaction is active.</summary>
    internal Request PlaceRequest(object? source, Func<Transaction, object?> operation, Request? existing = null)
    {
        lock (Connection.Backend.Gate)
        {
            var req = existing ?? new Request(Client, source);
            req.Transaction = this;
            req.Operation = operation;
            req.Processed = false;
            req.Done = false;
            _requests.AddLast(req);
            if (Started)
            {
                SchedulePump();
            }
            return req;
        }
    }

    /// <summary>Called when the scheduling rules let the transaction start.</summary>
    internal void Start()
    {
        Started = true;
        if (_requests.Count > 0)
        {
            SchedulePump();
        }
        else
        {
            TryFinish();
        }
    }

    private void SchedulePump()
    {
        if (_pumpQueued)
        {
            return;
        }
        _pumpQueued = true;
        Client.QueueDatabaseTask(() =>
        {
            _pumpQueued = false;
            ProcessNext();
        });
    }

    private void ProcessNext()
    {
        if (State == TransactionState.Finished || !Started)
        {
            return;
        }
        var node = _requests.First;
        if (node is null)
        {
            TryFinish();
            return;
        }
        var req = node.Value;
        var mark = Mark();
        object? result = null;
        DomError? err = null;
        try
        {
            result = req.Operation!(this);
        }
        catch (DomError e)
        {
            err = e;
            RollbackTo(mark);
        }
        if (err is not null && State == TransactionState.Committing)
        {
            Abort(err);
            return;
        }
        req.Processed = true;
        _requests.Remove(node);
        req.Done = true;
        if (req.Silent)
        {
            // An internal step (filling a new index): a failure aborts the transaction, a success fires nothing.
            if (err is not null)
            {
                Abort(err);
            }
            else if (_requests.Count == 0 && State == TransactionState.Inactive)
            {
                Commit();
            }
            else if (_requests.Count > 0)
            {
                SchedulePump();
            }
            return;
        }
        if (err is not null)
        {
            req.Result = IdbUndefined.Value;
            req.Error = err;
            FireError(req);
        }
        else
        {
            req.Result = result;
            req.Error = null;
            FireSuccess(req);
        }
        if (State != TransactionState.Finished && _requests.Count > 0)
        {
            SchedulePump();
        }
    }

    // IndexedDB §5.9 "fire a success event".
    private void FireSuccess(Request req)
    {
        var e = new IdbEvent("success", false, false);
        if (State == TransactionState.Inactive)
        {
            State = TransactionState.Active;
        }
        bool threw = req.Fire(e);
        if (State == TransactionState.Active)
        {
            State = TransactionState.Inactive;
            if (threw)
            {
                Abort(new DomError("AbortError", "An event handler threw an exception."));
            }
        }
        if (_requests.Count == 0)
        {
            Commit();
        }
    }

    // IndexedDB §5.10 "fire an error event".
    private void FireError(Request req)
    {
        var e = new IdbEvent("error", true, true);
        if (State == TransactionState.Inactive)
        {
            State = TransactionState.Active;
        }
        bool threw = req.Fire(e);
        if (State == TransactionState.Active)
        {
            State = TransactionState.Inactive;
            if (threw)
            {
                Abort(new DomError("AbortError", "An event handler threw an exception."));
                return;
            }
        }
        if (!e.Canceled)
        {
            Abort(req.Error);
            return;
        }
        if (_requests.Count == 0)
        {
            Commit();
        }
    }

    /// <summary>HTML cleanup of Indexed Database transactions: the task or checkpoint that made the transaction has ended.</summary>
    internal void Cleanup()
    {
        lock (Connection.Backend.Gate)
        {
            if (State == TransactionState.Active)
            {
                State = TransactionState.Inactive;
            }
            if (State == TransactionState.Inactive && _requests.Count == 0)
            {
                Commit();
            }
        }
    }

    /// <summary>IndexedDB §5.4 "commit a transaction".</summary>
    internal void Commit()
    {
        if (State == TransactionState.Finished)
        {
            return;
        }
        State = TransactionState.Committing;
        TryFinish();
    }

    private void TryFinish()
    {
        if (State != TransactionState.Committing || _requests.Count > 0 || !Started || _finalizing)
        {
            return;
        }
        if (Connection.Cleared)
        {
            Abort(new DomError("AbortError", "The database was deleted by the host."));
            return;
        }
        _finalizing = true;
        try
        {
            Connection.Backend.Persist(_ops);
        }
        catch (DomError e)
        {
            _finalizing = false;
            Abort(e);
            return;
        }
        _ops.Clear();
        _undo.Clear();
        Client.QueueDatabaseTask(() =>
        {
            if (IsUpgrade)
            {
                Db.UpgradeTransaction = null;
            }
            State = TransactionState.Finished;
            Fire(new IdbEvent("complete", false, false));
            if (IsUpgrade && OpenRequest is not null)
            {
                OpenRequest.Transaction = null;
            }
            Finish();
        });
    }

    /// <summary>IndexedDB §5.5 "abort a transaction". <paramref name="error"/> is null for <c>abort()</c>.</summary>
    internal void Abort(DomError? error)
    {
        if (State == TransactionState.Finished)
        {
            return;
        }
        RollbackTo((0, 0));
        State = TransactionState.Finished;
        Error = error;
        Aborted = true;
        var pending = new List<Request>(_requests);
        _requests.Clear();
        foreach (var req in pending)
        {
            req.Processed = true;
            var r = req;
            Client.QueueDatabaseTask(() =>
            {
                r.Done = true;
                r.Result = IdbUndefined.Value;
                r.Error = new DomError("AbortError", "The transaction was aborted, so the request cannot be fulfilled.");
                r.Fire(new IdbEvent("error", true, true));
            });
        }
        Client.QueueDatabaseTask(() =>
        {
            if (IsUpgrade)
            {
                Db.UpgradeTransaction = null;
            }
            Fire(new IdbEvent("abort", true, false));
            if (IsUpgrade && OpenRequest is { } open)
            {
                open.Transaction = null;
                open.Result = IdbUndefined.Value;
                open.Processed = false;
                open.Done = false;
            }
            Finish();
        });
    }

    /// <summary>
    /// Ends the transaction of a destroyed context at once: the tasks that would have ended it never run. What was already written
    /// stays written; anything else is rolled back.
    /// </summary>
    internal void Drop()
    {
        lock (Connection.Backend.Gate)
        {
            if (State == TransactionState.Finished && !Connection.Transactions.Contains(this))
            {
                return;
            }
            if (_finalizing)
            {
                State = TransactionState.Finished;
            }
            else
            {
                Abort(new DomError("AbortError", "The document was destroyed."));
            }
            if (IsUpgrade)
            {
                Db.UpgradeTransaction = null;
            }
            Finish();
        }
    }

    private void Finish()
    {
        Connection.TransactionFinished(this);
        IdbBackend.TransactionFinished(this);
        FinishedCallback?.Invoke(this);
    }
}
