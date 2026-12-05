using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Events;

/// <summary>
/// The platform's side of trusted input that a renderer raises through OneHtml's dispatcher: what the renderer does not know and the
/// platform objects need. It listens at the window in the capture phase, so it runs before any page listener, and does three things.
/// It measures pointer movement (Pointer Lock: the distance from the previous <c>pointermove</c>). It pulls an edited text control's value
/// into the element before its <c>input</c> event is seen (HTML: the value changes first). And it applies pointer capture (Pointer
/// Events §9): while a pointer is captured, its events are re-raised at the capturing element instead of the element under the pointer.
/// </summary>
/// <remarks>
/// Threading: event-loop thread only. Created with the document's layout, because only a renderer raises trusted input.
/// </remarks>
internal sealed class InputBridge
{
    private readonly DomHost _host;
    private double _lastX;
    private double _lastY;
    private bool _haveLast;
    private double _moveX;
    private double _moveY;
    private bool _redispatching;

    private static readonly string[] s_pointerTypes =
    [
        "pointerover", "pointerenter", "pointerdown", "pointermove", "pointerup", "pointercancel", "pointerout", "pointerleave",
        "mouseover", "mouseenter", "mousedown", "mousemove", "mouseup", "mouseout", "mouseleave", "click", "dblclick", "auxclick", "contextmenu",
    ];

    // Trusted UI events other than pointer and mouse ones: each dispatch gets its own platform object (see OnTrustedUi).
    private static readonly string[] s_otherTrusted =
    [
        "wheel", "keydown", "keypress", "keyup", "focus", "blur", "focusin", "focusout", "beforeinput",
        "compositionstart", "compositionupdate", "compositionend",
    ];

    internal InputBridge(DomHost host)
    {
        _host = host;
        if (host.Document.EventWindow is not { } window)
        {
            return;
        }
        var options = new H.ListenerOptions { Capture = true, Passive = false };
        foreach (string type in s_pointerTypes)
        {
            window.AddEventListener(type, OnPointerOrMouse, options);
        }
        foreach (string type in s_otherTrusted)
        {
            window.AddEventListener(type, OnTrustedUi, options);
        }
        window.AddEventListener("input", OnInput, options);
    }

    // The renderer reuses one event object per kind of input. A listener that keeps an event must not see it change when the next input
    // arrives, so each dispatch starts with no platform object: the first listener's call makes a fresh one with a copy of the payload
    // (Event.Snapshot). Events that do not pass the window (non-composed ones inside a shadow tree) keep the earlier object.
    private static void Fresh(H.DomEvent e) => e.HostData = null;

    private void OnTrustedUi(H.DomEvent e)
    {
        if (e.IsTrusted)
        {
            Fresh(e);
        }
    }

    // ---- pointer and mouse events ----

    private void OnPointerOrMouse(H.DomEvent e)
    {
        if (!e.IsTrusted || _redispatching || e is not H.MouseEvent mouse)
        {
            return;
        }
        Fresh(e);
        PointerCaptureState captures = _host.Captures;
        string type = e.Type;
        // click, auxclick and contextmenu are pointer events by class but follow the mouse events: they are not among the events that move capture.
        bool isPointer = e is H.PointerEvent && type.StartsWith("pointer", StringComparison.Ordinal);
        int id = e is H.PointerEvent pe ? pe.PointerId : 1;
        if (type == "pointermove")
        {
            _moveX = _haveLast ? mouse.ClientX - _lastX : 0;
            _moveY = _haveLast ? mouse.ClientY - _lastY : 0;
            _lastX = mouse.ClientX;
            _lastY = mouse.ClientY;
            _haveLast = true;
        }
        if (type is "pointermove" or "mousemove" && Event.For(e, _host) is MouseEvent wrapper)
        {
            wrapper.SetMovement(_moveX, _moveY);
        }
        if (isPointer)
        {
            captures.Observe((H.PointerEvent)e);
        }
        // Pointer Events §9.2 "process pending pointer capture" runs before a pointer event is fired; it moves the capture target override.
        if (isPointer)
        {
            captures.ClearTrailing(id);
            captures.ProcessPending(id, (H.PointerEvent)e, _host);
        }
        // The compatibility mouse events and the click that follow a captured pointerup still go to the element that had the capture.
        if (!captures.TryGetOverride(id, out MutableNode captor) && (isPointer || !captures.TryGetTrailing(id, out captor)))
        {
            if (isPointer && type is "pointerup" or "pointercancel")
            {
                captures.ReleaseImplicitly(id, _host);
            }
            return;
        }
        // Workaround: onerender pointer capture. The renderer targets pointer events at the element under the pointer; until it takes a
        // capture target, the original event is stopped here and a copy is raised at the capturing element.
        if (type is "pointerover" or "pointerenter" or "pointerout" or "pointerleave" or "mouseover" or "mouseenter" or "mouseout" or "mouseleave")
        {
            // While the pointer is captured it is "over" the captor: the boundary events wait for the release (Pointer Events §9.3).
            H.EventTargetRef[] path = e.ComposedPath();
            if (path.Length > 0)
            {
                H.MouseEvent held = Copy(mouse);
                held.RelatedTarget = mouse.RelatedTarget;
                captures.Defer(id, path[0], held);
            }
            e.StopImmediatePropagation();
            return;
        }
        H.MouseEvent copy = Copy(mouse);
        if (type is "pointermove" or "mousemove" && Event.For(copy, _host) is MouseEvent copied)
        {
            copied.SetMovement(_moveX, _moveY);
        }
        e.StopImmediatePropagation();
        _redispatching = true;
        try
        {
            H.EventDispatcher.Dispatch(new H.EventTargetRef(captor), copy, _host.EventHooks);
        }
        finally
        {
            _redispatching = false;
        }
        if (copy.DefaultPrevented)
        {
            e.PreventDefault();
        }
        if (isPointer && type is "pointerup" or "pointercancel")
        {
            captures.ReleaseImplicitly(id, _host);
            ReplayBoundaryEvents(id);
        }
    }

    // Pointer Events §9.3: after the implicit release the boundary events that reflect where the pointer is now are sent.
    private void ReplayBoundaryEvents(int id)
    {
        _redispatching = true;
        try
        {
            foreach ((H.EventTargetRef target, H.MouseEvent held) in _host.Captures.TakeDeferred(id))
            {
                H.EventDispatcher.Dispatch(target, held, _host.EventHooks);
            }
        }
        finally
        {
            _redispatching = false;
        }
    }

    private static H.MouseEvent Copy(H.MouseEvent from)
    {
        H.MouseEvent to = from is H.PointerEvent ? new H.PointerEvent() : new H.MouseEvent();
        to.Reset(from.Type, from.Bubbles, from.Cancelable, from.Composed);
        to.IsTrusted = true;
        to.TimeStamp = from.TimeStamp;
        to.Detail = from.Detail;
        to.View = from.View;
        to.ScreenX = from.ScreenX;
        to.ScreenY = from.ScreenY;
        to.ClientX = from.ClientX;
        to.ClientY = from.ClientY;
        to.Button = from.Button;
        to.Buttons = from.Buttons;
        to.Modifiers = from.Modifiers;
        if (from is H.PointerEvent p && to is H.PointerEvent q)
        {
            q.PointerId = p.PointerId;
            q.Width = p.Width;
            q.Height = p.Height;
            q.Pressure = p.Pressure;
            q.TangentialPressure = p.TangentialPressure;
            q.TiltX = p.TiltX;
            q.TiltY = p.TiltY;
            q.Twist = p.Twist;
            q.PointerType = p.PointerType;
            q.IsPrimary = p.IsPrimary;
        }
        return to;
    }

    // ---- text editing ----

    private void OnInput(H.DomEvent e)
    {
        if (!e.IsTrusted || e is not H.InputEvent)
        {
            return;
        }
        Fresh(e);
        // The first entry of the composed path is the real target even inside an open shadow tree.
        H.EventTargetRef[] path = e.ComposedPath();
        if (path.Length == 0 || !path[0].IsNode)
        {
            return;
        }
        if (_host.Wrap(path[0].Node) is HTMLInputElement or HTMLTextAreaElement)
        {
            TextControlSync.Pull((HTMLElement)_host.Wrap(path[0].Node)!);
        }
    }
}

/// <summary>
/// Pointer capture state of a document (Pointer Events §9): per pointer the pending and the effective capture target override, and which
/// pointers exist and have buttons down.
/// </summary>
internal sealed class PointerCaptureState
{
    private readonly Dictionary<int, MutableNode> _pending = [];
    private readonly Dictionary<int, MutableNode> _override = [];
    private readonly HashSet<int> _active = [1];
    private readonly HashSet<int> _down = [];
    private readonly Dictionary<int, H.PointerEvent> _last = [];

    /// <summary>Records what a trusted pointer event says about its pointer: that it exists, and whether a button is down.</summary>
    public void Observe(H.PointerEvent e)
    {
        _active.Add(e.PointerId);
        if (e.Buttons != 0 || e.Type == "pointerdown")
        {
            _down.Add(e.PointerId);
        }
        else if (e.Type is "pointerup" or "pointercancel")
        {
            _down.Remove(e.PointerId);
        }
        if (!_last.TryGetValue(e.PointerId, out H.PointerEvent? snapshot))
        {
            _last[e.PointerId] = snapshot = new H.PointerEvent();
        }
        snapshot.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
        snapshot.PointerId = e.PointerId;
        snapshot.PointerType = e.PointerType;
        snapshot.IsPrimary = e.IsPrimary;
        snapshot.Width = e.Width;
        snapshot.Height = e.Height;
        snapshot.ClientX = e.ClientX;
        snapshot.ClientY = e.ClientY;
        snapshot.ScreenX = e.ScreenX;
        snapshot.ScreenY = e.ScreenY;
    }

    /// <summary>Pointer Events §9.1 <c>setPointerCapture</c> steps 1 to 5, as far as they concern state.</summary>
    public void Set(int pointerId, MutableNode element)
    {
        if (!_active.Contains(pointerId))
        {
            throw new Dom.DomException("No active pointer with the given id is found.", "NotFoundError");
        }
        if (!element.IsConnected)
        {
            throw new Dom.DomException("The element is not connected.", "InvalidStateError");
        }
        // Level 3: a pointer that is not in the active buttons state takes no capture (and the call is not an error).
        if (!_down.Contains(pointerId))
        {
            return;
        }
        _pending[pointerId] = element;
    }

    /// <summary><c>releasePointerCapture</c>: clears the pending override when it is this element.</summary>
    public void Release(int pointerId, MutableNode element)
    {
        if (!_active.Contains(pointerId))
        {
            throw new Dom.DomException("No active pointer with the given id is found.", "NotFoundError");
        }
        if (_pending.TryGetValue(pointerId, out MutableNode p) && p == element)
        {
            _pending.Remove(pointerId);
        }
    }

    /// <summary><c>hasPointerCapture</c>: whether the element is the pending capture target.</summary>
    public bool Has(int pointerId, MutableNode element) => _pending.TryGetValue(pointerId, out MutableNode p) && p == element;

    /// <summary>The element the events of <paramref name="pointerId"/> go to now (the capture target override), when there is one in the document.</summary>
    public bool TryGetOverride(int pointerId, out MutableNode captor) =>
        _override.TryGetValue(pointerId, out captor) && !captor.IsStale && captor.IsConnected;

    private readonly Dictionary<int, List<(H.EventTargetRef Target, H.MouseEvent Event)>> _deferred = [];

    /// <summary>Holds a boundary event (over, out, enter, leave) that the pointer's capture keeps from firing until it is released.</summary>
    public void Defer(int pointerId, H.EventTargetRef target, H.MouseEvent copy)
    {
        if (!_deferred.TryGetValue(pointerId, out var list))
        {
            _deferred[pointerId] = list = [];
        }
        // A drag over a very busy page must not grow without bound: the newest events are what describe where the pointer is.
        if (list.Count >= 256)
        {
            list.RemoveAt(0);
        }
        list.Add((target, copy));
    }

    /// <summary>The held boundary events in the order they were raised, emptying the list.</summary>
    public List<(H.EventTargetRef Target, H.MouseEvent Event)> TakeDeferred(int pointerId) =>
        _deferred.Remove(pointerId, out var list) ? list : [];

    private readonly Dictionary<int, MutableNode> _trailing = [];

    /// <summary>The element that had the capture when its pointer was released, until the next pointer event: the compatibility mouse events and <c>click</c> of that release go to it.</summary>
    public bool TryGetTrailing(int pointerId, out MutableNode captor) => _trailing.TryGetValue(pointerId, out captor) && !captor.IsStale && captor.IsConnected;

    /// <summary>Forgets the trailing target of a pointer.</summary>
    public void ClearTrailing(int pointerId) => _trailing.Remove(pointerId);

    /// <summary>Pointer Events §9.2 "process pending pointer capture": <c>lostpointercapture</c> at the old target, <c>gotpointercapture</c> at the new one.</summary>
    public void ProcessPending(int pointerId, H.PointerEvent cause, DomHost host)
    {
        _override.TryGetValue(pointerId, out MutableNode current);
        _pending.TryGetValue(pointerId, out MutableNode next);
        if (!current.IsNull && current != next)
        {
            Fire("lostpointercapture", pointerId, current, cause, host);
        }
        if (!next.IsNull && current != next)
        {
            Fire("gotpointercapture", pointerId, next, cause, host);
        }
        if (next.IsNull)
        {
            _override.Remove(pointerId);
        }
        else
        {
            _override[pointerId] = next;
        }
    }

    /// <summary>Pointer Events §9.3 implicit release: after <c>pointerup</c> or <c>pointercancel</c> the pending target is cleared and <c>lostpointercapture</c> fires.</summary>
    public void ReleaseImplicitly(int pointerId, DomHost host)
    {
        _pending.Remove(pointerId);
        _down.Remove(pointerId);
        if (_override.Remove(pointerId, out MutableNode old) && !old.IsStale && old.IsConnected && _last.TryGetValue(pointerId, out H.PointerEvent? cause))
        {
            _trailing[pointerId] = old;
            Fire("lostpointercapture", pointerId, old, cause, host);
        }
    }

    // gotpointercapture and lostpointercapture are pointer events that bubble, are not cancelable and are composed (Pointer Events §4.? table).
    private static void Fire(string type, int pointerId, MutableNode target, H.PointerEvent cause, DomHost host)
    {
        var e = new H.PointerEvent();
        e.Reset(type, true, false, true);
        e.IsTrusted = true;
        e.TimeStamp = cause.TimeStamp;
        e.PointerId = pointerId;
        e.PointerType = cause.PointerType;
        e.IsPrimary = cause.IsPrimary;
        e.Width = cause.Width;
        e.Height = cause.Height;
        e.ClientX = cause.ClientX;
        e.ClientY = cause.ClientY;
        e.ScreenX = cause.ScreenX;
        e.ScreenY = cause.ScreenY;
        H.EventDispatcher.Dispatch(new H.EventTargetRef(target), e, host.EventHooks);
    }
}
