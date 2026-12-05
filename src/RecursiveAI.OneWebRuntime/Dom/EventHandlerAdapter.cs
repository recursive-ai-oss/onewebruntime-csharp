using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// Backs the generated C# events (<c>element.Click += ...</c>) and the script event handler attributes (<c>element.onclick = ...</c>): both are
/// listeners on the target's one listener list, so C# handlers and script listeners share one dispatch order (DOM "inner invoke").
/// </summary>
/// <remarks>
/// The same C# delegate always maps to the same listener object, so adding it twice registers it once and removing it finds it. An event handler
/// attribute registers its listener the first time it is set to a function and keeps its place in the list when it is set again (HTML 8.1.8.1
/// "event handlers"); setting it to something that is not a function clears the handler but leaves the registration.
/// </remarks>
public static class EventHandlerAdapter
{
    private static readonly ConditionalWeakTable<Action<Event>, DelegateListener> s_listeners = [];
    private static readonly ConditionalWeakTable<EventTarget, Dictionary<string, HandlerListener>> s_attributes = [];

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

    /// <summary>The value of the event handler attribute for <paramref name="type"/>: the script function, or <c>null</c>.</summary>
    /// <param name="realm">The realm of the call.</param>
    /// <param name="target">The event target.</param>
    /// <param name="type">The event type.</param>
    public static JsValue GetAttribute(WebRealm realm, EventTarget target, string type)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(target);
        return s_attributes.TryGetValue(target, out var map) && map.TryGetValue(type, out var l) && l.Callback is { } cb ? cb.Value : JsValue.Null;
    }

    /// <summary>Sets the event handler attribute for <paramref name="type"/> (<c>onclick = fn</c>).</summary>
    /// <param name="realm">The realm of the call.</param>
    /// <param name="target">The event target.</param>
    /// <param name="type">The event type.</param>
    /// <param name="value">The script value; anything that is not a function clears the handler.</param>
    public static void SetAttribute(WebRealm realm, EventTarget target, string type, JsValue value)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(target);
        var callback = JsCallbacks.ToFunction(realm.Js, value, "EventTarget.on" + type, string.Empty, "value", JsCallbackConversion.TreatNonObjectAsNull);
        var map = s_attributes.GetOrCreateValue(target);
        if (!map.TryGetValue(type, out var listener))
        {
            if (callback is null)
            {
                return;
            }
            listener = new HandlerListener(realm);
            map[type] = listener;
            listener.Callback = callback;
            target.AddEventListener(type, listener);
            return;
        }
        listener.Callback = callback;
    }

    private sealed class DelegateListener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event @event) => handler(@event);
    }

    private sealed class HandlerListener(WebRealm realm) : EventListener
    {
        public JsCallback? Callback { get; set; }

        public void HandleEvent(Event @event)
        {
            var callback = Callback;
            if (callback is null)
            {
                return;
            }
            // HTML 8.1.8.1 "the event handler processing algorithm": a thrown error is reported, not propagated; a false result cancels the event.
            if (callback.TryInvoke(realm.Wrap(@event.CurrentTarget), [realm.Wrap(@event)], out var result, out _) && result.IsBoolean && !result.AsBoolean)
            {
                @event.PreventDefault();
            }
        }
    }
}
