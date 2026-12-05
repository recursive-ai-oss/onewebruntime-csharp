using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// The same objects from script: identity, promises, events and the shapes of dictionaries, through the generated bindings of the realm's global.
public sealed class ScriptAnimationTests
{
    private static string Run(string body, double ms = 400)
    {
        using HeadlessPage p = Pages.Open("<div id=a style='width:10px;height:10px'></div><script>" + body + "</script>");
        p.AdvanceTime(ms);
        p.RenderingUpdate();
        p.RunUntilIdle(2000);
        return string.Join("|", p.Console.Select(m => m.Text)) + (p.UncaughtErrors.Count > 0 ? "|ERR:" + string.Join(";", p.UncaughtErrors.Select(e => e.Message)) : "");
    }

    [Fact]
    public void Animate_returns_one_wrapper_with_the_spec_state_machine_and_promises()
    {
        string log = Run(@"
const el = document.getElementById('a');
const a = el.animate([{opacity: 0}, {opacity: 1}], {duration: 100, fill: 'forwards', id: 'x'});
console.log(a instanceof Animation, a === el.getAnimations()[0], a.id, a.playState, a.pending, a.effect instanceof KeyframeEffect, a.timeline === document.timeline);
a.ready.then(r => console.log('ready', r === a, a.pending));
a.finished.then(r => console.log('finished', r === a, a.playState, a.currentTime));
a.onfinish = e => console.log('onfinish', e.type, e.currentTime, e instanceof AnimationPlaybackEvent, e.target === a);
const t = a.effect.getComputedTiming();
console.log(t.endTime, t.duration, t.fill, a.effect.getTiming().duration, a.effect.target === el);");
        Assert.Equal("true true x running true true true|100 100 forwards 100 true|ready true false|", log[..log.IndexOf("ready true false|", System.StringComparison.Ordinal)] + "ready true false|");
        Assert.Contains("finished true finished 100", log);
        Assert.Contains("onfinish finish 100 true true", log);
    }

    [Fact]
    public void Cancel_rejects_with_an_AbortError_and_a_dictionary_comes_back_as_an_object()
    {
        string log = Run(@"
const a = document.getElementById('a').animate({opacity: ['0', '1']}, 1000);
a.finished.catch(e => console.log('rejected', e.name, e instanceof DOMException));
a.oncancel = e => console.log('cancel', a.playState, e.currentTime);
a.cancel();
const k = new KeyframeEffect(null, {opacity: ['0', '1'], offset: [0, 0.5]}).getKeyframes();
console.log(k.length, k[1].offset, k[1].computedOffset, k[1].opacity, JSON.stringify(Object.keys(k[0])));
try { document.getElementById('a').animate([{opacity:'0', offset: 2}], 100); } catch (e) { console.log(e.name); }", 100);
        Assert.Equal("2 0.5 0.5 1 [\"offset\",\"computedOffset\",\"easing\",\"composite\",\"opacity\"]|TypeError|rejected AbortError true|cancel idle null", log);
    }

    [Fact]
    public void Document_fonts_is_a_FontFaceSet_whose_ready_resolves()
    {
        string log = Run(@"
console.log(document.fonts instanceof FontFaceSet, document.fonts === document.fonts, document.fonts.status, document.fonts.size);
document.fonts.ready.then(s => console.log('ready', s === document.fonts), e => console.log('ready failed', e));
document.fonts.check('12px serif');
try { document.fonts.check('nonsense'); } catch (e) { console.log(e.name); }
const f = new FontFace('X', 'url(x.ttf)');
console.log(f.status, f.family, f.weight);", 50);
        Assert.Equal("true true loaded 0|SyntaxError|unloaded X normal|ready true", log);
    }

    [Fact]
    public void Promise_attributes_are_the_same_object_until_replaced_nullable_members_are_null_and_stretch_aliases_width()
    {
        string log = Run(@"
const a = document.getElementById('a').animate({opacity: ['0', '1']}, 1000);
console.log(a.ready === a.ready, a.finished === a.finished, document.fonts.ready === document.fonts.ready);
const t = new KeyframeEffect(null, {opacity: ['0', '1']}, 100).getComputedTiming();
console.log(t.localTime === null, t.progress === null, t.currentIteration === null, 'localTime' in t);
const f = new FontFace('X', 'url(x.ttf)', {stretch: 'condensed'});
console.log(f.width, f.stretch);
f.stretch = 'expanded';
console.log(f.width);", 50);
        Assert.Equal("true true true|true true true true|condensed condensed|expanded", log);
    }

    private static string RunIn(string html, string body, double ms = 100)
    {
        using HeadlessPage p = Pages.Open(html + "<script>" + body + "</script>");
        p.AdvanceTime(ms);
        p.RenderingUpdate();
        p.RunUntilIdle(2000);
        return string.Join("|", p.Console.Select(m => m.Text)) + (p.UncaughtErrors.Count > 0 ? "|ERR:" + string.Join(";", p.UncaughtErrors.Select(e => e.Message)) : "");
    }

    [Fact]
    public void Computed_style_shows_animated_values_and_getTiming_omits_playbackRate()
    {
        string log = RunIn("<style>#a{width:10px;height:10px;opacity:1}</style><div id=a></div>", @"
const el = document.getElementById('a');
const a = el.animate([{opacity: 0}, {opacity: 1}], {duration: 100, fill: 'both'});
a.pause();
a.currentTime = 25;
console.log(getComputedStyle(el).getPropertyValue('opacity'), 'playbackRate' in a.effect.getTiming(), Object.keys(a.effect.getTiming()).join());
a.currentTime = 50;
a.commitStyles();
console.log(el.style.opacity);
a.cancel();
console.log(getComputedStyle(el).getPropertyValue('opacity'));", 0);
        Assert.Equal("0.25 false delay,direction,duration,easing,endDelay,fill,iterationStart,iterations|0.5|0.5", log);
    }

    [Fact]
    public void Effect_and_timeline_replacement_and_pseudo_element_targets_from_script()
    {
        string log = RunIn("<style>#a::before{content:'x';display:block}</style><div id=a></div><div id=b></div>", @"
const a = document.getElementById('a'), b = document.getElementById('b');
const anim = a.animate({opacity: ['0', '1']}, {duration: 100, pseudoElement: '::before'});
console.log(anim.effect.pseudoElement, anim.effect.target === a, a.getAnimations().length, a.getAnimations({pseudoElement: '::before'}).length, document.getAnimations().length);
const e = new KeyframeEffect(b, {opacity: ['1', '0']}, 50);
anim.effect = e;
console.log(anim.effect === e, anim.effect.pseudoElement, b.getAnimations()[0] === anim, a.getAnimations({pseudoElement: '::before'}).length);
const tl = new DocumentTimeline({originTime: 10});
anim.timeline = tl;
console.log(anim.timeline === tl);
try { new KeyframeEffect(a, [], {pseudoElement: 'x'}); } catch (err) { console.log(err.name); }", 0);
        Assert.Equal("::before true 0 1 1|true null true 0|true|SyntaxError", log);
    }

    [Fact]
    public void FontFace_descriptors_of_a_css_face_are_the_text_the_rule_wrote()
    {
        string log = RunIn("<style>@font-face{font-family:T;src:url(t.ttf);font-weight:bold;font-stretch:condensed;ascent-override:90%;font-feature-settings:'liga' 0}</style>", @"
const f = [...document.fonts][0];
console.log(f.family, f.weight, f.stretch, f.width, f.ascentOverride, f.featureSettings, f.display);", 0);
        Assert.Equal("T bold condensed condensed 90% 'liga' 0 auto", log);
    }

    [Fact]
    public void An_animation_on_a_pseudo_element_finishes_on_the_clock()
    {
        // A component that runs several animations at once awaits all of their finished promises: one that never settles stalls it.
        using HeadlessPage p = Pages.Open("<style>#a{position:relative;height:100px}#a::before{content:'';position:absolute;inset:0}</style><div id=a></div><script>" + @"
const a = document.getElementById('a');
const plain = a.animate({opacity: ['0', '1']}, {duration: 50});
const pseudo = a.animate([{opacity: 0}, {opacity: 1}], {duration: 50, easing: 'linear', pseudoElement: '::before'});
const grow = a.animate([{height: '35%'}, {height: '100%'}], {duration: 500, easing: 'cubic-bezier(.3,0,0,1)', pseudoElement: '::before'});
plain.finished.then(() => console.log('plain finished'));
pseudo.finished.then(() => console.log('pseudo finished', pseudo.playState));
grow.finished.then(() => console.log('grow finished'));" + "</script>");
        p.AdvanceTime(400);
        p.RenderingUpdate();
        p.RunUntilIdle(2000);
        Assert.Equal("plain finished|pseudo finished finished|grow finished", string.Join("|", p.Console.Select(m => m.Text)));
    }

    [Fact]
    public void Pseudo_element_animations_in_a_modal_dialog_of_a_shadow_tree_settle_their_finished_promises()
    {
        using HeadlessPage p = Pages.Open("<div id=h></div><script>" + @"
const root = document.getElementById('h').attachShadow({mode: 'open'});
root.innerHTML = '<style>dialog{display:none}dialog[open]{display:flex;flex-direction:column}.c{position:relative;display:flex;flex-grow:1;overflow:hidden}.c::before{content:"";position:absolute;inset:0;background:#ccc}</style><dialog><div class=c><p>x</p></div></dialog>';
const d = root.querySelector('dialog'), c = root.querySelector('.c');
d.showModal();
const anims = [
  c.animate([{opacity: 0}, {opacity: 1}], {duration: 50, easing: 'linear', pseudoElement: '::before'}),
  c.animate([{height: '35%'}, {height: '100%'}], {duration: 500, easing: 'cubic-bezier(.3,0,0,1)', pseudoElement: '::before'}),
  d.animate([{opacity: 0}, {opacity: 1}], {duration: 500, easing: 'linear'}),
];
Promise.all(anims.map(a => a.finished.catch(() => {}))).then(() => console.log('all finished', anims.map(a => a.playState).join()));" + "</script>");
        // A window draws another frame only while the renderer says an animation is running (IsAnimating), 16 ms apart, then waits for input.
        p.RenderingUpdate();
        for (int i = 0; i < 200 && p.View.IsAnimating; i++)
        {
            p.AdvanceTime(16);
            p.RenderingUpdate();
        }
        p.RunUntilIdle(0);
        Assert.Equal("all finished finished,finished,finished", string.Join("|", p.Console.Select(m => m.Text)));
    }

    [Fact(Skip = "Repro for the renderer: an animation on a ::before box loses its target and never finishes once the document changes after it started (OneRender animation keys).")]
    public void A_pseudo_element_animation_survives_document_changes_and_settles()
    {
        using HeadlessPage p = Pages.Open("<style>#a{position:relative}#a::before{content:'';position:absolute;inset:0}</style><div id=a>x</div><script>" + @"
const a = document.getElementById('a');
const endless = a.animate([{opacity: 0.5}, {opacity: 1}], {duration: 700, iterations: Infinity});
const pseudo = a.animate([{opacity: 0}, {opacity: 1}], {duration: 300, pseudoElement: '::before'});
pseudo.finished.then(() => console.log('pseudo finished'));
setTimeout(() => { for (let i = 0; i < 8; i++) { const d = document.createElement('div'); document.body.append(d); d.animate([{opacity: 0}, {opacity: 1}], {duration: 100}); } }, 20);
setTimeout(() => console.log('state', pseudo.playState, pseudo.effect.target === a, pseudo.effect.pseudoElement), 100);" + "</script>");
        for (int i = 0; i < 60; i++)
        {
            p.AdvanceTime(16);
            p.RenderingUpdate();
            p.RunUntilIdle(0);
        }
        Assert.Equal("state running true ::before|pseudo finished", string.Join("|", p.Console.Select(m => m.Text)));
    }
}
