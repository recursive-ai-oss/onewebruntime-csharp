using RecursiveAI.OneWebRuntime.Cssom;
using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Animations;

// Timing dictionaries to the model's timing and back (Web Animations 1 §6.5.1 to §6.5.3).
internal static class TimingConvert
{
    internal static TimingData FromTiming(EffectTiming? t)
    {
        var r = new TimingData();
        if (t is null)
        {
            return r;
        }
        r.Delay = t.Delay ?? 0;
        r.EndDelay = t.EndDelay ?? 0;
        r.Fill = t.Fill;
        r.IterationStart = t.IterationStart;
        r.Iterations = t.Iterations;
        r.Duration = Duration(t.Duration);
        r.Direction = t.Direction;
        r.Easing = t.Easing;
        Validate(r);
        return r;
    }

    internal static TimingData From(Union<double, KeyframeEffectOptions>? options) => options switch
    {
        null => new TimingData(),
        { } u when u.Is1 => FromTiming(new EffectTiming { Duration = new Union<double, CSSNumericValue, string>(u.As1()) }),
        { } u => FromTiming(u.As2()),
    };

    internal static TimingData From(Union<double, KeyframeAnimationOptions>? options) => options switch
    {
        null => new TimingData(),
        { } u when u.Is1 => FromTiming(new EffectTiming { Duration = new Union<double, CSSNumericValue, string>(u.As1()) }),
        { } u => FromTiming(u.As2()),
    };

    // §6.5.1 "update the timing properties of an animation effect": only members that are present change the effect.
    internal static TimingData Merge(TimingData current, OptionalEffectTiming? o)
    {
        var r = new TimingData
        {
            Delay = current.Delay,
            EndDelay = current.EndDelay,
            Fill = current.Fill,
            IterationStart = current.IterationStart,
            Iterations = current.Iterations,
            Duration = current.Duration,
            Direction = current.Direction,
            Easing = current.Easing,
        };
        if (o is null)
        {
            return r;
        }
        r.Delay = o.Delay ?? r.Delay;
        r.EndDelay = o.EndDelay ?? r.EndDelay;
        r.Fill = o.Fill ?? r.Fill;
        r.IterationStart = o.IterationStart ?? r.IterationStart;
        r.Iterations = o.Iterations ?? r.Iterations;
        if (o.Duration is { } d)
        {
            r.Duration = Duration(d);
        }
        r.Direction = o.Direction ?? r.Direction;
        r.Easing = o.Easing ?? r.Easing;
        Validate(r);
        return r;
    }

    private static double Duration(Union<double, string> d) =>
        d.Is1 ? d.As1() : Duration(new Union<double, CSSNumericValue, string>(d.As2()));

    private static double Duration(Union<double, CSSNumericValue, string> d)
    {
        if (d.Is1)
        {
            return d.As1();
        }
        if (d.Is2)
        {
            return Numberish.ToMilliseconds(d.As2());
        }
        string s = d.As3();
        return s == "auto" ? double.NaN : throw WebErrors.TypeError("The duration '" + s + "' is not a number or 'auto'.");
    }

    // §6.5.1 "validate a timing": the errors are TypeErrors.
    private static void Validate(TimingData t)
    {
        if (double.IsNaN(t.Iterations) || t.Iterations < 0)
        {
            throw WebErrors.TypeError("Iterations must not be negative or NaN.");
        }
        if (t.IterationStart < 0 || !double.IsFinite(t.IterationStart))
        {
            throw WebErrors.TypeError("iterationStart must be a finite number that is not negative.");
        }
        if (!double.IsNaN(t.Duration) && t.Duration < 0)
        {
            throw WebErrors.TypeError("The duration must not be negative.");
        }
        if (!EasingSyntax.IsValid(t.Easing))
        {
            throw WebErrors.TypeError("'" + t.Easing + "' is not an easing function.");
        }
        if (!double.IsFinite(t.Delay) || !double.IsFinite(t.EndDelay))
        {
            throw WebErrors.TypeError("The delay and end delay must be finite.");
        }
    }

    internal static EffectTiming ToDictionary(TimingData t) => new()
    {
        Delay = t.Delay,
        EndDelay = t.EndDelay,
        Fill = t.Fill,
        IterationStart = t.IterationStart,
        Iterations = t.Iterations,
        Duration = double.IsNaN(t.Duration) ? new Union<double, CSSNumericValue, string>("auto") : new Union<double, CSSNumericValue, string>(t.Duration),
        Direction = t.Direction,
        Easing = t.Easing,
    };

    internal static ComputedEffectTiming ToComputed(ComputedTimingData c) => new()
    {
        Delay = c.Timing.Delay,
        EndDelay = c.Timing.EndDelay,
        Fill = c.Timing.Fill,
        IterationStart = c.Timing.IterationStart,
        Iterations = c.Timing.Iterations,
        Duration = new Union<double, CSSNumericValue, string>(c.Timing.Duration),
        Direction = c.Timing.Direction,
        Easing = c.Timing.Easing,
        StartTime = 0,
        EndTime = c.EndTime,
        ActiveDuration = c.ActiveDuration,
        LocalTime = double.IsNaN(c.LocalTime) ? null : c.LocalTime,
        Progress = double.IsNaN(c.Progress) ? null : c.Progress,
        CurrentIteration = double.IsNaN(c.CurrentIteration) ? null : c.CurrentIteration,
    };

    // §4.6.? computed timing of an effect with no animation: no local time, so no progress or iteration.
    internal static ComputedTimingData Detached(TimingData t)
    {
        double duration = double.IsNaN(t.Duration) ? 0 : t.Duration;
        double active = duration == 0 || t.Iterations == 0 ? 0 : duration * t.Iterations;
        var resolved = new TimingData
        {
            Delay = t.Delay,
            EndDelay = t.EndDelay,
            Fill = t.Fill == FillMode.Auto ? FillMode.None : t.Fill,
            IterationStart = t.IterationStart,
            Iterations = t.Iterations,
            Duration = duration,
            Direction = t.Direction,
            Easing = t.Easing,
        };
        return new ComputedTimingData(resolved, Math.Max(0, t.Delay + active + t.EndDelay), active, double.NaN, double.NaN, double.NaN);
    }
}

/// <summary><c>AnimationEffect</c> (Web Animations 1 §6.5): the timing of an effect, read and updated through the animation that plays it.</summary>
public partial class AnimationEffect
{
    /// <summary>The timing the effect holds while no animation plays it.</summary>
    internal TimingData TimingValue { get; set; } = new();

    internal virtual AnimationHandle? BoundHandle => null;

    internal virtual DomHost? EffectContext => null;

    /// <summary>Implements <c>getTiming()</c>: the timing properties as given, with <c>auto</c> where the duration is auto.</summary>
    public virtual partial EffectTiming GetTiming() => TimingConvert.ToDictionary(BoundHandle?.GetTiming() ?? TimingValue);

    /// <summary>Implements <c>getComputedTiming()</c>: the timing with defaults resolved, plus the effect's end time, active duration and, once played, local time, progress and iteration.</summary>
    public virtual partial ComputedEffectTiming GetComputedTiming() =>
        TimingConvert.ToComputed(BoundHandle?.GetComputedTiming() ?? TimingConvert.Detached(TimingValue));

    /// <summary>Implements <c>updateTiming()</c>: only the members present change; invalid values are a <c>TypeError</c> and change nothing.</summary>
    public virtual partial void UpdateTiming(OptionalEffectTiming? timing)
    {
        TimingData merged = TimingConvert.Merge(BoundHandle?.GetTiming() ?? TimingValue, timing);
        TimingValue = merged;
        if (BoundHandle is { } h)
        {
            h.SetTiming(merged);
            AfterTimingChange();
        }
    }

    internal virtual void AfterTimingChange()
    {
    }
}

/// <summary><c>KeyframeEffect</c> (Web Animations 1 §6.6): keyframes, a target element and a composite operation.</summary>
public partial class KeyframeEffect
{
    private Element? _target;
    private string? _pseudo;
    private Animation? _animation;
    private AnimationHandle? _handle;
    private DomHost? _host;
    private List<KeyframeData> _keyframes = [];
    private CompositeOperation _composite = CompositeOperation.Replace;

    internal AnimationHost? Animations => _host?.Animations;

    internal List<KeyframeData> KeyframeList => _keyframes;

    internal CompositeOperation CompositeValue => _composite;

    internal override AnimationHandle? BoundHandle => _animation?.Handle ?? _handle;

    internal override DomHost? EffectContext => _host;

    // The effect of an animation the model made (animate(), a CSS animation or transition).
    internal static KeyframeEffect ForHandle(Animation animation, AnimationHandle handle)
    {
        var e = new KeyframeEffect { _handle = handle, _animation = animation, _host = animation.Context };
        e._target = handle.Target is { IsNull: false } n ? e._host?.Wrap(n) as Element : null;
        e._pseudo = handle.PseudoElement;
        return e;
    }

    internal void Bind(Animation animation) => _animation = animation;

    internal Animation? BoundAnimation => _animation;

    /// <summary>The keyframes, timing and composite operation this effect holds now, from the model when an animation plays it.</summary>
    internal (List<KeyframeData> Keyframes, TimingData Timing, CompositeOperation Composite) Snapshot() =>
        BoundHandle is { } h ? ([.. h.GetKeyframes()], h.GetTiming(), h.Composite) : (_keyframes, TimingValue, _composite);

    /// <summary>The effect stops being the effect of its animation (Web Animations 1 §4.4.3, step on the previous effect): it keeps what it held.</summary>
    internal void Detach()
    {
        (_keyframes, TimingValue, _composite) = Snapshot();
        _animation = null;
        _handle = null;
    }

    /// <summary>
    /// The normal form of a <c>pseudoElement</c> value (Web Animations 1 §6.6): <c>::before</c> and <c>::after</c> (also with one colon) are supported;
    /// other pseudo-elements are valid selectors the renderer does not animate (<c>NotSupportedError</c>); anything else is a <c>SyntaxError</c>.
    /// </summary>
    internal static string? NormalizePseudoElement(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }
        string v = value.ToLowerInvariant();
        if (v is "::before" or ":before")
        {
            return "::before";
        }
        if (v is "::after" or ":after")
        {
            return "::after";
        }
        bool pseudoSyntax = v.Length > 2 && v.StartsWith("::", StringComparison.Ordinal) && char.IsAsciiLetter(v[2]) && v.AsSpan(2).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz-".AsSpan()) < 0;
        if (pseudoSyntax || v is ":first-line" or ":first-letter")
        {
            throw new DomException("The pseudo-element '" + value + "' cannot be animated; only ::before and ::after can.", "NotSupportedError");
        }
        throw new DomException("'" + value + "' is not a pseudo-element selector.", "SyntaxError");
    }

    private partial void Construct(Element? target, object? keyframes, Union<double, KeyframeEffectOptions>? options)
    {
        _host = target?.Ctx ?? DomHost.Ambient;
        _target = target;
        _keyframes = Keyframes.Process(keyframes);
        TimingValue = TimingConvert.From(options);
        if (options is { } o && o.Is2)
        {
            _composite = o.As2().Composite;
            _pseudo = NormalizePseudoElement(o.As2().PseudoElement);
        }
    }

    private partial void Construct(KeyframeEffect source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _host = source._host;
        _target = source._target;
        _pseudo = source._pseudo;
        _composite = source.Composite;
        _keyframes = [.. source.BoundHandle?.GetKeyframes() ?? source._keyframes];
        TimingValue = source.BoundHandle?.GetTiming() ?? source.TimingValue;
    }

    /// <summary>Implements <c>target</c>: the animation the effect belongs to applies to the new element from its current time, at once.</summary>
    public virtual partial Element? Target
    {
        get => _target;
        set
        {
            if (ReferenceEquals(value, _target))
            {
                return;
            }
            BoundHandle?.SetTarget(value?.MNode, _pseudo);
            _target = value;
            _host ??= value?.Ctx;
        }
    }

    /// <summary>Implements <c>pseudoElement</c>: <c>::before</c>, <c>::after</c> or null for the element itself; other pseudo-elements are a <c>NotSupportedError</c>, a value that is no pseudo-element a <c>SyntaxError</c>.</summary>
    public virtual partial string? PseudoElement
    {
        get => _pseudo;
        set
        {
            string? normal = NormalizePseudoElement(value);
            BoundHandle?.SetTarget(_target?.MNode, normal);
            _pseudo = normal;
        }
    }

    /// <summary>Implements <c>composite</c>.</summary>
    public virtual partial CompositeOperation Composite
    {
        get => BoundHandle?.Composite ?? _composite;
        set
        {
            _composite = value;
            if (BoundHandle is { } h)
            {
                h.Composite = value;
                AfterTimingChange();
            }
        }
    }

    /// <summary>Implements <c>getKeyframes()</c>: one object per keyframe with <c>offset</c>, <c>computedOffset</c>, <c>easing</c>, <c>composite</c> and the animated properties as camel-cased names.</summary>
    public virtual partial IReadOnlyList<object> GetKeyframes()
    {
        IReadOnlyList<KeyframeData> source = BoundHandle?.GetKeyframes() ?? SpreadOffsets(_keyframes);
        var list = new List<object>(source.Count);
        foreach (KeyframeData k in source)
        {
            list.Add(Keyframes.ToObject(k));
        }
        return list;
    }

    /// <summary>Implements <c>setKeyframes()</c>.</summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c>: the keyframes are not valid (offsets outside 0 to 1 or decreasing, an easing that does not parse).</exception>
    public virtual partial void SetKeyframes(object? keyframes)
    {
        List<KeyframeData> list = Keyframes.Process(keyframes);
        if (BoundHandle is { } h)
        {
            h.SetKeyframes(list);
            AfterTimingChange();
        }
        _keyframes = list;
    }

    internal override void AfterTimingChange() => _host?.Animations.Changed();

    // §6.5.? "compute missing keyframe offsets" for an effect nobody plays: the first defaults to 0, the last to 1, the rest are spread evenly.
    private static List<KeyframeData> SpreadOffsets(List<KeyframeData> keyframes)
    {
        var result = new List<KeyframeData>(keyframes.Count);
        foreach (KeyframeData k in keyframes)
        {
            var c = new KeyframeData { Offset = k.Offset, Easing = k.Easing, Composite = k.Composite, ComputedOffset = k.Offset ?? double.NaN };
            c.Values.AddRange(k.Values);
            result.Add(c);
        }
        if (result.Count == 0)
        {
            return result;
        }
        if (double.IsNaN(result[0].ComputedOffset))
        {
            result[0].ComputedOffset = 0;
        }
        if (double.IsNaN(result[^1].ComputedOffset))
        {
            result[^1].ComputedOffset = result.Count == 1 ? 1 : 1;
        }
        for (int i = 1; i < result.Count - 1; i++)
        {
            if (!double.IsNaN(result[i].ComputedOffset))
            {
                continue;
            }
            int next = i + 1;
            while (double.IsNaN(result[next].ComputedOffset))
            {
                next++;
            }
            double from = result[i - 1].ComputedOffset, to = result[next].ComputedOffset;
            for (int j = i; j < next; j++)
            {
                result[j].ComputedOffset = from + ((to - from) * (j - i + 1) / (next - i + 1));
            }
        }
        return result;
    }
}

/// <summary><c>AnimationTimeline</c> (Web Animations 1 §6.2).</summary>
public partial class AnimationTimeline
{
    /// <summary>The animation host of the document the timeline belongs to.</summary>
    internal virtual AnimationHost? Animations => null;

    /// <summary>The origin time on the document clock, in milliseconds.</summary>
    internal virtual double OriginTime => 0;

    /// <summary>
    /// Implements <c>currentTime</c> in milliseconds: the document clock minus the origin; null when the timeline is inactive, which is
    /// the case for a document the host does not lay out (§6.2.1 "inactive timeline").
    /// </summary>
    public virtual partial Union<double, CSSNumericValue>? CurrentTime
    {
        get
        {
            double t = Animations?.Layout?.TimelineTime(OriginTime) ?? double.NaN;
            return double.IsNaN(t) ? null : t;
        }
    }

    /// <summary>Implements <c>duration</c>: null; a document timeline is unbounded.</summary>
    public virtual partial Union<double, CSSNumericValue>? Duration => null;

    /// <summary>Implements <c>play()</c> (Web Animations 2 §3.2): <c>new Animation(effect, this)</c> and play it.</summary>
    public virtual partial Animation Play(AnimationEffect? effect)
    {
        var a = new Animation(effect, this);
        a.Play();
        return a;
    }
}

/// <summary><c>DocumentTimeline</c> (Web Animations 1 §6.3): the timeline of a document, running from its creation plus an origin time.</summary>
public partial class DocumentTimeline
{
    private AnimationHost? _animations;
    private double _origin;

    internal static DocumentTimeline Make(AnimationHost animations, double origin) =>
        new(default(InheritanceToken)) { _animations = animations, _origin = origin };

    internal override AnimationHost? Animations => _animations;

    internal override double OriginTime => _origin;

    private partial void Construct(DocumentTimelineOptions? options)
    {
        _animations = DomHost.Ambient?.Animations ?? throw new InvalidOperationException("A DocumentTimeline needs a current document.");
        _origin = options?.OriginTime ?? 0;
    }
}
