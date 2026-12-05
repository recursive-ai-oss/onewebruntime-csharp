using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Events;

// Touch Events over the renderer's touch pointers. The renderer raises the pointer events and the compatibility mouse events of a touch
// (Pointer Events §11.3) but not TouchEvent; the bridge makes them from the pointer events, so a page that listens for touchstart sees
// what a finger did.
internal sealed partial class InputBridge
{
    // One touch contact that is down: the identifier script sees, and what its element and last position were.
    private sealed class Contact
    {
        public int Identifier;
        public EventTarget Target = null!;
        public H.PointerEvent Last = null!;
    }

    private readonly Dictionary<int, Contact> _contacts = [];
    private readonly List<(TouchEvent Event, EventTarget Target)> _pendingTouch = [];
    private int _nextIdentifier;
    private bool _suppressMouse;

    // The most contacts one page tracks; a host reporting more (a stuck contact that never lifted) loses the oldest.
    private const int MaxContacts = 32;

    /// <summary>
    /// Looks at a trusted pointer or mouse event for touch input. Touch pointer events are turned into pending touch events; the first
    /// compatibility mouse event after them (and the end of the input call, <see cref="FlushTouch"/>) sends them, so a touch event comes after
    /// its pointer event and before the mouse events of the same gesture. Returns true when the event is a compatibility mouse event that a
    /// canceled touch event suppresses (Touch Events §7.1, "If the touchstart or touchend event is canceled, mouse events are not sent").
    /// </summary>
    private bool TouchSequence(H.DomEvent e, string type)
    {
        if (e is H.PointerEvent pe && type.StartsWith("pointer", StringComparison.Ordinal))
        {
            if (pe.PointerType == "touch")
            {
                if (type == "pointerdown")
                {
                    _suppressMouse = false;
                }
                QueueTouch(pe, type);
            }
            else
            {
                _suppressMouse = false;
            }
            return false;
        }
        if (type == "lostpointercapture" && _pendingTouch.Count > 0)
        {
            // Chrome: touchend comes before the lostpointercapture that the end of the touch causes.
            FlushTouch();
            return false;
        }
        if (type is "gotpointercapture" or "lostpointercapture" || (_pendingTouch.Count == 0 && !_suppressMouse))
        {
            return false;
        }
        FlushTouch();
        if (_suppressMouse && e.IsTrusted)
        {
            e.PreventDefault();
            e.StopImmediatePropagation();
            return true;
        }
        return false;
    }

    private void QueueTouch(H.PointerEvent pe, string type)
    {
        string? touchType = type switch { "pointerdown" => "touchstart", "pointermove" => "touchmove", "pointerup" => "touchend", "pointercancel" => "touchcancel", _ => null };
        if (touchType is null)
        {
            return;
        }
        H.EventTargetRef[] path = pe.ComposedPath();
        if (path.Length == 0 || Event.Resolve(path[0], _host) is not { } hit)
        {
            return;
        }
        if (!_contacts.TryGetValue(pe.PointerId, out Contact? contact))
        {
            if (type != "pointerdown")
            {
                return;
            }
            if (_contacts.Count >= MaxContacts)
            {
                _contacts.Clear();
            }
            // Touch identifiers count up from 0, as the platform's touch points of a session do.
            _contacts[pe.PointerId] = contact = new Contact { Identifier = _nextIdentifier++, Target = hit };
        }
        contact.Last = Copy(pe);
        var changed = new List<Touch> { TouchOf(contact) };
        if (touchType is "touchend" or "touchcancel")
        {
            _contacts.Remove(pe.PointerId);
        }
        var all = new List<Touch>();
        var onTarget = new List<Touch>();
        foreach (Contact c in _contacts.Values)
        {
            Touch t = ReferenceEquals(c, contact) ? changed[0] : TouchOf(c);
            all.Add(t);
            if (ReferenceEquals(c.Target, contact.Target))
            {
                onTarget.Add(t);
            }
        }
        // A touch that ended is in changedTouches only; one that is still down is in all three lists when it moved.
        var payload = new H.TouchEvent();
        payload.Reset(touchType, true, touchType != "touchcancel", true);
        payload.IsTrusted = true;
        payload.TimeStamp = pe.TimeStamp;
        payload.View = pe.View;
        payload.Modifiers = pe.Modifiers;
        var wrapper = (TouchEvent)Event.For(payload, _host);
        wrapper.SetTouches(all.ToArray(), onTarget.ToArray(), changed.ToArray());
        // The touch event goes to the element the touch started on, whatever the finger is over now (Touch Events §7).
        _pendingTouch.Add((wrapper, contact.Target));
    }

    // The renderer reuses one pointer event object per kind of input, so what a contact needs later is copied out now.
    private static H.PointerEvent Copy(H.PointerEvent from)
    {
        var to = new H.PointerEvent();
        to.Reset(from.Type, from.Bubbles, from.Cancelable, from.Composed);
        to.PointerId = from.PointerId;
        to.ClientX = from.ClientX;
        to.ClientY = from.ClientY;
        to.ScreenX = from.ScreenX;
        to.ScreenY = from.ScreenY;
        to.Width = from.Width;
        to.Height = from.Height;
        to.Pressure = from.Pressure;
        return to;
    }

    private Touch TouchOf(Contact c)
    {
        H.PointerEvent p = c.Last;
        double pageX = p.ClientX + (_host.Services.Provider?.ViewportScrollX ?? 0);
        double pageY = p.ClientY + (_host.Services.Provider?.ViewportScrollY ?? 0);
        return Touch.Make(_host, c.Identifier, c.Target, p.ClientX, p.ClientY, p.ScreenX, p.ScreenY, pageX, pageY, p.Width, p.Height, p.Pressure);
    }

    /// <summary>Sends the touch events waiting for their turn: at the first compatibility mouse event, and at the end of every input call.</summary>
    internal void FlushTouch()
    {
        if (_pendingTouch.Count == 0)
        {
            return;
        }
        var pending = _pendingTouch.ToArray();
        _pendingTouch.Clear();
        foreach ((TouchEvent e, EventTarget target) in pending)
        {
            _sendingTouch = true;
            try
            {
                H.EventDispatcher.Dispatch(Event.RefOf(target), e.Inner, _host.EventHooks);
            }
            finally
            {
                _sendingTouch = false;
            }
            // Touch Events: a canceled touchstart or touchend means the gesture is not a click; no mouse events follow.
            if (e.Inner.DefaultPrevented && e.Inner.Type is "touchstart" or "touchend")
            {
                _suppressMouse = true;
            }
        }
    }
}
