using System;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.IndexedDb;

/// <summary>
/// <c>IDBRequest</c> (IndexedDB §4.1): the result of one operation, delivered later by a <c>success</c> or <c>error</c> event. Events
/// are dispatched along request → transaction → database, so a listener on the transaction or the database sees what its requests
/// fire; a listener that throws aborts the transaction (§5.9, §5.10).
/// </summary>
/// <remarks>
/// Threading: event-loop thread of the document. A result "no value" reads as C# <c>null</c>. <see cref="Result"/> and
/// <see cref="Error"/> throw <c>InvalidStateError</c> while the request is pending.
/// </remarks>
public partial class IDBRequest
{
    private Request? _request;

    internal Request Engine => _request ?? throw new InvalidOperationException("This request was not made by a database.");

    internal static IDBRequest For(Request request)
    {
        if (request.Wrapper is IDBRequest existing)
        {
            return existing;
        }
        var wrapper = request is OpenRequest ? IDBOpenDBRequest.Make() : new IDBRequest();
        wrapper._request = request;
        request.Wrapper = wrapper;
        return wrapper;
    }

    internal override HostEventTarget CreateHostTarget() => new IdbHostTarget(this, () => _request);

    /// <summary>The result: a value, a key, a cursor or a database; null when there is none.</summary>
    /// <exception cref="WebDomException"><c>InvalidStateError</c> while the request is pending.</exception>
    public virtual partial object? Result
    {
        get
        {
            var r = Engine;
            if (!r.Done)
            {
                throw new WebDomException("The request has not finished.", "InvalidStateError");
            }
            return IdbConvert.Result(r.Result);
        }
    }

    /// <summary>The error of a failed request, or null.</summary>
    /// <exception cref="WebDomException"><c>InvalidStateError</c> while the request is pending.</exception>
    public virtual partial DOMException? Error
    {
        get
        {
            var r = Engine;
            if (!r.Done)
            {
                throw new WebDomException("The request has not finished.", "InvalidStateError");
            }
            return IdbErrors.ToObject(r.Error);
        }
    }

    /// <summary>The object store, index or cursor the request was made on; null for an open request.</summary>
    public virtual partial Union<IDBObjectStore, IDBIndex, IDBCursor>? Source => IdbConvert.Source(Engine.Source);

    /// <summary>The transaction the request runs in; null for an open request outside its upgrade.</summary>
    public virtual partial IDBTransaction? Transaction => Engine.Transaction is { } t ? IDBTransaction.For(t) : null;

    /// <summary><c>pending</c> until the request has a result or an error, then <c>done</c>.</summary>
    public virtual partial IDBRequestReadyState ReadyState => Engine.Done ? IDBRequestReadyState.Done : IDBRequestReadyState.Pending;
}

/// <summary><c>IDBOpenDBRequest</c> (IndexedDB §4.2): a request that opens or deletes a database; adds the <c>blocked</c> and <c>upgradeneeded</c> events.</summary>
public partial class IDBOpenDBRequest
{
    internal static IDBOpenDBRequest Make() => new();
}

/// <summary><c>IDBVersionChangeEvent</c> (IndexedDB §4.3): the old and new version of a database.</summary>
public partial class IDBVersionChangeEvent
{
    private ulong _oldVersion;
    private ulong? _newVersion;

    internal static IDBVersionChangeEvent Create(string type, long oldVersion, long? newVersion)
    {
        var e = new IDBVersionChangeEvent
        {
            _oldVersion = (ulong)oldVersion,
            _newVersion = newVersion is { } n ? (ulong)n : null,
        };
        e.Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, false, false, false);
        e.Inner.HostData = e;
        return e;
    }

    private partial void Construct(string type, IDBVersionChangeEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _oldVersion = eventInitDict?.OldVersion ?? 0;
        _newVersion = eventInitDict?.NewVersion;
    }

    /// <summary>The version the database had before the change; 0 when it did not exist.</summary>
    public virtual partial ulong OldVersion => _oldVersion;

    /// <summary>The version after the change; null when the database is being deleted.</summary>
    public virtual partial ulong? NewVersion => _newVersion;
}
