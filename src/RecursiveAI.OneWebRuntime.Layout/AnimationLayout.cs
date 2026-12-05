using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Animations;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Layout;

// The animation model and the font faces of the page, offered to Web Animations and CSS Font Loading (see IAnimationLayout, IFontLayout).
public sealed partial class OneRenderLayoutProvider : IAnimationLayout, IFontLayout
{
    private readonly ConditionalWeakTable<PageAnimation, PageAnimationHandle> _handles = new();

    // ---- Web Animations ----

    /// <inheritdoc/>
    double IAnimationLayout.TimelineTime(double origin) => _page.AnimationTime - origin;

    /// <inheritdoc/>
    AnimationHandle IAnimationLayout.Animate(MutableNode target, IReadOnlyList<KeyframeData> keyframes, TimingData timing, CompositeOperation composite, double timelineOrigin, bool play)
    {
        PageTimeline timeline = timelineOrigin == 0 ? _page.DocumentTimeline : _page.CreateTimeline(timelineOrigin);
        return Guard(() => HandleOf(_page.Animate(target, ToModel(keyframes), ToModel(timing), ToModel(composite), timeline, play)));
    }

    /// <inheritdoc/>
    IReadOnlyList<AnimationHandle> IAnimationLayout.GetAnimations(MutableNode? target, bool subtree)
    {
        IReadOnlyList<PageAnimation> list = target is { } t ? _page.GetAnimations(t, subtree) : _page.GetAnimations();
        var result = new List<AnimationHandle>(list.Count);
        foreach (PageAnimation a in list)
        {
            result.Add(HandleOf(a));
        }
        return result;
    }

    /// <inheritdoc/>
    bool IAnimationLayout.TryDequeueNotification(out AnimationNotification notification)
    {
        if (_page.TryDequeueAnimationEvent(out OneRender.Interaction.AnimationPlaybackEvent e))
        {
            notification = new AnimationNotification((AnimationNotificationKind)(int)e.Kind, HandleOf(e.Animation), e.CurrentTime, e.TimelineTime, e.ScheduledTime);
            return true;
        }
        notification = default;
        return false;
    }

    /// <inheritdoc/>
    void IAnimationLayout.Advance(double timestamp)
    {
        _page.Advance(timestamp);
        if (_page.IsAnimating)
        {
            // Another frame is due while an animation runs.
            Touched();
        }
    }

    private PageAnimationHandle HandleOf(PageAnimation a)
    {
        if (!_handles.TryGetValue(a, out PageAnimationHandle? h))
        {
            h = new PageAnimationHandle(a, _page);
            _handles.Add(a, h);
        }
        return h;
    }

    // The model's state errors are the DOM's InvalidStateError (Web Animations 1 §4.4); its argument errors stay ArgumentException (TypeError).
    internal static T Guard<T>(Func<T> f)
    {
        try
        {
            return f();
        }
        catch (AnimationStateException e)
        {
            throw new RecursiveAI.OneWebRuntime.Dom.DomException(e.Message, "InvalidStateError");
        }
    }

    internal static void Guard(Action f) => Guard(() =>
    {
        f();
        return 0;
    });

    private static List<AnimationKeyframe> ToModel(IReadOnlyList<KeyframeData> keyframes)
    {
        var list = new List<AnimationKeyframe>(keyframes.Count);
        foreach (KeyframeData k in keyframes)
        {
            var m = new AnimationKeyframe { Offset = k.Offset, Easing = k.Easing, Composite = k.Composite is { } c ? ToModel(c) : null };
            foreach (var kv in k.Values)
            {
                m.Set(kv.Key, kv.Value);
            }
            list.Add(m);
        }
        return list;
    }

    private static AnimationTiming ToModel(TimingData t) => new()
    {
        Delay = t.Delay,
        EndDelay = t.EndDelay,
        Fill = t.Fill switch { FillMode.None => AnimationFill.None, FillMode.Forwards => AnimationFill.Forwards, FillMode.Backwards => AnimationFill.Backwards, FillMode.Both => AnimationFill.Both, _ => AnimationFill.Auto },
        IterationStart = t.IterationStart,
        Iterations = t.Iterations,
        Duration = t.Duration,
        Direction = t.Direction switch { PlaybackDirection.Reverse => AnimationPlaybackDirection.Reverse, PlaybackDirection.Alternate => AnimationPlaybackDirection.Alternate, PlaybackDirection.AlternateReverse => AnimationPlaybackDirection.AlternateReverse, _ => AnimationPlaybackDirection.Normal },
        Easing = t.Easing,
    };

    private static TimingData FromModel(AnimationTiming t) => new()
    {
        Delay = t.Delay,
        EndDelay = t.EndDelay,
        Fill = t.Fill switch { AnimationFill.None => FillMode.None, AnimationFill.Forwards => FillMode.Forwards, AnimationFill.Backwards => FillMode.Backwards, AnimationFill.Both => FillMode.Both, _ => FillMode.Auto },
        IterationStart = t.IterationStart,
        Iterations = t.Iterations,
        Duration = t.Duration,
        Direction = t.Direction switch { AnimationPlaybackDirection.Reverse => PlaybackDirection.Reverse, AnimationPlaybackDirection.Alternate => PlaybackDirection.Alternate, AnimationPlaybackDirection.AlternateReverse => PlaybackDirection.AlternateReverse, _ => PlaybackDirection.Normal },
        Easing = t.Easing,
    };

    private static AnimationComposite ToModel(CompositeOperation c) => c switch { CompositeOperation.Add => AnimationComposite.Add, CompositeOperation.Accumulate => AnimationComposite.Accumulate, _ => AnimationComposite.Replace };

    private static CompositeOperation FromModel(AnimationComposite c) => c switch { AnimationComposite.Add => CompositeOperation.Add, AnimationComposite.Accumulate => CompositeOperation.Accumulate, _ => CompositeOperation.Replace };

    private sealed class PageAnimationHandle(PageAnimation a, InteractivePage page) : AnimationHandle
    {
        public override AnimationOriginKind Origin => (AnimationOriginKind)(int)a.Origin;

        public override string? AnimationName => a.AnimationName;

        public override string? TransitionProperty => a.TransitionProperty;

        public override string Id
        {
            get => a.Id;
            set => a.Id = value;
        }

        public override MutableNode? Target => a.Target is { } n ? page.MutableNodeOf(n) : null;

        public override double TimelineOrigin => a.Timeline.OriginTime;

        public override double CurrentTime
        {
            get => a.CurrentTime;
            set => Guard(() => a.CurrentTime = value);
        }

        public override double StartTime
        {
            get => a.StartTime;
            set => Guard(() => a.StartTime = value);
        }

        public override double PlaybackRate
        {
            get => a.PlaybackRate;
            set => Guard(() => a.PlaybackRate = value);
        }

        public override Animations.AnimationPlayState PlayState => (Animations.AnimationPlayState)(int)a.PlayState;

        public override bool Pending => a.Pending;

        public override Animations.AnimationReplaceState ReplaceState => (Animations.AnimationReplaceState)(int)a.ReplaceState;

        public override CompositeOperation Composite
        {
            get => FromModel(a.Composite);
            set => a.Composite = ToModel(value);
        }

        public override void Play() => Guard(a.Play);

        public override void Pause() => Guard(a.Pause);

        public override void Reverse() => Guard(a.Reverse);

        public override void Finish() => Guard(a.Finish);

        public override void Cancel() => Guard(a.Cancel);

        public override void UpdatePlaybackRate(double rate) => Guard(() => a.UpdatePlaybackRate(rate));

        public override void Persist() => Guard(a.Persist);

        // The renderer has no commitStyles() yet (animation-model docs, "Not implemented").
        public override void CommitStyles() => throw new RecursiveAI.OneWebRuntime.Dom.DomException("commitStyles() is not supported by this renderer yet.", "NotSupportedError");

        public override TimingData GetTiming() => FromModel(a.GetTiming());

        public override void SetTiming(TimingData timing) => Guard(() => a.SetTiming(ToModel(timing)));

        public override ComputedTimingData GetComputedTiming()
        {
            ComputedAnimationTiming c = a.GetComputedTiming();
            TimingData t = new()
            {
                Delay = c.Delay,
                EndDelay = c.EndDelay,
                Fill = c.Fill switch { AnimationFill.Forwards => FillMode.Forwards, AnimationFill.Backwards => FillMode.Backwards, AnimationFill.Both => FillMode.Both, _ => FillMode.None },
                IterationStart = c.IterationStart,
                Iterations = c.Iterations,
                Duration = c.Duration,
                Direction = c.Direction switch { AnimationPlaybackDirection.Reverse => PlaybackDirection.Reverse, AnimationPlaybackDirection.Alternate => PlaybackDirection.Alternate, AnimationPlaybackDirection.AlternateReverse => PlaybackDirection.AlternateReverse, _ => PlaybackDirection.Normal },
                Easing = c.Easing,
            };
            return new ComputedTimingData(t, c.EndTime, c.ActiveDuration, c.LocalTime, c.Progress, c.CurrentIteration);
        }

        public override IReadOnlyList<KeyframeData> GetKeyframes()
        {
            var result = new List<KeyframeData>();
            foreach (AnimationKeyframe k in a.GetKeyframes())
            {
                var d = new KeyframeData
                {
                    Offset = k.Offset,
                    ComputedOffset = k.ComputedOffset,
                    Easing = k.Easing,
                    Composite = k.Composite is { } c ? FromModel(c) : null,
                };
                d.Values.AddRange(k.Values);
                result.Add(d);
            }
            return result;
        }

        public override void SetKeyframes(IReadOnlyList<KeyframeData> keyframes) => Guard(() => a.SetKeyframes(ToModel(keyframes)));
    }

    // ---- CSS Font Loading ----

    private event Action? FontFacesChangedCore;

    event Action? IFontLayout.FontFacesChanged
    {
        add => FontFacesChangedCore += value;
        remove => FontFacesChangedCore -= value;
    }

    /// <inheritdoc/>
    IReadOnlyList<PageFontFaceData> IFontLayout.GetFontFaces() => ToData(_page.GetFontFaces());

    /// <inheritdoc/>
    IReadOnlyList<PageFontFaceData> IFontLayout.LoadFontFaces(string family, string text) => ToData(_page.LoadFontFaces(family, text));

    /// <inheritdoc/>
    bool IFontLayout.CheckFontFaces(string family, string text) => _page.CheckFontFaces(family, text);

    /// <inheritdoc/>
    bool IFontLayout.TryDequeueFontFaceChange(out FontFaceChangeData change)
    {
        if (_page.TryDequeueFontFaceChange(out OneRender.Text.FontFaceChange c))
        {
            change = new FontFaceChangeData((Host.FontFaceChangeKind)(int)c.Kind, ToData(c.Face));
            return true;
        }
        change = default;
        return false;
    }

    /// <inheritdoc/>
    bool IFontLayout.AddScriptFont(byte[] data, string family, float? weight, bool? italic)
    {
        FontStyleKind? style = italic is null ? null : italic.Value ? FontStyleKind.Italic : FontStyleKind.Normal;
        return _fonts.Catalog.AddFont(data, family, weight, style);
    }

    /// <inheritdoc/>
    bool IFontLayout.IsUsableFont(byte[] data) => FontLoader.Load(data, _fonts.Catalog.Limits).Face is not null;

    private static List<PageFontFaceData> ToData(IReadOnlyList<PageFontFace> faces)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var list = new List<PageFontFaceData>(faces.Count);
        foreach (PageFontFace f in faces)
        {
            list.Add(ToData(f, seen));
        }
        return list;
    }

    private static PageFontFaceData ToData(PageFontFace f) => ToData(f, null);

    // A face is identified by its descriptors and sources, as the renderer matches them across a rebuild; the nth identical rule gets suffix n.
    private static PageFontFaceData ToData(PageFontFace f, Dictionary<string, int>? seen)
    {
        string key = f.Family + "|" + f.Style + "|" + f.Weight + "|" + f.Stretch + "|" + f.UnicodeRange + "|" + string.Join(",", f.Sources.Select(s => s.Value));
        if (seen is not null)
        {
            seen[key] = seen.TryGetValue(key, out int n) ? n + 1 : 0;
            key += "#" + seen[key];
        }
        return new PageFontFaceData(key, f.Family, f.Style, f.Weight, f.Stretch, f.UnicodeRange, f.Display.ToString().ToLowerInvariant(), (FontLoadState)(int)f.Status);
    }
}
