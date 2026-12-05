using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Animations;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Web Animations 1 on the real event loop with a manual clock: the timing procedures run in the renderer's model, the API above it settles promises
// and sends events in the order of Web Animations 1 §4.4.18 and HTML "update animations and send events".
public sealed class WebAnimationsTests
{
    private const string Page = "<style>#a{position:absolute;left:0;top:0;width:50px;height:50px;opacity:1}#b{opacity:1}</style><div id=a></div><div id=b></div>";

    private static Element El(HeadlessPage p, string id) => p.DomDocument.GetElementById(id)!;

    private static Dictionary<string, object?> Fade() => new() { ["opacity"] = new List<object?> { "0", "1" } };

    // Moves the clock and runs one rendering update, so a frame comes at a known time whatever the refresh boundaries are.
    private static void Frames(HeadlessPage p, double ms)
    {
        p.AdvanceTime(ms);
        p.RenderingUpdate();
    }

    [Fact]
    public void Animate_starts_pending_and_is_running_after_the_next_frame()
    {
        using HeadlessPage p = Pages.Open(Page);
        Animation a = El(p, "a").Animate(Fade(), 1000);
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
        Assert.True(a.Pending);
        Assert.False(a.Ready.IsCompleted);
        Frames(p, 16);
        Assert.False(a.Pending);
        Assert.True(a.Ready.IsCompleted);
        Assert.True(a.CurrentTime!.Value.As1() is >= 0 and < 100);
        Assert.True(a.Ready.IsCompletedSuccessfully);
    }

    [Fact]
    public void Playing_to_the_end_finishes_once_and_fires_finish_after_the_promise_resolves()
    {
        using HeadlessPage p = Pages.Open(Page);
        var log = new List<string>();
        Animation a = El(p, "a").Animate(Fade(), 200);
        a.FinishEvent += e => log.Add("finish:" + ((AnimationPlaybackEvent)e).CurrentTime?.As1());
        Frames(p, 16);
        Assert.False(a.Finished.IsCompleted);
        Frames(p, 400);
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
        Assert.True(a.Finished.IsCompleted);
        Frames(p, 100);
        Assert.Equal(["finish:200"], log);
    }

    [Fact]
    public void Pause_seek_and_reverse_follow_the_timing_model()
    {
        using HeadlessPage p = Pages.Open(Page);
        Animation a = El(p, "a").Animate(Fade(), 1000);
        Frames(p, 16);
        a.Pause();
        Assert.True(a.Pending);
        Assert.Equal(AnimationPlayState.Paused, a.PlayState);
        Frames(p, 16);
        Assert.False(a.Pending);
        a.CurrentTime = 250;
        Assert.Equal(250, a.CurrentTime);
        Assert.Equal(AnimationPlayState.Paused, a.PlayState);
        Frames(p, 500);
        Assert.Equal(250, a.CurrentTime); // paused animations do not move
        a.Reverse();
        Assert.Equal(1, a.PlaybackRate); // the new rate applies when the pending task completes (4.4.11)
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
        Frames(p, 16);
        Assert.Equal(-1, a.PlaybackRate);
        Frames(p, 100);
        Assert.True(a.CurrentTime!.Value.As1() < 250);
        a.UpdatePlaybackRate(2);
        Frames(p, 16);
        Assert.Equal(2, a.PlaybackRate);
    }

    [Fact]
    public async Task Finish_settles_the_promise_in_a_microtask_and_sends_the_event_at_the_next_update()
    {
        using HeadlessPage p = Pages.Open(Page);
        var log = new List<string>();
        Animation a = El(p, "a").Animate(Fade(), 5000);
        a.FinishEvent += _ => log.Add("finish");
        Frames(p, 16);
        p.RunOnLoop(() => a.Finish());
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
        Assert.Empty(log);
        p.RunUntilIdle(50);
        await a.Finished;
        Frames(p, 16);
        Assert.Equal(["finish"], log);
    }

    [Fact]
    public async Task Cancel_rejects_finished_with_AbortError_and_fires_cancel_with_a_null_current_time()
    {
        using HeadlessPage p = Pages.Open(Page);
        var log = new List<string>();
        Animation a = El(p, "a").Animate(Fade(), 5000);
        a.CancelEvent += e => log.Add("cancel:" + ((AnimationPlaybackEvent)e).CurrentTime?.As1());
        a.FinishEvent += _ => log.Add("finish");
        Task<Animation> finished = a.Finished;
        Frames(p, 16);
        a.Cancel();
        Assert.Equal(AnimationPlayState.Idle, a.PlayState);
        Assert.Null(a.CurrentTime);
        DomException e = await Assert.ThrowsAsync<DomException>(() => finished);
        Assert.Equal("AbortError", e.Name);
        Frames(p, 16);
        Assert.Equal(["cancel:"], log);
        Assert.NotSame(finished, a.Finished);
    }

    [Fact]
    public async Task Cancelling_while_pending_rejects_ready()
    {
        using HeadlessPage p = Pages.Open(Page);
        Animation a = El(p, "a").Animate(Fade(), 1000);
        Task<Animation> ready = a.Ready;
        a.Cancel();
        DomException e = await Assert.ThrowsAsync<DomException>(() => ready);
        Assert.Equal("AbortError", e.Name);
        Assert.True(a.Ready.IsCompletedSuccessfully);
    }

    [Fact]
    public void A_finished_filling_animation_is_removed_when_a_later_one_covers_its_properties()
    {
        using HeadlessPage p = Pages.Open(Page);
        var log = new List<string>();
        Element el = El(p, "a");
        Animation first = el.Animate(Fade(), new KeyframeAnimationOptions { Duration = 100, Fill = FillMode.Forwards });
        first.Remove += _ => log.Add("remove");
        Animation second = el.Animate(Fade(), new KeyframeAnimationOptions { Duration = 100, Fill = FillMode.Forwards });
        Frames(p, 16);
        Frames(p, 300);
        Frames(p, 16);
        Assert.Equal(AnimationReplaceState.Removed, first.ReplaceState);
        Assert.Equal(AnimationReplaceState.Active, second.ReplaceState);
        Assert.Equal(["remove"], log);
        Assert.Same(second, Assert.Single(el.GetAnimations()));
        first.Persist();
        Assert.Equal(AnimationReplaceState.Persisted, first.ReplaceState);
        Assert.Equal(2, el.GetAnimations().Count);
    }

    [Fact]
    public void Animation_objects_are_stable_and_listed_on_element_and_document()
    {
        using HeadlessPage p = Pages.Open(Page);
        Animation a = El(p, "a").Animate(Fade(), 1000);
        Animation b = El(p, "b").Animate(Fade(), 1000);
        Assert.Same(a, Assert.Single(El(p, "a").GetAnimations()));
        Assert.Equal([a, b], p.DomDocument.GetAnimations());
        Assert.Same(a, El(p, "a").GetAnimations()[0]);
        Assert.IsType<Animation>(a);
        Assert.Same(p.DomDocument.Timeline, a.Timeline);
        Assert.NotNull(a.Effect);
        Assert.Same(a.Effect, a.Effect);
    }

    [Fact]
    public void Effect_timing_and_keyframes_read_back()
    {
        using HeadlessPage p = Pages.Open(Page);
        Animation a = El(p, "a").Animate(new Dictionary<string, object?> { ["opacity"] = new List<object?> { "0", "0.5", "1" }, ["offset"] = new List<object?> { 0.0, 0.25, 1.0 } },
            new KeyframeAnimationOptions { Duration = 400, Delay = 100, Iterations = 2, Fill = FillMode.Both, Direction = PlaybackDirection.Alternate, Easing = "ease-in" });
        AnimationEffect e = a.Effect!;
        EffectTiming t = e.GetTiming();
        Assert.Equal(100, t.Delay);
        Assert.Equal(2, t.Iterations);
        Assert.Equal(FillMode.Both, t.Fill);
        Assert.Equal("ease-in", t.Easing);
        Assert.Equal(400, t.Duration.As1());
        ComputedEffectTiming c = e.GetComputedTiming();
        Assert.Equal(900, c.EndTime);
        Assert.Equal(800, c.ActiveDuration);
        var keyframes = ((KeyframeEffect)e).GetKeyframes();
        Assert.Equal(3, keyframes.Count);
        var k1 = (IReadOnlyDictionary<string, object?>)keyframes[1];
        Assert.Equal(0.25, k1["computedOffset"]);
        Assert.Equal("0.5", k1["opacity"]);
        e.UpdateTiming(new OptionalEffectTiming { Duration = 800 });
        Assert.Equal(800, e.GetTiming().Duration.As1());
        Assert.Equal(1600 + 100, e.GetComputedTiming().EndTime);
        Assert.Throws<ArgumentException>(() => e.UpdateTiming(new OptionalEffectTiming { Iterations = -1 }));
    }

    [Fact]
    public void Invalid_keyframes_and_timing_are_type_errors()
    {
        using HeadlessPage p = Pages.Open(Page);
        Element el = El(p, "a");
        Assert.Throws<ArgumentException>(() => el.Animate(new Dictionary<string, object?> { ["opacity"] = new List<object?> { "0", "1" }, ["offset"] = new List<object?> { 0.8, 0.2 } }, 100));
        Assert.Throws<ArgumentException>(() => el.Animate(Fade(), -5));
        Assert.Throws<ArgumentException>(() => el.Animate("opacity", 100));
    }

    [Fact]
    public void Keyframes_accept_a_sequence_of_objects_and_camel_cased_names()
    {
        using HeadlessPage p = Pages.Open(Page);
        var frames = new List<IReadOnlyDictionary<string, object?>>
        {
            new Dictionary<string, object?> { ["opacity"] = "0", ["backgroundColor"] = "red", ["offset"] = 0.0 },
            new Dictionary<string, object?> { ["opacity"] = "1", ["backgroundColor"] = "blue", ["easing"] = "ease-out" },
        };
        Animation a = El(p, "a").Animate(frames, 100);
        var k = (IReadOnlyDictionary<string, object?>)((KeyframeEffect)a.Effect!).GetKeyframes()[0];
        Assert.Equal("red", k["backgroundColor"]);
        Assert.Equal(1.0, ((IReadOnlyDictionary<string, object?>)((KeyframeEffect)a.Effect!).GetKeyframes()[1])["computedOffset"]);
    }

    [Fact]
    public void An_animation_made_from_an_effect_plays_when_asked()
    {
        using HeadlessPage p = Pages.Open(Page);
        var effect = new KeyframeEffect(El(p, "a"), Fade(), 300);
        Assert.Null(effect.GetComputedTiming().Progress);
        var a = new Animation(effect, p.DomDocument.Timeline);
        Assert.Equal(AnimationPlayState.Idle, a.PlayState);
        Assert.True(a.Ready.IsCompletedSuccessfully);
        a.Play();
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
        Assert.False(a.Ready.IsCompleted);
        Frames(p, 16);
        Assert.True(a.Ready.IsCompleted);
        Assert.Same(a, Assert.Single(El(p, "a").GetAnimations()));
    }

    [Fact]
    public void Document_timeline_follows_the_host_clock()
    {
        using HeadlessPage p = Pages.Open(Page);
        double t0 = p.DomDocument.Timeline.CurrentTime!.Value.As1();
        Frames(p, 250);
        Assert.True(p.DomDocument.Timeline.CurrentTime!.Value.As1() >= t0 + 200);
        Assert.Null(p.DomDocument.Timeline.Duration);
    }

    [Fact]
    public void Css_animations_and_transitions_are_listed_as_animation_objects_over_the_same_model()
    {
        using HeadlessPage p = Pages.Open("<style>@keyframes slide{from{opacity:0}to{opacity:1}}#a{animation:slide 1s linear infinite}#b{opacity:1;transition:opacity 1s linear}#b.x{opacity:0}</style><div id=a>a</div><div id=b>b</div>");
        Frames(p, 16);
        Animation css = Assert.Single(El(p, "a").GetAnimations());
        CSSAnimation ca = Assert.IsType<CSSAnimation>(css);
        Assert.Equal("slide", ca.AnimationName);
        El(p, "b").ClassName = "x";
        Frames(p, 16);
        Frames(p, 16);
        CSSTransition ct = Assert.IsType<CSSTransition>(Assert.Single(El(p, "b").GetAnimations()));
        Assert.Equal("opacity", ct.TransitionProperty);
        Assert.Equal(2, p.DomDocument.GetAnimations().Count);
        // CSS animations come before script animations in composite order (§5.4.1), transitions before both.
        Animation s = El(p, "a").Animate(Fade(), 100);
        Assert.Same(s, El(p, "a").GetAnimations()[^1]);
        Frames(p, 16);
    }

    [Fact]
    public void Commit_styles_writes_the_current_value_into_inline_style()
    {
        using HeadlessPage p = Pages.Open(Page);
        Element a = El(p, "a");
        Animation anim = a.Animate(Fade(), 100);
        Frames(p, 16);
        anim.Pause();
        Frames(p, 16);
        anim.CurrentTime = 50.0;
        anim.CommitStyles();
        Assert.Equal("0.5", ((Html.HTMLElement)a).Style.GetPropertyValue("opacity"));
    }

    [Fact]
    public void Commit_styles_on_a_pseudo_element_target_is_a_NoModificationAllowedError()
    {
        using HeadlessPage p = Pages.Open("<style>#a::before{content:'x'}</style><div id=a></div>");
        Animation anim = El(p, "a").Animate(Fade(), new KeyframeAnimationOptions { Duration = 100.0, PseudoElement = "::before" });
        Assert.Equal("NoModificationAllowedError", Assert.Throws<DomException>(anim.CommitStyles).Name);
    }

    [Fact]
    public void A_pseudo_element_animation_is_found_by_the_pseudo_element_option_only()
    {
        using HeadlessPage p = Pages.Open("<style>#a::before{content:'x';display:block}</style><div id=a></div>");
        Element a = El(p, "a");
        Animation anim = a.Animate(Fade(), new KeyframeAnimationOptions { Duration = 100.0, PseudoElement = ":before" });
        Assert.Equal("::before", ((KeyframeEffect)anim.Effect!).PseudoElement);
        Assert.Empty(a.GetAnimations(null));
        Assert.Same(anim, Assert.Single(a.GetAnimations(new GetAnimationsOptions { PseudoElement = "::before" })));
        Assert.Single(p.DomDocument.GetAnimations());
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => a.Animate(Fade(), new KeyframeAnimationOptions { PseudoElement = "nonsense" })).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => a.Animate(Fade(), new KeyframeAnimationOptions { PseudoElement = "::marker" })).Name);
    }

    [Fact]
    public void The_effect_and_the_timeline_of_a_running_animation_can_be_replaced()
    {
        using HeadlessPage p = Pages.Open(Page);
        Element a = El(p, "a"), b = El(p, "b");
        Animation anim = a.Animate(Fade(), 100);
        Frames(p, 16);
        var other = new KeyframeEffect(b, new Dictionary<string, object?> { ["opacity"] = new List<object?> { "1", "0" } }, 200.0);
        var first = (KeyframeEffect)anim.Effect!;
        anim.Effect = other;
        Assert.Same(other, anim.Effect);
        Assert.Equal(200.0, other.GetTiming().Duration.As1());
        Assert.Empty(a.GetAnimations(null));
        Assert.Same(anim, Assert.Single(b.GetAnimations(null)));
        Assert.Same(a, first.Target);
        Assert.Equal(100.0, first.GetTiming().Duration.As1());
        first.Target = b; // a detached effect keeps its own target
        Assert.Same(anim, Assert.Single(b.GetAnimations(null)));
        anim.Effect = null;
        Assert.Null(anim.Effect);
        Assert.Empty(b.GetAnimations(null));
    }

    [Fact]
    public void Setting_effect_target_moves_the_animation()
    {
        using HeadlessPage p = Pages.Open(Page);
        Element a = El(p, "a"), b = El(p, "b");
        Animation anim = a.Animate(Fade(), 100);
        ((KeyframeEffect)anim.Effect!).Target = b;
        Assert.Empty(a.GetAnimations(null));
        Assert.Single(b.GetAnimations(null));
    }

    [Fact]
    public void getTiming_has_no_playbackRate_member()
    {
        using HeadlessPage p = Pages.Open(Page);
        Animation anim = El(p, "a").Animate(Fade(), 100);
        Assert.DoesNotContain("PlaybackRate", typeof(EffectTiming).GetProperties().Select(x => x.Name));
        Assert.NotNull(anim.Effect!.GetTiming());
    }
}
