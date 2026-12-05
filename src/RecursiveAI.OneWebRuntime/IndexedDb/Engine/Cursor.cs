using System;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>A cursor (IndexedDB §2.10): a position in an object store or index and the steps that move it.</summary>
/// <remarks>
/// Threading: event-loop thread of the transaction's client. The cursor keeps its place as a key (and, for an index, the referenced
/// record's key), not as a pointer into the data, so records added or removed between steps never invalidate it: every step looks the
/// next record up again, as the specification's "iterate a cursor" does.
/// </remarks>
internal sealed class Cursor
{
    internal Cursor(StoreHandle store, IndexHandle? index, CursorDirection direction, KeyRange range, bool keyOnly)
    {
        StoreHandle = store;
        IndexHandle = index;
        Direction = direction;
        Range = range;
        KeyOnly = keyOnly;
    }

    /// <summary>The store handle (the cursor's source for a store cursor; the index's store handle otherwise).</summary>
    public StoreHandle StoreHandle { get; }

    /// <summary>The index handle for an index cursor.</summary>
    public IndexHandle? IndexHandle { get; }

    /// <summary>The platform object for this cursor.</summary>
    public object? Wrapper { get; set; }

    /// <summary>The source handle: the index handle or the store handle.</summary>
    public object SourceHandle => (object?)IndexHandle ?? StoreHandle;

    /// <summary>The direction.</summary>
    public CursorDirection Direction { get; }

    /// <summary>The range.</summary>
    public KeyRange Range { get; }

    /// <summary>The key only flag.</summary>
    public bool KeyOnly { get; }

    /// <summary>The request the cursor was opened with and that carries every step's result.</summary>
    public Request? Request { get; internal set; }

    /// <summary>The key of the current record, or null before the first record and after the last.</summary>
    public Key? CurrentKey { get; private set; }

    /// <summary>The key of the current record in the object store.</summary>
    public Key? EffectiveKey { get; private set; }

    /// <summary>The value of the current record; null for a key cursor.</summary>
    public object? Value { get; private set; }

    /// <summary>True when the cursor holds a record and can be moved (IndexedDB "got value flag").</summary>
    public bool GotValue { get; private set; }

    private Transaction Tx => StoreHandle.Transaction;

    private IIdbValueModel Values => Tx.Client.Values;

    private bool IsIndex => IndexHandle is not null;

    private EntryList Records => IndexHandle is { } ih ? ih.Index.Records : StoreHandle.Store.Records;

    private Key? _position;
    private Key? _objectStorePosition;

    private bool SourceDeleted => StoreHandle.Store.Deleted || (IndexHandle?.IsDeleted ?? false);

    private bool IsForward => Direction is CursorDirection.Next or CursorDirection.NextUnique;

    /// <summary>IndexedDB §6.7 "iterate a cursor". Returns the cursor, or null when no record is left.</summary>
    internal object? Iterate(Key? key, Key? primaryKey, int count)
    {
        var list = Records;
        Entry? found = null;
        while (count > 0)
        {
            found = FindNext(list, key, primaryKey);
            if (found is null)
            {
                CurrentKey = null;
                if (IsIndex)
                {
                    _objectStorePosition = null;
                }
                if (!KeyOnly)
                {
                    Value = null;
                }
                return null;
            }
            _position = found.K;
            if (IsIndex)
            {
                _objectStorePosition = found.P;
            }
            count--;
            // A key and primary key to reach apply to the first step only; later steps of advance(count) follow from the position.
            key = null;
            primaryKey = null;
        }
        CurrentKey = found!.K;
        EffectiveKey = IsIndex ? found.P : found.K;
        if (!KeyOnly)
        {
            var bytes = IsIndex ? StoreHandle.Store.Records.Find(found.P)!.Value! : found.Value!;
            Value = Values.Deserialize(bytes);
        }
        GotValue = true;
        return this;
    }

    private Entry? FindNext(EntryList list, Key? key, Key? primaryKey)
    {
        int idx;
        switch (Direction)
        {
            case CursorDirection.Next:
            case CursorDirection.NextUnique:
                idx = list.FirstInRange(Range);
                if (key is not null)
                {
                    idx = Math.Max(idx, primaryKey is not null && Direction == CursorDirection.Next ? list.LowerBound(key, primaryKey) : list.LowerBound(key));
                }
                if (_position is not null)
                {
                    idx = Math.Max(idx, IsIndex && Direction == CursorDirection.Next ? list.UpperBound(_position, _objectStorePosition!) : list.UpperBound(_position));
                }
                return idx < list.Count && !Range.IsAbove(list[idx].K) ? list[idx] : null;
            default:
                idx = list.EndOfRange(Range) - 1;
                if (key is not null)
                {
                    idx = Math.Min(idx, (primaryKey is not null && Direction == CursorDirection.Prev ? list.UpperBound(key, primaryKey) : list.UpperBound(key)) - 1);
                }
                if (_position is not null)
                {
                    idx = Math.Min(idx, (IsIndex && Direction == CursorDirection.Prev ? list.LowerBound(_position, _objectStorePosition!) : list.LowerBound(_position)) - 1);
                }
                if (idx < 0 || Range.IsBelow(list[idx].K))
                {
                    return null;
                }
                // "prevunique" reports the first record of the key it stopped in.
                return Direction == CursorDirection.PrevUnique ? list[list.LowerBound(list[idx].K)] : list[idx];
        }
    }

    private void CheckMovable()
    {
        if (Tx.State != TransactionState.Active)
        {
            throw new DomError("TransactionInactiveError", "The transaction is not active.");
        }
        if (SourceDeleted)
        {
            throw new DomError("InvalidStateError", "The cursor's source or effective object store has been deleted.");
        }
    }

    private Request Move(Key? key, Key? primaryKey, int count)
    {
        GotValue = false;
        return Tx.PlaceRequest(SourceHandle, _ => Iterate(key, primaryKey, count), Request);
    }

    /// <summary>IndexedDB §4.9 <c>advance(count)</c>. <paramref name="count"/> is above zero (the caller throws <c>TypeError</c> for zero).</summary>
    public void Advance(uint count)
    {
        CheckMovable();
        if (!GotValue)
        {
            throw new DomError("InvalidStateError", "The cursor is being iterated or has iterated past its end.");
        }
        Move(null, null, (int)Math.Min(count, int.MaxValue));
    }

    /// <summary>IndexedDB §4.9 <c>continue(key)</c>.</summary>
    public void Continue(bool hasKey, object? keyArg)
    {
        CheckMovable();
        if (!GotValue)
        {
            throw new DomError("InvalidStateError", "The cursor is being iterated or has iterated past its end.");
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
            int cmp = Key.Compare(key!, _position!);
            if (IsForward ? cmp <= 0 : cmp >= 0)
            {
                throw new DomError("DataError", "The parameter is " + (IsForward ? "less than or equal to" : "greater than or equal to") + " this cursor's position.");
            }
        }
        Move(key, null, 1);
    }

    /// <summary>IndexedDB §4.9 <c>continuePrimaryKey(key, primaryKey)</c>.</summary>
    public void ContinuePrimaryKey(object? keyArg, object? primaryKeyArg)
    {
        CheckMovable();
        if (!IsIndex)
        {
            throw new DomError("InvalidAccessError", "The cursor's source is not an index.");
        }
        if (Direction is not (CursorDirection.Next or CursorDirection.Prev))
        {
            throw new DomError("InvalidAccessError", "The cursor's direction is not 'next' or 'prev'.");
        }
        if (!GotValue)
        {
            throw new DomError("InvalidStateError", "The cursor is being iterated or has iterated past its end.");
        }
        var k = Values.ToKey(keyArg);
        if (k.IsInvalid)
        {
            throw new DomError("DataError", "The key parameter is not a valid key.");
        }
        var p = Values.ToKey(primaryKeyArg);
        if (p.IsInvalid)
        {
            throw new DomError("DataError", "The primaryKey parameter is not a valid key.");
        }
        int cmp = Key.Compare(k.Key!, _position!);
        if (Direction == CursorDirection.Next)
        {
            if (cmp < 0 || (cmp == 0 && Key.Compare(p.Key!, _objectStorePosition!) <= 0))
            {
                throw new DomError("DataError", "The key and primaryKey parameters are before the cursor's position.");
            }
        }
        else if (cmp > 0 || (cmp == 0 && Key.Compare(p.Key!, _objectStorePosition!) >= 0))
        {
            throw new DomError("DataError", "The key and primaryKey parameters are after the cursor's position.");
        }
        Move(k.Key, p.Key, 1);
    }

    /// <summary>IndexedDB §4.9 <c>update(value)</c>.</summary>
    public Request Update(object? value)
    {
        if (Tx.State != TransactionState.Active)
        {
            throw new DomError("TransactionInactiveError", "The transaction is not active.");
        }
        if (Tx.Mode == TransactionMode.ReadOnly)
        {
            throw new DomError("ReadOnlyError", "The transaction is read-only.");
        }
        if (SourceDeleted)
        {
            throw new DomError("InvalidStateError", "The cursor's source or effective object store has been deleted.");
        }
        if (!GotValue)
        {
            throw new DomError("InvalidStateError", "The cursor is being iterated or has iterated past its end.");
        }
        if (KeyOnly)
        {
            throw new DomError("InvalidStateError", "The cursor is a key cursor.");
        }
        byte[] bytes;
        object? clone;
        Tx.State = TransactionState.Inactive;
        try
        {
            bytes = Values.Serialize(value);
            clone = Values.Deserialize(bytes);
        }
        finally
        {
            if (Tx.State == TransactionState.Inactive)
            {
                Tx.State = TransactionState.Active;
            }
        }
        var store = StoreHandle.Store;
        var effective = EffectiveKey!;
        if (store.KeyPath is { } kp)
        {
            var status = kp.Extract(clone, Values, false, out var kpk);
            if (status != ExtractStatus.Key || Key.Compare(kpk!, effective) != 0)
            {
                throw new DomError("DataError", "The effective object store of this cursor uses in-line keys and the key of the new value is not the cursor's key.");
            }
        }
        return Tx.PlaceRequest(this, t => Ops.StoreRecord(t, store, clone, bytes, effective, false));
    }

    /// <summary>IndexedDB §4.9 <c>delete()</c>.</summary>
    public Request Delete()
    {
        if (Tx.State != TransactionState.Active)
        {
            throw new DomError("TransactionInactiveError", "The transaction is not active.");
        }
        if (Tx.Mode == TransactionMode.ReadOnly)
        {
            throw new DomError("ReadOnlyError", "The transaction is read-only.");
        }
        if (SourceDeleted)
        {
            throw new DomError("InvalidStateError", "The cursor's source or effective object store has been deleted.");
        }
        if (!GotValue)
        {
            throw new DomError("InvalidStateError", "The cursor is being iterated or has iterated past its end.");
        }
        if (KeyOnly)
        {
            throw new DomError("InvalidStateError", "The cursor is a key cursor.");
        }
        var store = StoreHandle.Store;
        var range = KeyRange.Only(EffectiveKey!);
        return Tx.PlaceRequest(this, t => Ops.DeleteRange(t, store, range));
    }
}
