using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Animations;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>One keyframe in the form the animation model takes (Web Animations 1 §6.5): an offset, an easing, a composite operation and property/value pairs as CSS text.</summary>
public sealed class KeyframeData
{
    /// <summary>The offset in 0 to 1, or null for "spread evenly".</summary>
    public double? Offset { get; set; }

    /// <summary>The offset after the even spread; NaN until the model has computed it.</summary>
    public double ComputedOffset { get; set; } = double.NaN;

    /// <summary>The easing as CSS text; null is <c>linear</c>.</summary>
    public string? Easing { get; set; }

    /// <summary>The keyframe's composite operation; null is <c>auto</c> (the effect's).</summary>
    public CompositeOperation? Composite { get; set; }

    /// <summary>CSS property names (hyphenated) and their values as CSS text, in the order given.</summary>
    public List<KeyValuePair<string, string>> Values { get; } = [];
}

/// <summary>An effect's timing properties (Web Animations 1 §4.6.1 and §6.5.2) as the model takes them.</summary>
public sealed class TimingData
{
    /// <summary>Start delay in milliseconds.</summary>
    public double Delay { get; set; }

    /// <summary>End delay in milliseconds.</summary>
    public double EndDelay { get; set; }

    /// <summary>The fill mode, <see cref="FillMode.Auto"/> by default.</summary>
    public FillMode Fill { get; set; } = FillMode.Auto;

    /// <summary>The iteration start.</summary>
    public double IterationStart { get; set; }

    /// <summary>The iteration count, possibly infinity.</summary>
    public double Iterations { get; set; } = 1;

    /// <summary>The iteration duration in milliseconds; NaN is <c>auto</c>.</summary>
    public double Duration { get; set; } = double.NaN;

    /// <summary>The playback direction.</summary>
    public PlaybackDirection Direction { get; set; }

    /// <summary>The timing function as CSS text.</summary>
    public string Easing { get; set; } = "linear";
}

/// <summary>An effect's computed timing (Web Animations 1 §6.5.3); unresolved values are NaN.</summary>
/// <param name="Timing">The timing with defaults resolved (<c>auto</c> fill is <c>none</c>, <c>auto</c> duration is 0).</param>
/// <param name="EndTime">End time in milliseconds.</param>
/// <param name="ActiveDuration">Active duration in milliseconds.</param>
/// <param name="LocalTime">The effect's local time.</param>
/// <param name="Progress">The transformed progress, NaN when the effect has no effect value.</param>
/// <param name="CurrentIteration">The current iteration, NaN when none.</param>
public readonly record struct ComputedTimingData(TimingData Timing, double EndTime, double ActiveDuration, double LocalTime, double Progress, double CurrentIteration);

/// <summary>Where an animation comes from.</summary>
public enum AnimationOriginKind
{
    /// <summary>Made by script (<c>element.animate()</c> or <c>new Animation()</c>).</summary>
    Script,
    /// <summary>Driven by an <c>animation-name</c> declaration.</summary>
    CssAnimation,
    /// <summary>Started by a transition.</summary>
    CssTransition,
}

/// <summary>The kinds of notification the animation model queues (Web Animations 1 §4.4.18).</summary>
public enum AnimationNotificationKind
{
    /// <summary>The ready promise resolves.</summary>
    Ready,
    /// <summary>The ready promise rejects with an <c>AbortError</c> (the animation was cancelled while pending).</summary>
    ReadyRejected,
    /// <summary>A <c>finish</c> event is due and the finished promise resolves.</summary>
    Finish,
    /// <summary>A <c>cancel</c> event is due and the finished promise rejects.</summary>
    Cancel,
    /// <summary>A <c>remove</c> event is due.</summary>
    Remove,
}

/// <summary>A queued notification.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Animation">The animation it concerns.</param>
/// <param name="CurrentTime">The event's <c>currentTime</c>, NaN for none.</param>
/// <param name="TimelineTime">The event's <c>timelineTime</c>, NaN for none.</param>
/// <param name="ScheduledTime">The time it was scheduled for, in milliseconds on the timeline.</param>
public readonly record struct AnimationNotification(AnimationNotificationKind Kind, AnimationHandle Animation, double CurrentTime, double TimelineTime, double ScheduledTime);

/// <summary>
/// One animation of the host's animation model: the timing state of Web Animations 1 §4.4 behind an <see cref="Animations.Animation"/>. The
/// implementation turns the model's state errors into <see cref="DomException"/>s (<c>InvalidStateError</c>) and bad arguments into
/// <see cref="ArgumentException"/>. Event-loop thread only; instances are stable: the same animation is always the same handle.
/// </summary>
public abstract class AnimationHandle
{
    /// <summary>Where the animation comes from.</summary>
    public abstract AnimationOriginKind Origin { get; }

    /// <summary>For a CSS animation, its <c>animation-name</c>; otherwise null.</summary>
    public abstract string? AnimationName { get; }

    /// <summary>For a CSS transition, the transitioned property; otherwise null.</summary>
    public abstract string? TransitionProperty { get; }

    /// <summary>The animation's <c>id</c>.</summary>
    public abstract string Id { get; set; }

    /// <summary>The effect's target element, or null.</summary>
    public abstract MutableNode? Target { get; }

    /// <summary>The generated box the effect targets, <c>::before</c> or <c>::after</c>; null for the element itself.</summary>
    public abstract string? PseudoElement { get; }

    /// <summary>Sets the element and generated box the effect targets (<c>effect.target</c> with <c>effect.pseudoElement</c>); a null target leaves the animation without one.</summary>
    /// <param name="target">The element, or null.</param>
    /// <param name="pseudoElement"><c>::before</c>, <c>::after</c> or null.</param>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a CSS animation or transition.</exception>
    public abstract void SetTarget(MutableNode? target, string? pseudoElement);

    /// <summary>The origin time of the animation's timeline in milliseconds.</summary>
    public abstract double TimelineOrigin { get; set; }

    /// <summary>The current time in milliseconds, NaN when unresolved. Setting follows §4.4.4.</summary>
    public abstract double CurrentTime { get; set; }

    /// <summary>The start time in milliseconds, NaN when unresolved.</summary>
    public abstract double StartTime { get; set; }

    /// <summary>The playback rate.</summary>
    public abstract double PlaybackRate { get; set; }

    /// <summary>The play state.</summary>
    public abstract AnimationPlayState PlayState { get; }

    /// <summary>Whether a play or pause task is pending.</summary>
    public abstract bool Pending { get; }

    /// <summary>The replace state.</summary>
    public abstract AnimationReplaceState ReplaceState { get; }

    /// <summary>The effect's composite operation.</summary>
    public abstract CompositeOperation Composite { get; set; }

    /// <summary>Plays the animation (§4.4.9).</summary>
    public abstract void Play();

    /// <summary>Pauses the animation (§4.4.10).</summary>
    public abstract void Pause();

    /// <summary>Reverses the animation (§4.4.11).</summary>
    public abstract void Reverse();

    /// <summary>Finishes the animation (§4.4.12).</summary>
    public abstract void Finish();

    /// <summary>Cancels the animation (§4.4.14).</summary>
    public abstract void Cancel();

    /// <summary>Updates the playback rate without a jump (§4.4.15).</summary>
    /// <param name="rate">The new rate.</param>
    public abstract void UpdatePlaybackRate(double rate);

    /// <summary>Keeps the animation from being removed by replacement (§4.4.16).</summary>
    public abstract void Persist();

    /// <summary>
    /// What <c>commitStyles()</c> writes into the target's inline style (Web Animations 1 §6.4): property names (hyphenated) and values as CSS text,
    /// computed from the effect stack at the current time. The caller writes them.
    /// </summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the target is not being rendered.</exception>
    public abstract IReadOnlyList<KeyValuePair<string, string>> ComputeCommitStyles();

    /// <summary>The effect's timing.</summary>
    public abstract TimingData GetTiming();

    /// <summary>Replaces the effect's timing.</summary>
    /// <param name="timing">The new timing.</param>
    public abstract void SetTiming(TimingData timing);

    /// <summary>The effect's computed timing.</summary>
    public abstract ComputedTimingData GetComputedTiming();

    /// <summary>The effect's keyframes with computed offsets.</summary>
    public abstract IReadOnlyList<KeyframeData> GetKeyframes();

    /// <summary>Replaces the effect's keyframes.</summary>
    /// <param name="keyframes">The new keyframes.</param>
    public abstract void SetKeyframes(IReadOnlyList<KeyframeData> keyframes);
}

/// <summary>What a CSS animation or transition event says (CSS Animations §4.2, CSS Transitions §5.1).</summary>
/// <param name="Name">The animation name, or the property that transitioned.</param>
/// <param name="PseudoElement"><c>::before</c>, <c>::after</c> or empty.</param>
/// <param name="ElapsedTime">Seconds the animation or transition has run.</param>
public readonly record struct MotionEventPayload(string Name, string PseudoElement, double ElapsedTime);

/// <summary>
/// What a layout provider offers when it also animates: the animation model of its page behind the Web Animations API. A provider that
/// does not implement it leaves <c>document.getAnimations()</c> empty, <c>element.animate()</c> throwing <c>NotSupportedError</c> and the document
/// timeline inactive (<c>currentTime</c> null).
/// </summary>
public interface IAnimationLayout
{
    /// <summary>
    /// The current payload of a CSS animation or transition event this layout dispatched, read from the object it put in the event's
    /// <c>HostData</c>. False when <paramref name="source"/> is no such object. Default false.
    /// </summary>
    bool TryGetMotionEvent(object source, out MotionEventPayload payload)
    {
        payload = default;
        return false;
    }

    /// <summary>The time of a timeline that began at <paramref name="origin"/> milliseconds on the document clock; NaN when the clock has not started.</summary>
    /// <param name="origin">The origin time.</param>
    double TimelineTime(double origin);

    /// <summary>Makes an animation of <paramref name="target"/> (<c>element.animate()</c>, or <c>new Animation(effect)</c> when <paramref name="play"/> is false).</summary>
    /// <param name="target">The element.</param>
    /// <param name="pseudoElement"><c>::before</c> or <c>::after</c> to animate that generated box, null for the element.</param>
    /// <param name="keyframes">The keyframes.</param>
    /// <param name="timing">The timing.</param>
    /// <param name="composite">The effect's composite operation.</param>
    /// <param name="timelineOrigin">The origin of the timeline in milliseconds.</param>
    /// <param name="play">Whether to start playing.</param>
    /// <exception cref="ArgumentException">Invalid keyframes or timing.</exception>
    AnimationHandle Animate(MutableNode target, string? pseudoElement, IReadOnlyList<KeyframeData> keyframes, TimingData timing, CompositeOperation composite, double timelineOrigin, bool play);

    /// <summary>The relevant animations (Web Animations 1 §4.5.6) of the document, or of <paramref name="target"/> (and its descendants with <paramref name="subtree"/>), in composite order.</summary>
    /// <param name="target">The element, or null for the whole document.</param>
    /// <param name="subtree">Whether descendants count.</param>
    IReadOnlyList<AnimationHandle> GetAnimations(MutableNode? target, bool subtree);

    /// <summary>The animations whose effect targets the generated box <paramref name="pseudoElement"/> (<c>::before</c> or <c>::after</c>) of <paramref name="target"/>, in composite order.</summary>
    /// <param name="target">The element.</param>
    /// <param name="pseudoElement">The generated box.</param>
    IReadOnlyList<AnimationHandle> GetPseudoElementAnimations(MutableNode target, string pseudoElement);

    /// <summary>The value an animation or transition gives a property of an element (or its generated box) now, as the resolved value; null when none drives it.</summary>
    /// <param name="element">The element.</param>
    /// <param name="pseudoElement">The generated box or null.</param>
    /// <param name="property">A longhand property name.</param>
    string? GetAnimatedValue(MutableNode element, string? pseudoElement, string property);

    /// <summary>Takes the next notification, in the order of §4.4.18.1; false when none is waiting.</summary>
    /// <param name="notification">The notification.</param>
    bool TryDequeueNotification(out AnimationNotification notification);

    /// <summary>Moves the animations to the frame at <paramref name="timestamp"/> (milliseconds, the host clock): the first half of "update animations and send events".</summary>
    /// <param name="timestamp">The frame time.</param>
    void Advance(double timestamp);
}

/// <summary>The load state of one font face of the page (CSS Font Loading 3 §2.7).</summary>
public enum FontLoadState
{
    /// <summary>Not loaded yet.</summary>
    Unloaded,
    /// <summary>Loading.</summary>
    Loading,
    /// <summary>Loaded.</summary>
    Loaded,
    /// <summary>Failed.</summary>
    Error,
}

/// <summary>One <c>@font-face</c> face of the page, as the layout engine reports it.</summary>
/// <param name="Key">An identity that is stable while the face's rule stays the same.</param>
/// <param name="Family">The family name.</param>
/// <param name="Style">The <c>font-style</c> descriptor as CSS text.</param>
/// <param name="Weight">The <c>font-weight</c> descriptor.</param>
/// <param name="Stretch">The <c>font-stretch</c> descriptor.</param>
/// <param name="UnicodeRange">The <c>unicode-range</c> descriptor.</param>
/// <param name="Display">The <c>font-display</c> descriptor.</param>
/// <param name="State">The load state.</param>
/// <param name="Overrides">Further descriptors as the rule wrote them: ascent-override, descent-override, line-gap-override, font-feature-settings, font-variation-settings; null for the initial values.</param>
public sealed record PageFontFaceData(string Key, string Family, string Style, string Weight, string Stretch, string UnicodeRange, string Display, FontLoadState State, FontDescriptorTexts? Overrides = null);

/// <summary>The descriptors of a face's rule that <see cref="PageFontFaceData"/> does not carry as members.</summary>
/// <param name="AscentOverride">The <c>ascent-override</c> text.</param>
/// <param name="DescentOverride">The <c>descent-override</c> text.</param>
/// <param name="LineGapOverride">The <c>line-gap-override</c> text.</param>
/// <param name="FeatureSettings">The <c>font-feature-settings</c> text.</param>
/// <param name="VariationSettings">The <c>font-variation-settings</c> text.</param>
public sealed record FontDescriptorTexts(string AscentOverride, string DescentOverride, string LineGapOverride, string FeatureSettings, string VariationSettings);

/// <summary>What changed about the page's declared faces.</summary>
public enum FontFaceChangeKind
{
    /// <summary>A rule appeared.</summary>
    Added,
    /// <summary>A rule went away.</summary>
    Removed,
    /// <summary>A face loaded or failed.</summary>
    StatusChanged,
}

/// <summary>A change of the page's declared faces.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Face">The face after (or, for a removal, before) the change.</param>
public readonly record struct FontFaceChangeData(FontFaceChangeKind Kind, PageFontFaceData Face);

/// <summary>
/// What a layout provider offers when it owns the fonts: the <c>@font-face</c> faces of its page, their loading, and faces made by script.
/// Loads are synchronous here (the renderer reads fonts on the calling thread through the host's resolver), so no face is ever observed
/// in the loading state through this interface.
/// </summary>
public interface IFontLayout
{
    /// <summary>The faces declared by the page's style sheets, in rule order.</summary>
    IReadOnlyList<PageFontFaceData> GetFontFaces();

    /// <summary>Loads the faces of <paramref name="family"/> that cover a character of <paramref name="text"/> (all of them when it is empty) and returns them with their new state.</summary>
    /// <param name="family">The family.</param>
    /// <param name="text">The text.</param>
    IReadOnlyList<PageFontFaceData> LoadFontFaces(string family, string text);

    /// <summary>True when none of the matching faces is still unloaded; a family without a rule counts as loaded.</summary>
    /// <param name="family">The family.</param>
    /// <param name="text">The text.</param>
    bool CheckFontFaces(string family, string text);

    /// <summary>Takes the next change; false when none is waiting.</summary>
    /// <param name="change">The change.</param>
    bool TryDequeueFontFaceChange(out FontFaceChangeData change);

    /// <summary>
    /// Makes a face from font file bytes available to text under <paramref name="family"/> (a script-made face added to <c>document.fonts</c>).
    /// The renderer cannot unregister a face yet, so deleting the script face from the set does not remove it from text.
    /// </summary>
    /// <param name="data">The font file (TrueType, OpenType, WOFF or WOFF2).</param>
    /// <param name="family">The family name.</param>
    /// <param name="weight">The weight, 1 to 1000, or null for the font's own.</param>
    /// <param name="italic">True for italic, false for normal, null for the font's own.</param>
    /// <returns>False when the data is not a usable font.</returns>
    bool AddScriptFont(byte[] data, string family, float? weight, bool? italic);

    /// <summary>Whether <paramref name="data"/> decodes as a font (TrueType, OpenType, WOFF or WOFF2) within the renderer's limits.</summary>
    /// <param name="data">The font file.</param>
    bool IsUsableFont(byte[] data);

    /// <summary>Raised when the page's faces may have changed.</summary>
    event Action? FontFacesChanged;
}
