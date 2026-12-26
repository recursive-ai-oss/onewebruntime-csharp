using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>The kind of items a multi-item retrieval returns (IndexedDB §5.12).</summary>
internal enum RetrieveKind
{
    /// <summary>The values.</summary>
    Value,
    /// <summary>The keys (record keys for a store; the referenced primary keys for an index).</summary>
    Key,
    /// <summary>Key, primary key and value together; each item is a <see cref="RecordSnapshot"/>.</summary>
    Record,
}

/// <summary>A record snapshot (IndexedDB §2.12): the key, the primary key and the value of one record, as script values.</summary>
/// <param name="Key">The record key, or the index key for an index record.</param>
/// <param name="PrimaryKey">The record key.</param>
/// <param name="Value">The value.</param>
internal sealed record RecordSnapshot(object? Key, object? PrimaryKey, object? Value);

/// <summary>The direction of a cursor or multi-item retrieval (IndexedDB §4.9).</summary>
internal enum CursorDirection
{
    /// <summary>Ascending.</summary>
    Next,
    /// <summary>Ascending, skipping duplicate index keys.</summary>
    NextUnique,
    /// <summary>Descending.</summary>
    Prev,
    /// <summary>Descending, skipping duplicate index keys.</summary>
    PrevUnique,
}

/// <summary>
/// An object store handle (IndexedDB §2.2.1): a transaction's view of a store. All methods follow the steps of the matching
/// <c>IDBObjectStore</c> method and throw <see cref="DomError"/> where the steps throw a <c>DOMException</c>.
/// </summary>
/// <remarks>Threading: event-loop thread of the transaction's client.</remarks>
internal sealed class StoreHandle
{
    private readonly Dictionary<IndexState, IndexHandle> _indexHandles = [];
    private string _name;

    internal StoreHandle(Transaction tx, StoreState store)
    {
        Transaction = tx;
        Store = store;
        _name = store.Name;
    }

    /// <summary>The transaction.</summary>
    public Transaction Transaction { get; }

    /// <summary>The store.</summary>
    public StoreState Store { get; }

    /// <summary>The platform object for this handle.</summary>
    public object? Wrapper { get; set; }

    private IIdbValueModel Values => Transaction.Client.Values;

    /// <summary>The name: live while the transaction is, then frozen.</summary>
    public string Name => Transaction.State == TransactionState.Finished ? _name : (_name = Store.Name);

    /// <summary>Reverts the cached names after an aborted upgrade transaction (IndexedDB §5.8).</summary>
    internal void SyncNames()
    {
        if (!Store.Deleted)
        {
            _name = Store.Name;
        }
        foreach (var h in _indexHandles.Values)
        {
            h.SyncName();
        }
    }

    /// <summary>The names of the indexes, sorted.</summary>
    public IReadOnlyList<string> IndexNames
    {
        get
        {
            var names = new List<string>();
            foreach (var ix in Store.Indexes)
            {
                if (!ix.Deleted)
                {
                    names.Add(ix.Name);
                }
            }
            names.Sort(string.CompareOrdinal);
            return names;
        }
    }

    /// <summary>IndexedDB §4.5 <c>name</c> setter.</summary>
    public void Rename(string name)
    {
        lock (Transaction.Connection.Backend.Gate)
        {
            if (Store.Deleted)
            {
                throw new DomError("InvalidStateError", "The object store has been deleted.");
            }
            if (!Transaction.IsUpgrade)
            {
                throw new DomError("InvalidStateError", "The object store can only be renamed in a version change transaction.");
            }
            if (Transaction.State != TransactionState.Active)
            {
                throw new DomError("TransactionInactiveError", "The transaction is not active.");
            }
            if (string.Equals(Store.Name, name, StringComparison.Ordinal))
            {
                return;
            }
            var db = Transaction.Db;
            if (db.FindStore(name) is not null)
            {
                throw new DomError("ConstraintError", "An object store with the specified name already exists.");
            }
            string old = Store.Name;
            SetStoreName(db, Store, name);
            Transaction.AddUndo(() => SetStoreName(db, Store, old));
            Transaction.AddOp(new PersistOp(OpKind.RenameStore, db.Name) { Store = old, NewName = name });
            _name = name;
        }
    }

    private static void SetStoreName(DatabaseState db, StoreState store, string name)
    {
        store.Name = name;
        db.Stores.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
    }

    private void CheckActive(bool write)
    {
        if (Store.Deleted)
        {
            throw new DomError("InvalidStateError", "The object store has been deleted.");
        }
        if (Transaction.State != TransactionState.Active)
        {
            throw new DomError("TransactionInactiveError", "The transaction is not active.");
        }
        if (write && Transaction.Mode == TransactionMode.ReadOnly)
        {
            throw new DomError("ReadOnlyError", "The transaction is read-only.");
        }
    }

    /// <summary>IndexedDB §4.5 "add or put".</summary>
    /// <param name="value">The value to store.</param>
    /// <param name="hasKey">True when a key argument was given.</param>
    /// <param name="keyArg">The key argument, when given.</param>
    /// <param name="noOverwrite">True for <c>add()</c>.</param>
    public Request Put(object? value, bool hasKey, object? keyArg, bool noOverwrite)
    {
        CheckActive(write: true);
        if (Store.KeyPath is not null && hasKey)
        {
            throw new DomError("DataError", "The object store uses in-line keys and the key parameter was provided.");
        }
        if (Store.KeyPath is null && !Store.AutoIncrement && !hasKey)
        {
            throw new DomError("DataError", "The object store uses out-of-line keys and has no key generator and the key parameter was not provided.");
        }
        Key? key = null;
        if (hasKey)
        {
            var c = Values.ToKey(keyArg);
            if (c.IsInvalid)
            {
                throw new DomError("DataError", "The parameter is not a valid key.");
            }
            key = c.Key;
        }
        // IndexedDB §5.11: the transaction is inactive while the value is cloned, so getters cannot place requests.
        byte[] bytes;
        object? clone;
        Transaction.State = TransactionState.Inactive;
        try
        {
            bytes = Values.Serialize(value);
            clone = Values.Deserialize(bytes);
        }
        finally
        {
            if (Transaction.State == TransactionState.Inactive)
            {
                Transaction.State = TransactionState.Active;
            }
        }
        if (Store.KeyPath is { } kp)
        {
            switch (kp.Extract(clone, Values, false, out var kpk))
            {
                case ExtractStatus.Invalid:
                    throw new DomError("DataError", "The key path yields a value that is not a valid key.");
                case ExtractStatus.Key:
                    key = kpk;
                    break;
                default:
                    if (!Store.AutoIncrement)
                    {
                        throw new DomError("DataError", "Evaluating the object store's key path did not yield a value.");
                    }
                    if (!Values.CanInject(clone, kp.Single!))
                    {
                        throw new DomError("DataError", "A value could not be injected for the object store's key path.");
                    }
                    break;
            }
        }
        var store = Store;
        return Transaction.PlaceRequest(this, tx => Ops.StoreRecord(tx, store, clone, bytes, key, noOverwrite));
    }

    /// <summary>IndexedDB §4.5 <c>delete(query)</c>.</summary>
    public Request Delete(object? query)
    {
        CheckActive(write: true);
        var range = Ops.ToRange(Values, query, nullDisallowed: true);
        var store = Store;
        return Transaction.PlaceRequest(this, tx => Ops.DeleteRange(tx, store, range));
    }

    /// <summary>IndexedDB §4.5 <c>clear()</c>.</summary>
    public Request Clear()
    {
        CheckActive(write: true);
        var store = Store;
        return Transaction.PlaceRequest(this, tx => Ops.Clear(tx, store));
    }

    /// <summary>IndexedDB §4.5 <c>get(query)</c>.</summary>
    public Request Get(object? query)
    {
        CheckActive(write: false);
        var range = Ops.ToRange(Values, query, nullDisallowed: true);
        var store = Store;
        return Transaction.PlaceRequest(this, tx => Ops.RetrieveValue(tx, store.Records, range, null));
    }

    /// <summary>IndexedDB §4.5 <c>getKey(query)</c>.</summary>
    public Request GetKey(object? query)
    {
        CheckActive(write: false);
        var range = Ops.ToRange(Values, query, nullDisallowed: true);
        var store = Store;
        return Transaction.PlaceRequest(this, tx => Ops.RetrieveKey(tx, store.Records, range, false));
    }

    /// <summary>IndexedDB §5.12 "create a request to retrieve multiple items" for a store.</summary>
    public Request GetAll(RetrieveKind kind, object? query, CursorDirection direction, uint count)
    {
        CheckActive(write: false);
        var range = Ops.ToRange(Values, query, nullDisallowed: false);
        var store = Store;
        return Transaction.PlaceRequest(this, tx => Ops.RetrieveMany(tx, store.Records, null, range, kind, direction, count));
    }

    /// <summary>IndexedDB §4.5 <c>count(query)</c>.</summary>
    public Request Count(object? query)
    {
        CheckActive(write: false);
        var range = Ops.ToRange(Values, query, nullDisallowed: false);
        var store = Store;
        return Transaction.PlaceRequest(this, tx => Ops.Count(store.Records, range));
    }

    /// <summary>IndexedDB §4.5 <c>openCursor</c> and <c>openKeyCursor</c>.</summary>
    public Request OpenCursor(object? query, CursorDirection direction, bool keyOnly)
    {
        CheckActive(write: false);
        var range = Ops.ToRange(Values, query, nullDisallowed: false);
        var cursor = new Cursor(this, null, direction, range, keyOnly);
        var req = Transaction.PlaceRequest(this, tx => cursor.Iterate(null, null, 1));
        cursor.Request = req;
        return req;
    }

    /// <summary>IndexedDB §4.5 <c>index(name)</c>: the one handle per index of this store handle.</summary>
    public IndexHandle Index(string name)
    {
        if (Store.Deleted)
        {
            throw new DomError("InvalidStateError", "The object store has been deleted.");
        }
        if (Transaction.State == TransactionState.Finished)
        {
            throw new DomError("InvalidStateError", "The transaction has finished.");
        }
        var ix = Store.FindIndex(name);
        if (ix is null || ix.Deleted)
        {
            throw new DomError("NotFoundError", "The specified index was not found.");
        }
        return GetIndexHandle(ix);
    }

    internal IndexHandle GetIndexHandle(IndexState ix)
    {
        if (!_indexHandles.TryGetValue(ix, out var h))
        {
            _indexHandles[ix] = h = new IndexHandle(this, ix);
        }
        return h;
    }

    /// <summary>IndexedDB §4.5 <c>createIndex(name, keyPath, options)</c>.</summary>
    /// <param name="name">The index name.</param>
    /// <param name="keyPath">A string or a list of strings.</param>
    /// <param name="unique">The unique flag.</param>
    /// <param name="multiEntry">The multiEntry flag.</param>
    public IndexHandle CreateIndex(string name, object keyPath, bool unique, bool multiEntry)
    {
        lock (Transaction.Connection.Backend.Gate)
        {
            if (!Transaction.IsUpgrade)
            {
                throw new DomError("InvalidStateError", "The index can only be created in a version change transaction.");
            }
            if (Store.Deleted)
            {
                throw new DomError("InvalidStateError", "The object store has been deleted.");
            }
            if (Transaction.State != TransactionState.Active)
            {
                throw new DomError("TransactionInactiveError", "The transaction is not active.");
            }
            if (Store.FindIndex(name) is { Deleted: false })
            {
                throw new DomError("ConstraintError", "An index with the specified name already exists.");
            }
            var kp = keyPath switch
            {
                string s => KeyPath.FromString(s),
                IReadOnlyList<string> l => KeyPath.FromList(l),
                _ => null,
            } ?? throw new DomError("SyntaxError", "The keyPath argument contains an invalid key path.");
            if (kp.IsSequence && multiEntry)
            {
                throw new DomError("InvalidAccessError", "The keyPath argument is a sequence and multiEntry is true.");
            }
            var store = Store;
            var ix = new IndexState(store, name, kp, unique, multiEntry) { Populated = false };
            int at = store.Indexes.FindIndex(i => string.CompareOrdinal(i.Name, name) > 0);
            store.Indexes.Insert(at < 0 ? store.Indexes.Count : at, ix);
            var tx = Transaction;
            tx.AddUndo(() =>
            {
                store.Indexes.Remove(ix);
                ix.Deleted = true;
            });
            tx.AddOp(new PersistOp(OpKind.CreateIndex, tx.Db.Name) { Store = store.Name, Index = name, KeyPath = kp.Encode(), FlagA = unique, FlagB = multiEntry });
            // The index is filled by a step queued behind the requests already placed (IndexedDB §4.5, notes of createIndex()).
            var populate = tx.PlaceRequest(null, t => Ops.PopulateIndex(t, ix));
            populate.Silent = true;
            return GetIndexHandle(ix);
        }
    }

    /// <summary>IndexedDB §4.5 <c>deleteIndex(name)</c>.</summary>
    public void DeleteIndex(string name)
    {
        lock (Transaction.Connection.Backend.Gate)
        {
            if (!Transaction.IsUpgrade)
            {
                throw new DomError("InvalidStateError", "The index can only be deleted in a version change transaction.");
            }
            if (Store.Deleted)
            {
                throw new DomError("InvalidStateError", "The object store has been deleted.");
            }
            if (Transaction.State != TransactionState.Active)
            {
                throw new DomError("TransactionInactiveError", "The transaction is not active.");
            }
            var ix = Store.FindIndex(name);
            if (ix is null || ix.Deleted)
            {
                throw new DomError("NotFoundError", "The specified index was not found.");
            }
            var store = Store;
            int at = store.Indexes.IndexOf(ix);
            store.Indexes.RemoveAt(at);
            ix.Deleted = true;
            var tx = Transaction;
            tx.AddUndo(() =>
            {
                ix.Deleted = false;
                store.Indexes.Insert(Math.Min(at, store.Indexes.Count), ix);
            });
            tx.AddOp(new PersistOp(OpKind.DeleteIndex, tx.Db.Name) { Store = store.Name, Index = name });
        }
    }
}

/// <summary>An index handle (IndexedDB §2.6.1): a store handle's view of an index.</summary>
/// <remarks>Threading: event-loop thread of the transaction's client.</remarks>
internal sealed class IndexHandle
{
    private string _name;

    internal IndexHandle(StoreHandle store, IndexState index)
    {
        StoreHandle = store;
        Index = index;
        _name = index.Name;
    }

    /// <summary>The store handle the index was obtained from (IDBIndex.objectStore).</summary>
    public StoreHandle StoreHandle { get; }

    /// <summary>The index.</summary>
    public IndexState Index { get; }

    /// <summary>The platform object for this handle.</summary>
    public object? Wrapper { get; set; }

    private Transaction Tx => StoreHandle.Transaction;

    private IIdbValueModel Values => Tx.Client.Values;

    /// <summary>The name: live while the transaction is, then frozen.</summary>
    public string Name => Tx.State == TransactionState.Finished ? _name : (_name = Index.Name);

    internal void SyncName()
    {
        if (!Index.Deleted)
        {
            _name = Index.Name;
        }
    }

    /// <summary>True when the index or its store has been deleted.</summary>
    public bool IsDeleted => Index.Deleted || Index.Store.Deleted;

    /// <summary>IndexedDB §4.6 <c>name</c> setter.</summary>
    public void Rename(string name)
    {
        lock (Tx.Connection.Backend.Gate)
        {
            if (!Tx.IsUpgrade)
            {
                throw new DomError("InvalidStateError", "The index can only be renamed in a version change transaction.");
            }
            if (Tx.State != TransactionState.Active)
            {
                throw new DomError("TransactionInactiveError", "The transaction is not active.");
            }
            if (IsDeleted)
            {
                throw new DomError("InvalidStateError", "The index or its object store has been deleted.");
            }
            if (string.Equals(Index.Name, name, StringComparison.Ordinal))
            {
                return;
            }
            if (Index.Store.FindIndex(name) is { Deleted: false })
            {
                throw new DomError("ConstraintError", "An index with the specified name already exists.");
            }
            string old = Index.Name;
            var store = Index.Store;
            SetName(store, Index, name);
            Tx.AddUndo(() => SetName(store, Index, old));
            Tx.AddOp(new PersistOp(OpKind.RenameIndex, Tx.Db.Name) { Store = store.Name, Index = old, NewName = name });
            _name = name;
        }
    }

    private static void SetName(StoreState store, IndexState ix, string name)
    {
        ix.Name = name;
        store.Indexes.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
    }

    private void CheckActive()
    {
        if (IsDeleted)
        {
            throw new DomError("InvalidStateError", "The index or its object store has been deleted.");
        }
        if (Tx.State != TransactionState.Active)
        {
            throw new DomError("TransactionInactiveError", "The transaction is not active.");
        }
    }

    /// <summary>IndexedDB §4.6 <c>get(query)</c>.</summary>
    public Request Get(object? query)
    {
        CheckActive();
        var range = Ops.ToRange(Values, query, nullDisallowed: true);
        var ix = Index;
        return Tx.PlaceRequest(this, t => Ops.RetrieveValue(t, ix.Records, range, ix.Store));
    }

    /// <summary>IndexedDB §4.6 <c>getKey(query)</c>.</summary>
    public Request GetKey(object? query)
    {
        CheckActive();
        var range = Ops.ToRange(Values, query, nullDisallowed: true);
        var ix = Index;
        return Tx.PlaceRequest(this, t => Ops.RetrieveKey(t, ix.Records, range, true));
    }

    /// <summary>IndexedDB §5.12 for an index.</summary>
    public Request GetAll(RetrieveKind kind, object? query, CursorDirection direction, uint count)
    {
        CheckActive();
        var range = Ops.ToRange(Values, query, nullDisallowed: false);
        var ix = Index;
        return Tx.PlaceRequest(this, t => Ops.RetrieveMany(t, ix.Records, ix.Store, range, kind, direction, count));
    }

    /// <summary>IndexedDB §4.6 <c>count(query)</c>.</summary>
    public Request Count(object? query)
    {
        CheckActive();
        var range = Ops.ToRange(Values, query, nullDisallowed: false);
        var ix = Index;
        return Tx.PlaceRequest(this, t => Ops.Count(ix.Records, range));
    }

    /// <summary>IndexedDB §4.6 <c>openCursor</c> and <c>openKeyCursor</c>.</summary>
    public Request OpenCursor(object? query, CursorDirection direction, bool keyOnly)
    {
        CheckActive();
        var range = Ops.ToRange(Values, query, nullDisallowed: false);
        var cursor = new Cursor(StoreHandle, this, direction, range, keyOnly);
        var req = Tx.PlaceRequest(this, t => cursor.Iterate(null, null, 1));
        cursor.Request = req;
        return req;
    }
}
