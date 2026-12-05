using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Shadow DOM through script: parts, reference targets, ElementInternals, events after dispatch, hit testing against a shadow root, and
// declarative shadow roots that meet an imperative root. Each page logs with console.log.
public sealed class ShadowDomScriptTests
{
    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    private static string Run(string body)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body>" + body);
        page.RunUntilIdle();
        return Log(page);
    }

    [Fact]
    public void Element_part_is_a_live_token_list_over_the_part_attribute()
    {
        string log = Run("""
            <div id=a part="x y"></div>
            <script>
            const a = document.getElementById('a');
            console.log(a.part === a.part, a.part.length, a.part.contains('y'));
            a.part.add('z'); console.log(a.getAttribute('part'));
            a.part = 'q'; console.log(a.getAttribute('part'), a.part.value);
            </script>
            """);
        Assert.Equal("true 2 true|x y z|q q", log);
    }

    [Fact]
    public void Reference_target_is_read_and_written_through_the_root_the_init_and_the_template_attribute()
    {
        string log = Run("""
            <div id=h><template shadowrootmode=open shadowrootreferencetarget="t"></template></div>
            <script>
            const root = h.shadowRoot;
            console.log(root.referenceTarget);
            root.referenceTarget = null; console.log(root.referenceTarget);
            const d = document.createElement('div');
            console.log(d.attachShadow({mode: 'open', referenceTarget: 42}).referenceTarget);
            const t = document.createElement('template');
            console.log(t.shadowRootReferenceTarget);
            t.shadowRootReferenceTarget = 'x'; console.log(t.getAttribute('shadowrootreferencetarget'));
            t.shadowRootReferenceTarget = null; console.log(t.hasAttribute('shadowrootreferencetarget'));
            t.shadowRootAdoptedStyleSheets = 'a b'; console.log(t.getAttribute('shadowrootadoptedstylesheets'), JSON.stringify(document.createElement('template').shadowRootAdoptedStyleSheets));
            </script>
            """);
        Assert.Equal("t|null|42|null|x|false|a b \"\"", log);
    }

    [Fact]
    public void ElementInternals_shadowRoot_returns_the_declarative_root_of_an_upgraded_host()
    {
        string log = Run("""
            <custom-element id=ce><template shadowrootmode=open></template></custom-element>
            <script>
            let ei;
            customElements.define('custom-element', class extends HTMLElement { constructor() { super(); ei = this.attachInternals(); } });
            console.log(!!ei.shadowRoot, ei.shadowRoot === ce.shadowRoot);
            </script>
            """);
        Assert.Equal("true true", log);
    }

    [Fact]
    public void A_form_attribute_names_a_form_only_while_the_control_is_connected()
    {
        string log = Run("""
            <div id=tc><form id=f>f</form><input id=i form=f></div>
            <script>
            const h = document.createElement('div'); const sr = h.attachShadow({mode: 'open'}); sr.innerHTML = tc.innerHTML;
            const i = sr.getElementById('i');
            console.log(i.form === null);
            tc.appendChild(h); console.log(i.form === sr.getElementById('f'));
            h.remove(); console.log(i.form === null);
            </script>
            """);
        Assert.Equal("true|true|true", log);
    }

    [Fact]
    public void RelatedTarget_is_cleared_after_dispatch_out_of_a_shadow_tree()
    {
        string log = Run("""
            <script>
            const host = document.createElement('div'); const sr = host.attachShadow({mode: 'open'});
            const inner = document.createElement('div'); sr.append(inner); document.body.append(host);
            const outside = document.createElement('div'); document.body.append(outside);
            const e = new MouseEvent('test', {bubbles: true, composed: true, relatedTarget: inner});
            console.log(e.relatedTarget === inner);
            outside.dispatchEvent(e);
            console.log(e.relatedTarget === host);
            const e2 = new MouseEvent('test', {bubbles: true, composed: false, relatedTarget: outside});
            inner.dispatchEvent(e2);
            console.log(e2.relatedTarget, e2.target);
            </script>
            """);
        Assert.Equal("true|true|null null", log);
    }

    [Fact]
    public void A_shadow_root_answers_elementFromPoint_retargeted_against_itself()
    {
        string log = Run("""
            <style>x-h { display: block; width: 100px; height: 100px }</style>
            <x-h id=h></x-h>
            <script>
            const sr = h.attachShadow({mode: 'closed'}); sr.innerHTML = '<span>text</span>';
            console.log(document.elementFromPoint(20, 20) === h, sr.elementFromPoint(20, 20) === sr.querySelector('span'));
            console.log(sr.elementsFromPoint(20, 20).length > 0);
            </script>
            """);
        Assert.Equal("true true|true", log);
    }

    [Fact]
    public void Range_insertNode_accepts_a_shadow_root_as_a_fragment()
    {
        string log = Run("""
            <script>
            const range = document.createRange(); const c = document.createElement('div');
            range.setStart(c, 0); range.setEnd(c, 0);
            const sr = document.createElement('span').attachShadow({mode: 'open'});
            const h1 = sr.appendChild(document.createElement('h1'));
            range.insertNode(sr);
            console.log(c.firstChild === h1);
            </script>
            """);
        Assert.Equal("true", log);
    }

    [Fact]
    public void A_style_sheet_in_a_shadow_tree_has_no_title()
    {
        string log = Run("""
            <div id=host></div>
            <script>
            host.attachShadow({mode: 'open'}).innerHTML = '<style title="Foo">p{}</style>';
            console.log(host.shadowRoot.styleSheets[0].title);
            </script>
            """);
        Assert.Equal("null", log);
    }

    [Fact]
    public void Computed_style_of_first_line_and_first_letter_in_light_dom()
    {
        string log = Run("""
            <style>#a::first-line{color:rgb(1,2,3)} #a::first-letter{color:rgb(1,2,4)}</style>
            <div id=a>first line<br>second</div>
            <script>
            console.log(getComputedStyle(a, '::first-line').color, getComputedStyle(a, '::first-letter').color);
            </script>
            """);
        Assert.Equal("rgb(1, 2, 3) rgb(1, 2, 4)", log);
    }

    [Fact]
    public void A_custom_element_with_shadow_disabled_keeps_a_declarative_template()
    {
        string log = Run("""
            <script>
            class D extends HTMLElement { static get disabledFeatures() { return ['shadow']; } }
            customElements.define('shadow-disabled', D);
            </script>
            <shadow-disabled><template shadowrootmode=open><span id=inside></span></template></shadow-disabled>
            <script>
            const e = document.querySelector('shadow-disabled');
            console.log(e instanceof D, !!e.querySelector('template'), !e.shadowRoot);
            </script>
            """);
        Assert.Equal("true true true", log);
    }

    [Fact]
    public void Document_parseHTMLUnsafe_keeps_declarative_shadow_roots()
    {
        string log = Run("""
            <script>
            const d = Document.parseHTMLUnsafe('<div id=h><template shadowrootmode=open><b>x</b></template></div>');
            const h = d.getElementById('h');
            console.log(!!h.shadowRoot, h.shadowRoot.firstChild.localName, d.defaultView);
            </script>
            """);
        Assert.Equal("true b null", log);
    }

    [Fact]
    public void Focus_on_a_host_that_delegates_focus_moves_focus_to_its_delegate()
    {
        string log = Run("""
            <div id=h></div>
            <script>
            const sr = h.attachShadow({mode: 'open', delegatesFocus: true});
            sr.innerHTML = '<span>a</span><input id=i>';
            h.focus();
            console.log(sr.activeElement === sr.getElementById('i'), document.activeElement === h);
            </script>
            """);
        Assert.Equal("true true", log);
    }
}
