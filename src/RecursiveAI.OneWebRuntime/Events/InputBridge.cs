using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using H = RecursiveAI.OneHtml.Events;
using StaticRange = RecursiveAI.OneWebRuntime.Dom.StaticRange;
using StaticRangeInit = RecursiveAI.OneWebRuntime.Dom.StaticRangeInit;

namespace RecursiveAI.OneWebRuntime.Events;

/// <summary>
/// The platform's side of trusted input that a renderer raises through OneHtml's dispatcher: what the renderer does not know and the
/// platform objects need. It listens at the window in the capture phase, so it runs before any page listener, and does two things.
/// It measures pointer movement (Pointer Lock: the distance from the previous <c>pointermove</c>), and it pulls an edited text control's
/// value into the element before its <c>input</c> event is seen (HTML: the value changes first). Pointer capture is the renderer's.
/// </summary>
/// <remarks>
/// Threading: event-loop thread only. Created with the document's layout, because only a renderer raises trusted input.
/// </remarks>
internal sealed partial class InputBridge
{
    private readonly DomHost _host;
    private double _lastX;
    private double _lastY;
    private bool _haveLast;
    private double _moveX;
    private double _moveY;
    private H.EventCallback? _controlSelection;

    private static readonly string[] s_pointerTypes =
    [
        "pointerover", "pointerenter", "pointerdown", "pointermove", "pointerup", "pointercancel", "pointerout", "pointerleave",
        "mouseover", "mouseenter", "mousedown", "mousemove", "mouseup", "mouseout", "mouseleave", "click", "dblclick", "auxclick", "contextmenu",
        "gotpointercapture", "lostpointercapture",
    ];

    // Trusted UI events other than pointer and mouse ones: each dispatch gets its own platform object (see OnTrustedUi).
    private static readonly string[] s_otherTrusted =
    [
        "wheel", "keydown", "keypress", "keyup", "focus", "blur", "focusin", "focusout", "beforeinput",
        "compositionstart", "compositionupdate", "compositionend",
    ];

    // Editing hosts (HTML §6.8): the renderer holds the caret and edits the DOM at it. The platform's Selection is told before input the renderer
    // interprets, and reads the renderer's selection back once it has moved it.
    private static readonly string[] s_selectionSync =
    [
        "pointerdown", "mousedown", "keydown", "keypress", "compositionstart", "compositionupdate", "beforeinput", "copy", "cut", "paste",
        "input", "selectionchange", "keyup", "compositionend", "pointerup", "mouseup", "click",
    ];

    // Touch Events: the renderer fires these after the pointer event of the same contact, native to the page. The platform object of each is made
    // here, before any page listener, so its touches name the elements they started on.
    private static readonly string[] s_touchTypes = ["touchstart", "touchmove", "touchend", "touchcancel"];

    internal InputBridge(DomHost host)
    {
        _host = host;
        Listen();
    }

    /// <summary>Adds the bridge's listeners to the window: at first, and again when <c>document.open()</c> has erased them.</summary>
    internal void Listen()
    {
        if (_host.Document.EventWindow is not { } window)
        {
            return;
        }
        // Passive: these only observe, so a wheel or touch listener of the bridge must not make the renderer hold scrolling for a page that has none (DOM §2.7).
        var options = new H.ListenerOptions { Capture = true, Passive = true };
        foreach (string type in s_pointerTypes)
        {
            window.AddEventListener(type, OnPointerOrMouse, options);
        }
        foreach (string type in s_otherTrusted)
        {
            window.AddEventListener(type, OnTrustedUi, options);
        }
        foreach (string type in s_touchTypes)
        {
            window.AddEventListener(type, OnTouch, options);
        }
        window.AddEventListener("input", OnInput, options);
        window.AddEventListener("keydown", OnKeyDownDefaultAction, new H.ListenerOptions { Capture = false, Passive = true });
        window.AddEventListener("select", OnControlSelection, options);
        window.AddEventListener("selectionchange", OnControlSelection, options);
        foreach (string type in s_selectionSync)
        {
            window.AddEventListener(type, OnSelectionSync, options);
        }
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
            if (e is H.KeyboardEvent { Type: "keydown" } key)
            {
                // HTML §6.4.3 activation triggering input event: a keydown of any key but Escape.
                if (key.Key != "Escape")
                {
                    _host.ActivationNotification();
                }

                _host.DragDrop.KeyDown(key.Key);
            }
        }
    }

    // Activation triggering input events (HTML §6.4.3: mousedown, a touch's pointerup) and the mouse events that drive drag and drop (HTML §6.11.5).
    private void UserGestureAndDrag(H.DomEvent e, H.MouseEvent mouse, string type)
    {
        switch (type)
        {
            case "mousedown":
                _host.ActivationNotification();
                H.EventTargetRef[] path = e.ComposedPath();
                _host.DragDrop.MouseDown(path.Length > 0 && path[0].IsNode ? _host.Wrap(path[0].Node) as Element : null, mouse.ClientX, mouse.ClientY, mouse.Button);
                break;
            case "pointerup" when e is H.PointerEvent { PointerType: "touch" }:
                _host.ActivationNotification();
                break;
            case "mousemove":
                _host.DragDrop.MouseMove(mouse.ClientX, mouse.ClientY, (int)mouse.Buttons);
                break;
            case "mouseup":
                _host.DragDrop.MouseUp(mouse.ClientX, mouse.ClientY);
                break;
        }
    }

    // ---- pointer and mouse events ----

    private void OnPointerOrMouse(H.DomEvent e)
    {
        if (!e.IsTrusted || e is not H.MouseEvent mouse)
        {
            return;
        }
        Fresh(e);
        string type = e.Type;
        if (e is H.PointerEvent pointer)
        {
            NoteContact(pointer);
        }
        UserGestureAndDrag(e, mouse, type);
        if (type is "pointerdown" or "pointerup")
        {
            // HTML §6.12.? "light dismiss open popovers": runs as the event reaches the window, before any listener of the page.
            H.EventTargetRef[] path = e.ComposedPath();
            Element? target = path.Length > 0 && path[0].IsNode ? _host.Wrap(path[0].Node) as Element : null;
            _host.DocumentObject.LightDismissOnPointerEvent(type == "pointerdown", target, mouse.ClientX, mouse.ClientY);
        }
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
    }

    private void OnTouch(H.DomEvent e)
    {
        if (e.IsTrusted && e is H.TouchEvent touch)
        {
            Fresh(e);
            ((TouchEvent)Event.For(e, _host)).AdoptPoints(_host, _contacts);
            if (e.Type is "touchend" or "touchcancel")
            {
                // The touch objects exist now; a lifted contact's number and size are not needed again.
                foreach (H.TouchPoint point in touch.ChangedTouches)
                {
                    ForgetContact(point.Identifier);
                }
            }
        }
    }

    // The renderer's touch points carry an identifier (a small number counted from 0 within a touch sequence, reused once every contact has lifted;
    // not the pointer id) and a position; the size, pressure and twist of the contact are on the pointer event it fires just before. The bridge
    // numbers the contacts the same way, so the contact of each touch point is found by its identifier (Touch Events section 5: radiusX, radiusY,
    // rotationAngle, force). A contact it cannot match reads as zero.
    private readonly Dictionary<int, TouchContact> _contacts = [];
    private readonly Dictionary<int, int> _touchIdOfPointer = [];
    private int _nextTouchId;

    // The most contacts one page tracks; a host reporting more (a stuck contact that never lifted) loses the oldest.
    private const int MaxContacts = 32;

    private void NoteContact(H.PointerEvent pe)
    {
        if (pe.PointerType != "touch")
        {
            return;
        }

        if (!_touchIdOfPointer.TryGetValue(pe.PointerId, out int id))
        {
            if (pe.Type is "pointerup" or "pointercancel")
            {
                return;
            }

            if (_touchIdOfPointer.Count >= MaxContacts)
            {
                _touchIdOfPointer.Clear();
                _contacts.Clear();
            }

            if (_touchIdOfPointer.Count == 0)
            {
                _nextTouchId = 0;
            }

            id = _nextTouchId++;
            _touchIdOfPointer[pe.PointerId] = id;
        }

        if (pe.Type is "pointerup" or "pointercancel")
        {
            // Kept until the touch event after it has been made.
            return;
        }

        // Touch Events: rotationAngle is the twist modulo 90, as the renderer reports it.
        _contacts[id] = new TouchContact(pe.Width / 2, pe.Height / 2, pe.Pressure, (float)(pe.Twist % 90));
    }

    private void ForgetContact(int identifier)
    {
        _ = _contacts.Remove(identifier);
        foreach (KeyValuePair<int, int> pair in _touchIdOfPointer)
        {
            if (pair.Value == identifier)
            {
                _ = _touchIdOfPointer.Remove(pair.Key);
                break;
            }
        }
    }

    // ---- close requests ----

    // HTML §6.? close requests: the Escape key, when no listener canceled its keydown, closes the topmost popover or modal dialog.
    // A page that stops the event before the window hides it from this listener.
    private void OnKeyDownDefaultAction(H.DomEvent e)
    {
        if (e.IsTrusted && !e.DefaultPrevented && e is H.KeyboardEvent { Key: "Escape" })
        {
            _host.DocumentObject.ProcessCloseRequest();
        }
    }

    // ---- text editing ----

    // The keys and the pointer move the selection of a text field inside the renderer, which says so with select and selectionchange (HTML
    // §4.10.20). The element takes it over before a listener reads selectionStart.
    private void OnControlSelection(H.DomEvent e)
    {
        if (e.IsTrusted && FieldOf(e) is { } field)
        {
            TextControlSync.PullSelection(field);
        }
    }

    private HTMLElement? FieldOf(H.DomEvent e)
    {
        H.EventTargetRef[] path = e.ComposedPath();
        return path.Length > 0 && path[0].IsNode && _host.Wrap(path[0].Node) is HTMLElement field and (HTMLInputElement or HTMLTextAreaElement) ? field : null;
    }

    // Neither event is composed, so a field in a shadow tree is listened to itself, from the first key or press that reaches it. Adding the same
    // listener again does nothing (DOM §2.7).
    private void WatchField(H.DomEvent e)
    {
        if (FieldOf(e) is { } field)
        {
            var options = new H.ListenerOptions { Capture = true, Passive = true };
            _ = field.MNode.AddEventListener("select", _controlSelection ??= OnControlSelection, options, this);
            _ = field.MNode.AddEventListener("selectionchange", _controlSelection, options, this);
        }
    }

    private void OnSelectionSync(H.DomEvent e)
    {
        if (e.IsTrusted && e.Type is "keydown" or "pointerdown")
        {
            WatchField(e);
        }
        if (!e.IsTrusted || _host.DocumentObject.GetSelection() is not { } selection)
        {
            return;
        }
        if (selection.IsPushing)
        {
            if (e.Type == "selectionchange")
            {
                e.StopImmediatePropagation();
            }
            return;
        }
        // Selection API: the document's selectionchange. The renderer queues one for a change it was given or that was read back from it, and
        // script has been told of those already.
        if (e.Type == "selectionchange" && !e.Bubbles && !selection.IsFiring && selection.TakeRendererEcho())
        {
            e.StopImmediatePropagation();
            return;
        }
        switch (e.Type)
        {
            case "pointerdown" or "mousedown" or "keydown" or "keypress" or "compositionstart" or "compositionupdate" or "beforeinput" or "copy" or "cut" or "paste":
                selection.PushToRenderer();
                if (e is H.InputEvent { Type: "beforeinput" } before)
                {
                    SetTargetRanges(before, selection);
                }
                break;
            default:
                selection.PullFromRenderer();
                break;
        }
    }

    // Input Events §5.1.2 getTargetRanges(): the range an edit at an editing host replaces. The renderer reports none, so it is the selection, for the
    // edits that replace or insert at it; a delete with a collapsed selection removes something the platform does not know the extent of.
    private void SetTargetRanges(H.InputEvent e, Selection selection)
    {
        H.EventTargetRef[] path = e.ComposedPath();
        if (path.Length == 0 || !path[0].IsNode || _host.Wrap(path[0].Node) is not HTMLElement target || target is HTMLInputElement or HTMLTextAreaElement
            || e.InputType.StartsWith("insertComposition", StringComparison.Ordinal)
            || selection.RangeCount == 0 || selection.GetRangeAt(0) is not { } range
            || (range.Collapsed && e.InputType.StartsWith("delete", StringComparison.Ordinal)))
        {
            return;
        }
        if (Event.For(e, _host) is InputEvent wrapper)
        {
            wrapper.SetTargetRanges([new StaticRange(new StaticRangeInit { StartContainer = range.StartContainer, StartOffset = range.StartOffset, EndContainer = range.EndContainer, EndOffset = range.EndOffset })]);
        }
    }

    private void OnInput(H.DomEvent e)
    {
        if (!e.IsTrusted)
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
        else if (_host.Wrap(path[0].Node) is HTMLSelectElement select)
        {
            select.PullSelectedness();
        }
    }
}
