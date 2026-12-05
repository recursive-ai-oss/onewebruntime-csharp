using RecursiveAI.OneWebRuntime.Cssom;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Animations;

/// <summary>
/// <c>Animation</c> (Web Animations 1 §6.4) over the animation model of the document's layout. The timing procedures of §4.4 (play,
/// pause, reverse, finish, cancel, seeking) run in the model; this class is their script and C# face: states, the <c>ready</c> and
/// <c>finished</c> promises (as <see cref="Task"/>s that complete in the model's notification order) and the playback events.
/// </summary>
/// <remarks>
/// An animation made with <c>new Animation(effect)</c> is bound to the model when an operation first needs it, because the model makes
/// animations of an element. A document whose host has no animation model has idle animations that never play. Event-loop thread only.
/// </remarks>
public partial class Animation
{
    private AnimationHost? _animations;
    private AnimationHandle? _handle;
    private AnimationEffect? _effect;
    private AnimationTimeline? _timeline;
    private bool _effectCleared;
    private string _id = string.Empty;
    private double _rate = 1;
    private TaskCompletionSource<Animation> _ready = null!;
    private TaskCompletionSource<Animation> _finished = new();

    internal static Animation Make() => new(default(InheritanceToken));

    private TaskCompletionSource<Animation> Completed()
    {
        var t = new TaskCompletionSource<Animation>();
        t.SetResult(this);
        return t;
    }

    internal override DomHost? Context => _animations?.Host;

    internal AnimationHandle? Handle => _handle;

    // The model's animation behind a CSS animation or transition, or behind animate().
    internal void Attach(AnimationHost animations, AnimationHandle handle)
    {
        _animations = animations;
        _handle = handle;
        _ready = Completed();
        _finished = new TaskCompletionSource<Animation>();
        if (handle.PlayState == AnimationPlayState.Finished)
        {
            _finished.SetResult(this);
        }
        else if (handle.Pending)
        {
            _ready = new TaskCompletionSource<Animation>();
        }
    }

    private partial void Construct(AnimationEffect? effect, AnimationTimeline? timeline)
    {
        _effect = effect;
        _timeline = timeline;
        _ready = Completed();
        _animations = (timeline as DocumentTimeline)?.Animations ?? (effect as KeyframeEffect)?.Animations ?? DomHost.Ambient?.Animations;
        if (effect is KeyframeEffect ke)
        {
            ke.Bind(this);
        }
    }

    // The model animation of this object, made on first need from the effect and the timeline.
    private AnimationHandle? EnsureHandle()
    {
        if (_handle is not null)
        {
            return _handle;
        }
        if (_effect is not KeyframeEffect { Target: { } target } ke || _animations?.Layout is not { } layout)
        {
            return null;
        }
        double origin = (_timeline as DocumentTimeline)?.OriginTime ?? 0;
        _handle = layout.Animate(target.MNode, ke.PseudoElement, ke.KeyframeList, ke.TimingValue, ke.CompositeValue, origin, play: false);
        _handle.Id = _id;
        if (_rate != 1)
        {
            _handle.PlaybackRate = _rate;
        }
        _animations.Register(_handle, this);
        return _handle;
    }

    // Before an operation that can start a pending task: a resolved ready promise is replaced by a pending one (§4.4.9 step 8 and its siblings).
    private void BeforeOperation()
    {
        if (_ready.Task.IsCompleted)
        {
            _ready = new TaskCompletionSource<Animation>();
        }
    }

    // After an operation: an animation that left the finished state gets a new finished promise; one with nothing pending has a settled ready promise.
    private void AfterOperation()
    {
        if (_handle is { } h)
        {
            if (_finished.Task.IsCompletedSuccessfully && h.PlayState != AnimationPlayState.Finished)
            {
                _finished = new TaskCompletionSource<Animation>();
            }
            _animations?.Changed();
            _animations?.Pump();
            if (!h.Pending && !_ready.Task.IsCompleted)
            {
                _ready.TrySetResult(this);
            }
        }
        else if (!_ready.Task.IsCompleted)
        {
            _ready.TrySetResult(this);
        }
    }

    internal void SettleReady(bool rejected)
    {
        if (rejected)
        {
            Reject(_ready);
            _ready = Completed();
        }
        else
        {
            _ready.TrySetResult(this);
        }
    }

    internal void SettleFinished(bool rejected)
    {
        if (rejected)
        {
            Reject(_finished);
            _finished = new TaskCompletionSource<Animation>();
        }
        else
        {
            _finished.TrySetResult(this);
        }
    }

    // A rejection nobody observes must not surface as an unobserved task exception (§4.4.14: the promise is marked handled).
    private static void Reject(TaskCompletionSource<Animation> promise)
    {
        if (promise.TrySetException(new DomException("The animation was cancelled.", "AbortError")))
        {
            _ = promise.Task.Exception;
        }
    }

    /// <summary>
    /// Implements <c>overallProgress</c> (Web Animations 2 §3.?): the current time as a fraction of the effect's end time, clamped to 0 to 1; null while
    /// the current time is unresolved, 0 when the end time is unbounded.
    /// </summary>
    public virtual partial double? OverallProgress
    {
        get
        {
            if (_handle is not { } h || double.IsNaN(h.CurrentTime))
            {
                return null;
            }
            double end = h.GetComputedTiming().EndTime;
            if (double.IsInfinity(end))
            {
                return 0;
            }
            if (end <= 0)
            {
                return h.CurrentTime >= end ? 1 : 0;
            }
            return Math.Clamp(h.CurrentTime / end, 0, 1);
        }
    }

    /// <summary>Implements <c>id</c>.</summary>
    public virtual partial string Id
    {
        get => _handle?.Id ?? _id;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _id = value;
            if (_handle is { } h)
            {
                h.Id = value;
            }
        }
    }

    /// <summary>
    /// Implements <c>effect</c> (§4.4.3 "set the associated effect"): the animation takes the new effect's keyframes, timing, composite operation and
    /// target; the previous effect keeps what it held and belongs to no animation. A new effect that another animation plays leaves that one.
    /// </summary>
    public virtual partial AnimationEffect? Effect
    {
        get
        {
            if (_effect is null && !_effectCleared && _handle is { } h)
            {
                _effect = KeyframeEffect.ForHandle(this, h);
            }
            return _effect;
        }
        set
        {
            if (ReferenceEquals(value, Effect))
            {
                return;
            }
            if (value is not null and not KeyframeEffect)
            {
                throw new DomException("Only a KeyframeEffect can be the effect of an animation here.", "NotSupportedError");
            }
            var incoming = value as KeyframeEffect;
            if (incoming?.BoundAnimation is { } other && !ReferenceEquals(other, this))
            {
                other.Effect = null;
            }
            if (_handle is { } h)
            {
                var previous = Effect as KeyframeEffect;
                previous?.Detach();
                if (incoming is not null)
                {
                    var (keyframes, timing, composite) = incoming.Snapshot();
                    h.SetKeyframes(keyframes);
                    h.SetTiming(timing);
                    h.Composite = composite;
                    h.SetTarget(incoming.Target?.MNode, incoming.PseudoElement);
                }
                else
                {
                    h.SetTarget(null, null);
                }
                _effectCleared = incoming is null;
                _effect = incoming;
                incoming?.Bind(this);
                AfterOperation();
                return;
            }
            (_effect as KeyframeEffect)?.Detach();
            _effect = value;
            _effectCleared = value is null;
            incoming?.Bind(this);
        }
    }

    /// <summary>Implements <c>timeline</c> (§4.4.3): a start time stays and now counts on the new timeline, so the current time can jump. Only document timelines exist.</summary>
    public virtual partial AnimationTimeline? Timeline
    {
        get => _handle is { } h && _animations is { } a ? (_timeline is DocumentTimeline t && t.OriginTime == h.TimelineOrigin ? t : a.TimelineFor(h.TimelineOrigin)) : _timeline;
        set
        {
            if (ReferenceEquals(value, Timeline))
            {
                return;
            }
            if (_handle is { } h)
            {
                if (value is not DocumentTimeline dt)
                {
                    throw new DomException("An animation here needs a document timeline.", "NotSupportedError");
                }
                h.TimelineOrigin = dt.OriginTime;
                _timeline = dt;
                AfterOperation();
                return;
            }
            _timeline = value;
        }
    }

    /// <summary>Implements <c>playbackRate</c>: setting keeps the current time (§4.4.15.1).</summary>
    public virtual partial double PlaybackRate
    {
        get => _handle?.PlaybackRate ?? _rate;
        set
        {
            _rate = value;
            if (EnsureHandle() is { } h)
            {
                h.PlaybackRate = value;
                AfterOperation();
            }
        }
    }

    /// <summary>Implements <c>playState</c> (§4.4.17); idle until the animation is played.</summary>
    public virtual partial AnimationPlayState PlayState => _handle?.PlayState ?? AnimationPlayState.Idle;

    /// <summary>Implements <c>replaceState</c>.</summary>
    public virtual partial AnimationReplaceState ReplaceState => _handle?.ReplaceState ?? AnimationReplaceState.Active;

    /// <summary>Implements <c>pending</c>: true while a play or pause task waits for the next frame.</summary>
    public virtual partial bool Pending => _handle?.Pending ?? false;

    /// <summary>Implements <c>ready</c>: completes when the pending play or pause task is done (the next rendering update), faults with <c>AbortError</c> when the animation is cancelled first.</summary>
    public virtual partial Task<Animation> Ready => _ready.Task;

    /// <summary>Implements <c>finished</c>: completes when the animation reaches its end, faults with <c>AbortError</c> on cancel; a new one is made when it plays again.</summary>
    public virtual partial Task<Animation> Finished => _finished.Task;

    /// <summary>Implements <c>startTime</c> in milliseconds on the timeline; null while unresolved.</summary>
    public virtual partial Union<double, CSSNumericValue>? StartTime
    {
        get => _handle is { } h && !double.IsNaN(h.StartTime) ? h.StartTime : null;
        set
        {
            if (EnsureHandle() is { } h)
            {
                BeforeOperation();
                h.StartTime = Numberish.ToMilliseconds(value);
                AfterOperation();
            }
        }
    }

    /// <summary>Implements <c>currentTime</c> in milliseconds; null while unresolved. Setting seeks (§4.4.4).</summary>
    /// <exception cref="ArgumentException">Setting null while the animation has a current time.</exception>
    public virtual partial Union<double, CSSNumericValue>? CurrentTime
    {
        get => _handle is { } h && !double.IsNaN(h.CurrentTime) ? h.CurrentTime : null;
        set
        {
            if (EnsureHandle() is { } h)
            {
                BeforeOperation();
                try
                {
                    h.CurrentTime = Numberish.ToMilliseconds(value);
                }
                finally
                {
                    AfterOperation();
                }
            }
        }
    }

    /// <summary>Implements <c>play()</c> (§4.4.9).</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when a negative rate runs to an infinite end.</exception>
    public virtual partial void Play() => Operate(h => h.Play());

    /// <summary>Implements <c>pause()</c> (§4.4.10).</summary>
    public virtual partial void Pause() => Operate(h => h.Pause());

    /// <summary>Implements <c>reverse()</c> (§4.4.11).</summary>
    public virtual partial void Reverse() => Operate(h => h.Reverse());

    /// <summary>Implements <c>finish()</c> (§4.4.12): jumps to the end; the <c>finish</c> event follows at the next rendering update.</summary>
    public virtual partial void Finish() => Operate(h => h.Finish(), pending: false);

    /// <summary>Implements <c>cancel()</c> (§4.4.14): the animation goes idle, <c>finished</c> faults and a <c>cancel</c> event follows.</summary>
    public virtual partial void Cancel() => Operate(h => h.Cancel(), pending: false);

    /// <summary>Implements <c>updatePlaybackRate()</c> (§4.4.15.2): changes the rate when the next frame comes, without a jump.</summary>
    public virtual partial void UpdatePlaybackRate(double playbackRate) => Operate(h => h.UpdatePlaybackRate(playbackRate));

    /// <summary>Implements <c>persist()</c>: keeps the animation from being removed when others replace it.</summary>
    public virtual partial void Persist() => Operate(h => h.Persist(), pending: false);

    /// <summary>
    /// Implements <c>commitStyles()</c> (§6.4): writes the effect's current values for the properties it animates into the target's inline style.
    /// </summary>
    /// <exception cref="DomException"><c>NoModificationAllowedError</c> for a pseudo-element target or a target without a style attribute; <c>InvalidStateError</c> when the target is not rendered.</exception>
    protected virtual partial void CommitStylesCore()
    {
        if (Effect is not KeyframeEffect { Target: { } target } ke)
        {
            return;
        }
        if (ke.PseudoElement is not null || target is not Html.HTMLElement html)
        {
            throw new DomException("The target of this animation has no inline style to commit to.", "NoModificationAllowedError");
        }
        if (EnsureHandle() is not { } h)
        {
            return;
        }
        foreach (KeyValuePair<string, string> declaration in h.ComputeCommitStyles())
        {
            html.Style.SetProperty(declaration.Key, declaration.Value, string.Empty);
        }
        _animations?.Changed();
    }

    private void Operate(Action<AnimationHandle> operation, bool pending = true)
    {
        if (EnsureHandle() is not { } h)
        {
            return;
        }
        if (pending)
        {
            BeforeOperation();
        }
        try
        {
            operation(h);
        }
        finally
        {
            AfterOperation();
        }
    }
}

/// <summary><c>AnimationPlaybackEvent</c> (Web Animations 1 §6.10): <c>finish</c>, <c>cancel</c> and <c>remove</c> events of an animation.</summary>
public partial class AnimationPlaybackEvent
{
    private double? _currentTime;
    private double? _timelineTime;

    private partial void Construct(string type, AnimationPlaybackEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _currentTime = Numberish.ToNullableMilliseconds(eventInitDict?.CurrentTime);
        _timelineTime = Numberish.ToNullableMilliseconds(eventInitDict?.TimelineTime);
    }

    /// <summary>Implements <c>currentTime</c>: the animation's current time when the event was scheduled; null when unresolved.</summary>
    public virtual partial Union<double, CSSNumericValue>? CurrentTime => _currentTime;

    /// <summary>Implements <c>timelineTime</c>: the timeline's time when the event was scheduled.</summary>
    public virtual partial Union<double, CSSNumericValue>? TimelineTime => _timelineTime;
}
