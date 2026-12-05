using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Events;

/// <summary>The behaviour of <c>Touch</c> (Touch Events §5): one contact point of a <see cref="TouchEvent"/>.</summary>
/// <remarks>Threading: event-loop thread only.</remarks>
public partial class Touch
{
    private DomHost? _host;
    private H.DomEvent? _owner;
    private EventTarget? _target;
    private double _screenX;
    private double _screenY;
    private double _pageX;
    private double _pageY;
    private float _radiusX;
    private float _radiusY;
    private float _rotationAngle;
    private float _force;
    private float _altitudeAngle;
    private float _azimuthAngle;
    private TouchType _touchType;

    /// <summary>The dispatcher's view of the touch: its identifier, client position and the target it retargets per listener.</summary>
    internal H.TouchPoint Point { get; } = new();

    private partial void Construct(TouchInit touchInitDict)
    {
        ArgumentNullException.ThrowIfNull(touchInitDict);
        ArgumentNullException.ThrowIfNull(touchInitDict.Target);
        _target = touchInitDict.Target;
        Point.Identifier = touchInitDict.Identifier;
        Point.Target = Event.RefOf(_target);
        Point.ClientX = touchInitDict.ClientX;
        Point.ClientY = touchInitDict.ClientY;
        _screenX = touchInitDict.ScreenX;
        _screenY = touchInitDict.ScreenY;
        _pageX = touchInitDict.PageX;
        _pageY = touchInitDict.PageY;
        _radiusX = touchInitDict.RadiusX;
        _radiusY = touchInitDict.RadiusY;
        _rotationAngle = touchInitDict.RotationAngle;
        _force = touchInitDict.Force;
        _altitudeAngle = (float)touchInitDict.AltitudeAngle;
        _azimuthAngle = (float)touchInitDict.AzimuthAngle;
        _touchType = touchInitDict.TouchType;
    }

    /// <summary>A touch the platform makes for a trusted touch event: a contact of a touch pointer as it was when the pointer event fired.</summary>
    internal static Touch Make(DomHost host, int identifier, EventTarget target, double clientX, double clientY, double screenX, double screenY,
        double pageX, double pageY, double width, double height, double force)
    {
        var t = new Touch { _host = host, _target = target };
        t.Point.Identifier = identifier;
        t.Point.Target = Event.RefOf(target);
        t.Point.ClientX = clientX;
        t.Point.ClientY = clientY;
        t._screenX = screenX;
        t._screenY = screenY;
        t._pageX = pageX;
        t._pageY = pageY;
        // Touch Events: the radius is half the contact's width and height.
        t._radiusX = (float)(width / 2);
        t._radiusY = (float)(height / 2);
        t._force = (float)force;
        return t;
    }

    /// <summary>Remembers the event this touch was made for, so <see cref="Target"/> follows the dispatcher's per-listener retargeting while it runs.</summary>
    internal void Own(H.DomEvent owner, DomHost? host)
    {
        _owner = owner;
        _host ??= host;
    }

    /// <summary>Implements <c>identifier</c>.</summary>
    public virtual partial int Identifier => Point.Identifier;

    /// <summary>Implements <c>target</c>: the element the touch started on, retargeted against the running listener while an event is dispatched.</summary>
    public virtual partial EventTarget Target
    {
        get
        {
            // DOM §2.9: while dispatching, the dispatcher holds the target as the running listener sees it (null when hidden by a shadow tree).
            DomHost? host = _host ?? (_owner?.HostData as Event)?.Host;
            if (_owner is { IsDispatching: true } && Event.Resolve(Point.Target, host) is { } live)
            {
                return live;
            }
            return _target!;
        }
    }

    /// <summary>Implements <c>screenX</c>.</summary>
    public virtual partial double ScreenX => _screenX;

    /// <summary>Implements <c>screenY</c>.</summary>
    public virtual partial double ScreenY => _screenY;

    /// <summary>Implements <c>clientX</c>.</summary>
    public virtual partial double ClientX => Point.ClientX;

    /// <summary>Implements <c>clientY</c>.</summary>
    public virtual partial double ClientY => Point.ClientY;

    /// <summary>Implements <c>pageX</c>.</summary>
    public virtual partial double PageX => _pageX;

    /// <summary>Implements <c>pageY</c>.</summary>
    public virtual partial double PageY => _pageY;

    /// <summary>Implements <c>radiusX</c>: half the width of the contact in CSS pixels.</summary>
    public virtual partial float RadiusX => _radiusX;

    /// <summary>Implements <c>radiusY</c>: half the height of the contact in CSS pixels.</summary>
    public virtual partial float RadiusY => _radiusY;

    /// <summary>Implements <c>rotationAngle</c>.</summary>
    public virtual partial float RotationAngle => _rotationAngle;

    /// <summary>Implements <c>force</c>: the pressure of the contact, 0 to 1.</summary>
    public virtual partial float Force => _force;

    /// <summary>Implements <c>altitudeAngle</c>.</summary>
    public virtual partial float AltitudeAngle => _altitudeAngle;

    /// <summary>Implements <c>azimuthAngle</c>.</summary>
    public virtual partial float AzimuthAngle => _azimuthAngle;

    /// <summary>Implements <c>touchType</c>: <c>direct</c> for a finger.</summary>
    public virtual partial TouchType TouchType => _touchType;
}

/// <summary>The behaviour of <c>TouchList</c> (Touch Events §6): a fixed list of touches.</summary>
public partial class TouchList
{
    private Touch[] _items = [];

    internal static TouchList Of(Touch[] items) => new() { _items = items };

    /// <summary>Implements <c>length</c>.</summary>
    public virtual partial uint Length => (uint)_items.Length;

    /// <summary>Implements <c>item(index)</c>: null when the index is out of range.</summary>
    public virtual partial Touch? Item(uint index) => index < (uint)_items.Length ? _items[index] : null;

    internal Touch[] Items => _items;
}

/// <summary>The behaviour of <c>TouchEvent</c> (Touch Events §7).</summary>
public partial class TouchEvent
{
    private TouchList _touches = TouchList.Of([]);
    private TouchList _targetTouches = TouchList.Of([]);
    private TouchList _changedTouches = TouchList.Of([]);

    internal H.TouchEvent Touch => (H.TouchEvent)Payload;

    internal static TouchEvent NewTouch() => new();

    internal static TouchEvent NewTouch(H.TouchEvent uninitialized)
    {
        var e = new TouchEvent();
        e.Inner = uninitialized;
        uninitialized.HostData = e;
        return e;
    }

    private partial void Construct(string type, TouchEventInit? eventInitDict)
    {
        var payload = new H.TouchEvent();
        Create(payload, type, eventInitDict);
        if (eventInitDict is null)
        {
            return;
        }
        payload.Modifiers = ReadModifiers(eventInitDict);
        SetTouches(Copy(eventInitDict.Touches), Copy(eventInitDict.TargetTouches), Copy(eventInitDict.ChangedTouches));
    }

    private static Touch[] Copy(IReadOnlyList<Touch> list)
    {
        var items = new Touch[list.Count];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = list[i];
        }
        return items;
    }

    /// <summary>Gives the event its three lists. The payload gets the same touches' dispatcher views, which it retargets for each listener.</summary>
    internal void SetTouches(Touch[] touches, Touch[] targetTouches, Touch[] changedTouches)
    {
        _touches = TouchList.Of(touches);
        _targetTouches = TouchList.Of(targetTouches);
        _changedTouches = TouchList.Of(changedTouches);
        H.TouchEvent payload = (H.TouchEvent)Inner;
        payload.Touches = Points(touches);
        payload.TargetTouches = Points(targetTouches);
        payload.ChangedTouches = Points(changedTouches);
        foreach (Touch[] list in new[] { touches, targetTouches, changedTouches })
        {
            foreach (Touch t in list)
            {
                t.Own(payload, Host);
            }
        }
    }

    private static H.TouchPoint[] Points(Touch[] touches)
    {
        var points = new H.TouchPoint[touches.Length];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = touches[i].Point;
        }
        return points;
    }

    /// <summary>Implements <c>touches</c>: every touch on the surface.</summary>
    public virtual partial TouchList Touches => _touches;

    /// <summary>Implements <c>targetTouches</c>: the touches that started on this event's target.</summary>
    public virtual partial TouchList TargetTouches => _targetTouches;

    /// <summary>Implements <c>changedTouches</c>: the touches that caused this event.</summary>
    public virtual partial TouchList ChangedTouches => _changedTouches;

    /// <summary>Implements <c>altKey</c>.</summary>
    public virtual partial bool AltKey => (Touch.Modifiers & H.EventModifiers.Alt) != 0;

    /// <summary>Implements <c>metaKey</c>.</summary>
    public virtual partial bool MetaKey => (Touch.Modifiers & H.EventModifiers.Meta) != 0;

    /// <summary>Implements <c>ctrlKey</c>.</summary>
    public virtual partial bool CtrlKey => (Touch.Modifiers & H.EventModifiers.Control) != 0;

    /// <summary>Implements <c>shiftKey</c>.</summary>
    public virtual partial bool ShiftKey => (Touch.Modifiers & H.EventModifiers.Shift) != 0;

    /// <summary>Implements <c>getModifierState(keyArg)</c>.</summary>
    public virtual partial bool GetModifierState(string keyArg) => ModifierState(keyArg);
}
