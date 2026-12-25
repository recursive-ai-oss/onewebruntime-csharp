using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// One end of a message channel (HTML §9.5). Messages posted to the other end are cloned with the structured clone algorithm and arrive as
/// <c>message</c> events in posted-message tasks of this port's event loop, once the port's queue is enabled.
/// </summary>
/// <remarks>
/// The queue starts disabled. <see cref="Start"/> enables it, and so does the first assignment of the <c>onmessage</c> event handler (from
/// script, or <see cref="EventTarget.SetEventHandler"/>). Adding a listener with <c>addEventListener</c> or the C# <see cref="Message"/> event does
/// not, as the specification says. Threading: <see cref="PostMessage(object?, IReadOnlyList{object})"/> may be called from any thread that
/// owns an environment; delivery happens on the receiving port's loop thread.
/// </remarks>
public partial class MessagePort
{
    private PortState? _state;
    private MessagingHub _hub = null!;

    internal MessagePort(MessagingHub hub, PortState state)
        : this()
    {
        _hub = hub;
        hub.Add(this);
        lock (PortState.Gate)
        {
            _state = state;
            state.Owner = this;
            state.Hub = hub;
            state.Enabled = false;
        }
    }

    /// <summary>
    /// Where <c>message</c> events fire instead of at the port itself: the implicit ports of a worker (HTML §10.2.6.4) deliver to the
    /// <see cref="Worker"/> object and to the worker's global scope, which is where script listens.
    /// </summary>
    internal EventTarget? DeliveryTarget { get; set; }

    /// <summary>The state, or null once the port was transferred or closed.</summary>
    internal PortState? State => _state;

    /// <summary>Creates two entangled ports in <paramref name="hub"/>'s environment (HTML "new MessageChannel" steps).</summary>
    internal static (MessagePort, MessagePort) CreatePair(MessagingHub hub)
    {
        var s1 = new PortState();
        var s2 = new PortState();
        s1.Remote = s2;
        s2.Remote = s1;
        return (new MessagePort(hub, s1), new MessagePort(hub, s2));
    }

    /// <summary>The transfer steps (§9.5.2): this object lets go of its state, which the receiving environment adopts.</summary>
    internal PortState Detach()
    {
        lock (PortState.Gate)
        {
            PortState state = _state ?? throw StructuredSerializer.Error("The MessagePort is detached");
            _state = null;
            state.Owner = null;
            state.Hub = null;
            state.Enabled = false;
            return state;
        }
    }

    /// <summary><c>postMessage(message, transfer)</c> (§9.5.5 "message port post message steps"): clones <paramref name="message"/> and queues it on the entangled port.</summary>
    /// <param name="message">The value to clone.</param>
    /// <param name="transfer">Objects to move instead of copy: ports and byte arrays.</param>
    /// <exception cref="DomException"><c>DataCloneError</c> when the value cannot be cloned, the list holds a non-transferable object or this port, or a port twice.</exception>
    public virtual partial void PostMessage(object? message, IReadOnlyList<object> transfer)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        PortState? remote;
        bool doomed = false;
        lock (PortState.Gate)
        {
            remote = _state?.Remote;
        }

        foreach (object t in transfer)
        {
            if (ReferenceEquals(t, this))
            {
                throw StructuredSerializer.Error("Transfer list contains the source port");
            }

            if (remote is not null && ReferenceEquals(t, remote.Owner))
            {
                // Step 4: posting the target port to itself loses the channel; the message is dropped.
                doomed = true;
            }
        }

        SerializedMessage serialized = _hub.Serialize(message, transfer);
        if (remote is null || doomed)
        {
            return;
        }

        MessagingHub.Enqueue(remote, serialized);
    }

    /// <summary><c>postMessage(message, options)</c>.</summary>
    /// <param name="message">The value to clone.</param>
    /// <param name="options">The transfer list; null for none.</param>
    public virtual partial void PostMessage(object? message, StructuredSerializeOptions? options) =>
        PostMessage(message, options?.Transfer ?? []);

    /// <summary><c>start()</c> (§9.5.4): enables the port's message queue, so queued and later messages are delivered.</summary>
    public virtual partial void Start() => Enable();

    /// <summary><c>close()</c>: disentangles this port from its partner; nothing more is delivered to either.</summary>
    public virtual partial void Close()
    {
        lock (PortState.Gate)
        {
            if (_state is not { } state)
            {
                return;
            }

            state.Closed = true;
            state.Queue.Clear();
            if (state.Remote is { } remote)
            {
                remote.Remote = null;
                state.Remote = null;
            }

            state.Owner = null;
            _state = null;
        }
    }

    internal override void SetHandlerCore(string type, EventCallback? handler)
    {
        base.SetHandlerCore(type, handler);
        if (type == "message" && handler is not null)
        {
            Enable();
        }
    }

    internal override void HandlerAttributeSet(string type)
    {
        if (type == "message")
        {
            Enable();
        }
    }

    private void Enable()
    {
        int pending;
        lock (PortState.Gate)
        {
            if (_state is not { } state || state.Enabled)
            {
                return;
            }

            state.Enabled = true;
            pending = state.Queue.Count;
        }

        PortState s = _state!;
        for (int i = 0; i < pending; i++)
        {
            _hub.ScheduleDelivery(s);
        }
    }
}

/// <summary><c>MessageChannel</c> (HTML §9.5.1): two entangled <see cref="MessagePort"/>s.</summary>
/// <remarks>The constructor needs an active script environment: call it inside a task of the environment's loop or under <see cref="Hosting.ScriptingContext.MakeCurrent"/>.</remarks>
public partial class MessageChannel
{
    private MessagePort _port1 = null!;
    private MessagePort _port2 = null!;

    private partial void Construct() => (_port1, _port2) = MessagePort.CreatePair(MessagingHub.Current);

    /// <summary>The first port.</summary>
    public virtual partial MessagePort Port1 => _port1;

    /// <summary>The second port.</summary>
    public virtual partial MessagePort Port2 => _port2;
}
