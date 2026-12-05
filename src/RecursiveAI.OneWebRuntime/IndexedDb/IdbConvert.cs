using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.IndexedDb;

/// <summary>Conversions between the engine's values and the public types (IndexedDB §4, §7).</summary>
internal static class IdbConvert
{
    /// <summary>A query argument as the engine takes it: an <see cref="IDBKeyRange"/> becomes its range, any other value passes through to key conversion.</summary>
    public static object? Query(object? query) => query is IDBKeyRange r ? r.Range : query;

    /// <summary>A request result as a public value: "no value" is C# <c>null</c>; handles and cursors become their platform objects.</summary>
    public static object? Result(object? value) => value switch
    {
        // "No value" is script undefined for a document with script, and C# null for plain C# callers.
        IdbUndefined => WebContext.Current.IdbValueModel is null ? null : Html.UndefinedValue.Instance,
        IdbConnection c => IDBDatabase.For(c),
        Cursor c => IDBCursor.For(c),
        RecordSnapshot r => IDBRecord.For(r),
        List<object?> list => MapList(list),
        _ => value,
    };

    private static List<object?> MapList(List<object?> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is RecordSnapshot r)
            {
                list[i] = IDBRecord.For(r);
            }
        }
        return list;
    }

    /// <summary>A handle as the public object a request's <c>source</c> shows.</summary>
    public static Union<IDBObjectStore, IDBIndex, IDBCursor>? Source(object? source) => source switch
    {
        StoreHandle s => new Union<IDBObjectStore, IDBIndex, IDBCursor>(IDBObjectStore.For(s)),
        IndexHandle i => new Union<IDBObjectStore, IDBIndex, IDBCursor>(IDBIndex.For(i)),
        Cursor c => new Union<IDBObjectStore, IDBIndex, IDBCursor>(IDBCursor.For(c)),
        _ => default(Union<IDBObjectStore, IDBIndex, IDBCursor>?),
    };

    /// <summary>The engine direction for an enumeration value.</summary>
    public static CursorDirection Direction(IDBCursorDirection d) => d switch
    {
        IDBCursorDirection.Next => CursorDirection.Next,
        IDBCursorDirection.Nextunique => CursorDirection.NextUnique,
        IDBCursorDirection.Prev => CursorDirection.Prev,
        _ => CursorDirection.PrevUnique,
    };

    /// <summary>The enumeration value for an engine direction.</summary>
    public static IDBCursorDirection Direction(CursorDirection d) => d switch
    {
        CursorDirection.Next => IDBCursorDirection.Next,
        CursorDirection.NextUnique => IDBCursorDirection.Nextunique,
        CursorDirection.Prev => IDBCursorDirection.Prev,
        _ => IDBCursorDirection.Prevunique,
    };

    /// <summary>A key path as it is read back: a string, a list of strings or null.</summary>
    public static object? KeyPathValue(KeyPath? kp) => kp?.ToScriptValue();

    /// <summary>A key path from the IDL union; null when the value is not a valid key path (the caller throws <c>SyntaxError</c>).</summary>
    public static KeyPath? ParseKeyPath(Union<string, IReadOnlyList<string>> value) =>
        value.Is1 ? Engine.KeyPath.FromString(value.As1()) : Engine.KeyPath.FromList(value.As2());

    /// <summary>Splits <c>getAll</c>'s first argument, which is a query or an options dictionary.</summary>
    public static (object? Query, uint Count, CursorDirection Direction) GetAllArguments(object? queryOrOptions, uint? count)
    {
        if (queryOrOptions is IDBGetAllOptions o)
        {
            return (Query(o.Query), o.Count ?? 0, Direction(o.Direction));
        }
        return (Query(queryOrOptions), count ?? 0, CursorDirection.Next);
    }

    /// <summary>Makes a <see cref="DOMStringList"/> over a snapshot of names.</summary>
    public static DOMStringList Names(IReadOnlyList<string> names) => DOMStringList.Of(names);
}
