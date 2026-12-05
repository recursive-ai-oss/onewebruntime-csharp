using System;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>C# conveniences over <see cref="EventTarget"/>.</summary>
public static class EventTargetExtensions
{
    /// <summary>
    /// Subscribes a C# delegate to events of a type (DOM §2.7 <c>addEventListener(type, callback)</c>) and returns what removes it again.
    /// The delegate runs on the event-loop thread, in listener order with script listeners, and sees the same <see cref="Event"/> object script sees.
    /// </summary>
    /// <param name="target">The target to listen on.</param>
    /// <param name="type">The event type, such as <c>click</c>.</param>
    /// <param name="handler">Called for each event.</param>
    /// <returns>Dispose to call <c>removeEventListener</c>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static IDisposable On(this EventTarget target, string type, Action<Event> handler)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(handler);
        var listener = new DelegateListener(handler);
        target.AddEventListener(type, listener);
        return new Subscription(target, type, listener);
    }

    private sealed class DelegateListener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event @event) => handler(@event);
    }

    private sealed class Subscription(EventTarget target, string type, EventListener listener) : IDisposable
    {
        private EventTarget? _target = target;

        public void Dispose()
        {
            if (_target is { } t)
            {
                _target = null;
                t.RemoveEventListener(type, listener);
            }
        }
    }
}
