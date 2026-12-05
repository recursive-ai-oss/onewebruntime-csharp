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
}
