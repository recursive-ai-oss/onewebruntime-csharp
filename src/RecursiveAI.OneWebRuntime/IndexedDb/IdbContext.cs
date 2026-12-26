using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.IndexedDb;

/// <summary>
/// What one document brings to IndexedDB: its event loop, the engine client that places every database task on that loop, and the
/// delivery of engine events as DOM events through the real event dispatcher (DOM §2.9) along request → transaction → database.
/// </summary>
/// <remarks>Threading: event-loop thread of the document.</remarks>
internal sealed class IdbContext : IIdbEventDispatcher
{
    private readonly EventHostHooks _hooks;

    /// <summary>Creates the context of a document.</summary>
    /// <param name="loop">The document's event loop.</param>
    /// <param name="backend">The backend of the document's storage key.</param>
    /// <param name="hooks">Where a listener's exception is reported (the loop's error reporting); null drops them.</param>
    /// <param name="values">How script values are cloned, keyed and read; null for plain C# values.</param>
    public IdbContext(IEventLoop loop, IdbBackend backend, EventHostHooks? hooks, IIdbValueModel? values = null)
    {
        Backend = backend;
        _hooks = hooks ?? new EventHostHooks();
        Client = new IdbClient(loop, this, values ?? IdbValueModels.Current) { Gate = backend.Gate };
    }

    /// <summary>The engine client.</summary>
    public IdbClient Client { get; }

    /// <summary>The backend of the storage key.</summary>
    public IdbBackend Backend { get; }

    /// <summary>
    /// IndexedDB §5.9 "fire a success event" and its siblings: builds the event, dispatches it at the target's platform object and
    /// reports whether a listener threw (the "legacy output did listeners throw flag" the engine aborts the transaction on).
    /// </summary>
    public bool Dispatch(IdbTarget target, IdbEvent e)
    {
        var owner = IdbWrappers.Of(target);
        Event ev = e.IsVersionChange
            ? IDBVersionChangeEvent.Create(e.Type, e.OldVersion, e.NewVersion)
            : Event.CreatePlain(e.Type, e.Bubbles, e.Cancelable);
        var tracking = new ThrowTracking(_hooks);
        // DOM §2.9: the path always runs request → transaction → database; only capture listeners above the target see an event
        // that does not bubble.
        bool notCanceled = owner.DispatchWithHooks(ev, tracking);
        e.Canceled = !notCanceled;
        return tracking.Threw;
    }

    private sealed class ThrowTracking(EventHostHooks inner) : EventHostHooks
    {
        public bool Threw { get; private set; }

        public override void ReportException(Exception exception, DomEvent e, EventTargetRef currentTarget)
        {
            Threw = true;
            inner.ReportException(exception, e, currentTarget);
        }
    }
}

/// <summary>
/// The event target of a request, a transaction or a database in the mutable layer's dispatcher: its parent is the platform object of
/// the engine target's parent (IndexedDB §4.1 "get the parent" of each interface).
/// </summary>
internal sealed class IdbHostTarget(EventTarget owner, Func<IdbTarget?> engine) : HostEventTarget
{
    /// <inheritdoc />
    public override EventTargetRef GetTheParent(DomEvent e)
    {
        return engine()?.GetTheParent() is { } parent ? IdbWrappers.Of(parent).HostTarget : default;
    }

    /// <summary>The platform object this target stands for.</summary>
    public EventTarget Owner { get; } = owner;
}

/// <summary>The platform object of an engine event target, made when the first event or listener needs it.</summary>
internal static class IdbWrappers
{
    /// <summary>The request, transaction or database object for <paramref name="target"/>.</summary>
    public static EventTarget Of(IdbTarget target) => target switch
    {
        Request r => IDBRequest.For(r),
        Transaction t => IDBTransaction.For(t),
        IdbConnection c => IDBDatabase.For(c),
        _ => throw new ArgumentException("Unknown event target.", nameof(target)),
    };
}

/// <summary>Where the script value model comes from.</summary>
internal static class IdbValueModels
{
    /// <summary>
    /// The model engine clients use. The realm's structured-clone model replaces this one when the document has script; C# callers
    /// store plain values (see <see cref="PlainValueModel"/>).
    /// </summary>
    public static IIdbValueModel Current => WebContext.Current.IdbValueModel ?? PlainValueModel.Instance;
}

/// <summary>Turns the engine's <see cref="DomError"/> into what public members throw and what <c>error</c> properties return.</summary>
/// <remarks>The one place to change when the platform's public exception type changes.</remarks>
internal static class IdbErrors
{
    /// <summary>The exception a public member throws for an engine error.</summary>
    public static Exception ToException(DomError e) => new DomException(e.Message, e.Name, e);

    /// <summary>The <c>DOMException</c> object for an <c>error</c> property.</summary>
    public static DOMException? ToObject(DomError? e) => e is null ? null : new IdbDomException(e.Name, e.Message);

    /// <summary>A <c>TypeError</c> for a bad argument (Web IDL conversion).</summary>
    public static Exception TypeError(string message) => new ArgumentException(message);

    private sealed class IdbDomException : DOMException
    {
        private readonly string _name;
        private readonly string _message;

        public IdbDomException(string name, string message)
            : base(default(InheritanceToken))
        {
            _name = name;
            _message = message;
        }

        public override string Name => _name;

        public override string Message => _message;

        public override ushort Code => (ushort)DomException.CodeOf(_name);
    }
}
