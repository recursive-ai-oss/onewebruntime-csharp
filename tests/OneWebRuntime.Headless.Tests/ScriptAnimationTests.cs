using System;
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

    [Fact]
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

    [Fact]
    public void A_pseudo_element_surface_is_painted_after_its_animations_end()
    {
        // The shape of Material's dialog container: a surface drawn by ::before, faded in and grown by two animations without fill.
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0'><style>#c{position:relative;width:100px;height:100px;overflow:hidden}#c::before{content:'';position:absolute;inset:0;background:#00ff00}</style><div id=c></div><script>" + @"
const c = document.getElementById('c');
Promise.all([
  c.animate([{opacity: 0}, {opacity: 1}], {duration: 50, easing: 'linear', pseudoElement: '::before'}),
  c.animate([{height: '35%'}, {height: '100%'}], {duration: 500, easing: 'linear', pseudoElement: '::before'}),
].map(a => a.finished)).then(() => console.log('done'));" + "</script>");
        for (int i = 0; i < 60; i++)
        {
            p.AdvanceTime(16);
            p.RenderingUpdate();
            p.RunUntilIdle(0);
        }
        Assert.Equal("done", string.Join("|", p.Console.Select(m => m.Text)));
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((90 * image.Width) + 50) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_modal_dialog_paints_above_a_positioned_sibling_with_a_z_index(bool inShadowRoot)
    {
        // Material's scrim is a fixed, z-index 1 sibling of the dialog; the dialog is in the top layer, so it covers the scrim.
        string markup = "<style>dialog{border:0;padding:0;margin:0;width:100px;height:100px;background:#00ff00;position:fixed;left:50px;top:50px}.scrim{position:fixed;inset:0;background:#000;z-index:1}dialog::backdrop{background:none}</style><div class=scrim></div><dialog id=d></dialog>";
        string setup = inShadowRoot
            ? "const h = document.getElementById('h').attachShadow({mode: 'open'}); h.innerHTML = '" + markup + "'; h.getElementById('d').showModal();"
            : "document.getElementById('d').showModal();";
        string body = inShadowRoot ? "<div id=h></div>" : markup;
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0'>" + body + "<script>" + setup + "</script>");
        p.RunUntilIdle(0);
        p.RenderingUpdate();
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((100 * image.Width) + 100) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Theory]
    [InlineData("<rect style='width:20px;height:20px;fill:#00ff00'/>", "css width and height on an svg rect")]
    [InlineData("<rect width='20' height='20' style='fill:#00ff00;transform:scaleY(-1) translate(0px,-20px)'/>", "css transform on an svg rect")]
    [InlineData("<rect style='width:10px;height:20px;fill:#00ff00;transform:translate(5px,0px) rotate(0deg)'/>", "css geometry with a transform")]
    public void An_svg_rect_is_painted_by_its_css_geometry_and_transform(string rect, string what)
    {
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0'><svg width=40 height=40 viewBox='0 0 40 40' style='display:block'>" + rect + "</svg>");
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((10 * image.Width) + 10) * 4;
        Assert.True(image.Pixels[o + 1] == 255 && image.Pixels[o] == 0, what);
    }

    [Fact]
    public void A_transform_scale_given_as_a_percentage_scales_the_box()
    {
        // CSS Transforms 2: scaleX(50%) is scaleX(0.5); Material's linear progress bar is drawn this way.
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0'><div style='width:100px;height:20px;background:#00ff00;transform:scaleX(50%);transform-origin:0 0'></div>");
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int left = ((10 * image.Width) + 25) * 4, right = ((10 * image.Width) + 75) * 4;
        // Half the width is the box (green, no red), the rest is the white page (red 255); with the transform ignored the box would reach x=100.
        Assert.Equal(0, image.Pixels[left]);
        Assert.Equal(255, image.Pixels[left + 1]);
        Assert.Equal(255, image.Pixels[right]);
    }

    [Theory]
    [InlineData("scaleX(50%)", "none")]
    [InlineData("scaleX(0.5)", "none")]
    [InlineData("scaleX(50%)", "scaleX(100%)")]
    [InlineData("scaleX(0.5)", "none", "none")]
    public void A_transform_set_by_script_after_the_first_frame_with_a_transition_ends_at_the_new_value(string to, string from, string transition = "transform 250ms linear")
    {
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0'><div id=b style='width:100px;height:20px;background:#00ff00;transform-origin:0 0;transition:" + transition + ";transform:" + from + "'></div><script>requestAnimationFrame(() => requestAnimationFrame(() => { document.getElementById('b').style.transform = '" + to + "'; }));</script>");
        for (int i = 0; i < 40; i++)
        {
            p.AdvanceTime(16);
            p.RenderingUpdate();
        }
        OneRender.Image.RgbaImage image = p.Capture();
        int right = ((10 * image.Width) + 75) * 4;
        Assert.NotEqual(0, image.Pixels[right]);
    }

    [Fact]
    public void Animation_frame_callbacks_run_once_per_frame_while_a_css_animation_runs()
    {
        // The animation asks for frames besides the callbacks: both are served by the one update of each frame.
        using HeadlessPage p = Pages.Open("<!doctype html><style>@keyframes k { to { opacity: 0 } } div { animation: k 1s infinite }</style><div>x</div><script>let n = 0; const times = new Set(); (function frame(t) { n++; times.add(t); requestAnimationFrame(frame); })(0);</script>");
        p.RunUntilIdle(2000);
        int calls = int.Parse(p.Script.Realm.Js.Evaluate("String(n)", "t.js").ToString()!, System.Globalization.CultureInfo.InvariantCulture);
        int frames = int.Parse(p.Script.Realm.Js.Evaluate("String(times.size)", "t.js").ToString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(frames, 100, 125);
        Assert.Equal(frames, calls);
    }

    [Theory]
    [InlineData("transform", "scaleX(0.5)")]
    [InlineData("width", "50px")]
    public void A_style_property_set_by_script_after_the_first_frame_changes_the_capture(string property, string value)
    {
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0'><div id=b style='width:100px;height:20px;background:#00ff00;transform-origin:0 0'></div><script>requestAnimationFrame(() => requestAnimationFrame(() => { document.getElementById('b').style." + property + " = '" + value + "'; console.log(Math.round(document.getElementById('b').getBoundingClientRect().width) + ',' + Math.round(document.getElementById('b').getBoundingClientRect().left)); }));</script>");
        for (int i = 0; i < 10; i++)
        {
            p.AdvanceTime(16);
            p.RenderingUpdate();
        }
        OneRender.Image.RgbaImage image = p.Capture();
        int right = ((10 * image.Width) + 75) * 4;
        Assert.True(image.Pixels[right + 1] != 255 || image.Pixels[right] != 0, string.Join("|", p.Console.Select(m => m.Text)));
    }

    [Theory]
    [InlineData("position:relative;z-index:1", false)]
    [InlineData("position:relative;z-index:1", true)]
    public void A_negative_z_index_child_paints_above_the_background_of_its_z_indexed_parent_stacking_context(string parentStyle, bool inShadowRoot)
    {
        // Material's tab indicator: absolutely positioned, z-index -1, in a tab that has position relative and z-index 1, on a page with a background.
        string inner = "<div style='" + parentStyle + ";width:60px;height:40px;display:inline-flex'><div style='position:absolute;z-index:-1;left:0;right:0;bottom:0;height:10px;background:#00ff00'></div></div>";
        string body = inShadowRoot ? "<div id=h></div><script>document.getElementById('h').attachShadow({mode: 'open'}).innerHTML = \"" + inner.Replace("\"", "'") + "\";</script>" : inner;
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0;background:#ffffff'>" + body);
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((35 * image.Width) + 30) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Theory]
    [InlineData("translateX(-30px) scaleX(0.5)", "none")]
    [InlineData("none", "translateX(0px)")]
    public void A_transform_animation_to_none_leaves_the_element_painted_in_place(string from, string to)
    {
        // Material's tab indicator slides from the previous tab with a transform animation that ends at none (no fill).
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0;background:#ffffff'><div style='position:relative;width:60px;height:40px'><div id=i style='position:absolute;left:0;right:0;bottom:0;height:10px;background:#00ff00;transform-origin:bottom left'></div></div><script>" +
            "requestAnimationFrame(() => requestAnimationFrame(() => document.getElementById('i').animate([{transform: '" + from + "'}, {transform: '" + to + "'}], {duration: 250, easing: 'cubic-bezier(0.05, 0.7, 0.1, 1)'}).finished.then(() => console.log('finished'))));</script>");
        for (int i = 0; i < 60; i++)
        {
            p.AdvanceTime(16);
            p.RenderingUpdate();
            p.RunUntilIdle(0);
        }
        Assert.Equal("finished", string.Join("|", p.Console.Select(m => m.Text)));
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((35 * image.Width) + 50) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Theory]
    [InlineData("inset:auto 0 0 0;height:10px;opacity:1;transform-origin:bottom left")]
    [InlineData("inset:auto 0 0 0;height:10px;border-radius:3px 3px 0 0;box-sizing:border-box")]
    [InlineData("left:0;right:0;bottom:0;height:10px;border-radius:3px 3px 0px 0px")]
    [InlineData("inset:auto 0 0 0;height:10px")]
    public void A_bottom_aligned_indicator_with_a_negative_z_index_is_painted(string style)
    {
        string inner = "<div style='position:relative;z-index:1;width:60px;height:40px;display:inline-flex'><div style='position:relative;width:60px;height:40px'><div style='position:absolute;z-index:-1;background:#00ff00;" + style + "'></div></div></div>";
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0;background:#ffffff'>" + inner);
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((35 * image.Width) + 30) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Theory]
    [InlineData("overflow:auto;position:relative", true)]
    [InlineData("overflow:auto", true)]
    [InlineData("overflow:hidden;position:relative", true)]
    [InlineData("overflow:auto;position:relative", false)]
    public void A_negative_z_index_child_of_a_z_indexed_item_is_painted_inside_a_scrolling_container(string container, bool zIndexedItem)
    {
        // Material's tab bar: a scrolling flex container whose tab has position relative and z-index 1.
        string item = zIndexedItem ? "position:relative;z-index:1;" : "position:relative;";
        string inner = "<div style='display:flex;flex-direction:column;" + container + ";width:100px;height:40px'><div style='" + item + "display:inline-flex;width:60px;height:40px'><div style='position:absolute;z-index:-1;background:#00ff00;inset:auto 0 0 0;height:10px'></div></div></div>";
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0;background:#ffffff'>" + inner);
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((35 * image.Width) + 30) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Fact]
    public void The_indicator_of_a_tab_in_a_tab_bar_made_of_shadow_trees_is_painted()
    {
        // The structure and style of Material's tabs: a scrolling shadow host slotting tab hosts whose shadow holds an absolutely positioned indicator at z-index -1.
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0;background:#ffffff'><x-tabs><x-tab active></x-tab></x-tabs><script>" + @"
const tabs = document.querySelector('x-tabs'), tab = document.querySelector('x-tab');
tabs.attachShadow({mode: 'open'}).innerHTML = '<style>:host{box-sizing:border-box;display:flex;flex-direction:column;overflow:auto;scroll-behavior:smooth;scrollbar-width:none;position:relative;width:200px}:host::-webkit-scrollbar{display:none}.tabs{align-items:end;display:flex;height:100%;overflow:inherit;scroll-behavior:inherit;scrollbar-width:inherit;justify-content:space-between;width:100%}::slotted(*){flex:1}::slotted([active]){z-index:1}</style><div class=tabs><slot></slot></div>';
tab.attachShadow({mode: 'open'}).innerHTML = '<style>:host{display:inline-flex;align-items:center;justify-content:center;outline:none;padding:0 16px;position:relative;vertical-align:middle;user-select:none;z-index:0}.content{position:relative;box-sizing:border-box;display:inline-flex;flex-direction:row;align-items:center;justify-content:center;height:48px;gap:8px}.indicator{position:absolute;box-sizing:border-box;z-index:-1;transform-origin:bottom left;background:#00ff00;border-radius:3px 3px 0px 0px;height:10px;inset:auto 0 0 0;opacity:1}</style><div class=button><div class=content><span>Label</span><div class=indicator></div></div></div>';" + "</script>");
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int green = 0;
        for (int y = 30; y < 60; y++)
        {
            for (int x = 20; x < 120; x++)
            {
                int o = ((y * image.Width) + x) * 4;
                if (image.Pixels[o] == 0 && image.Pixels[o + 1] == 255 && image.Pixels[o + 2] == 0)
                {
                    green++;
                }
            }
        }
        Assert.True(green > 100, "green pixels: " + green);
    }

    [Theory]
    [InlineData("display:flex;flex-direction:column;overflow:auto;position:relative;width:200px", "display:flex;height:100%;overflow:inherit;width:100%;align-items:end")]
    [InlineData("display:flex;flex-direction:column;overflow:auto;width:200px", "display:flex;height:100%;overflow:inherit;width:100%")]
    [InlineData("display:flex;flex-direction:column;overflow:auto;width:200px", "display:flex;height:100%;width:100%")]
    [InlineData("display:flex;flex-direction:column;width:200px", "display:flex;height:100%;overflow:auto;width:100%")]
    public void A_z_indexed_item_in_nested_auto_height_scrolling_containers_paints_its_positioned_children(string outer, string inner)
    {
        // The shape of Material's tab bar: a scrolling host with no height of its own holding a scrolling row at height 100%.
        string html = "<div style='" + outer + "'><div style='" + inner + "'><div style='position:relative;z-index:0;display:inline-flex;width:60px;height:40px'><div style='position:absolute;inset:0;background:#00ff00'></div></div></div></div>";
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0;background:#ffffff'>" + html);
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((20 * image.Width) + 30) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Theory]
    [InlineData("position:relative;z-index:0")]
    [InlineData("position:relative")]
    public void A_fixed_child_of_an_item_in_a_scrolling_container_is_not_clipped_by_it(string item)
    {
        // CSS Positioned Layout: the containing block of a fixed box is the viewport, so overflow of ancestors (other than a transformed one) does not clip it.
        string html = "<div style='display:flex;flex-direction:column;overflow:auto;position:relative;width:200px;height:49px'><div style='display:flex;height:100%;overflow:inherit;width:100%'><div style='" + item + ";display:inline-flex;width:60px;height:40px'><div style='position:fixed;left:100px;top:100px;width:50px;height:50px;background:#00ff00'></div></div></div></div>";
        using HeadlessPage p = Pages.Open("<!doctype html><body style='margin:0;background:#ffffff'>" + html);
        p.RunUntilIdle(0);
        OneRender.Image.RgbaImage image = p.Capture();
        int o = ((120 * image.Width) + 120) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }
}
