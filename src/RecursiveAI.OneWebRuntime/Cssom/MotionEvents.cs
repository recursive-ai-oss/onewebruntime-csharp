using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Cssom;

// The layout dispatches animation and transition events with an object of its own that it reuses between events, so the platform
// object reads through to it instead of copying.
internal readonly struct MotionSource(IAnimationLayout layout, object source)
{
    internal MotionEventPayload Read() => layout.TryGetMotionEvent(source, out MotionEventPayload payload) ? payload : default;
}

internal static class MotionEvents
{
    internal static Event? Wrap(H.DomEvent e, DomHost? host)
    {
        if (e.HostData is not { } source || host?.Services.Provider is not IAnimationLayout layout || !layout.TryGetMotionEvent(source, out _))
        {
            return null;
        }
        var from = new MotionSource(layout, source);
        return e.Type.StartsWith("transition", StringComparison.Ordinal) ? TransitionEvent.FromLayout(from) : AnimationEvent.FromLayout(from);
    }
}

/// <summary><c>TransitionEvent</c> (CSS Transitions §5.1).</summary>
public partial class TransitionEvent
{
    private MotionSource? _source;
    private MotionEventPayload _payload;

    internal static TransitionEvent FromLayout(MotionSource source) => new() { _source = source };

    private MotionEventPayload Current => _source?.Read() ?? _payload;

    private partial void Construct(string type, TransitionEventInit? transitionEventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new H.DomEvent(type, transitionEventInitDict?.Bubbles ?? false, transitionEventInitDict?.Cancelable ?? false, transitionEventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _payload = new(transitionEventInitDict?.PropertyName ?? "", transitionEventInitDict?.PseudoElement ?? "", transitionEventInitDict?.ElapsedTime ?? 0);
    }

    /// <summary><c>propertyName</c>: the property that transitioned.</summary>
    public virtual partial string PropertyName => Current.Name ?? "";

    /// <summary><c>elapsedTime</c> in seconds.</summary>
    public virtual partial double ElapsedTime => Current.ElapsedTime;

    /// <summary><c>pseudoElement</c>.</summary>
    public virtual partial string PseudoElement => Current.PseudoElement ?? "";

    /// <summary><c>animation</c> (CSS Transitions 2): not carried by the layout's events.</summary>
    public virtual partial CSSTransition? Animation => null;
}

/// <summary><c>AnimationEvent</c> (CSS Animations §4.2).</summary>
public partial class AnimationEvent
{
    private MotionSource? _source;
    private MotionEventPayload _payload;

    internal static AnimationEvent FromLayout(MotionSource source) => new() { _source = source };

    private MotionEventPayload Current => _source?.Read() ?? _payload;

    private partial void Construct(string type, AnimationEventInit? animationEventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new H.DomEvent(type, animationEventInitDict?.Bubbles ?? false, animationEventInitDict?.Cancelable ?? false, animationEventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _payload = new(animationEventInitDict?.AnimationName ?? "", animationEventInitDict?.PseudoElement ?? "", animationEventInitDict?.ElapsedTime ?? 0);
    }

    /// <summary><c>animationName</c>.</summary>
    public virtual partial string AnimationName => Current.Name ?? "";

    /// <summary><c>elapsedTime</c> in seconds.</summary>
    public virtual partial double ElapsedTime => Current.ElapsedTime;

    /// <summary><c>pseudoElement</c>.</summary>
    public virtual partial string PseudoElement => Current.PseudoElement ?? "";

    /// <summary><c>animation</c> (CSS Animations 2): not carried by the layout's events.</summary>
    public virtual partial CSSAnimation? Animation => null;
}
