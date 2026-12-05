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

    private partial void Construct(string type, MessageEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _data = eventInitDict?.Data;
        _origin = eventInitDict?.Origin ?? "";
        _lastEventId = eventInitDict?.LastEventId ?? "";
        _ports = eventInitDict is null ? [] : [.. eventInitDict.Ports];
    }

    /// <summary>The message (<c>data</c>): a string, a <c>Blob</c>, an ArrayBuffer or a structured clone of what was posted.</summary>
    public virtual partial object? Data => _data;

    /// <summary>The serialized origin of the sender (<c>origin</c>); empty when none.</summary>
    public virtual partial string Origin => _origin;

    /// <summary>The last event ID of the event stream (<c>lastEventId</c>); empty for other senders.</summary>
    public virtual partial string LastEventId => _lastEventId;

    /// <summary>The ports sent with the message (<c>ports</c>).</summary>
    public virtual partial IReadOnlyList<MessagePort> Ports => _ports;
}
