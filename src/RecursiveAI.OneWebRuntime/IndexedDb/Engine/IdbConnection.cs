using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>The mode of a transaction (IndexedDB §4.10).</summary>
internal enum TransactionMode
{
    /// <summary><c>readonly</c>.</summary>
    ReadOnly,
    /// <summary><c>readwrite</c>.</summary>
    ReadWrite,
    /// <summary><c>versionchange</c>: the upgrade transaction.</summary>
    VersionChange,
}

/// <summary>The lifecycle state of a transaction (IndexedDB §2.7.1).</summary>
internal enum TransactionState
{
    /// <summary>Requests may be placed.</summary>
    Active,
    /// <summary>No requests may be placed; the state between events.</summary>
    Inactive,
    /// <summary>All requests are done and the changes are being written.</summary>
    Committing,
    /// <summary>Committed or aborted.</summary>
    Finished,
}

/// <summary>A request (IndexedDB §2.8). One request stands for one operation, or for a cursor's whole iteration.</summary>
/// <remarks>Threading: event-loop thread.</remarks>
internal class Request : IdbTarget
{
    /// <summary>Creates a request.</summary>
    public Request(IdbClient client, object? source)
        : base(client)
    {
        Source = source;
    }

    /// <summary>The store handle, index handle or cursor the request was made on; null for an open request.</summary>
    public object? Source { get; }

    /// <summary>The transaction the request is placed against; null for an open request until its upgrade transaction exists.</summary>
    public Transaction? Transaction { get; internal set; }

    /// <summary>The operation ran (IndexedDB §2.8 "processed flag").</summary>
    public bool Processed { get; internal set; }

    /// <summary>The result is available (IndexedDB §2.8 "done flag"); <c>readyState</c> is <c>done</c>.</summary>
    public bool Done { get; internal set; }

    /// <summary>The result: a value, <see langword="null"/> (script <c>null</c>) or <see cref="IdbUndefined.Value"/>.</summary>
    public object? Result { get; internal set; } = IdbUndefined.Value;

    /// <summary>The error, when the request failed.</summary>
    public DomError? Error { get; internal set; }

    internal Func<Transaction, object?>? Operation { get; set; }

    /// <summary>An internal step with no script-visible request: no event fires when it completes.</summary>
    internal bool Silent { get; set; }

    /// <inheritdoc />
    public override IdbTarget? GetTheParent() => Transaction;
}

/// <summary>An open request (IndexedDB §2.8.1): the request <c>open()</c> and <c>deleteDatabase()</c> return. Its parent is null.</summary>
internal sealed class OpenRequest(IdbClient client) : Request(client, null)
{
    /// <inheritdoc />
    public override IdbTarget? GetTheParent() => null;
}

/// <summary>A connection to a database (IndexedDB §2.1.1).</summary>
/// <remarks>Threading: event-loop thread of its client.</remarks>
internal sealed class IdbConnection : IdbTarget
{
    private string[]? _frozenStoreNames;

    /// <summary>The host deleted what was stored under this connection: it is about to be closed, and writes nothing any more.</summary>
    internal bool Cleared { get; set; }

    internal IdbConnection(IdbClient client, IdbBackend backend, DatabaseState db)
        : base(client)
    {
        Backend = backend;
        Db = db;
        Name = db.Name;
    }

    /// <summary>The backend.</summary>
    public IdbBackend Backend { get; }

    /// <summary>The database.</summary>
    public DatabaseState Db { get; }

    /// <summary>The database name.</summary>
    public string Name { get; }

    /// <summary>The connection's version: the database's while open, and the value it had when it closed after that.</summary>
    public long Version { get; internal set; }

    /// <summary><c>close()</c> was called (or the close was forced): no new transactions.</summary>
    public bool ClosePending { get; private set; }

    /// <summary>All transactions of the connection finished after a close.</summary>
    public bool Closed { get; private set; }

    /// <summary>Counts this connection as told of a version change, while one is on its way to it.</summary>
    internal Action? VersionChangeAnswer { get; set; }

    /// <summary>Transactions that are not finished.</summary>
    internal List<Transaction> Transactions { get; } = [];

    /// <summary>IDBDatabase.objectStoreNames: the sorted names of the stores (frozen once the connection closed).</summary>
    public IReadOnlyList<string> ObjectStoreNames
    {
        get
        {
            return _frozenStoreNames ?? CurrentNames();
        }
    }

    private string[] CurrentNames()
    {
        var names = new string[Db.Stores.Count];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = Db.Stores[i].Name;
        }
        return names;
    }

    /// <summary>IndexedDB §4.4 <c>transaction(storeNames, mode, options)</c>.</summary>
    /// <param name="storeNames">The scope; duplicates are ignored.</param>
    /// <param name="mode"><c>readonly</c> or <c>readwrite</c>.</param>
    /// <param name="durability">The durability hint: <c>default</c>, <c>strict</c> or <c>relaxed</c>.</param>
    /// <exception cref="DomError"><c>InvalidStateError</c>, <c>NotFoundError</c> or <c>InvalidAccessError</c> per the steps.</exception>
    public Transaction CreateTransaction(IReadOnlyList<string> storeNames, TransactionMode mode, string durability)
    {
        lock (Backend.Gate)
        {
            if (Db.UpgradeTransaction is { } up && up.Connection == this)
            {
                throw new DomError("InvalidStateError", "A version change transaction is running.");
            }
            if (ClosePending)
            {
                throw new DomError("InvalidStateError", "The database connection is closing.");
            }
            var scope = new List<StoreState>();
            foreach (var n in storeNames)
            {
                var s = Db.FindStore(n) ?? throw new DomError("NotFoundError", "One of the specified object stores was not found.");
                if (!scope.Contains(s))
                {
                    scope.Add(s);
                }
            }
            if (scope.Count == 0)
            {
                throw new DomError("InvalidAccessError", "The storeNames parameter is empty.");
            }
            if (mode == TransactionMode.VersionChange)
            {
                throw new ArgumentException("A version change transaction is created by an upgrade only.", nameof(mode));
            }
            var tx = new Transaction(this, mode, durability, scope, null);
            IdbBackend.RegisterTransaction(tx);
            tx.Client.RegisterCleanup(tx);
            IdbBackend.StartEligible(Db);
            return tx;
        }
    }

    /// <summary>IndexedDB §5.2 "close a database connection". <paramref name="forced"/> aborts the transactions and fires <c>close</c>.</summary>
    public void Close(bool forced = false)
    {
        lock (Backend.Gate)
        {
            ClosePending = true;
            if (forced)
            {
                foreach (var tx in Transactions.ToArray())
                {
                    if (!tx.IsStored)
                    {
                        tx.Abort(new DomError("AbortError", "The connection was closed."));
                    }
                }
            }
            CheckClosed();
            if (forced)
            {
                Client.QueueDatabaseTask(() => Fire(new IdbEvent("close", false, false)));
            }
        }
    }

    /// <summary>Called when a transaction finishes.</summary>
    internal void TransactionFinished(Transaction tx)
    {
        Transactions.Remove(tx);
        CheckClosed();
    }

    private void CheckClosed()
    {
        if (ClosePending && !Closed && Transactions.Count == 0)
        {
            Closed = true;
            _frozenStoreNames = CurrentNames();
            Db.Connections.Remove(this);
            Backend.ConnectionClosed(Db);
        }
    }

    /// <summary>IndexedDB §4.4 <c>createObjectStore(name, options)</c>.</summary>
    public StoreHandle CreateObjectStore(string name, KeyPath? keyPath, bool autoIncrement)
    {
        lock (Backend.Gate)
        {
            var tx = Db.UpgradeTransaction ?? throw new DomError("InvalidStateError", "The database is not running a version change transaction.");
            if (tx.State != TransactionState.Active)
            {
                throw new DomError("TransactionInactiveError", "The transaction is not active.");
            }
            if (Db.FindStore(name) is not null)
            {
                throw new DomError("ConstraintError", "An object store with the specified name already exists.");
            }
            if (autoIncrement && keyPath is not null && (keyPath.IsSequence || keyPath.IsEmptyString))
            {
                throw new DomError("InvalidAccessError", "The autoIncrement option cannot be used with an empty or sequence key path.");
            }
            var store = new StoreState(name, keyPath, autoIncrement);
            int at = Db.Stores.FindIndex(s => string.CompareOrdinal(s.Name, name) > 0);
            Db.Stores.Insert(at < 0 ? Db.Stores.Count : at, store);
            tx.AddUndo(() =>
            {
                Db.Stores.Remove(store);
                store.Deleted = true;
            });
            tx.AddOp(new PersistOp(OpKind.CreateStore, Db.Name) { Store = name, KeyPath = keyPath?.Encode(), FlagA = autoIncrement, Number = 1 });
            return tx.GetStoreHandle(store);
        }
    }

    /// <summary>IndexedDB §4.4 <c>deleteObjectStore(name)</c>.</summary>
    public void DeleteObjectStore(string name)
    {
        lock (Backend.Gate)
        {
            var tx = Db.UpgradeTransaction ?? throw new DomError("InvalidStateError", "The database is not running a version change transaction.");
            if (tx.State != TransactionState.Active)
            {
                throw new DomError("TransactionInactiveError", "The transaction is not active.");
            }
            var store = Db.FindStore(name) ?? throw new DomError("NotFoundError", "The specified object store was not found.");
            int at = Db.Stores.IndexOf(store);
            Db.Stores.RemoveAt(at);
            store.Deleted = true;
            foreach (var ix in store.Indexes)
            {
                ix.Deleted = true;
            }
            tx.AddUndo(() =>
            {
                store.Deleted = false;
                foreach (var ix in store.Indexes)
                {
                    ix.Deleted = false;
                }
                Db.Stores.Insert(Math.Min(at, Db.Stores.Count), store);
            });
            tx.AddOp(new PersistOp(OpKind.DeleteStore, Db.Name) { Store = name });
        }
    }
}
