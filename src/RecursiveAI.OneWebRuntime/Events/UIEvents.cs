using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Events;

/// <summary>Makes the typed platform object of an event the mutable layer or the renderer made (UI Events payload classes).</summary>
internal static class UiEventFactory
{
    /// <summary>The typed object for <paramref name="e"/>, or null for an event with no typed payload (the caller then uses a plain <c>Event</c>).</summary>
    public static Event? Wrap(H.DomEvent e) => e switch
    {
        H.PointerEvent => PointerEvent.NewPointer(),
        H.WheelEvent => WheelEvent.NewWheel(),
        H.DragEvent => null,
        H.MouseEvent => MouseEvent.NewMouse(),
        H.KeyboardEvent => KeyboardEvent.NewKeyboard(),
        H.FocusEvent => FocusEvent.NewFocus(),
        H.InputEvent => InputEvent.NewInput(),
        H.CompositionEvent => CompositionEvent.NewComposition(),
        H.TouchEvent => TouchEvent.NewTouch(),
        H.UiEvent => UIEvent.NewUi(),
        _ => null,
    };

    /// <summary>
    /// A copy of the payload of a trusted event, for <see cref="Event.Snapshot"/>; null for an event without a typed payload. The related target
    /// is not copied: it is read live, because the dispatcher retargets it for each listener.
    /// </summary>
    public static H.DomEvent? Snapshot(H.DomEvent e)
    {
        H.DomEvent copy;
        switch (e)
        {
            case H.PointerEvent p:
                var pc = new H.PointerEvent();
                pc.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
                pc.PointerId = p.PointerId;
                pc.Width = p.Width;
                pc.Height = p.Height;
                pc.Pressure = p.Pressure;
                pc.TangentialPressure = p.TangentialPressure;
                pc.TiltX = p.TiltX;
                pc.TiltY = p.TiltY;
                pc.Twist = p.Twist;
                pc.PointerType = p.PointerType;
                pc.IsPrimary = p.IsPrimary;
                CopyMouse(p, pc);
                copy = pc;
                break;
            case H.WheelEvent w:
                var wc = new H.WheelEvent();
                wc.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
                wc.DeltaX = w.DeltaX;
                wc.DeltaY = w.DeltaY;
                wc.DeltaZ = w.DeltaZ;
                wc.DeltaMode = w.DeltaMode;
                CopyMouse(w, wc);
                copy = wc;
                break;
            case H.DragEvent:
                return null;
            case H.MouseEvent m:
                var mc = new H.MouseEvent();
                mc.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
                CopyMouse(m, mc);
                copy = mc;
                break;
            case H.KeyboardEvent k:
                var kc = new H.KeyboardEvent();
                kc.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
                kc.Key = k.Key;
                kc.Code = k.Code;
                kc.Location = k.Location;
                kc.Repeat = k.Repeat;
                kc.IsComposing = k.IsComposing;
                kc.KeyCode = k.KeyCode;
                kc.CharCode = k.CharCode;
                kc.Modifiers = k.Modifiers;
                kc.Detail = k.Detail;
                kc.View = k.View;
                copy = kc;
                break;
            case H.InputEvent i:
                var ic = new H.InputEvent();
                ic.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
                ic.Data = i.Data;
                ic.IsComposing = i.IsComposing;
                ic.InputType = i.InputType;
                ic.Detail = i.Detail;
                ic.View = i.View;
                copy = ic;
                break;
            case H.CompositionEvent c:
                var cc = new H.CompositionEvent();
                cc.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
                cc.Data = c.Data;
                cc.Detail = c.Detail;
                cc.View = c.View;
                copy = cc;
                break;
            case H.FocusEvent f:
                var fc = new H.FocusEvent();
                fc.Reset(e.Type, e.Bubbles, e.Cancelable, e.Composed);
                fc.Detail = f.Detail;
                fc.View = f.View;
                copy = fc;
                break;
            default:
                return null;
        }
        copy.IsTrusted = e.IsTrusted;
        copy.TimeStamp = e.TimeStamp;
        return copy;
    }

    private static void CopyMouse(H.MouseEvent from, H.MouseEvent to)
    {
        to.Detail = from.Detail;
        to.View = from.View;
        to.ScreenX = from.ScreenX;
        to.ScreenY = from.ScreenY;
        to.ClientX = from.ClientX;
        to.ClientY = from.ClientY;
        to.Button = from.Button;
        to.Buttons = from.Buttons;
        to.Modifiers = from.Modifiers;
    }

    /// <summary>The object <c>document.createEvent(interface)</c> makes (DOM §4.5.? "createEvent"): an uninitialized event of the named interface, or null for a name this platform does not know.</summary>
    public static Event? CreateByName(string name) => name.ToLowerInvariant() switch
    {
        "event" or "events" or "htmlevents" or "svgevents" => Event.NewUninitialized(),
        "uievent" or "uievents" => UIEvent.NewUi(new H.UiEvent()),
        "mouseevent" or "mouseevents" => MouseEvent.NewMouse(new H.MouseEvent()),
        "keyboardevent" => KeyboardEvent.NewKeyboard(new H.KeyboardEvent()),
        "focusevent" => FocusEvent.NewFocus(new H.FocusEvent()),
        "touchevent" => TouchEvent.NewTouch(new H.TouchEvent()),
        "compositionevent" => CompositionEvent.NewComposition(new H.CompositionEvent()),
        "customevent" => CustomEvent.NewCustom(),
        _ => null,
    };
}

/// <summary>Modifier bits that OneHtml's payload has no flag for (UI Events §3.8.3 "Modifier keys" beyond the common ones).</summary>
[Flags]
internal enum ExtraModifiers : ushort
{
    None = 0,
    Fn = 1,
    FnLock = 2,
    Hyper = 4,
    ScrollLock = 8,
    Super = 16,
    Symbol = 32,
    SymbolLock = 64,
}

/// <summary>The behaviour of <c>UIEvent</c> (UI Events §3.2): the wrapper of one OneHtml UI payload.</summary>
public partial class UIEvent
{
    private Window? _view;

    /// <summary>Modifier states the payload has no flag for.</summary>
    internal ExtraModifiers Extra;

    internal H.UiEvent Ui => (H.UiEvent)Payload;

    internal static UIEvent NewUi() => new();

    internal static UIEvent NewUi(H.UiEvent uninitialized)
    {
        var e = new UIEvent();
        e.Inner = uninitialized;
        uninitialized.HostData = e;
        return e;
    }

    private partial void Construct(string type, UIEventInit? eventInitDict) => Create(new H.UiEvent(), type, eventInitDict);

    /// <summary>Gives the wrapper its payload and applies the dictionary members shared by the whole family.</summary>
    internal void Create(H.UiEvent payload, string type, UIEventInit? init)
    {
        ArgumentNullException.ThrowIfNull(type);
        payload.Reset(type, init?.Bubbles ?? false, init?.Cancelable ?? false, init?.Composed ?? false);
        Inner = payload;
        payload.HostData = this;
        payload.Detail = init?.Detail ?? 0;
        _view = init?.View;
    }

    /// <summary>Applies the modifier members of <see cref="EventModifierInit"/> to a payload that carries flags.</summary>
    internal H.EventModifiers ReadModifiers(EventModifierInit? init)
    {
        var m = H.EventModifiers.None;
        if (init is null)
        {
            return m;
        }
        if (init.CtrlKey)
        {
            m |= H.EventModifiers.Control;
        }
        if (init.ShiftKey)
        {
            m |= H.EventModifiers.Shift;
        }
        if (init.AltKey)
        {
            m |= H.EventModifiers.Alt;
        }
        if (init.MetaKey)
        {
            m |= H.EventModifiers.Meta;
        }
        if (init.ModifierCapsLock)
        {
            m |= H.EventModifiers.CapsLock;
        }
        if (init.ModifierNumLock)
        {
            m |= H.EventModifiers.NumLock;
        }
        if (init.ModifierAltGraph)
        {
            m |= H.EventModifiers.AltGraph;
        }
        Extra = (init.ModifierFn ? ExtraModifiers.Fn : 0) | (init.ModifierFnLock ? ExtraModifiers.FnLock : 0) | (init.ModifierHyper ? ExtraModifiers.Hyper : 0)
            | (init.ModifierScrollLock ? ExtraModifiers.ScrollLock : 0) | (init.ModifierSuper ? ExtraModifiers.Super : 0)
            | (init.ModifierSymbol ? ExtraModifiers.Symbol : 0) | (init.ModifierSymbolLock ? ExtraModifiers.SymbolLock : 0);
        return m;
    }

    internal H.EventModifiers CurrentModifiers => Payload switch
    {
        H.MouseEvent m => m.Modifiers,
        H.KeyboardEvent k => k.Modifiers,
        H.TouchEvent t => t.Modifiers,
        _ => H.EventModifiers.None,
    };

    /// <summary>UI Events §3.8.2 <c>getModifierState</c>: the modifier names of the specification; a name it does not define is false.</summary>
    internal bool ModifierState(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        H.EventModifiers m = CurrentModifiers;
        return key switch
        {
            "Control" => (m & H.EventModifiers.Control) != 0,
            "Shift" => (m & H.EventModifiers.Shift) != 0,
            "Alt" => (m & H.EventModifiers.Alt) != 0,
            "Meta" => (m & H.EventModifiers.Meta) != 0,
            "CapsLock" => (m & H.EventModifiers.CapsLock) != 0,
            "NumLock" => (m & H.EventModifiers.NumLock) != 0,
            "AltGraph" => (m & H.EventModifiers.AltGraph) != 0,
            "Fn" => (Extra & ExtraModifiers.Fn) != 0,
            "FnLock" => (Extra & ExtraModifiers.FnLock) != 0,
            "Hyper" => (Extra & ExtraModifiers.Hyper) != 0,
            "ScrollLock" => (Extra & ExtraModifiers.ScrollLock) != 0,
            "Super" => (Extra & ExtraModifiers.Super) != 0,
            "Symbol" => (Extra & ExtraModifiers.Symbol) != 0,
            "SymbolLock" => (Extra & ExtraModifiers.SymbolLock) != 0,
            _ => false,
        };
    }

    /// <summary>Implements <c>view</c>: the window for events the platform raises, except input events (observed in Chrome).</summary>
    public virtual partial Window? View => _view ?? (Payload.IsTrusted && this is not InputEvent ? Host?.DefaultView : null);

    /// <summary>Implements <c>detail</c>.</summary>
    public virtual partial int Detail => Ui.Detail;

    /// <summary>Implements <c>which</c>: the legacy button or key number (see <see cref="LegacyWhich"/>).</summary>
    public virtual partial uint Which => LegacyWhich();

    /// <summary>The value of <c>which</c> for this kind of event; 0 for a plain UI event.</summary>
    internal virtual uint LegacyWhich() => 0;

    /// <summary>Implements <c>initUIEvent(...)</c> (deprecated): does nothing while the event is dispatching.</summary>
    public virtual partial void InitUIEvent(string typeArg, bool bubblesArg, bool cancelableArg, Window? viewArg, int detailArg)
    {
        ArgumentNullException.ThrowIfNull(typeArg);
        if (Inner.IsDispatching)
        {
            return;
        }
        Inner.Reset(typeArg, bubblesArg, cancelableArg, false);
        _view = viewArg;
        Ui.Detail = detailArg;
    }
}

/// <summary>The behaviour of <c>MouseEvent</c> (UI Events §3.4, CSSOM View §9 for the page, offset and layer coordinates, Pointer Lock for movement).</summary>
public partial class MouseEvent
{
    private double _movementX;
    private double _movementY;
    private EventTarget? _related;
    // The viewport's scroll offset when the event was made, which its page coordinates keep (observed in Chrome).
    private double _scrollX, _scrollY;

    internal void TakeScrollOffset(DomHost? host) => (_scrollX, _scrollY) = host?.CreatedLayout?.ScrollOffsetAsShown ?? default;

    internal void TakeScrollOffset(MouseEvent from) => (_scrollX, _scrollY) = (from._scrollX, from._scrollY);

    internal H.MouseEvent Mouse => (H.MouseEvent)Payload;

    internal static MouseEvent NewMouse() => new();

    internal static MouseEvent NewMouse(H.MouseEvent uninitialized)
    {
        var e = new MouseEvent();
        e.Inner = uninitialized;
        uninitialized.HostData = e;
        return e;
    }

    private partial void Construct(string type, MouseEventInit? eventInitDict) => CreateMouse(new H.MouseEvent(), type, eventInitDict);

    /// <summary>Gives the wrapper a mouse payload from the dictionary.</summary>
    internal void CreateMouse(H.MouseEvent payload, string type, MouseEventInit? init)
    {
        Create(payload, type, init);
        if (init is null)
        {
            return;
        }
        payload.ScreenX = init.ScreenX;
        payload.ScreenY = init.ScreenY;
        payload.ClientX = init.ClientX;
        payload.ClientY = init.ClientY;
        payload.Button = init.Button;
        payload.Buttons = init.Buttons;
        payload.Modifiers = ReadModifiers(init);
        payload.RelatedTarget = RefOf(init.RelatedTarget);
        _related = init.RelatedTarget;
        // An event with no view has no window whose scroll offset its page coordinates could add.
        TakeScrollOffset(init.View?.DocHost);
        _movementX = Math.Truncate(init.MovementX);
        _movementY = Math.Truncate(init.MovementY);
    }

    /// <summary>Sets the movement of a trusted <c>pointermove</c> or <c>mousemove</c> (Pointer Lock §4.1): the distance from the previous one.</summary>
    internal void SetMovement(double x, double y)
    {
        _movementX = x;
        _movementY = y;
    }

    /// <summary>
    /// A coordinate as script reads it. Pointer events keep the fractions of the device position, except <c>click</c>, <c>auxclick</c> and
    /// <c>contextmenu</c>; every other mouse event class reports whole CSS pixels, rounded down (observed in Chrome, for events the user
    /// agent raises and for constructed ones alike; UI Events leaves it open and WPT accepts either).
    /// </summary>
    private double Coord(double value) => this is PointerEvent && Payload.Type is not ("click" or "auxclick" or "contextmenu") ? value : Math.Floor(value);

    private bool IsMoveType => Payload.Type is "pointermove" or "mousemove" or "pointerrawupdate";

    /// <summary>Implements <c>screenX</c>: the viewport position plus the window's place on the screen the host gives (CSSOM View §4).</summary>
    public virtual partial double ScreenX => Coord(Mouse.ScreenX);

    /// <summary>Implements <c>screenY</c>.</summary>
    public virtual partial double ScreenY => Coord(Mouse.ScreenY);

    /// <summary>Implements <c>clientX</c>: the position in the viewport in CSS pixels, fractions kept (<c>double</c>, as current browsers and the drafts have it).</summary>
    public virtual partial double ClientX => Coord(Mouse.ClientX);

    /// <summary>Implements <c>clientY</c>.</summary>
    public virtual partial double ClientY => Coord(Mouse.ClientY);

    /// <summary>Implements <c>layerX</c> (legacy): the same as the page coordinate.</summary>
    public virtual partial int LayerX => (int)PageX;

    /// <summary>Implements <c>layerY</c> (legacy).</summary>
    public virtual partial int LayerY => (int)PageY;

    /// <summary>Implements <c>ctrlKey</c>.</summary>
    public virtual partial bool CtrlKey => (Mouse.Modifiers & H.EventModifiers.Control) != 0;

    /// <summary>Implements <c>shiftKey</c>.</summary>
    public virtual partial bool ShiftKey => (Mouse.Modifiers & H.EventModifiers.Shift) != 0;

    /// <summary>Implements <c>altKey</c>.</summary>
    public virtual partial bool AltKey => (Mouse.Modifiers & H.EventModifiers.Alt) != 0;

    /// <summary>Implements <c>metaKey</c>.</summary>
    public virtual partial bool MetaKey => (Mouse.Modifiers & H.EventModifiers.Meta) != 0;

    /// <summary>
    /// Implements <c>button</c>. Pointer events that do not report a button change (move, over, out, enter, leave) report -1, as
    /// Pointer Events §8.1 says (the renderer's payload holds 0 for them).
    /// </summary>
    public virtual partial short Button => this is PointerEvent && Payload.IsTrusted && !ChangesButton ? (short)-1 : Mouse.Button;

    /// <summary>Whether the event type reports the button that changed.</summary>
    internal bool ChangesButton => Payload.Type is "pointerdown" or "pointerup" or "click" or "auxclick" or "contextmenu" or "dblclick" or "mousedown" or "mouseup";

    /// <summary>Implements <c>buttons</c>.</summary>
    public virtual partial ushort Buttons => Mouse.Buttons;

    /// <summary>Implements <c>relatedTarget</c>: retargeted for the current listener by the dispatcher.</summary>
    public virtual partial EventTarget? RelatedTarget => Resolve(((H.MouseEvent)Inner).RelatedTarget, Host) ?? (Host is null ? _related : null); // DOM §2.9 dispatch, "clearTargets": once dispatched, only the dispatcher's value stands

    /// <summary>
    /// Implements <c>pageX</c> (CSSOM View §9): the client position plus the viewport's scroll offset when the event was made, as observed
    /// in Chrome: a later scroll does not change it, reading it lays nothing out, and an event script makes without a <c>view</c> adds nothing.
    /// </summary>
    public virtual partial double PageX => Coord(Mouse.ClientX + _scrollX);

    /// <summary>Implements <c>pageY</c>; see <see cref="PageX"/>.</summary>
    public virtual partial double PageY => Coord(Mouse.ClientY + _scrollY);

    /// <summary>Implements <c>x</c>: the same as <c>clientX</c>.</summary>
    public virtual partial double X => ClientX;

    /// <summary>Implements <c>y</c>: the same as <c>clientY</c>.</summary>
    public virtual partial double Y => ClientY;

    private double? _offsetX, _offsetY;

    /// <summary>
    /// Implements <c>offsetX</c> (CSSOM View §9): the position relative to the padding edge of the target element. A script that keeps the event and
    /// reads it after dispatch (a library that handles pointer events on the next animation frame) still gets the position relative to the target,
    /// as observed in Chrome 156 (testdata/oracle/mouse-offset gives identical results on both engines), computed at the first read and kept; the specification's text would give the page position then. A target that is not an
    /// element has the page position.
    /// </summary>
    public virtual partial double OffsetX => (_offsetX = OffsetFromTarget(horizontal: true, _offsetX)).Value;

    /// <summary>Implements <c>offsetY</c>; see <see cref="OffsetX"/>.</summary>
    public virtual partial double OffsetY => (_offsetY = OffsetFromTarget(horizontal: false, _offsetY)).Value;

    private double OffsetFromTarget(bool horizontal, double? kept)
    {
        // While the event is dispatching the target's box can still move between listeners, so it is measured again; afterwards the first value stands.
        if (kept is { } known && !Inner.IsDispatching)
        {
            return known;
        }

        if (Target is not Element el || Host?.Services.Provider is null)
        {
            return horizontal ? PageX : PageY;
        }

        var box = el.GetBoundingClientRect();
        return horizontal ? Coord(ClientX - (box.Left + el.ClientLeft)) : Coord(ClientY - (box.Top + el.ClientTop));
    }

    /// <summary>Implements <c>movementX</c>: for a <c>pointermove</c> or <c>mousemove</c> the distance from the previous one; 0 for other types.</summary>
    public virtual partial double MovementX => IsMoveType || !Payload.IsTrusted ? _movementX : 0;

    /// <summary>Implements <c>movementY</c>.</summary>
    public virtual partial double MovementY => IsMoveType || !Payload.IsTrusted ? _movementY : 0;

    /// <summary>
    /// The legacy <c>which</c> of a mouse event: the button plus one for events that report a button change, and for events made by
    /// script. For the user agent's own move, over, out, enter and leave mouse events, the button held down (left 1, else middle 2,
    /// else right 3, else 0); 0 for its pointer, wheel and other events that report no change (observed in Chrome).
    /// </summary>
    internal override uint LegacyWhich()
    {
        if (!Payload.IsTrusted || ChangesButton)
        {
            return (uint)Math.Max(0, Button + 1);
        }
        if (Payload.Type is not ("mousemove" or "mouseover" or "mouseout" or "mouseenter" or "mouseleave"))
        {
            return 0;
        }
        ushort held = Buttons;
        return (held & 1) != 0 ? 1u : (held & 4) != 0 ? 2u : (held & 2) != 0 ? 3u : 0u;
    }

    /// <summary>Implements <c>getModifierState(keyArg)</c>.</summary>
    public virtual partial bool GetModifierState(string keyArg) => ModifierState(keyArg);

    /// <summary>Implements <c>initMouseEvent(...)</c> (deprecated): does nothing while the event is dispatching.</summary>
    public virtual partial void InitMouseEvent(string typeArg, bool bubblesArg, bool cancelableArg, Window? viewArg, int detailArg, int screenXArg, int screenYArg, int clientXArg, int clientYArg, bool ctrlKeyArg, bool altKeyArg, bool shiftKeyArg, bool metaKeyArg, short buttonArg, EventTarget? relatedTargetArg)
    {
        if (Inner.IsDispatching)
        {
            return;
        }
        InitUIEvent(typeArg, bubblesArg, cancelableArg, viewArg, detailArg);
        TakeScrollOffset(viewArg?.DocHost);
        Mouse.ScreenX = screenXArg;
        Mouse.ScreenY = screenYArg;
        Mouse.ClientX = clientXArg;
        Mouse.ClientY = clientYArg;
        Mouse.Button = buttonArg;
        Mouse.RelatedTarget = RefOf(relatedTargetArg);
        _related = relatedTargetArg;
        H.EventModifiers m = H.EventModifiers.None;
        m |= ctrlKeyArg ? H.EventModifiers.Control : 0;
        m |= altKeyArg ? H.EventModifiers.Alt : 0;
        m |= shiftKeyArg ? H.EventModifiers.Shift : 0;
        m |= metaKeyArg ? H.EventModifiers.Meta : 0;
        Mouse.Modifiers = m;
    }
}

/// <summary>The behaviour of <c>PointerEvent</c> (Pointer Events §4).</summary>
public partial class PointerEvent
{
    private int? _tiltX;
    private int? _tiltY;
    private double? _altitude;
    private double? _azimuth;
    private int _twist;
    private int _persistentDeviceId;
    private IReadOnlyList<PointerEvent> _coalesced = [];
    private IReadOnlyList<PointerEvent> _predicted = [];

    internal H.PointerEvent Pointer => (H.PointerEvent)Payload;

    internal static PointerEvent NewPointer() => new();

    private partial void Construct(string type, PointerEventInit? eventInitDict)
    {
        var payload = new H.PointerEvent();
        CreateMouse(payload, type, eventInitDict);
        if (eventInitDict is null)
        {
            payload.Width = payload.Height = 1;
            return;
        }
        payload.PointerId = eventInitDict.PointerId;
        payload.Width = eventInitDict.Width;
        payload.Height = eventInitDict.Height;
        payload.Pressure = eventInitDict.Pressure;
        payload.TangentialPressure = eventInitDict.TangentialPressure;
        payload.PointerType = eventInitDict.PointerType;
        payload.IsPrimary = eventInitDict.IsPrimary;
        _twist = eventInitDict.Twist;
        _persistentDeviceId = eventInitDict.PersistentDeviceId;
        _coalesced = eventInitDict.CoalescedEvents;
        _predicted = eventInitDict.PredictedEvents;
        // Pointer Events §4.1.? "tilt and spherical angles": give one pair and the other follows; both given, the tilt wins.
        if (eventInitDict.TiltX is not null || eventInitDict.TiltY is not null)
        {
            _tiltX = eventInitDict.TiltX ?? 0;
            _tiltY = eventInitDict.TiltY ?? 0;
        }
        else if (eventInitDict.AltitudeAngle is not null || eventInitDict.AzimuthAngle is not null)
        {
            _altitude = eventInitDict.AltitudeAngle ?? Math.PI / 2;
            _azimuth = eventInitDict.AzimuthAngle ?? 0;
        }
    }

    private (int X, int Y) Tilt()
    {
        if (_tiltX is { } x)
        {
            return (x, _tiltY ?? 0);
        }
        if (_altitude is { } alt)
        {
            double az = _azimuth ?? 0;
            double r = Math.Tan(Math.PI / 2 - alt);
            return ((int)Math.Round(Math.Atan(r * Math.Cos(az)) * 180 / Math.PI), (int)Math.Round(Math.Atan(r * Math.Sin(az)) * 180 / Math.PI));
        }
        return ((int)Math.Round(Pointer.TiltX), (int)Math.Round(Pointer.TiltY));
    }

    private (double Altitude, double Azimuth) Spherical()
    {
        if (_altitude is { } alt)
        {
            return (alt, _azimuth ?? 0);
        }
        (int tx, int ty) = Tilt();
        if (tx == 0 && ty == 0)
        {
            return (Math.PI / 2, 0);
        }
        double tanX = Math.Tan(tx * Math.PI / 180);
        double tanY = Math.Tan(ty * Math.PI / 180);
        double azimuth = Math.Atan2(tanY, tanX);
        if (azimuth < 0)
        {
            azimuth += 2 * Math.PI;
        }
        double altitude = Math.Abs(tx) == 90 || Math.Abs(ty) == 90 ? 0 : Math.Atan(1 / Math.Sqrt(tanX * tanX + tanY * tanY));
        return (altitude, azimuth);
    }

    /// <summary>Implements <c>pointerId</c>.</summary>
    public virtual partial int PointerId => Pointer.PointerId;

    /// <summary>Implements <c>width</c>: the contact width in CSS pixels, 1 by default.</summary>
    public virtual partial double Width => Pointer.Width;

    /// <summary>Implements <c>height</c>.</summary>
    public virtual partial double Height => Pointer.Height;

    /// <summary>Implements <c>pressure</c>: 0 to 1.</summary>
    public virtual partial float Pressure => Pointer.Pressure;

    /// <summary>Implements <c>tangentialPressure</c>.</summary>
    public virtual partial float TangentialPressure => Pointer.TangentialPressure;

    /// <summary>Implements <c>tiltX</c> in whole degrees.</summary>
    public virtual partial int TiltX => Tilt().X;

    /// <summary>Implements <c>tiltY</c> in whole degrees.</summary>
    public virtual partial int TiltY => Tilt().Y;

    /// <summary>Implements <c>twist</c> in whole degrees.</summary>
    public virtual partial int Twist => _twist != 0 ? _twist : (int)Pointer.Twist;

    /// <summary>Implements <c>altitudeAngle</c> in radians: π/2 when the pointer is perpendicular to the surface.</summary>
    public virtual partial double AltitudeAngle => Spherical().Altitude;

    /// <summary>Implements <c>azimuthAngle</c> in radians.</summary>
    public virtual partial double AzimuthAngle => Spherical().Azimuth;

    /// <summary>Implements <c>pointerType</c>: <c>mouse</c>, <c>pen</c>, <c>touch</c> or empty.</summary>
    public virtual partial string PointerType => Pointer.PointerType;

    /// <summary>Implements <c>isPrimary</c>. A <c>click</c> is never primary (observed in Chrome).</summary>
    public virtual partial bool IsPrimary => Pointer.IsPrimary && !(Payload.IsTrusted && Payload.Type is "click" or "auxclick" or "contextmenu");

    /// <summary>Implements <c>persistentDeviceId</c>: 0, the pointer has no stable device identity.</summary>
    public virtual partial int PersistentDeviceId => _persistentDeviceId;

    private IReadOnlyList<PointerEvent>? _selfList;

    /// <summary>
    /// Implements <c>getCoalescedEvents()</c> (Pointer Events §9): for a trusted <c>pointermove</c> or <c>pointerrawupdate</c> a list of one event
    /// that carries the same data (the host does not coalesce, so the event stands for itself) but is not itself dispatched: it does not
    /// bubble, is not cancelable and has no coalesced events of its own. Otherwise the list given at construction.
    /// </summary>
    public virtual partial IReadOnlyList<PointerEvent> GetCoalescedEvents() =>
        Payload.IsTrusted && Payload.Type is "pointermove" or "pointerrawupdate" ? _selfList ??= [new CoalescedEvent(this)] : _coalesced;

    // The one entry of a trusted move's coalesced list: the container's data, none of its dispatch state.
    private sealed class CoalescedEvent : PointerEvent
    {
        private readonly PointerEvent _owner;

        internal CoalescedEvent(PointerEvent owner)
        {
            _owner = owner;
            Inner = owner.Inner;
            Snapshot = owner.Snapshot;
            TakeScrollOffset(owner);
            if (owner.Host is { } host)
            {
                BindHost(host);
            }
        }

        public override EventTarget? Target => _owner.Target;

        public override EventTarget? SrcElement => _owner.Target;

        public override EventTarget? CurrentTarget => null;

        public override ushort EventPhase => 0;

        public override bool Bubbles => false;

        public override bool Cancelable => false;

        public override IReadOnlyList<PointerEvent> GetCoalescedEvents() => [];
    }

    /// <summary>Implements <c>getPredictedEvents()</c>: the list given at construction; the host predicts nothing.</summary>
    public virtual partial IReadOnlyList<PointerEvent> GetPredictedEvents() => _predicted;
}

/// <summary>The behaviour of <c>WheelEvent</c> (UI Events §3.5).</summary>
public partial class WheelEvent
{
    private bool _momentum;
    private int _initWheelDeltaX, _initWheelDeltaY;

    internal H.WheelEvent Wheel => (H.WheelEvent)Payload;

    internal static WheelEvent NewWheel() => new();

    private partial void Construct(string type, WheelEventInit? eventInitDict)
    {
        var payload = new H.WheelEvent();
        CreateMouse(payload, type, eventInitDict);
        if (eventInitDict is null)
        {
            return;
        }
        // A legacy delta given without its modern one stands for it, with the sign turned.
        (_initWheelDeltaX, _initWheelDeltaY) = (eventInitDict.WheelDeltaX, eventInitDict.WheelDeltaY);
        payload.DeltaX = eventInitDict.DeltaX != 0 ? eventInitDict.DeltaX : -(double)_initWheelDeltaX;
        payload.DeltaY = eventInitDict.DeltaY != 0 ? eventInitDict.DeltaY : -(double)_initWheelDeltaY;
        payload.DeltaZ = eventInitDict.DeltaZ;
        payload.DeltaMode = (int)Math.Min(eventInitDict.DeltaMode, int.MaxValue);
        _momentum = eventInitDict.Momentum;
    }

    /// <summary>Implements <c>deltaX</c>.</summary>
    public virtual partial double DeltaX => Wheel.DeltaX;

    /// <summary>Implements <c>deltaY</c>.</summary>
    public virtual partial double DeltaY => Wheel.DeltaY;

    /// <summary>Implements <c>deltaZ</c>.</summary>
    public virtual partial double DeltaZ => Wheel.DeltaZ;

    /// <summary>Implements <c>deltaMode</c>: 0 pixels, 1 lines, 2 pages.</summary>
    public virtual partial uint DeltaMode => (uint)Wheel.DeltaMode;

    /// <summary>Implements <c>wheelDelta</c> (legacy): <see cref="WheelDeltaY"/>, or <see cref="WheelDeltaX"/> when that is 0.</summary>
    public virtual partial int WheelDelta => WheelDeltaY != 0 ? WheelDeltaY : WheelDeltaX;

    /// <summary>Implements <c>wheelDeltaX</c> (legacy), by the rule of <see cref="WheelDeltaY"/>.</summary>
    public virtual partial int WheelDeltaX => LegacyDelta(Wheel.DeltaX, _initWheelDeltaX);

    /// <summary>
    /// Implements <c>wheelDeltaY</c> (legacy), as observed in Chrome: for the user's wheel 120 against the direction of <c>deltaY</c>, however
    /// far it turned; for an event a script made the given <c>wheelDeltaY</c>, or else <c>deltaY</c> without its fraction, sign kept.
    /// </summary>
    public virtual partial int WheelDeltaY => LegacyDelta(Wheel.DeltaY, _initWheelDeltaY);

    private int LegacyDelta(double delta, int given) =>
        Payload.IsTrusted ? delta > 0 ? -120 : delta < 0 ? 120 : 0 : given != 0 ? given : (int)delta;

    /// <summary>Implements <c>momentum</c>.</summary>
    public virtual partial bool Momentum => _momentum;
}

/// <summary>The behaviour of <c>KeyboardEvent</c> (UI Events §3.7).</summary>
public partial class KeyboardEvent
{
    private bool _legacyKeyCodeSet;

    internal H.KeyboardEvent Keyboard => (H.KeyboardEvent)Payload;

    internal static KeyboardEvent NewKeyboard() => new();

    internal static KeyboardEvent NewKeyboard(H.KeyboardEvent uninitialized)
    {
        var e = new KeyboardEvent();
        e.Inner = uninitialized;
        uninitialized.HostData = e;
        return e;
    }

    private partial void Construct(string type, KeyboardEventInit? eventInitDict)
    {
        var payload = new H.KeyboardEvent();
        Create(payload, type, eventInitDict);
        if (eventInitDict is null)
        {
            return;
        }
        payload.Key = eventInitDict.Key;
        payload.Code = eventInitDict.Code;
        payload.Location = (int)Math.Min(eventInitDict.Location, int.MaxValue);
        payload.Repeat = eventInitDict.Repeat;
        payload.IsComposing = eventInitDict.IsComposing;
        payload.KeyCode = (int)Math.Min(eventInitDict.KeyCode, int.MaxValue);
        payload.CharCode = (int)Math.Min(eventInitDict.CharCode, int.MaxValue);
        payload.Modifiers = ReadModifiers(eventInitDict);
        _legacyKeyCodeSet = true;
    }

    /// <summary>Implements <c>key</c>.</summary>
    public virtual partial string Key => Keyboard.Key;

    /// <summary>Implements <c>code</c>.</summary>
    public virtual partial string Code => Keyboard.Code;

    /// <summary>Implements <c>location</c>: the payload's, else derived from <c>code</c> for events the renderer raised.</summary>
    public virtual partial uint Location => Keyboard.Location != 0 || !Payload.IsTrusted ? (uint)Keyboard.Location : LegacyKeys.Location(Keyboard.Code);

    /// <summary>Implements <c>ctrlKey</c>.</summary>
    public virtual partial bool CtrlKey => (Keyboard.Modifiers & H.EventModifiers.Control) != 0;

    /// <summary>Implements <c>shiftKey</c>.</summary>
    public virtual partial bool ShiftKey => (Keyboard.Modifiers & H.EventModifiers.Shift) != 0;

    /// <summary>Implements <c>altKey</c>.</summary>
    public virtual partial bool AltKey => (Keyboard.Modifiers & H.EventModifiers.Alt) != 0;

    /// <summary>Implements <c>metaKey</c>.</summary>
    public virtual partial bool MetaKey => (Keyboard.Modifiers & H.EventModifiers.Meta) != 0;

    /// <summary>Implements <c>repeat</c>.</summary>
    public virtual partial bool Repeat => Keyboard.Repeat;

    /// <summary>Implements <c>isComposing</c>.</summary>
    public virtual partial bool IsComposing => Keyboard.IsComposing;

    /// <summary>
    /// Implements <c>charCode</c> (legacy): non-zero only for <c>keypress</c>, as the character the key produces. A <c>keypress</c> the
    /// renderer raised without one gets it from <c>key</c>.
    /// </summary>
    public virtual partial uint CharCode =>
        Keyboard.CharCode != 0 || _legacyKeyCodeSet || !Payload.IsTrusted || Payload.Type != "keypress" ? (uint)Keyboard.CharCode : (uint)LegacyKeys.CharCode(Keyboard.Key);

    /// <summary>Implements <c>keyCode</c> (legacy): the virtual key code of a <c>keydown</c> or <c>keyup</c>, the character code of a <c>keypress</c> (observed in Chrome, US layout).</summary>
    public virtual partial uint KeyCode
    {
        get
        {
            if (Keyboard.KeyCode != 0 || _legacyKeyCodeSet || !Payload.IsTrusted)
            {
                return (uint)Keyboard.KeyCode;
            }
            return Payload.Type == "keypress" ? CharCode : (uint)LegacyKeys.KeyCode(Keyboard.Key, Keyboard.Code);
        }
    }

    /// <summary>
    /// The legacy <c>which</c> of a key event: the character code for the user agent's <c>keypress</c>, else the key code. An event made
    /// by script answers with its <c>keyCode</c> whatever its type, so <c>{ keyCode: 13 }</c> on a <c>keypress</c> reads as Enter
    /// (observed in Chrome).
    /// </summary>
    internal override uint LegacyWhich() => Payload.IsTrusted && Payload.Type == "keypress" ? CharCode : KeyCode;

    /// <summary>Implements <c>getModifierState(keyArg)</c>.</summary>
    public virtual partial bool GetModifierState(string keyArg) => ModifierState(keyArg);

    /// <summary>Implements <c>initKeyboardEvent(...)</c> (deprecated): does nothing while the event is dispatching.</summary>
    public virtual partial void InitKeyboardEvent(string typeArg, bool bubblesArg, bool cancelableArg, Window? viewArg, string keyArg, uint locationArg, bool ctrlKey, bool altKey, bool shiftKey, bool metaKey)
    {
        ArgumentNullException.ThrowIfNull(keyArg);
        if (Inner.IsDispatching)
        {
            return;
        }
        InitUIEvent(typeArg, bubblesArg, cancelableArg, viewArg, 0);
        Keyboard.Key = keyArg;
        Keyboard.Location = (int)Math.Min(locationArg, int.MaxValue);
        H.EventModifiers m = H.EventModifiers.None;
        m |= ctrlKey ? H.EventModifiers.Control : 0;
        m |= altKey ? H.EventModifiers.Alt : 0;
        m |= shiftKey ? H.EventModifiers.Shift : 0;
        m |= metaKey ? H.EventModifiers.Meta : 0;
        Keyboard.Modifiers = m;
        _legacyKeyCodeSet = true;
    }
}

/// <summary>The behaviour of <c>FocusEvent</c> (UI Events §3.3).</summary>
public partial class FocusEvent
{
    private EventTarget? _related;

    internal H.FocusEvent Focus => (H.FocusEvent)Payload;

    internal static FocusEvent NewFocus() => new();

    internal static FocusEvent NewFocus(H.FocusEvent uninitialized)
    {
        var e = new FocusEvent();
        e.Inner = uninitialized;
        uninitialized.HostData = e;
        return e;
    }

    private partial void Construct(string type, FocusEventInit? eventInitDict)
    {
        var payload = new H.FocusEvent();
        Create(payload, type, eventInitDict);
        payload.RelatedTarget = RefOf(eventInitDict?.RelatedTarget);
        _related = eventInitDict?.RelatedTarget;
    }

    /// <summary>Implements <c>relatedTarget</c>: the element losing or gaining focus, retargeted for the current listener.</summary>
    public virtual partial EventTarget? RelatedTarget => Resolve(((H.FocusEvent)Inner).RelatedTarget, Host) ?? (Host is null ? _related : null); // DOM §2.9 dispatch, "clearTargets": once dispatched, only the dispatcher's value stands
}

/// <summary>The behaviour of <c>CompositionEvent</c> (UI Events §3.6).</summary>
public partial class CompositionEvent
{
    internal H.CompositionEvent Composition => (H.CompositionEvent)Payload;

    internal static CompositionEvent NewComposition() => new();

    internal static CompositionEvent NewComposition(H.CompositionEvent uninitialized)
    {
        var e = new CompositionEvent();
        e.Inner = uninitialized;
        uninitialized.HostData = e;
        return e;
    }

    private partial void Construct(string type, CompositionEventInit? eventInitDict)
    {
        var payload = new H.CompositionEvent();
        Create(payload, type, eventInitDict);
        payload.Data = eventInitDict?.Data ?? string.Empty;
    }

    /// <summary>Implements <c>data</c>.</summary>
    public virtual partial string Data => Composition.Data;

    /// <summary>Implements <c>initCompositionEvent(...)</c> (deprecated): does nothing while the event is dispatching.</summary>
    public virtual partial void InitCompositionEvent(string typeArg, bool bubblesArg, bool cancelableArg, Window? viewArg, string dataArg)
    {
        ArgumentNullException.ThrowIfNull(dataArg);
        if (Inner.IsDispatching)
        {
            return;
        }
        InitUIEvent(typeArg, bubblesArg, cancelableArg, viewArg, 0);
        Composition.Data = dataArg;
    }
}

/// <summary>The behaviour of <c>InputEvent</c> (Input Events Level 2 §2).</summary>
public partial class InputEvent
{
    private IReadOnlyList<StaticRange> _targetRanges = [];
    private DataTransfer? _dataTransfer;

    internal H.InputEvent Input => (H.InputEvent)Payload;

    internal static InputEvent NewInput() => new();

    private partial void Construct(string type, InputEventInit? eventInitDict)
    {
        var payload = new H.InputEvent();
        Create(payload, type, eventInitDict);
        if (eventInitDict is null)
        {
            return;
        }
        payload.Data = eventInitDict.Data;
        payload.IsComposing = eventInitDict.IsComposing;
        payload.InputType = eventInitDict.InputType;
        _dataTransfer = eventInitDict.DataTransfer;
        _targetRanges = eventInitDict.TargetRanges;
    }

    /// <summary>Implements <c>data</c>: the inserted text, null for an edit that inserts none.</summary>
    public virtual partial string? Data => Input.Data;

    /// <summary>Implements <c>isComposing</c>.</summary>
    public virtual partial bool IsComposing => Input.IsComposing;

    /// <summary>Implements <c>inputType</c> (Input Events §5.1.2): <c>insertText</c>, <c>deleteContentBackward</c> and the others.</summary>
    public virtual partial string InputType => Input.InputType;

    /// <summary>Implements <c>dataTransfer</c>: null; paste and drop carry their text in <c>data</c> for text controls.</summary>
    public virtual partial DataTransfer? DataTransfer => _dataTransfer;

    // The ranges of an edit the renderer makes in an editing host: it does not report them, so the bridge gives the selection it replaces.
    internal void SetTargetRanges(IReadOnlyList<StaticRange> ranges) => _targetRanges = ranges;

    /// <summary>Implements <c>getTargetRanges()</c>: the ranges given at construction, or for an edit in an editing host the selection it replaces; text controls have none.</summary>
    public virtual partial IReadOnlyList<StaticRange> GetTargetRanges() => _targetRanges;
}
