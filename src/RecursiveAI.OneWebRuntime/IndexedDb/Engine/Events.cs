using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>The value of a request's result that script sees as <c>undefined</c> (no record found, nothing to return).</summary>
internal sealed class IdbUndefined
{
    /// <summary>The one value.</summary>
    public static IdbUndefined Value { get; } = new();

    private IdbUndefined()
    {
    }

    /// <inheritdoc />
    public override string ToString() => "undefined";
}

/// <summary>An event the engine fires (IndexedDB §5.9, §5.10, §4.2): a plain event, or a version change event.</summary>
internal sealed class IdbEvent
{
    /// <summary>Creates an event.</summary>
    public IdbEvent(string type, bool bubbles, bool cancelable)
    {
        Type = type;
        Bubbles = bubbles;
        Cancelable = cancelable;
    }

    /// <summary>The event type: <c>success</c>, <c>error</c>, <c>abort</c>, <c>complete</c>, <c>upgradeneeded</c>, <c>blocked</c>, <c>versionchange</c>, <c>close</c>.</summary>
    public string Type { get; }

    /// <summary>Whether it bubbles through the parent chain.</summary>
    public bool Bubbles { get; }

    /// <summary>Whether <c>preventDefault()</c> has an effect.</summary>
    public bool Cancelable { get; }

    /// <summary>True for an <c>IDBVersionChangeEvent</c>.</summary>
    public bool IsVersionChange { get; init; }

    /// <summary><c>oldVersion</c> of a version change event.</summary>
    public long OldVersion { get; init; }

    /// <summary><c>newVersion</c> of a version change event; null when a database is being deleted.</summary>
    public long? NewVersion { get; init; }

    /// <summary>Set by the dispatcher when a listener called <c>preventDefault()</c> on a cancelable event.</summary>
    public bool Canceled { get; set; }
}

/// <summary>
/// Delivers an engine event to listeners. The realm's implementation builds the DOM <c>Event</c>, dispatches it at the target's platform
/// object along the target's parent chain (<see cref="IdbTarget.GetTheParent"/>), and reports whether a listener threw.
/// </summary>
internal interface IIdbEventDispatcher
{
    /// <summary>Dispatches <paramref name="e"/> at <paramref name="target"/> (DOM §2.9) and returns true when a listener threw (the "legacy output did listeners throw flag").</summary>
    bool Dispatch(IdbTarget target, IdbEvent e);
}

/// <summary>
/// What one script context brings to the engine: its event loop (every "queue a database task" lands there), how events reach its
/// listeners, and the model of its script values. Several contexts of one storage key share one <see cref="IdbBackend"/>.
/// </summary>
/// <remarks>Threading: event-loop thread of the context.</remarks>
internal sealed class IdbClient
{
    private static readonly ConditionalWeakTable<IEventLoop, TransactionCleanup> Cleanups = new();

    /// <summary>Creates a client.</summary>
    public IdbClient(IEventLoop loop, IIdbEventDispatcher dispatcher, IIdbValueModel values)
    {
        Loop = loop ?? throw new ArgumentNullException(nameof(loop));
        Dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        Values = values ?? throw new ArgumentNullException(nameof(values));
    }

    /// <summary>The event loop.</summary>
    public IEventLoop Loop { get; }

    /// <summary>Event delivery.</summary>
    public IIdbEventDispatcher Dispatcher { get; }

    /// <summary>The value model.</summary>
    public IIdbValueModel Values { get; }

    /// <summary>True once the context was destroyed: its loop takes no more tasks, and nothing is opened for it any more.</summary>
    internal bool Disconnected { get; set; }

    /// <summary>Queues a task on the database access task source.</summary>
    public void QueueDatabaseTask(Action steps) => Loop.QueueTask(TaskSource.DatabaseAccess, () =>
    {
        lock (Gate)
        {
            steps();
        }
    });

    /// <summary>The lock of the backend this context uses (<see cref="IdbBackend"/>); every step on the engine is taken under it.</summary>
    internal object Gate { get; set; } = new();

    /// <summary>
    /// HTML "perform a microtask checkpoint" step "cleanup Indexed Database transactions" (IndexedDB §2.7.1): marks a transaction made by
    /// script to be deactivated when the current task or checkpoint ends.
    /// </summary>
    internal void RegisterCleanup(Transaction tx)
    {
        Cleanups.GetValue(Loop, static l => TransactionCleanup.Create(l)).Add(tx);
    }

    private sealed class TransactionCleanup : ICommitParticipant
    {
        private readonly List<Transaction> _pending = [];

        public static TransactionCleanup Create(IEventLoop loop)
        {
            var c = new TransactionCleanup();
            loop.AddCommitParticipant(c);
            return c;
        }

        public void Add(Transaction tx) => _pending.Add(tx);

        public void Commit()
        {
            if (_pending.Count == 0)
            {
                return;
            }
            var list = _pending.ToArray();
            _pending.Clear();
            foreach (var tx in list)
            {
                tx.Cleanup();
            }
        }
    }
}

/// <summary>An object events are fired at: a request, a transaction or a connection.</summary>
internal abstract class IdbTarget
{
    /// <summary>Creates a target of a client.</summary>
    protected IdbTarget(IdbClient client) => Client = client;

    /// <summary>The context the target belongs to.</summary>
    public IdbClient Client { get; }

    /// <summary>The platform object that stands for this target in script and C#; set by the layer that wraps it.</summary>
    public object? Wrapper { get; set; }

    /// <summary>DOM "get the parent": request → transaction → connection; null at the end.</summary>
    public virtual IdbTarget? GetTheParent() => null;

    /// <summary>Fires an event at this target and returns whether a listener threw.</summary>
    internal bool Fire(IdbEvent e)
    {
        // Listeners are script: the lock is opened for them, so that no page waits for another's script, and taken again after.
        object gate = Client.Gate;
        int held = 0;
        while (Monitor.IsEntered(gate))
        {
            Monitor.Exit(gate);
            held++;
        }

        try
        {
            return Client.Dispatcher.Dispatch(this, e);
        }
        finally
        {
            while (held-- > 0)
            {
                Monitor.Enter(gate);
            }
        }
    }
}
