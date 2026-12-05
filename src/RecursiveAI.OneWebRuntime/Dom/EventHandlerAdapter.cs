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
    /// <param name="kind">Which handler processing the attribute has.</param>
    public static JsValue GetAttribute(WebRealm realm, EventTarget target, string type, EventHandlerKind kind = EventHandlerKind.Plain)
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
    /// <param name="kind">Which handler processing the attribute has; it is fixed by the first set.</param>
    public static void SetAttribute(WebRealm realm, EventTarget target, string type, JsValue value, EventHandlerKind kind = EventHandlerKind.Plain)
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
            listener = new HandlerListener(realm, kind);
            map[type] = listener;
            listener.Callback = callback;
            target.AddEventListener(type, listener);
            target.HandlerAttributeSet(type);
            return;
        }
        listener.Callback = callback;
        if (callback is not null)
        {
            target.HandlerAttributeSet(type);
        }
    }

    private sealed class DelegateListener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event @event) => handler(@event);
    }

    private sealed class HandlerListener(WebRealm realm, EventHandlerKind kind) : EventListener
    {
        public JsCallback? Callback { get; set; }

        public void HandleEvent(Event @event)
        {
            var callback = Callback;
            if (callback is null)
            {
                return;
            }
            // HTML 8.1.8.1 "the event handler processing algorithm": a thrown error is reported, not propagated.
            var thisValue = realm.Wrap(@event.CurrentTarget);
            if (kind == EventHandlerKind.Error && @event is Html.ErrorEvent error && @event.CurrentTarget is Html.Window)
            {
                // Step 3: at a global object an ErrorEvent calls the handler with five arguments, and a true result cancels the event.
                JsValue[] args = [JsValue.FromString(error.Message), JsValue.FromString(error.Filename), JsValue.FromNumber(error.Lineno), JsValue.FromNumber(error.Colno), error.ErrorValueIn(realm)];
                if (realm.TryInvokeCallback(callback, thisValue, args, out var errorResult) && errorResult.IsBoolean && errorResult.AsBoolean)
                {
                    @event.PreventDefault();
                }
                return;
            }
            if (!realm.TryInvokeCallback(callback, thisValue, [realm.Wrap(@event)], out var result))
            {
                return;
            }
            if (kind == EventHandlerKind.BeforeUnload)
            {
                // Step 5: a non-null result cancels the event (and becomes returnValue of a BeforeUnloadEvent).
                if (!result.IsNull && !result.IsUndefined)
                {
                    @event.PreventDefault();
                }
            }
            else if (result.IsBoolean && !result.AsBoolean)
            {
                @event.PreventDefault();
            }
        }
    }
}

/// <summary>Which processing an event handler IDL attribute needs (HTML 8.1.8.1): the plain one, or the special <c>onerror</c> and <c>onbeforeunload</c> forms.</summary>
public enum EventHandlerKind
{
    /// <summary><c>EventHandler</c>: called with the event; a false result cancels it.</summary>
    Plain,

    /// <summary><c>OnErrorEventHandler</c>: five arguments at a global object, a true result cancels.</summary>
    Error,

    /// <summary><c>OnBeforeUnloadEventHandler</c>: called with the event; a non-null result cancels.</summary>
    BeforeUnload,
}
