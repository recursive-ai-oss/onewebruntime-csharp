using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// getComputedStyle reads the styles of a layout that keeps them, and answers as it does with styles of its own.
public sealed class StyleLayoutTests
{
    private const string Html = """
        <!doctype html><style id=s>:root{--x:root} p{color:red} p::before{content:'it\'s "b"';color:lime} #n{display:none;color:blue}
        #k:checked{color:blue}</style><p id=p>x</p><div id=n><span id=c>y</span></div><div id=h></div><input id=k type=checkbox>
        <table><tr id=r hidden><td>x</td></tr></table><a id=a href=x>l</a>
        """;

    private const string Reads = """
        const out = [], s = document.getElementById('s'), p = document.getElementById('p'), k = document.getElementById('k');
        const read = (e, name, pseudo) => out.push(getComputedStyle(e, pseudo).getPropertyValue(name));
        document.body.offsetWidth;
        read(p, 'color'); read(p, '--x'); read(p, 'content', '::before'); read(p, 'color', '::before');
        read(document.getElementById('n'), 'display'); read(document.getElementById('c'), 'color');
        read(document.getElementById('r'), 'display'); read(document.getElementById('r'), 'visibility');
        p.setAttribute('style', 'color: blue; --x: own'); read(p, 'color'); read(p, '--x');
        p.removeAttribute('style'); s.textContent += 'p { color: green }'; read(p, 'color');
        const added = document.head.appendChild(document.createElement('style')); added.textContent = 'p { color: black }'; read(p, 'color');
        added.sheet.insertRule('p { color: white }', 1); read(p, 'color');
        const adopted = new CSSStyleSheet(); adopted.replaceSync('p { color: yellow }'); document.adoptedStyleSheets = [adopted]; read(p, 'color');
        const root = document.getElementById('h').attachShadow({ mode: 'open' });
        root.innerHTML = '<style>span { color: teal }</style><span>z</span>'; read(root.querySelector('span'), 'color');
        const gone = document.createElement('p'); read(gone, 'color');
        document.body.appendChild(gone); read(gone, 'color'); gone.remove(); read(gone, 'color');
        k.checked = true; read(k, 'color');
        CSS.registerProperty({ name: '--len', syntax: '<length>', inherits: false, initialValue: '7px' }); read(p, '--len');
        p.style.setProperty('--len', 'red'); read(p, '--len');
        out.join('|')
        """;

    private const string Expected = "rgb(255, 0, 0)|root|\"it's \\\"b\\\"\"|rgb(0, 255, 0)|none|rgb(0, 0, 255)|none|visible|rgb(0, 0, 255)|own"
        + "|rgb(0, 128, 0)|rgb(0, 0, 0)|rgb(255, 255, 255)|rgb(255, 255, 0)|rgb(0, 128, 128)||rgb(255, 255, 0)||rgb(0, 0, 255)|7px|7px";

    private static (Env Env, OneRenderLayoutFactory? Factory) Open(string html, bool withLayout)
    {
        OneRenderLayoutFactory? factory = withLayout ? new OneRenderLayoutFactory { Fonts = OneRender.Image.FontProviders.CreateDefault() } : null;
        var env = new Env(MutableDocument.Parse(html), layout: factory);
        env.Page.Dom!.MakeCurrent();
        return (env, factory);
    }

    private static string Run(Env env, string script) => env.Page.Engine.Evaluate(script).AsString;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Script_sees_the_same_styles_whoever_computes_them(bool withLayout)
    {
        (Env env, _) = Open(Html, withLayout);
        Assert.Equal(Expected, Run(env, Reads));
        // With a page the document never styles itself.
        Assert.Equal(withLayout, env.Page.Dom!.Styles.OwnStylePasses == 0);
    }

    [Fact]
    public void Reading_styles_after_an_edit_does_not_lay_the_page_out()
    {
        (Env env, OneRenderLayoutFactory? factory) = Open(Html, withLayout: true);
        Run(env, "document.body.offsetWidth; ''");
        Assert.Equal("rgb(0, 0, 255)|block", Run(env, """
            const p = document.getElementById('p'); p.style.color = 'blue';
            getComputedStyle(p).color + '|' + getComputedStyle(p).display
            """));
        Assert.True(factory!.Current!.Page.HasPendingChanges);
    }

    [Fact]
    public void Values_that_need_no_box_do_not_lay_the_page_out()
    {
        (Env env, OneRenderLayoutFactory? factory) = Open("""
            <!doctype html><style>p{font:10px/1.5 serif;padding:2px;margin:3px;transition:color 1s} #n{display:none;width:50%;top:auto}
            span{width:90%}</style><p id=p>x <span id=s>s</span></p><div id=n></div>
            """, withLayout: true);
        Run(env, "document.body.offsetWidth; ''");
        Assert.Equal("50%|auto|auto|90%|15px|0px|none|block", Run(env, """
            const p = document.getElementById('p'), n = document.getElementById('n'), s = document.getElementById('s');
            p.title = 'edited';
            const read = (e, name) => getComputedStyle(e).getPropertyValue(name);
            [read(n, 'width'), read(n, 'top'), read(p, 'top'), read(s, 'width'),
             read(p, 'line-height'), read(p, 'min-width'), read(p, 'transform'), read(p, 'display')].join('|')
            """));
        Assert.True(factory!.Current!.Page.HasPendingChanges);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Margins_and_paddings_are_the_used_ones_where_the_element_has_a_box(bool edited)
    {
        // A menu script measures its entries with these. A computed length in pixels is not always the used one.
        (Env env, _) = Open("""
            <!doctype html><style>:root{--a:.75rem;--b:.25rem} a{display:inline-flex;padding-block:calc(var(--a) + var(--b));
            margin-top:calc(var(--a) + var(--b))}</style><a id=a href=x>x</a>
            """, withLayout: true);
        if (edited)
        {
            Run(env, "document.body.offsetWidth; document.getElementById('a').title = 't'; ''");
        }

        Assert.Equal("16px|16px|16px", Run(env, """
            const s = getComputedStyle(document.getElementById('a'));
            [s.paddingTop, s.paddingBottom, s.marginTop].join('|')
            """));
    }

    [Fact]
    public void Sizes_of_elements_without_a_box_absolutize_math_functions()
    {
        (Env env, _) = Open("""
            <!doctype html><style>:root{--a:.75rem;--b:.25rem} #n{display:none} #n, span{width:calc(var(--a) + var(--b));
            padding-top:calc(.75em + .25em);margin-left:calc(var(--a) + var(--b))}</style><div id=n></div><span id=s>x</span>
            """, withLayout: true);
        Assert.Equal("16px|16px|16px|16px|16px|16px", Run(env, """
            ['n', 's'].flatMap(id => { const s = getComputedStyle(document.getElementById(id)); return [s.width, s.paddingTop, s.marginLeft] }).join('|')
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Values_the_cascade_does_not_have_come_from_the_renderer(bool withBox)
    {
        (Env env, _) = Open($$"""
            <!doctype html><style>#w{display:{{(withBox ? "block" : "none")}}} #m{min-height:calc(.75rem + .25rem);min-width:2lh;line-height:10px}</style>
            <div id=w><img id=i width=24 height=18><div id=m></div></div><audio id=a></audio>
            """, withLayout: true);
        // The renderer gives no minimum size for an element in a hidden tree.
        Assert.Equal(withBox ? "24px|18px|16px|20px|none" : "24px|18px|none", Run(env, """
            const read = (id, name) => getComputedStyle(document.getElementById(id)).getPropertyValue(name);
            const min = document.getElementById('w').offsetWidth ? [read('m', 'min-height'), read('m', 'min-width')] : [];
            [read('i', 'width'), read('i', 'height'), ...min, read('a', 'display')].join('|')
            """));
    }

    // CSS Values 4 §6: font-relative lengths are absolute in the computed value, also inside math functions.
    [Theory]
    [InlineData("block", false)]
    [InlineData("block", true)]
    [InlineData("inline-flex", false)]
    [InlineData("inline", false)]
    [InlineData("none", false)]
    [InlineData("none", true)]
    public void Math_functions_of_font_relative_lengths_are_read_in_pixels(string display, bool edited)
    {
        (Env env, _) = Open($$"""
            <!doctype html><style>:root{--a:.75rem;--b:.25rem} #e{display:{{display}};font-size:20px;
            margin:calc(var(--a) + var(--b)) calc(.5em + .25em) max(.75rem, .25rem) clamp(.5rem, 1rem, 2rem);
            padding:calc(.5em + .25rem) calc(1rem + 4px) calc(1em * 2) calc(2rem - .5em);
            width:calc(var(--a) + var(--b));height:calc(2em + 1rem)}</style><div id=e>x</div>
            """, withLayout: true);
        if (edited)
        {
            Run(env, "document.body.offsetWidth; document.getElementById('e').title = 't'; ''");
        }

        // Width and height do not apply to an inline box, whose computed value is then the resolved one.
        Assert.Equal("16px|15px|12px|16px|14px|20px|40px|22px|16px|56px", Run(env, """
            const s = getComputedStyle(document.getElementById('e'));
            ['Top', 'Right', 'Bottom', 'Left'].map(x => s['margin' + x]).concat(['Top', 'Right', 'Bottom', 'Left'].map(x => s['padding' + x]))
              .concat([s.width, s.height]).join('|')
            """));
    }

    // Values observed in Chrome.
    [Theory]
    [InlineData("<!doctype html>", "content-box")]
    [InlineData("", "border-box")]
    public void Form_fields_report_their_box_sizing_and_line_height(string doctype, string boxSizing)
    {
        (Env env, _) = Open(doctype + """
            <style>body{line-height:24px} input,textarea{font:inherit} #c{box-sizing:content-box}</style>
            <input id=t><textarea id=a></textarea><input id=c><input id=s type=submit>
            """, withLayout: true);
        Assert.Equal($"{boxSizing}|{boxSizing}|content-box|24px|normal", Run(env, """
            const read = (id, name) => getComputedStyle(document.getElementById(id)).getPropertyValue(name);
            [read('t', 'box-sizing'), read('a', 'box-sizing'), read('c', 'box-sizing'), read('t', 'line-height'), read('s', 'line-height')].join('|')
            """));
    }

    [Fact]
    public void Animations_and_transitions_give_their_current_values()
    {
        (Env env, _) = Open("""
            <!doctype html><style>#t{opacity:0;color:black;transition:opacity 10s, color 10s} @keyframes a{from{width:10px}to{width:20px}}
            #w{animation:a 10s paused}</style><div id=t><span id=i>x</span></div><div id=m></div>
            """, withLayout: true);
        Assert.Equal("0|rgb(0, 0, 0)", Run(env, "const t = document.getElementById('t'); getComputedStyle(t).opacity + '|' + getComputedStyle(t).color"));
        // Read straight after the change: the transition starts from the old values, and a child inherits them.
        Assert.Equal("0|rgb(0, 0, 0)", Run(env, """
            t.style.opacity = 1; t.style.color = 'red';
            getComputedStyle(t).opacity + '|' + getComputedStyle(document.getElementById('i')).color
            """));
        Assert.Equal("0.5", Run(env, """
            const m = document.getElementById('m'); m.animate([{ opacity: 0.5 }, { opacity: 0.5 }], { duration: 1, fill: 'both' });
            getComputedStyle(m).opacity
            """));
        // Animated after a read of it, with no change to any style.
        Assert.Equal("1|0.5", Run(env, """
            const l = document.body.appendChild(document.createElement('p')); const before = getComputedStyle(l).opacity;
            l.animate([{ opacity: 0.5 }, { opacity: 0.5 }], { duration: 1, fill: 'both' });
            before + '|' + getComputedStyle(l).opacity
            """));
        Assert.Equal("10px", Run(env, """
            const w = document.body.appendChild(document.createElement('div')); w.id = 'w'; getComputedStyle(w).width
            """));
    }

    [Fact]
    public void Focus_and_an_animated_variable_show_in_computed_styles()
    {
        (Env env, _) = Open("""
            <!doctype html><style>#t:focus{color:lime} @keyframes k{from{--v:lime}to{--v:lime}} #a{animation:k 10s paused;color:var(--v, red)}</style>
            <div id=t tabindex=0>f</div><div id=a>a</div>
            """, withLayout: true);
        Assert.Equal("rgb(0, 255, 0)|rgb(0, 255, 0)", Run(env, """
            document.body.offsetWidth;
            const t = document.getElementById('t');
            getComputedStyle(t).color;
            t.focus();
            getComputedStyle(t).color + '|' + getComputedStyle(document.getElementById('a')).color
            """));
    }

    [Fact]
    public void A_visited_link_reads_as_unvisited()
    {
        (Env env, OneRenderLayoutFactory? factory) = Open(
            "<!doctype html><style>a:link{color:red} a:visited{color:lime} a:visited span{color:blue}</style><a id=a href=x><span id=s>l</span></a>", withLayout: true);
        Run(env, "document.body.offsetWidth; ''");
        factory!.Current!.Page.SetVisitedLinks(_ => true);
        Assert.Equal("rgb(255, 0, 0)|rgb(255, 0, 0)", Run(env, """
            const a = document.getElementById('a');
            getComputedStyle(a).color + '|' + getComputedStyle(document.getElementById('s')).color
            """));
    }

    [Fact]
    public void Computed_typed_values_keep_numbers_that_are_out_of_range_until_computed()
    {
        (Env env, _) = Open("<!doctype html><p id=p>x</p>", withLayout: true);
        Assert.Equal("1|3|1", Run(env, """
            const p = document.getElementById('p'), out = [];
            for (const n of [-3.14, 3.14, 0]) {
              p.attributeStyleMap.set('column-count', CSS.number(n));
              getComputedStyle(p).color;
              out.push(String(p.computedStyleMap().get('column-count')));
            }
            out.join('|')
            """));
    }
}
