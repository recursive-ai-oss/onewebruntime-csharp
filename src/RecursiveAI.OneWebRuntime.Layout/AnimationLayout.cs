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
    AnimationHandle IAnimationLayout.Animate(MutableNode target, string? pseudoElement, IReadOnlyList<KeyframeData> keyframes, TimingData timing, CompositeOperation composite, double timelineOrigin, bool play)
    {
        if (!Ready())
        {
            throw new RecursiveAI.OneWebRuntime.Dom.DomException("The document has ended.", "InvalidStateError");
        }
        PageTimeline timeline = TimelineOf(timelineOrigin);
        _scriptAnimated.Add(target.Key);
        AnimationChanged();
        return Guard(() => HandleOf(_page.Animate(_page.NodeOf(target), PseudoOf(pseudoElement), ToModel(keyframes), ToModel(timing), ToModel(composite), timeline, play)));
    }

    private PageTimeline TimelineOf(double origin) => origin == 0 ? _page.DocumentTimeline : _page.CreateTimeline(origin);

    // The generated boxes the renderer animates; null or empty is the element itself.
    private static PseudoElementTarget PseudoOf(string? pseudoElement) => pseudoElement switch
    {
        null or "" => PseudoElementTarget.None,
        "::before" => PseudoElementTarget.Before,
        "::after" => PseudoElementTarget.After,
        _ => throw new RecursiveAI.OneWebRuntime.Dom.DomException("Only ::before and ::after can be animated.", "NotSupportedError"),
    };

    /// <inheritdoc/>
    IReadOnlyList<AnimationHandle> IAnimationLayout.GetPseudoElementAnimations(MutableNode target, string pseudoElement)
    {
        var result = new List<AnimationHandle>();
        if (!Ready())
        {
            return result;
        }
        foreach (PageAnimation a in _page.GetAnimations(target, true))
        {
            if (a.Target is { IsNull: false } n && _page.MutableNodeOf(n) == target && PseudoName(a.PseudoElement) == pseudoElement)
            {
                result.Add(HandleOf(a));
            }
        }
        return result;
    }

    private static string? PseudoName(PseudoElementTarget p) => p switch { PseudoElementTarget.Before => "::before", PseudoElementTarget.After => "::after", _ => null };

    /// <inheritdoc/>
    string? IAnimationLayout.GetAnimatedValue(MutableNode element, string? pseudoElement, string property)
    {
        PseudoElementTarget pseudo;
        switch (pseudoElement?.TrimStart(':').ToLowerInvariant())
        {
            case null or "":
                pseudo = PseudoElementTarget.None;
                break;
            case "before":
                pseudo = PseudoElementTarget.Before;
                break;
            case "after":
                pseudo = PseudoElementTarget.After;
                break;
            default:
                return null;
        }
        return Ready() ? _page.GetAnimatedValue(element, property, pseudo) : null;
    }

    /// <inheritdoc/>
    IReadOnlyList<AnimationHandle> IAnimationLayout.GetAnimations(MutableNode? target, bool subtree)
    {
        if (!Ready())
        {
            return [];
        }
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
    bool IAnimationLayout.TryGetMotionEvent(object source, out MotionEventPayload payload)
    {
        switch (source)
        {
            case OneRender.Interaction.TransitionEvent t:
                payload = new(t.PropertyName, t.PseudoElement, t.ElapsedTime);
                return true;
            case OneRender.Interaction.AnimationEvent a:
                payload = new(a.AnimationName, a.PseudoElement, a.ElapsedTime);
                return true;
            default:
                payload = default;
                return false;
        }
    }

    void IAnimationLayout.Advance(double timestamp)
    {
        // Frames are told on the origin input is stamped from (PageInput), and document.timeline counts from it too.
        bool wasAnimating = _page.IsAnimating;
        bool pending = _page.HasPendingChanges;
        if (!Ready())
        {
            return;
        }
        InputOutcome changed;
        try
        {
            changed = _page.Advance(Math.Max(0, timestamp - TimeOrigin), Stop);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return;
        }
        bool again = _page.IsAnimating || (changed & InputOutcome.Scrolled) != 0;
        // The last step of an animation moves what it animates too, though no further frame is due.
        if (!again && !wasAnimating && changed == InputOutcome.None)
        {
            return;
        }

        // A running animation need not change anything at a frame: during a delay, between the steps of a step easing, on an element that
        // is not rendered. Ask for the next frame and leave the version alone, so that nothing is observed again.
        if (again && !pending && changed == InputOutcome.None)
        {
            SyncMedia();
            Changed?.Invoke();
            return;
        }

        if (again)
        {
            // Another frame is due while an animation runs, and after a smooth scroll's step: its scroll events are fired in that one.
            Touched();
        }
        else
        {
            _version++;
        }

        // Without Relaid only transforms and opacity changed; anything else, or an edit this showed, counts.
        if (!pending && (changed & ~InputOutcome.Animated) == 0)
        {
            _compositedFrames++;
            _animatedFrames++;
        }
    }

    // Script changed an animation: what a query answers may differ, but what moved in the layout is counted by the frame that shows it.
    private void AnimationChanged()
    {
        _version++;
        _compositedFrames++;
    }

    private PageAnimationHandle HandleOf(PageAnimation a)
    {
        if (!_handles.TryGetValue(a, out PageAnimationHandle? h))
        {
            h = new PageAnimationHandle(a, _page, _scriptAnimated, AnimationChanged);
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

    private sealed class PageAnimationHandle(PageAnimation a, InteractivePage page, HashSet<ulong> scriptAnimated, Action changed) : AnimationHandle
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

        public override string? PseudoElement => PseudoName(a.PseudoElement);

        public override void SetTarget(MutableNode? target, string? pseudoElement)
        {
            try
            {
                if (target is { } animated)
            {
                scriptAnimated.Add(animated.Key);
            }

            Guard(() => a.SetTarget(target is { } t ? page.NodeOf(t) : default, PseudoOf(pseudoElement)));
                changed();
            }
            catch (ArgumentException e)
            {
                throw new RecursiveAI.OneWebRuntime.Dom.DomException(e.Message, "NotSupportedError");
            }
        }

        public override double TimelineOrigin
        {
            get => a.Timeline.OriginTime;
            set
            {
                try
                {
                    Guard(() => a.Timeline = value == 0 ? page.DocumentTimeline : page.CreateTimeline(value));
                    changed();
                }
                catch (ArgumentException e)
                {
                    throw new RecursiveAI.OneWebRuntime.Dom.DomException(e.Message, "NotSupportedError");
                }
            }
        }

        public override double CurrentTime
        {
            get => a.CurrentTime;
            set
            {
                Guard(() => a.CurrentTime = value);
                changed();
            }
        }

        public override double StartTime
        {
            get => a.StartTime;
            set
            {
                Guard(() => a.StartTime = value);
                changed();
            }
        }

        public override double PlaybackRate
        {
            get => a.PlaybackRate;
            set
            {
                Guard(() => a.PlaybackRate = value);
                changed();
            }
        }

        public override Animations.AnimationPlayState PlayState => (Animations.AnimationPlayState)(int)a.PlayState;

        public override bool Pending => a.Pending;

        public override Animations.AnimationReplaceState ReplaceState => (Animations.AnimationReplaceState)(int)a.ReplaceState;

        public override CompositeOperation Composite
        {
            get => FromModel(a.Composite);
            set
            {
                a.Composite = ToModel(value);
                changed();
            }
        }

        public override void Play()
        {
            Guard(a.Play);
            changed();
        }

        public override void Pause()
        {
            Guard(a.Pause);
            changed();
        }

        public override void Reverse()
        {
            Guard(a.Reverse);
            changed();
        }

        public override void Finish()
        {
            Guard(a.Finish);
            changed();
        }

        public override void Cancel()
        {
            Guard(a.Cancel);
            changed();
        }

        public override void UpdatePlaybackRate(double rate)
        {
            Guard(() => a.UpdatePlaybackRate(rate));
            changed();
        }

        public override void Persist() => Guard(a.Persist);

        public override IReadOnlyList<KeyValuePair<string, string>> ComputeCommitStyles() => Guard(a.ComputeCommitStyles);

        public override TimingData GetTiming() => FromModel(a.GetTiming());

        public override void SetTiming(TimingData timing)
        {
            Guard(() => a.SetTiming(ToModel(timing)));
            changed();
        }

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

        public override void SetKeyframes(IReadOnlyList<KeyframeData> keyframes)
        {
            Guard(() => a.SetKeyframes(ToModel(keyframes)));
            changed();
        }
    }

    // ---- CSS Font Loading ----

    /// <summary>
    /// For a host whose font files can arrive after layout asked for them (its reader answers "not there" meanwhile): given the addresses an
    /// <c>@font-face</c> rule names as its sources, as written, says how the face stands where the host knows better than the renderer, or
    /// null. <c>document.fonts</c> then shows such a face as loading rather than failed; see
    /// <see cref="Hosting.ScriptingContext.UpdateFontFaces"/>. Once a face was answered as loading, answer it as loaded or failed when its
    /// fetch ends: it stays loading otherwise.
    /// </summary>
    public Func<IReadOnlyList<string>, FontLoadState?>? FontSourceState { get; set; }

    private event Action? FontFacesChangedCore;

    event Action? IFontLayout.FontFacesChanged
    {
        add => FontFacesChangedCore += value;
        remove => FontFacesChangedCore -= value;
    }

    /// <inheritdoc/>
    IReadOnlyList<PageFontFaceData> IFontLayout.GetFontFaces() => Ready() ? ToData(_page.GetFontFaces()) : [];

    /// <inheritdoc/>
    IReadOnlyList<PageFontFaceData> IFontLayout.LoadFontFaces(string family, string text) => Ready() ? ToData(_page.LoadFontFaces(family, text)) : [];

    /// <inheritdoc/>
    bool IFontLayout.CheckFontFaces(string family, string text) => Ready() && _page.CheckFontFaces(family, text);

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

    private List<PageFontFaceData> ToData(IReadOnlyList<PageFontFace> faces)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var list = new List<PageFontFaceData>(faces.Count);
        foreach (PageFontFace f in faces)
        {
            list.Add(ToData(f, seen));
        }
        return list;
    }

    private PageFontFaceData ToData(PageFontFace f) => ToData(f, null);

    // A face is identified by its descriptors and sources, as the renderer matches them across a rebuild; the nth identical rule gets suffix n.
    private PageFontFaceData ToData(PageFontFace f, Dictionary<string, int>? seen)
    {
        string key = f.Family + "|" + f.Style + "|" + f.Weight + "|" + f.Stretch + "|" + f.UnicodeRange + "|" + string.Join(",", f.Sources.Select(s => s.Value));
        if (seen is not null)
        {
            seen[key] = seen.TryGetValue(key, out int n) ? n + 1 : 0;
            key += "#" + seen[key];
        }
        // The descriptors as the rule wrote them (CSS Font Loading 3 §2.1), not the renderer's normalized forms.
        string D(string name) => f.GetDescriptorText(name) ?? "normal";
        return new PageFontFaceData(key, f.Family, D("font-style"), D("font-weight"), D("font-stretch"), D("unicode-range"), f.GetDescriptorText("font-display") ?? "auto",
            FontSourceState?.Invoke([.. f.Sources.Select(s => s.Value)]) ?? (FontLoadState)(int)f.Status,
            new FontDescriptorTexts(D("ascent-override"), D("descent-override"), D("line-gap-override"), D("font-feature-settings"), D("font-variation-settings")));
    }
}
