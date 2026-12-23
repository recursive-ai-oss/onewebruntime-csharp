using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Behaviour of <c>MessageEvent</c> (HTML §9.3.3): a message from <c>EventSource</c>, <c>WebSocket</c> or <c>postMessage</c>.</summary>
public partial class MessageEvent
{
    private object? _data;
    private string _origin = "";
    private string _lastEventId = "";
    private IReadOnlyList<MessagePort> _ports = [];
    private Union<Window, MessagePort>? _source;

    private partial void Construct(string type, MessageEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _data = eventInitDict?.Data;
        _origin = eventInitDict?.Origin ?? "";
        _lastEventId = eventInitDict?.LastEventId ?? "";
        _ports = eventInitDict is null ? [] : [.. eventInitDict.Ports];
        _source = eventInitDict?.Source;
    }

    /// <summary>The message (<c>data</c>): a string, a <c>Blob</c>, an ArrayBuffer or a structured clone of what was posted.</summary>
    public virtual partial object? Data => _data;

    /// <summary>The serialized origin of the sender (<c>origin</c>); empty when none.</summary>
    public virtual partial string Origin => _origin;

    // What Origin.from(event) gives: set on messages the engine knows the sender of, never on one a script made.
    internal string? SenderOriginKey { get; set; }

    /// <summary>The last event ID of the event stream (<c>lastEventId</c>); empty for other senders.</summary>
    public virtual partial string LastEventId => _lastEventId;

    /// <summary>The ports sent with the message (<c>ports</c>).</summary>
    public virtual partial IReadOnlyList<MessagePort> Ports => _ports;

    /// <summary>The sender (<c>source</c>): the window or port the message came from; null when unknown. A shared worker's <c>connect</c> event carries the new port.</summary>
    public virtual partial Union<Window, MessagePort>? Source => _source;

    /// <summary>Implements <c>initMessageEvent</c> (HTML §9.3.3): does nothing while the event is dispatching.</summary>
    public virtual partial void InitMessageEvent(string type, bool bubbles, bool cancelable, object? data, string origin, string lastEventId, Union<Window, MessagePort>? source, IReadOnlyList<MessagePort> ports)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(lastEventId);
        ArgumentNullException.ThrowIfNull(ports);
        if (Inner.IsDispatching)
        {
            return;
        }
        InitEvent(type, bubbles, cancelable);
        _data = data;
        _origin = origin;
        _lastEventId = lastEventId;
        _source = source;
        _ports = [.. ports];
    }
}
