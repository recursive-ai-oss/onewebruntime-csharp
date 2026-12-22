using System;
using RecursiveAI.OneEcma;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary><c>PromiseRejectionEvent</c> (HTML §8.1.3.11): what <c>unhandledrejection</c> and <c>rejectionhandled</c> listeners receive.</summary>
public partial class PromiseRejectionEvent
{
    private object _promise = null!;
    private object? _reason;

    // The event loop's own event is what gets dispatched; this is the platform object script sees for it.
    internal static PromiseRejectionEvent From(Hosting.PromiseRejectionEvent e) =>
        new() { _promise = JsValue.FromObject(e.Promise), _reason = e.Reason };

    private partial void Construct(string type, PromiseRejectionEventInit eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Inner = new H.DomEvent(type, eventInitDict.Bubbles, eventInitDict.Cancelable, eventInitDict.Composed);
        Inner.HostData = this;
        _promise = eventInitDict.Promise;
        _reason = eventInitDict.Reason;
    }

    /// <summary><c>promise</c>: the rejected promise.</summary>
    public virtual partial object Promise => _promise;

    /// <summary><c>reason</c>: what it was rejected with.</summary>
    public virtual partial object? Reason => _reason;
}
