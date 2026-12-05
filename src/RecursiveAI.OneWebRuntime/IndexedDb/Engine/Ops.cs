using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>The database operations of IndexedDB §6, run when a request is processed. Each throws <see cref="DomError"/> where the operation "failed with" an exception; the caller reverts that operation's changes.</summary>
internal static class Ops
{
    /// <summary>IndexedDB §2.9 "convert a value to a key range".</summary>
    public static KeyRange ToRange(IIdbValueModel model, object? query, bool nullDisallowed)
    {
        if (query is KeyRange kr)
        {
            return kr;
        }
        if (query is null or IdbUndefined)
        {
            if (nullDisallowed)
            {
                throw new DomError("DataError", "The parameter is not a valid key or key range.");
            }
            return KeyRange.Unbounded;
        }
        var c = model.ToKey(query);
        if (c.IsInvalid)
        {
            throw new DomError("DataError", "The parameter is not a valid key or key range.");
        }
        return KeyRange.Only(c.Key!);
    }

    // IndexedDB §2.11 "generate a key".
    private static void SetGenerator(Transaction tx, StoreState store, long value)
    {
        long old = store.CurrentNumber;
        store.CurrentNumber = value;
        tx.AddUndo(() => store.CurrentNumber = old);
        tx.AddOp(new PersistOp(OpKind.SetKeyGenerator, tx.Db.Name) { Store = store.Name, Number = value });
    }

    // IndexedDB §2.11 "possibly update the key generator".
    private static void UpdateGenerator(Transaction tx, StoreState store, Key key)
    {
        if (key.Type != KeyType.Number)
        {
            return;
        }
        double v = Math.Floor(Math.Min(key.Number, StoreState.MaxGeneratorValue));
        if (v >= store.CurrentNumber)
        {
            SetGenerator(tx, store, (long)v + 1);
        }
    }

    /// <summary>IndexedDB §6.1 "store a record into an object store". Returns the key as a script value.</summary>
    public static object? StoreRecord(Transaction tx, StoreState store, object? clone, byte[] bytes, Key? key, bool noOverwrite)
    {
        var model = tx.Client.Values;
        if (store.AutoIncrement)
        {
            if (key is null)
            {
                if (store.CurrentNumber > StoreState.MaxGeneratorValue)
                {
                    throw new DomError("ConstraintError", "The key generator has reached its maximum value.");
                }
                key = Key.FromNumber(store.CurrentNumber);
                SetGenerator(tx, store, store.CurrentNumber + 1);
                if (store.KeyPath is { } kp)
                {
                    model.Inject(clone, kp.Single!, key);
                    bytes = model.Serialize(clone);
                }
            }
            else
            {
                UpdateGenerator(tx, store, key);
            }
        }
        if (key is null)
        {
            throw new DomError("DataError", "No key for the record.");
        }
        var existing = store.Records.Find(key);
        if (existing is not null)
        {
            if (noOverwrite)
            {
                throw new DomError("ConstraintError", "A record with the given key already exists in the object store.");
            }
            RemoveRecord(tx, store, existing);
        }
        var entry = new Entry(key, key, bytes);
        store.Records.Insert(entry);
        tx.AddUndo(() => store.Records.Remove(entry.K, entry.P));
        tx.AddOp(new PersistOp(OpKind.PutRecord, tx.Db.Name) { Store = store.Name, KeyBytes = key.Encode(), ValueBytes = bytes });
        foreach (var ix in store.Indexes.ToArray())
        {
            if (!ix.Deleted && ix.Populated)
            {
                AddIndexEntries(tx, ix, clone, key);
            }
        }
        return model.FromKey(key);
    }

    // The index loop of IndexedDB §6.1.
    private static void AddIndexEntries(Transaction tx, IndexState ix, object? value, Key primary)
    {
        var model = tx.Client.Values;
        if (ix.KeyPath.Extract(value, model, ix.MultiEntry, out var ik) != ExtractStatus.Key)
        {
            return;
        }
        if (ix.MultiEntry && ik!.Type == KeyType.Array)
        {
            if (ix.Unique)
            {
                foreach (var sub in ik.Items!)
                {
                    if (ix.Records.Contains(sub))
                    {
                        throw new DomError("ConstraintError", "Unable to add key to index '" + ix.Name + "': at least one key does not satisfy the uniqueness requirements.");
                    }
                }
            }
            foreach (var sub in ik.Items!)
            {
                AddIndexEntry(tx, ix, sub, primary);
            }
            return;
        }
        if (ix.Unique && ix.Records.Contains(ik!))
        {
            throw new DomError("ConstraintError", "Unable to add key to index '" + ix.Name + "': at least one key does not satisfy the uniqueness requirements.");
        }
        AddIndexEntry(tx, ix, ik!, primary);
    }

    private static void AddIndexEntry(Transaction tx, IndexState ix, Key ik, Key primary)
    {
        var e = new Entry(ik, primary, null);
        ix.Records.Insert(e);
        tx.AddUndo(() => ix.Records.Remove(e.K, e.P));
        tx.AddOp(new PersistOp(OpKind.PutIndexRecord, tx.Db.Name) { Store = ix.Store.Name, Index = ix.Name, KeyBytes = ik.Encode(), ValueBytes = primary.Encode() });
    }

    // IndexedDB §6.4: removes one record and every index record that points at it.
    private static void RemoveRecord(Transaction tx, StoreState store, Entry entry)
    {
        int i = store.Records.LowerBound(entry.K);
        store.Records.RemoveAt(i);
        tx.AddUndo(() => store.Records.Insert(entry));
        tx.AddOp(new PersistOp(OpKind.DeleteRecord, tx.Db.Name) { Store = store.Name, KeyBytes = entry.K.Encode() });
        foreach (var ix in store.Indexes)
        {
            foreach (var ik in ix.Records.KeysFor(entry.K))
            {
                ix.Records.Remove(ik, entry.K);
                var ixc = ix;
                var ikc = ik;
                var pk = entry.K;
                tx.AddUndo(() => ixc.Records.Insert(new Entry(ikc, pk, null)));
                tx.AddOp(new PersistOp(OpKind.DeleteIndexRecord, tx.Db.Name) { Store = store.Name, Index = ix.Name, KeyBytes = ik.Encode(), ValueBytes = pk.Encode() });
            }
        }
    }

    /// <summary>IndexedDB §6.4 "delete records from an object store".</summary>
    public static object? DeleteRange(Transaction tx, StoreState store, KeyRange range)
    {
        int start = store.Records.FirstInRange(range);
        int end = store.Records.EndOfRange(range);
        var doomed = new List<Entry>();
        for (int i = start; i < end; i++)
        {
            doomed.Add(store.Records[i]);
        }
        foreach (var e in doomed)
        {
            RemoveRecord(tx, store, e);
        }
        return IdbUndefined.Value;
    }

    /// <summary>IndexedDB §6.6 "clear an object store".</summary>
    public static object? Clear(Transaction tx, StoreState store)
    {
        var records = new List<Entry>(store.Records.ToArray());
        var indexRecords = new List<(IndexState Index, List<Entry> Entries)>();
        foreach (var ix in store.Indexes)
        {
            indexRecords.Add((ix, new List<Entry>(ix.Records.ToArray())));
            ix.Records.Clear();
        }
        store.Records.Clear();
        tx.AddUndo(() =>
        {
            store.Records.Load(records);
            foreach (var (ix, entries) in indexRecords)
            {
                ix.Records.Load(entries);
            }
        });
        tx.AddOp(new PersistOp(OpKind.ClearStore, tx.Db.Name) { Store = store.Name });
        return IdbUndefined.Value;
    }

    /// <summary>
    /// Fills a new index from the records already in its store (the queued step behind <c>createIndex()</c>). A record that breaks the
    /// index's uniqueness fails with <c>ConstraintError</c>, which aborts the upgrade transaction.
    /// </summary>
    public static object? PopulateIndex(Transaction tx, IndexState ix)
    {
        var model = tx.Client.Values;
        foreach (var e in ix.Store.Records.ToArray())
        {
            AddIndexEntries(tx, ix, model.Deserialize(e.Value!), e.K);
        }
        ix.Populated = true;
        tx.AddUndo(() => ix.Populated = false);
        return IdbUndefined.Value;
    }

    /// <summary>IndexedDB §6.2/§6.3 "retrieve a value from an object store" and "retrieve a referenced value from an index".</summary>
    public static object? RetrieveValue(Transaction tx, EntryList list, KeyRange range, StoreState? viaStore)
    {
        var e = FirstIn(list, range);
        if (e is null)
        {
            return IdbUndefined.Value;
        }
        return tx.Client.Values.Deserialize(ValueOf(e, viaStore));
    }

    /// <summary>IndexedDB §6.2/§6.3 "retrieve a key from an object store" and "retrieve a value from an index".</summary>
    public static object? RetrieveKey(Transaction tx, EntryList list, KeyRange range, bool isIndex)
    {
        var e = FirstIn(list, range);
        return e is null ? IdbUndefined.Value : tx.Client.Values.FromKey(isIndex ? e.P : e.K);
    }

    private static Entry? FirstIn(EntryList list, KeyRange range)
    {
        int i = list.FirstInRange(range);
        return i < list.Count && !range.IsAbove(list[i].K) ? list[i] : null;
    }

    private static byte[] ValueOf(Entry e, StoreState? viaStore) =>
        viaStore is null ? e.Value! : viaStore.Records.Find(e.P)!.Value!;

    /// <summary>IndexedDB §6.5 "count the records in a range".</summary>
    public static object? Count(EntryList list, KeyRange range) => (double)Math.Max(0, list.EndOfRange(range) - list.FirstInRange(range));

    /// <summary>The records a multi-item retrieval or a unique-direction cursor visits, in the order they are returned.</summary>
    internal static List<Entry> Select(EntryList list, KeyRange range, CursorDirection direction, uint count)
    {
        int start = list.FirstInRange(range);
        int end = Math.Max(start, list.EndOfRange(range));
        int limit = count == 0 ? int.MaxValue : (int)Math.Min(count, int.MaxValue);
        var result = new List<Entry>();
        switch (direction)
        {
            case CursorDirection.Next:
                for (int i = start; i < end && result.Count < limit; i++)
                {
                    result.Add(list[i]);
                }
                break;
            case CursorDirection.NextUnique:
                for (int i = start; i < end && result.Count < limit; i++)
                {
                    if (i > start && Key.Compare(list[i].K, list[i - 1].K) == 0)
                    {
                        continue;
                    }
                    result.Add(list[i]);
                }
                break;
            case CursorDirection.Prev:
                for (int i = end - 1; i >= start && result.Count < limit; i--)
                {
                    result.Add(list[i]);
                }
                break;
            default:
                // Each key's first record, last key first: the records "prevunique" visits.
                for (int i = end - 1; i >= start && result.Count < limit;)
                {
                    int j = i;
                    while (j > start && Key.Compare(list[j - 1].K, list[i].K) == 0)
                    {
                        j--;
                    }
                    result.Add(list[j]);
                    i = j - 1;
                }
                break;
        }
        return result;
    }

    /// <summary>IndexedDB §6.2/§6.3 "retrieve multiple items".</summary>
    public static object? RetrieveMany(Transaction tx, EntryList list, StoreState? viaStore, KeyRange range, RetrieveKind kind, CursorDirection direction, uint count)
    {
        var model = tx.Client.Values;
        var items = new List<object?>();
        foreach (var e in Select(list, range, direction, count))
        {
            switch (kind)
            {
                case RetrieveKind.Key:
                    items.Add(model.FromKey(viaStore is null ? e.K : e.P));
                    break;
                case RetrieveKind.Value:
                    items.Add(model.Deserialize(ValueOf(e, viaStore)));
                    break;
                default:
                    items.Add(new RecordSnapshot(model.FromKey(e.K), model.FromKey(e.P), model.Deserialize(ValueOf(e, viaStore))));
                    break;
            }
        }
        return items;
    }
}
