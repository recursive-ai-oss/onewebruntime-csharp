using System;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// Backs the generated C# events (<c>element.Click += …</c>): a delegate becomes an <see cref="EventListener"/> registered with
/// <see cref="EventTarget.AddEventListener(string, EventListener?)"/> for the event type, so C# handlers and script listeners share one
/// listener list and one dispatch order (DOM "event listener" and "inner invoke").
/// </summary>
/// <remarks>The same delegate always maps to the same listener object, so adding it twice registers it once and removing it finds it, as for any callback.</remarks>
public static class EventHandlerAdapter
{
    private static readonly ConditionalWeakTable<Action<Event>, DelegateListener> s_listeners = [];

    /// <summary>Adds <paramref name="handler"/> as a listener for <paramref name="type"/> on <paramref name="target"/>. A null handler does nothing.</summary>
    /// <param name="target">The event target.</param>
    /// <param name="type">The event type, such as <c>click</c>.</param>
    /// <param name="handler">The handler.</param>
    public static void Add(EventTarget target, string type, Action<Event>? handler)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (handler is not null)
        {
            target.AddEventListener(type, s_listeners.GetValue(handler, h => new DelegateListener(h)));
        }
    }

    /// <summary>Removes the listener <see cref="Add"/> made for <paramref name="handler"/>. A null or unknown handler does nothing.</summary>
    /// <param name="target">The event target.</param>
    /// <param name="type">The event type.</param>
    /// <param name="handler">The handler.</param>
    public static void Remove(EventTarget target, string type, Action<Event>? handler)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (handler is not null && s_listeners.TryGetValue(handler, out var listener))
        {
            target.RemoveEventListener(type, listener);
        }
    }

    private sealed class DelegateListener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event @event) => handler(@event);
    }
}
