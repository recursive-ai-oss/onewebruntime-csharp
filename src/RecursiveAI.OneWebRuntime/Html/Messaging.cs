using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>A message serialized for another port or window: the serialized value and the ports it transfers, in transfer-list order (HTML §2.7.2 StructuredSerializeWithTransfer).</summary>
internal sealed record SerializedMessage(SerializedValue Value, IReadOnlyList<PortState> Ports);

/// <summary>The payload of a transferred <c>MessagePort</c> inside a serialized value.</summary>
internal sealed record TransferredPort(PortState State);

/// <summary>
/// What a message port is, apart from the object script holds (HTML §9.5.1): its entangled partner, its port message queue and whether the
/// queue is enabled. A transfer moves the state to a new <see cref="MessagePort"/> in the receiving environment while messages keep
/// arriving, so the state, not the object, is what the other end points at.
/// </summary>
internal sealed class PortState
{
    /// <summary>Guards every field of every port; ports of different environments (threads) may be entangled.</summary>
    internal static readonly object Gate = new();

    internal PortState? Remote;
    internal readonly Queue<SerializedMessage> Queue = new();
    internal bool Enabled;
    internal bool Closed;
    internal MessagePort? Owner;
    internal MessagingHub? Hub;
}

/// <summary>
/// The messaging side of one script environment (HTML §9): serialization with transfer over <see cref="StructuredClone"/>, delivery of
/// port messages as posted-message tasks on the owner's loop, and the clone host that carries ports and, once the bindings exist, script
/// values.
/// </summary>
/// <remarks>Threading: methods run on the thread that owns the environment's loop, except <see cref="Enqueue"/>, which any thread may call.</remarks>
internal sealed class MessagingHub
{
    internal MessagingHub(ScriptingContext context) => Context = context;

    internal ScriptingContext Context { get; }

    // The ports this environment made or received, held weakly: a page may make any number of them.
    private readonly ConditionalWeakTable<MessagePort, object?> _ports = new();

    internal void Add(MessagePort port) => _ports.AddOrUpdate(port, null);

    // HTML "disentangle" for a global that goes away: the other end of a channel must not keep this one, and its document, alive.
    internal void ClosePorts()
    {
        foreach (KeyValuePair<MessagePort, object?> port in _ports)
        {
            port.Key.Close();
        }
    }

    internal HtmlEventLoop Loop => Context.Loop;

    /// <summary>The hub of the environment whose code is running, or an <see cref="InvalidOperationException"/> when no script environment is active.</summary>
    internal static MessagingHub Current =>
        (ScriptingContext.Current ?? throw new InvalidOperationException("No script environment is active on this thread. Create the object inside a task of the environment's event loop, or call ScriptingContext.MakeCurrent().")).Messaging;

    /// <summary>The clone host for this environment. <paramref name="transfer"/> is the transfer list being serialized, or null.</summary>
    internal IForeignCloneHost CloneHost(IReadOnlyList<object>? transfer) => new PortCloneHost(this, transfer);

    /// <summary>StructuredSerializeWithTransfer (§2.7.2).</summary>
    /// <exception cref="DomException"><c>DataCloneError</c> for an uncloneable value or a transfer list that holds something not transferable, a detached port or a duplicate.</exception>
    internal SerializedMessage Serialize(object? value, IReadOnlyList<object>? transfer)
    {
        transfer ??= [];
        var ports = new List<MessagePort>();
        foreach (object t in transfer)
        {
            if (t is MessagePort p)
            {
                if (p.State is null)
                {
                    throw StructuredSerializer.Error("A MessagePort in the transfer list is detached");
                }

                ports.Add(p);
            }
        }

        var host = new PortCloneHost(this, transfer);
        SerializedValue record = StructuredClone.Serialize(value, transfer, host);

        // Transfer steps (§9.5.2): only after the whole value serialized, so a failed message leaves the ports where they were.
        var states = new List<PortState>(ports.Count);
        foreach (MessagePort p in ports)
        {
            states.Add(p.Detach());
        }

        return new SerializedMessage(record, states);
    }

    /// <summary>StructuredDeserializeWithTransfer (§2.7.2): the value, and the new ports that replace the transferred ones.</summary>
    internal object? Deserialize(SerializedMessage message, out IReadOnlyList<MessagePort> ports)
    {
        var created = new Dictionary<PortState, MessagePort>(ReferenceEqualityComparer.Instance);
        var list = new List<MessagePort>(message.Ports.Count);
        foreach (PortState s in message.Ports)
        {
            var port = new MessagePort(this, s);
            created[s] = port;
            list.Add(port);
        }

        ports = list;
        return StructuredClone.Deserialize(message.Value, new PortCloneHost(this, null, created), created);
    }

    /// <summary><c>structuredClone(value, { transfer })</c> (HTML §2.7.4 "structuredClone"): serializes with transfer and deserializes in this environment.</summary>
    /// <exception cref="DomException"><c>DataCloneError</c> when the value or the transfer list cannot be cloned.</exception>
    internal object? Clone(object? value, IReadOnlyList<object>? transfer) => Deserialize(Serialize(value, transfer), out _);

    /// <summary>Adds a message to a port's queue and, when the queue is enabled, schedules its delivery (§9.5.3 "add a task to the port message queue").</summary>
    internal static void Enqueue(PortState target, SerializedMessage message)
    {
        MessagingHub? hub;
        lock (PortState.Gate)
        {
            if (target.Closed)
            {
                return;
            }

            target.Queue.Enqueue(message);
            hub = target.Enabled ? target.Hub : null;
        }

        hub?.ScheduleDelivery(target);
    }

    internal void ScheduleDelivery(PortState state) => Loop.QueueTask(TaskSource.PostedMessage, () => Deliver(state));

    /// <summary>The posted-message task of a port: takes the oldest message and fires it.</summary>
    private void Deliver(PortState state)
    {
        SerializedMessage message;
        MessagePort? owner;
        lock (PortState.Gate)
        {
            if (state.Closed || !state.Enabled || state.Hub != this || state.Queue.Count == 0)
            {
                return;
            }

            message = state.Queue.Dequeue();
            owner = state.Owner;
        }

        if (owner is null)
        {
            return;
        }

        Event ev;
        try
        {
            object? data = Deserialize(message, out IReadOnlyList<MessagePort> ports);
            ev = new MessageEvent("message", new MessageEventInit { Data = data, Ports = ports }).Trust();
        }
        catch (Exception e) when (e is DomException or InvalidOperationException)
        {
            // §9.5.3 step: deserialization failed in this realm: fire messageerror instead.
            ev = new MessageEvent("messageerror", new MessageEventInit()).Trust();
        }

        (owner.DeliveryTarget ?? owner).DispatchEventReportingErrors(ev, Loop);
    }

    /// <summary>The clone host: transfers ports, and defers everything else to the realm's script-value host.</summary>
    private sealed class PortCloneHost(MessagingHub hub, IReadOnlyList<object>? transfer, Dictionary<PortState, MessagePort>? created = null) : IForeignCloneHost
    {
        private readonly HashSet<object>? _transfer = transfer is null ? null : new HashSet<object>(transfer, ReferenceEqualityComparer.Instance);

        public bool IsTransferable(object value) => value is MessagePort || hub.Context.ForeignCloneHost?.IsTransferable(value) == true;

        public SerializedValue? Serialize(object value, StructuredSerializer serializer)
        {
            if (value is MessagePort port)
            {
                if (_transfer is null || !_transfer.Contains(port))
                {
                    throw StructuredSerializer.Error("A MessagePort could not be cloned");
                }

                return new SerializedForeign(new TransferredPort(port.State ?? throw StructuredSerializer.Error("A MessagePort in the transfer list is detached")));
            }

            return hub.Context.ForeignCloneHost?.Serialize(value, serializer);
        }

        public object? Deserialize(SerializedForeign value, StructuredDeserializer deserializer) => Deserialize(value, deserializer, created);

        public object? Deserialize(SerializedForeign value, StructuredDeserializer deserializer, IReadOnlyDictionary<PortState, MessagePort>? ports)
        {
            if (value.Payload is TransferredPort tp)
            {
                return created is not null && created.TryGetValue(tp.State, out MessagePort? port)
                    ? port
                    : throw StructuredSerializer.Error("A transferred MessagePort has no receiver");
            }

            return hub.Context.ForeignCloneHost?.Deserialize(value, deserializer, ports);
        }
    }
}

/// <summary>Event dispatch for events the platform fires itself: listener exceptions are reported to the loop, not thrown.</summary>
internal static class PlatformEvents
{
    /// <summary>Fires <paramref name="e"/> at <paramref name="target"/> (DOM §2.9 "dispatch"); an exception a listener throws is reported as an uncaught error.</summary>
    internal static bool DispatchEventReportingErrors(this EventTarget target, Event e, HtmlEventLoop loop) =>
        target.DispatchWithHooks(e, new ReportingHooks(loop));

    private sealed class ReportingHooks(HtmlEventLoop loop) : EventHostHooks
    {
        public override void ReportException(Exception exception, DomEvent e, EventTargetRef currentTarget) =>
            loop.ReportException(ErrorReport.FromException(exception));
    }
}
