using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>
/// One record of an object store or an index. For an object store <see cref="K"/> is the record key, <see cref="P"/> is the same key and
/// <see cref="Value"/> holds the serialized value. For an index <see cref="K"/> is the index key, <see cref="P"/> the key of the
/// referenced record, and there is no value of its own.
/// </summary>
internal sealed class Entry(Key k, Key p, byte[]? value)
{
    /// <summary>The key records are ordered by.</summary>
    public Key K { get; } = k;

    /// <summary>The record key (store) or the referenced record's key (index): the secondary order.</summary>
    public Key P { get; } = p;

    /// <summary>The serialized value of a store record; null in an index.</summary>
    public byte[]? Value { get; set; } = value;
}

/// <summary>
/// The records of one object store or index, sorted ascending by (key, primary key) as IndexedDB §2.1 and §2.6 require. Binary search
/// finds positions, so a cursor can re-seek after every change instead of holding an iterator.
/// </summary>
/// <remarks>
/// Threading: event-loop thread. Insertion and removal move array elements, so a store of a few hundred thousand records edits in
/// microseconds; that is the limit the in-memory model is meant for.
/// </remarks>
internal sealed class EntryList
{
    private readonly List<Entry> _items = [];
    private readonly Dictionary<Key, List<Key>>? _byPrimary;

    /// <summary>Creates a list; an index list also tracks, per primary key, the index keys that refer to it.</summary>
    public EntryList(bool isIndex)
    {
        if (isIndex)
        {
            _byPrimary = [];
        }
    }

    /// <summary>Number of entries.</summary>
    public int Count => _items.Count;

    /// <summary>The entry at a position.</summary>
    public Entry this[int index] => _items[index];

    /// <summary>First position whose key is at least <paramref name="k"/>.</summary>
    public int LowerBound(Key k)
    {
        int lo = 0, hi = _items.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Key.Compare(_items[mid].K, k) < 0) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>First position whose key is greater than <paramref name="k"/>.</summary>
    public int UpperBound(Key k)
    {
        int lo = 0, hi = _items.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Key.Compare(_items[mid].K, k) <= 0) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>First position whose (key, primary key) is at least the pair.</summary>
    public int LowerBound(Key k, Key p)
    {
        int lo = 0, hi = _items.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Cmp(_items[mid], k, p) < 0) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>First position whose (key, primary key) is greater than the pair.</summary>
    public int UpperBound(Key k, Key p)
    {
        int lo = 0, hi = _items.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Cmp(_items[mid], k, p) <= 0) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private static int Cmp(Entry e, Key k, Key p)
    {
        int c = Key.Compare(e.K, k);
        return c != 0 ? c : Key.Compare(e.P, p);
    }

    /// <summary>The entry with exactly this key (object stores, where keys are unique), or null.</summary>
    public Entry? Find(Key k)
    {
        int i = LowerBound(k);
        return i < _items.Count && Key.Compare(_items[i].K, k) == 0 ? _items[i] : null;
    }

    /// <summary>True when an entry with this key exists.</summary>
    public bool Contains(Key k) => Find(k) is not null;

    /// <summary>Inserts an entry at its sorted position. For an index list the primary-key map is updated.</summary>
    public void Insert(Entry e)
    {
        int i = UpperBound(e.K, e.P);
        _items.Insert(i, e);
        if (_byPrimary is not null)
        {
            if (!_byPrimary.TryGetValue(e.P, out var keys))
            {
                _byPrimary[e.P] = keys = [];
            }
            keys.Add(e.K);
        }
    }

    /// <summary>Removes the entry at a position and returns it.</summary>
    public Entry RemoveAt(int index)
    {
        var e = _items[index];
        _items.RemoveAt(index);
        if (_byPrimary is not null && _byPrimary.TryGetValue(e.P, out var keys))
        {
            keys.RemoveAll(x => Key.Compare(x, e.K) == 0);
            if (keys.Count == 0)
            {
                _byPrimary.Remove(e.P);
            }
        }
        return e;
    }

    /// <summary>Removes the entry with exactly this (key, primary key) pair; false when absent.</summary>
    public bool Remove(Key k, Key p)
    {
        int i = LowerBound(k, p);
        if (i < _items.Count && Cmp(_items[i], k, p) == 0)
        {
            RemoveAt(i);
            return true;
        }
        return false;
    }

    /// <summary>For an index list: the index keys that refer to a primary key (a copy).</summary>
    public Key[] KeysFor(Key primary) =>
        _byPrimary is not null && _byPrimary.TryGetValue(primary, out var keys) ? keys.ToArray() : [];

    /// <summary>A copy of all entries, for rollback and rebuilds.</summary>
    public Entry[] ToArray() => _items.ToArray();

    /// <summary>Replaces the contents with entries read from storage, in any order.</summary>
    public void Load(List<Entry> entries)
    {
        Clear();
        entries.Sort((a, b) => Cmp(a, b.K, b.P));
        _items.AddRange(entries);
        if (_byPrimary is not null)
        {
            foreach (var e in entries)
            {
                if (!_byPrimary.TryGetValue(e.P, out var keys))
                {
                    _byPrimary[e.P] = keys = [];
                }
                keys.Add(e.K);
            }
        }
    }

    /// <summary>Removes every entry.</summary>
    public void Clear()
    {
        _items.Clear();
        _byPrimary?.Clear();
    }

    /// <summary>The first position whose key is inside the range, or Count.</summary>
    public int FirstInRange(KeyRange range) => range.Lower is null ? 0 : range.LowerOpen ? UpperBound(range.Lower) : LowerBound(range.Lower);

    /// <summary>One past the last position whose key is inside the range.</summary>
    public int EndOfRange(KeyRange range) => range.Upper is null ? _items.Count : range.UpperOpen ? LowerBound(range.Upper) : UpperBound(range.Upper);
}

/// <summary>An object store (IndexedDB §2.2) with its key generator (§2.11) and records.</summary>
internal sealed class StoreState(string name, KeyPath? keyPath, bool autoIncrement)
{
    /// <summary>The 2^53 limit of the key generator (IndexedDB §2.11).</summary>
    public const long MaxGeneratorValue = 9007199254740992;

    /// <summary>The store's name.</summary>
    public string Name { get; set; } = name;

    /// <summary>The key path, or null for out-of-line keys.</summary>
    public KeyPath? KeyPath { get; } = keyPath;

    /// <summary>True when the store has a key generator.</summary>
    public bool AutoIncrement { get; } = autoIncrement;

    /// <summary>The key generator's current number.</summary>
    public long CurrentNumber { get; set; } = 1;

    /// <summary>The records.</summary>
    public EntryList Records { get; } = new(isIndex: false);

    /// <summary>The indexes, sorted by name.</summary>
    public List<IndexState> Indexes { get; } = [];

    /// <summary>True once the store was deleted (or its creation rolled back).</summary>
    public bool Deleted { get; set; }

    /// <summary>The index with this name, or null.</summary>
    public IndexState? FindIndex(string name) => Indexes.Find(i => string.Equals(i.Name, name, StringComparison.Ordinal));
}

/// <summary>An index (IndexedDB §2.6).</summary>
internal sealed class IndexState(StoreState store, string name, KeyPath keyPath, bool unique, bool multiEntry)
{
    /// <summary>The referenced object store.</summary>
    public StoreState Store { get; } = store;

    /// <summary>The index's name.</summary>
    public string Name { get; set; } = name;

    /// <summary>The key path.</summary>
    public KeyPath KeyPath { get; } = keyPath;

    /// <summary>The unique flag.</summary>
    public bool Unique { get; } = unique;

    /// <summary>The multiEntry flag.</summary>
    public bool MultiEntry { get; } = multiEntry;

    /// <summary>The index records.</summary>
    public EntryList Records { get; } = new(isIndex: true);

    /// <summary>
    /// False between <c>createIndex()</c> and the queued step that fills it (IndexedDB §4.5, "createIndex" notes): writes that run
    /// earlier in the transaction do not touch an index that does not exist yet.
    /// </summary>
    public bool Populated { get; set; } = true;

    /// <summary>True once the index was deleted (or its creation rolled back), directly or with its store.</summary>
    public bool Deleted { get; set; }
}

/// <summary>A database (IndexedDB §2.1): name, version and object stores, plus the connections and the transaction bookkeeping.</summary>
internal sealed class DatabaseState(string name)
{
    /// <summary>The database name.</summary>
    public string Name { get; } = name;

    /// <summary>The version; zero for a database whose first upgrade has not committed.</summary>
    public long Version { get; set; }

    /// <summary>The object stores, sorted by name in code unit order.</summary>
    public List<StoreState> Stores { get; } = [];

    /// <summary>Open connections, including those with close pending.</summary>
    public List<IdbConnection> Connections { get; } = [];

    /// <summary>The live upgrade transaction, or null.</summary>
    public Transaction? UpgradeTransaction { get; set; }

    /// <summary>Transactions that are not finished, in creation order.</summary>
    public List<Transaction> LiveTransactions { get; } = [];

    /// <summary>The store with this name, or null.</summary>
    public StoreState? FindStore(string name) => Stores.Find(s => string.Equals(s.Name, name, StringComparison.Ordinal));
}
