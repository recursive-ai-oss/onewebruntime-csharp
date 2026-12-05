using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.IndexedDb;

/// <summary>
/// <c>IDBObjectStore</c> (IndexedDB §4.5): a transaction's view of an object store. Every operation checks the transaction's state
/// and returns a request; values are copied with the structured clone the document's value model provides. In C# a missing optional
/// <c>key</c> argument is <c>null</c>.
/// </summary>
/// <remarks>Threading: event-loop thread of the document. Members throw <c>WebDomException</c>s named as the spec's steps name them.</remarks>
public partial class IDBObjectStore
{
    private StoreHandle? _handle;

    internal StoreHandle Engine => _handle ?? throw new InvalidOperationException("This object store was not made by a transaction.");

    internal static IDBObjectStore For(StoreHandle handle)
    {
        if (handle.Wrapper is IDBObjectStore existing)
        {
            return existing;
        }
        var wrapper = new IDBObjectStore { _handle = handle };
        handle.Wrapper = wrapper;
        return wrapper;
    }

    /// <summary>The store's name. Setting it renames the store; only inside a <c>versionchange</c> transaction.</summary>
    public virtual partial string Name
    {
        get => Engine.Name;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            try
            {
                Engine.Rename(value);
            }
            catch (DomError e)
            {
                throw IdbErrors.ToException(e);
            }
        }
    }

    /// <summary>The key path: a string, a list of strings, or null for out-of-line keys.</summary>
    public virtual partial object? KeyPath => IdbConvert.KeyPathValue(Engine.Store.KeyPath);

    /// <summary>The names of the store's indexes, sorted; a snapshot.</summary>
    public virtual partial DOMStringList IndexNames => IdbConvert.Names(Engine.IndexNames);

    /// <summary>The transaction this handle belongs to.</summary>
    public virtual partial IDBTransaction Transaction => IDBTransaction.For(Engine.Transaction);

    /// <summary>True when the store generates keys.</summary>
    public virtual partial bool AutoIncrement => Engine.Store.AutoIncrement;

    private static IDBRequest Run(Func<Request> action)
    {
        try
        {
            return IDBRequest.For(action());
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Stores <paramref name="value"/>, replacing a record with the same key.</summary>
    /// <param name="value">The value to store; copied.</param>
    /// <param name="key">The key, for stores without a key path; null for in-line keys or a key generator.</param>
    public virtual partial IDBRequest Put(object? value, object? key) => Run(() => Engine.Put(value, key is not null, key, false));

    /// <summary>Stores <paramref name="value"/>; the request fails with <c>ConstraintError</c> when the key exists.</summary>
    /// <param name="value">The value to store; copied.</param>
    /// <param name="key">As for <see cref="Put(object?, object?)"/>.</param>
    public virtual partial IDBRequest Add(object? value, object? key) => Run(() => Engine.Put(value, key is not null, key, true));

    /// <summary>Deletes the records whose key is <paramref name="query"/> or in the range.</summary>
    /// <param name="query">A key or an <see cref="IDBKeyRange"/>.</param>
    public virtual partial IDBRequest Delete(object? query) => Run(() => Engine.Delete(IdbConvert.Query(query)));

    /// <summary>Deletes every record.</summary>
    public virtual partial IDBRequest Clear() => Run(Engine.Clear);

    /// <summary>The first value whose key matches; the result is null when none does.</summary>
    /// <param name="query">A key or an <see cref="IDBKeyRange"/>.</param>
    public virtual partial IDBRequest Get(object? query) => Run(() => Engine.Get(IdbConvert.Query(query)));

    /// <summary>The first key that matches.</summary>
    /// <param name="query">A key or an <see cref="IDBKeyRange"/>.</param>
    public virtual partial IDBRequest GetKey(object? query) => Run(() => Engine.GetKey(IdbConvert.Query(query)));

    /// <summary>The values that match, in key order (a list).</summary>
    /// <param name="queryOrOptions">A key, a range, or an <see cref="IDBGetAllOptions"/>.</param>
    /// <param name="count">The most records to return; null or 0 for all.</param>
    public virtual partial IDBRequest GetAll(object? queryOrOptions, uint? count) =>
        Run(() => { var a = IdbConvert.GetAllArguments(queryOrOptions, count); return Engine.GetAll(RetrieveKind.Value, a.Query, a.Direction, a.Count); });

    /// <summary>The keys that match, in order (a list).</summary>
    /// <param name="queryOrOptions">A key, a range, or an <see cref="IDBGetAllOptions"/>.</param>
    /// <param name="count">The most keys to return; null or 0 for all.</param>
    public virtual partial IDBRequest GetAllKeys(object? queryOrOptions, uint? count) =>
        Run(() => { var a = IdbConvert.GetAllArguments(queryOrOptions, count); return Engine.GetAll(RetrieveKind.Key, a.Query, a.Direction, a.Count); });

    /// <summary>The records that match as <see cref="IDBRecord"/>s (key, primary key and value).</summary>
    /// <param name="options">Query, count and direction.</param>
    public virtual partial IDBRequest GetAllRecords(IDBGetAllOptions? options) =>
        Run(() => { var a = IdbConvert.GetAllArguments(options ?? new IDBGetAllOptions(), null); return Engine.GetAll(RetrieveKind.Record, a.Query, a.Direction, a.Count); });

    /// <summary>The number of records that match.</summary>
    /// <param name="query">A key, a range, or null for all.</param>
    public virtual partial IDBRequest Count(object? query) => Run(() => Engine.Count(IdbConvert.Query(query)));

    /// <summary>Opens a cursor over the records that match; the request's result is an <see cref="IDBCursorWithValue"/> or null.</summary>
    /// <param name="query">A key, a range, or null for all.</param>
    /// <param name="direction">The iteration order.</param>
    public virtual partial IDBRequest OpenCursor(object? query, IDBCursorDirection direction) =>
        Run(() => Engine.OpenCursor(IdbConvert.Query(query), IdbConvert.Direction(direction), false));

    /// <summary>Opens a cursor over the keys that match; the request's result is an <see cref="IDBCursor"/> or null.</summary>
    /// <param name="query">A key, a range, or null for all.</param>
    /// <param name="direction">The iteration order.</param>
    public virtual partial IDBRequest OpenKeyCursor(object? query, IDBCursorDirection direction) =>
        Run(() => Engine.OpenCursor(IdbConvert.Query(query), IdbConvert.Direction(direction), true));

    /// <summary>The index named <paramref name="name"/>; the same object on every call.</summary>
    /// <param name="name">The index name.</param>
    public virtual partial IDBIndex Index(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            return IDBIndex.For(Engine.Index(name));
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Creates an index; only inside a <c>versionchange</c> transaction.</summary>
    /// <param name="name">The index name.</param>
    /// <param name="keyPath">A key path or a list of key paths.</param>
    /// <param name="options">The <c>unique</c> and <c>multiEntry</c> flags.</param>
    public virtual partial IDBIndex CreateIndex(string name, Union<string, IReadOnlyList<string>> keyPath, IDBIndexParameters? options)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            object path = keyPath.Is1 ? keyPath.As1() : keyPath.As2();
            return IDBIndex.For(Engine.CreateIndex(name, path, options?.Unique ?? false, options?.MultiEntry ?? false));
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Deletes an index; only inside a <c>versionchange</c> transaction.</summary>
    /// <param name="name">The index name.</param>
    public virtual partial void DeleteIndex(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            Engine.DeleteIndex(name);
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }
}

/// <summary><c>IDBIndex</c> (IndexedDB §4.6): an index of an object store, read through the same transaction.</summary>
/// <remarks>Threading: event-loop thread of the document.</remarks>
public partial class IDBIndex
{
    private IndexHandle? _handle;

    internal IndexHandle Engine => _handle ?? throw new InvalidOperationException("This index was not made by an object store.");

    internal static IDBIndex For(IndexHandle handle)
    {
        if (handle.Wrapper is IDBIndex existing)
        {
            return existing;
        }
        var wrapper = new IDBIndex { _handle = handle };
        handle.Wrapper = wrapper;
        return wrapper;
    }

    private static IDBRequest Run(Func<Request> action)
    {
        try
        {
            return IDBRequest.For(action());
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>The index's name. Setting it renames the index; only inside a <c>versionchange</c> transaction.</summary>
    public virtual partial string Name
    {
        get => Engine.Name;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            try
            {
                Engine.Rename(value);
            }
            catch (DomError e)
            {
                throw IdbErrors.ToException(e);
            }
        }
    }

    /// <summary>The object store the index was obtained from.</summary>
    public virtual partial IDBObjectStore ObjectStore => IDBObjectStore.For(Engine.StoreHandle);

    /// <summary>The key path: a string or a list of strings.</summary>
    public virtual partial object? KeyPath => IdbConvert.KeyPathValue(Engine.Index.KeyPath);

    /// <summary>True when an array key path's members each index the record.</summary>
    public virtual partial bool MultiEntry => Engine.Index.MultiEntry;

    /// <summary>True when the index rejects records with a key another record has.</summary>
    public virtual partial bool Unique => Engine.Index.Unique;

    /// <summary>The first value whose index key matches.</summary>
    /// <param name="query">A key or an <see cref="IDBKeyRange"/>.</param>
    public virtual partial IDBRequest Get(object? query) => Run(() => Engine.Get(IdbConvert.Query(query)));

    /// <summary>The primary key of the first record whose index key matches.</summary>
    /// <param name="query">A key or an <see cref="IDBKeyRange"/>.</param>
    public virtual partial IDBRequest GetKey(object? query) => Run(() => Engine.GetKey(IdbConvert.Query(query)));

    /// <summary>The values that match, in index order.</summary>
    /// <param name="queryOrOptions">A key, a range, or an <see cref="IDBGetAllOptions"/>.</param>
    /// <param name="count">The most records to return; null or 0 for all.</param>
    public virtual partial IDBRequest GetAll(object? queryOrOptions, uint? count) =>
        Run(() => { var a = IdbConvert.GetAllArguments(queryOrOptions, count); return Engine.GetAll(RetrieveKind.Value, a.Query, a.Direction, a.Count); });

    /// <summary>The primary keys of the records that match, in index order.</summary>
    /// <param name="queryOrOptions">A key, a range, or an <see cref="IDBGetAllOptions"/>.</param>
    /// <param name="count">The most keys to return; null or 0 for all.</param>
    public virtual partial IDBRequest GetAllKeys(object? queryOrOptions, uint? count) =>
        Run(() => { var a = IdbConvert.GetAllArguments(queryOrOptions, count); return Engine.GetAll(RetrieveKind.Key, a.Query, a.Direction, a.Count); });

    /// <summary>The records that match as <see cref="IDBRecord"/>s.</summary>
    /// <param name="options">Query, count and direction.</param>
    public virtual partial IDBRequest GetAllRecords(IDBGetAllOptions? options) =>
        Run(() => { var a = IdbConvert.GetAllArguments(options ?? new IDBGetAllOptions(), null); return Engine.GetAll(RetrieveKind.Record, a.Query, a.Direction, a.Count); });

    /// <summary>The number of records that match.</summary>
    /// <param name="query">A key, a range, or null for all.</param>
    public virtual partial IDBRequest Count(object? query) => Run(() => Engine.Count(IdbConvert.Query(query)));

    /// <summary>Opens a cursor over the index records that match.</summary>
    /// <param name="query">A key, a range, or null for all.</param>
    /// <param name="direction">The iteration order.</param>
    public virtual partial IDBRequest OpenCursor(object? query, IDBCursorDirection direction) =>
        Run(() => Engine.OpenCursor(IdbConvert.Query(query), IdbConvert.Direction(direction), false));

    /// <summary>Opens a cursor over the index keys that match.</summary>
    /// <param name="query">A key, a range, or null for all.</param>
    /// <param name="direction">The iteration order.</param>
    public virtual partial IDBRequest OpenKeyCursor(object? query, IDBCursorDirection direction) =>
        Run(() => Engine.OpenCursor(IdbConvert.Query(query), IdbConvert.Direction(direction), true));
}

/// <summary>
/// <c>IDBCursor</c> (IndexedDB §4.9): a position in an object store or index. The cursor's <see cref="Request"/> fires a
/// <c>success</c> event for every move; <c>Continue</c> and <c>Advance</c> reuse it.
/// </summary>
/// <remarks>Threading: event-loop thread of the document.</remarks>
public partial class IDBCursor
{
    private Cursor? _cursor;

    internal Cursor Engine => _cursor ?? throw new InvalidOperationException("This cursor was not made by a request.");

    internal static IDBCursor For(Cursor cursor)
    {
        if (cursor.Wrapper is IDBCursor existing)
        {
            return existing;
        }
        IDBCursor wrapper = cursor.KeyOnly ? new IDBCursor() : IDBCursorWithValue.Make();
        wrapper._cursor = cursor;
        cursor.Wrapper = wrapper;
        return wrapper;
    }

    private IIdbValueModel Values => Engine.StoreHandle.Transaction.Client.Values;

    /// <summary>The object store or index the cursor iterates.</summary>
    public virtual partial Union<IDBObjectStore, IDBIndex> Source => Engine.IndexHandle is { } ih
        ? new Union<IDBObjectStore, IDBIndex>(IDBIndex.For(ih))
        : new Union<IDBObjectStore, IDBIndex>(IDBObjectStore.For(Engine.StoreHandle));

    /// <summary>The iteration order.</summary>
    public virtual partial IDBCursorDirection Direction => IdbConvert.Direction(Engine.Direction);

    /// <summary>The key of the current record (the index key for an index cursor); null when the cursor is finished.</summary>
    public virtual partial object? Key => Engine.CurrentKey is { } k ? Values.FromKey(k) : null;

    /// <summary>The key of the current record in the object store.</summary>
    public virtual partial object? PrimaryKey => Engine.EffectiveKey is { } k ? Values.FromKey(k) : null;

    /// <summary>The request every move of this cursor completes.</summary>
    public virtual partial IDBRequest Request => IDBRequest.For(Engine.Request!);

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Moves forward by <paramref name="count"/> records.</summary>
    /// <param name="count">Above zero.</param>
    /// <exception cref="ArgumentException">The count is zero (<c>TypeError</c> in script).</exception>
    public virtual partial void Advance(uint count)
    {
        if (count == 0)
        {
            throw IdbErrors.TypeError("The count must be above zero.");
        }
        Guard(() => Engine.Advance(count));
    }

    /// <summary>Moves to the next record, or to the first one at or after <paramref name="key"/>.</summary>
    /// <param name="key">A key beyond the cursor's position; null for the next record.</param>
    public virtual partial void Continue(object? key) => Guard(() => Engine.Continue(key is not null, key));

    /// <summary>Moves an index cursor to the record at or after (<paramref name="key"/>, <paramref name="primaryKey"/>).</summary>
    /// <param name="key">The index key.</param>
    /// <param name="primaryKey">The primary key.</param>
    public virtual partial void ContinuePrimaryKey(object? key, object? primaryKey) => Guard(() => Engine.ContinuePrimaryKey(key, primaryKey));

    /// <summary>Replaces the current record's value.</summary>
    /// <param name="value">The new value; copied.</param>
    public virtual partial IDBRequest Update(object? value)
    {
        try
        {
            return IDBRequest.For(Engine.Update(value));
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Deletes the current record.</summary>
    public virtual partial IDBRequest Delete()
    {
        try
        {
            return IDBRequest.For(Engine.Delete());
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }
}

/// <summary><c>IDBCursorWithValue</c> (IndexedDB §4.9): a cursor that also reads the record's value.</summary>
public partial class IDBCursorWithValue
{
    internal static IDBCursorWithValue Make() => new();

    /// <summary>The value of the current record; null when the cursor is finished.</summary>
    public virtual partial object? Value => Engine.Value;
}

/// <summary><c>IDBRecord</c> (IndexedDB §4.8): a key, primary key and value as <c>getAllRecords()</c> returns them.</summary>
public partial class IDBRecord
{
    private RecordSnapshot? _record;

    internal static IDBRecord For(RecordSnapshot snapshot) => new() { _record = snapshot };

    /// <summary>The record's key (the index key for an index).</summary>
    public virtual partial object? Key => _record?.Key;

    /// <summary>The key of the record in its object store.</summary>
    public virtual partial object? PrimaryKey => _record?.PrimaryKey;

    /// <summary>A copy of the record's value.</summary>
    public virtual partial object? Value => _record?.Value;
}

/// <summary>
/// <c>IDBKeyRange</c> (IndexedDB §4.7): a range of keys. Keys are the values IndexedDB accepts: numbers, dates, strings, binary data
/// and arrays of keys.
/// </summary>
/// <remarks>Threading: immutable; any thread.</remarks>
public partial class IDBKeyRange
{
    private KeyRange? _range;

    internal KeyRange Range => _range ?? throw new InvalidOperationException("This key range was not made by a factory method.");

    private static IDBKeyRange Make(KeyRange range) => new() { _range = range };

    private static Key ToKey(object? value)
    {
        var c = IdbValueModels.Current.ToKey(value);
        return c.IsInvalid ? throw new WebDomException("The parameter is not a valid key.", "DataError") : c.Key!;
    }

    /// <summary>The lower bound, or null when unbounded.</summary>
    public virtual partial object? Lower => Range.Lower is { } k ? IdbValueModels.Current.FromKey(k) : null;

    /// <summary>The upper bound, or null when unbounded.</summary>
    public virtual partial object? Upper => Range.Upper is { } k ? IdbValueModels.Current.FromKey(k) : null;

    /// <summary>True when the range excludes its lower bound.</summary>
    public virtual partial bool LowerOpen => Range.LowerOpen;

    /// <summary>True when the range excludes its upper bound.</summary>
    public virtual partial bool UpperOpen => Range.UpperOpen;

    /// <summary>The range holding only <paramref name="value"/>.</summary>
    /// <exception cref="WebDomException"><c>DataError</c> when the value is not a key.</exception>
    public static partial IDBKeyRange Only(object? value) => Make(KeyRange.Only(ToKey(value)));

    /// <summary>The range from <paramref name="lower"/> upwards.</summary>
    /// <param name="lower">The lower key.</param>
    /// <param name="open">True to exclude the key itself.</param>
    public static partial IDBKeyRange LowerBound(object? lower, bool open) => Make(KeyRange.LowerBound(ToKey(lower), open));

    /// <summary>The range up to <paramref name="upper"/>.</summary>
    /// <param name="upper">The upper key.</param>
    /// <param name="open">True to exclude the key itself.</param>
    public static partial IDBKeyRange UpperBound(object? upper, bool open) => Make(KeyRange.UpperBound(ToKey(upper), open));

    /// <summary>The range between two keys.</summary>
    /// <param name="lower">The lower key.</param>
    /// <param name="upper">The upper key.</param>
    /// <param name="lowerOpen">True to exclude the lower key.</param>
    /// <param name="upperOpen">True to exclude the upper key.</param>
    /// <exception cref="WebDomException"><c>DataError</c> when lower is above upper, or equal to it with either side open.</exception>
    public static partial IDBKeyRange Bound(object? lower, object? upper, bool lowerOpen, bool upperOpen)
    {
        try
        {
            return Make(KeyRange.Bound(ToKey(lower), ToKey(upper), lowerOpen, upperOpen));
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>True when <paramref name="key"/> is in the range.</summary>
    /// <param name="key">The key to test.</param>
    /// <exception cref="WebDomException"><c>DataError</c> when the value is not a key.</exception>
    public virtual partial bool Includes(object? key) => Range.Contains(ToKey(key));
}
