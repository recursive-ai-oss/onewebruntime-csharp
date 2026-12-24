using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// Backs the generated C# events (<c>element.Click += ...</c>) and the script event handlers (<c>element.onclick = ...</c> and the
/// <c>onclick="..."</c> content attribute): all are listeners on the target's one listener list, so C# handlers and script listeners
/// share one dispatch order (DOM "inner invoke").
/// </summary>
/// <remarks>
/// <para>The same C# delegate always maps to the same listener object, so adding it twice registers it once and removing it finds it.</para>
/// <para>An event handler follows HTML §8.1.8.1: setting it to a function (or a content attribute) <i>activates</i> it, which appends one
/// listener to the target's list unless it already has one; setting it to <c>null</c> (or removing the attribute) <i>deactivates</i> it,
/// which removes that listener, so the next activation goes to the end of the list. A content attribute is kept as source text and compiled
/// the first time the handler runs or is read; a compile error is reported to the document and leaves the handler <c>null</c>.
/// On <c>body</c> and <c>frameset</c> the handlers of the Window-reflecting set belong to the Window.</para>
/// </remarks>
public static class EventHandlerAdapter
{
    private static readonly ConditionalWeakTable<Action<Event>, DelegateListener> s_listeners = [];
    private static readonly ConditionalWeakTable<EventTarget, Dictionary<(bool Main, WebRealm? World, string Type), HandlerListener>> s_attributes = [];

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

    /// <summary>The value of the event handler attribute for <paramref name="type"/>: the script function, or <c>null</c>. A content attribute is compiled now if it was not yet.</summary>
    /// <param name="realm">The realm of the call.</param>
    /// <param name="target">The event target.</param>
    /// <param name="type">The event type.</param>
    /// <param name="kind">Which handler processing the attribute has.</param>
    public static JsValue GetAttribute(WebRealm realm, EventTarget target, string type, EventHandlerKind kind = EventHandlerKind.Plain)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(target);
        EventTarget? effective = DetermineTarget(target, type);
        return effective is not null && s_attributes.TryGetValue(effective, out var map) && map.TryGetValue(Key(realm, type), out var l) && l.Resolve() is { } cb
            ? cb.Value
            : JsValue.Null;
    }

    /// <summary>Sets the event handler attribute for <paramref name="type"/> (<c>onclick = fn</c>).</summary>
    /// <param name="realm">The realm of the call.</param>
    /// <param name="target">The event target.</param>
    /// <param name="type">The event type.</param>
    /// <param name="value">The script value; anything that is not a function deactivates the handler.</param>
    /// <param name="kind">Which handler processing the attribute has; it is fixed by the first set.</param>
    public static void SetAttribute(WebRealm realm, EventTarget target, string type, JsValue value, EventHandlerKind kind = EventHandlerKind.Plain)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(target);
        var callback = JsCallbacks.ToFunction(realm.Js, value, "EventTarget.on" + type, string.Empty, "value", JsCallbackConversion.TreatNonObjectAsNull);
        EventTarget? effective = DetermineTarget(target, type);
        if (effective is null)
        {
            return;
        }
        if (callback is null)
        {
            Deactivate(effective, type, realm);
            return;
        }
        var listener = GetOrCreate(effective, type, realm, null, kind);
        listener.Callback = callback;
        listener.Raw = null;
        Activate(effective, type, listener);
        effective.HandlerAttributeSet(type);
    }

    /// <summary>
    /// The attribute change steps of an event handler content attribute (HTML §8.1.8.1): <paramref name="value"/> of <c>null</c> removes the
    /// handler, anything else becomes its uncompiled source.
    /// </summary>
    /// <param name="element">The element with the attribute.</param>
    /// <param name="type">The event type: the attribute's name without <c>on</c>.</param>
    /// <param name="value">The attribute's new value, or null when it was removed.</param>
    /// <param name="keepExisting">True to leave an element that already has a handler state for the type alone (it arrives with the handler it had).</param>
    internal static void ContentAttributeChanged(Element element, string type, string? value, bool keepExisting = false)
    {
        EventTarget? effective = DetermineTarget(element, type);
        if (effective is null)
        {
            return;
        }
        if (keepExisting && s_attributes.TryGetValue(effective, out var existing) && existing.ContainsKey(Key(null, type)))
        {
            return;
        }
        if (value is null)
        {
            Deactivate(effective, type, null);
            return;
        }
        // The handler is compiled in the realm of the document the element belongs to; a document with no window has none, and the handler stays dormant.
        if (element.Ctx.DefaultView is not { } window)
        {
            return;
        }
        var listener = GetOrCreate(effective, type, null, window, type switch
        {
            "error" => EventHandlerKind.Error,
            "beforeunload" => EventHandlerKind.BeforeUnload,
            _ => EventHandlerKind.Plain,
        });
        listener.Callback = null;
        listener.Raw = new RawHandler(value, element, type, effective);
        Activate(effective, type, listener);
    }

    // HTML §8.1.8.1 "determining the target of an event handler": a body or frameset element reflects the window-reflecting handlers to its Window.
    private static EventTarget? DetermineTarget(EventTarget target, string type) =>
        target is Html.HTMLBodyElement or Html.HTMLFrameSetElement && EventHandlerNames.IsWindowReflecting(type)
            ? ((Element)target).Ctx.DefaultView
            : target;

    private static HandlerListener GetOrCreate(EventTarget target, string type, WebRealm? realm, Html.Window? window, EventHandlerKind kind)
    {
        var map = s_attributes.GetOrCreateValue(target);
        var key = Key(realm, type);
        if (!map.TryGetValue(key, out var listener))
        {
            listener = new HandlerListener(realm, window, kind);
            map[key] = listener;
        }
        return listener;
    }

    // Each isolated world has its own handler attributes; content attributes (no realm yet) and the main world share one.
    private static (bool Main, WebRealm? World, string Type) Key(WebRealm? realm, string type) =>
        realm is { IsIsolated: true } ? (false, realm, type) : (true, null, type);

    // "Activate an event handler": one listener, appended when the handler becomes non-null.
    private static void Activate(EventTarget target, string type, HandlerListener listener)
    {
        if (!listener.Active)
        {
            listener.Active = true;
            target.AddEventListener(type, listener);
        }
    }

    // "Deactivate an event handler": the value becomes null and the listener leaves the list.
    private static void Deactivate(EventTarget target, string type, WebRealm? realm)
    {
        if (s_attributes.TryGetValue(target, out var map) && map.TryGetValue(Key(realm, type), out var listener))
        {
            listener.Callback = null;
            listener.Raw = null;
            if (listener.Active)
            {
                listener.Active = false;
                target.RemoveEventListener(type, listener);
            }
        }
    }

    private sealed class DelegateListener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event @event) => handler(@event);
    }

    private sealed record RawHandler(string Source, Element Element, string Type, EventTarget Target);

    private sealed class HandlerListener(WebRealm? firstRealm, Html.Window? window, EventHandlerKind kind) : EventListener
    {
        private WebRealm? _realm = firstRealm;

        // A handler made from a content attribute learns its realm when it first runs: the script environment may still be starting when the attribute is seen.
        private WebRealm Realm => _realm ??= window!.Scripting.Realm;

        public JsCallback? Callback { get; set; }

        /// <summary>The source of a content attribute that has not been compiled yet (an "internal raw uncompiled handler").</summary>
        public RawHandler? Raw { get; set; }

        public bool Active { get; set; }

        /// <summary>The handler's function; a content attribute is compiled first (HTML §8.1.8.1 "get the current value of the event handler").</summary>
        public JsCallback? Resolve()
        {
            if (Raw is not { } raw)
            {
                return Callback;
            }
            // Cleared first: the value becomes null when compilation fails, and compiling must not run twice.
            Raw = null;
            var owner = raw.Element.Ctx.DefaultView;
            if (owner is null)
            {
                return null;
            }
            var scripting = owner.Scripting;
            // Scripting is disabled by the host, or because the document was unloaded.
            if (scripting.ScriptingDisabled || scripting.Realm.Js.IsReleased)
            {
                return null;
            }

            if (!scripting.Csp.AllowsInline(RecursiveAI.OneWebRuntime.Csp.InlineKind.ScriptAttribute, raw.Source, element: raw.Element.MNode))
            {
                return null;
            }

            try
            {
                // Compiling an attribute is not the page building code from a string.
                using var compiling = scripting.EvaluatingForHost();
                JsValue function = EventHandlerCompiler.Compile(
                    scripting.Realm, scripting.Modules.DocumentUrl.AbsoluteUri, raw.Type, kind == EventHandlerKind.Error && ReferenceEquals(raw.Target, owner), raw.Source, raw.Element);
                Callback = JsCallbacks.ToFunction(scripting.Realm.Js, function, "EventTarget.on" + raw.Type, string.Empty, "value", JsCallbackConversion.TreatNonObjectAsNull);
            }
            catch (JsException e)
            {
                // Step 4.3: report the exception; the handler stays null.
                scripting.Loop.ReportException(ErrorReport.FromException(e));
                Callback = null;
            }
            return Callback;
        }

        public void HandleEvent(Event @event)
        {
            var callback = Resolve();
            if (callback is null)
            {
                return;
            }
            // HTML 8.1.8.1 "the event handler processing algorithm": an error thrown by the handler propagates to the dispatch, which reports it.
            var thisValue = Realm.Wrap(@event.CurrentTarget);
            if (kind == EventHandlerKind.Error && @event is Html.ErrorEvent error && @event.CurrentTarget is Html.Window or Html.WorkerGlobalScope)
            {
                // Step 3: at a global object an ErrorEvent calls the handler with five arguments, and a true result cancels the event.
                JsValue[] args = [JsValue.FromString(error.Message), JsValue.FromString(error.Filename), JsValue.FromNumber(error.Lineno), JsValue.FromNumber(error.Colno), error.ErrorValueIn(Realm)];
                var errorResult = Realm.InvokeCallback(callback, thisValue, args);
                if (errorResult.IsBoolean && errorResult.AsBoolean)
                {
                    @event.PreventDefault();
                }
                return;
            }
            var result = Realm.InvokeCallback(callback, thisValue, [Realm.Wrap(@event)]);
            if (kind == EventHandlerKind.BeforeUnload)
            {
                // Step 5: a non-null result cancels the event (and becomes returnValue of a BeforeUnloadEvent).
                if (!result.IsNull && !result.IsUndefined)
                {
                    @event.PreventDefault();
                    if (result.IsString && @event is Html.BeforeUnloadEvent { ReturnValue.Length: 0 } unload)
                    {
                        unload.ReturnValue = result.AsString;
                    }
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
