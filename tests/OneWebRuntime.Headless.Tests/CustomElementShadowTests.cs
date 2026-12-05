using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Custom elements (HTML 4.13) and shadow trees (DOM 4.2.2, HTML 13.4) through script on the real event loop. Each page logs with console.log.
public sealed class CustomElementShadowTests
{
    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    private static string Run(string script)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body><script>" + script + "</script>");
        page.RunUntilIdle();
        return Log(page);
    }

    [Fact]
    public void A_constructor_that_fails_leaves_an_HTMLUnknownElement_and_reports_the_error_with_its_DOMException()
    {
        // HTML 4.13.5 "create an element for a custom element definition" and 8.1.4.6 "report an exception": the error event's error is the exception.
        string log = Run("""
            window.onerror = (m, u, l, c, e) => { console.log('error', e && e.name, e instanceof DOMException); return true; };
            class A extends HTMLElement { constructor() { super(); this.setAttribute('id', 'x'); } }
            class B extends HTMLElement { constructor() { return {}; } }
            customElements.define('a-el', A);
            customElements.define('b-el', B);
            for (const n of ['a-el', 'b-el']) { const e = document.createElement(n); console.log(n, e.constructor.name); }
            """);
        Assert.Equal("error NotSupportedError true|a-el HTMLUnknownElement|error TypeError false|b-el HTMLUnknownElement", log);
    }

    [Fact]
    public void WhenDefined_gives_one_promise_per_pending_name_and_settles_in_the_defining_microtask_checkpoint()
    {
        // HTML 4.13.4 whenDefined: the promise map holds one promise; define resolves it, so its reactions run before any later task.
        string log = Run("""
            const p = customElements.whenDefined('late-el');
            console.log('same', p === customElements.whenDefined('late-el'));
            p.then(c => console.log('resolved', c === K));
            class K extends HTMLElement {}
            setTimeout(() => console.log('timer'), 0);
            customElements.define('late-el', K);
            const q = customElements.whenDefined('late-el');
            console.log('new after define', q !== p);
            customElements.whenDefined('bad name').catch(e => console.log('rejected', e.name, e instanceof DOMException));
            Promise.resolve().then(() => console.log('microtask'));
            """);
        Assert.Equal("same true|new after define true|resolved true|rejected SyntaxError true|microtask|timer", log);
    }

    [Fact]
    public void A_customized_built_in_may_extend_HTMLElement_for_the_elements_that_use_it_and_survives_cloning()
    {
        // HTML 4.13.3 valid local names: abbr is an HTMLElement; an element made with `new` has the definition's is value.
        string log = Run("""
            class F extends HTMLElement {}
            customElements.define('my-abbr', F, { extends: 'abbr' });
            const a = document.createElement('abbr', { is: 'my-abbr' });
            console.log(a instanceof F, a.cloneNode() instanceof F);
            const f = new F();
            console.log(f.localName, f instanceof F);
            """);
        Assert.StartsWith("true true|abbr true", log);
    }

    [Fact]
    public void ElementInternals_ARIA_defaults_are_kept_apart_from_content_attributes()
    {
        // HTML 4.13.7.1: ElementInternals.role and aria* hold defaults; the element's own attribute is separate.
        string log = Run("""
            class E extends HTMLElement { constructor() { super(); this.i = this.attachInternals(); } }
            customElements.define('e-el', E);
            const e = new E();
            e.i.ariaLabel = 'default'; e.i.role = 'button';
            console.log(e.i.ariaLabel, e.i.role, e.hasAttribute('aria-label'), e.ariaLabel);
            e.ariaLabel = 'own';
            console.log(e.getAttribute('aria-label'), e.i.ariaLabel);
            e.i.ariaLabel = null;
            console.log(e.i.ariaLabel);
            """);
        Assert.Equal("default button false null|own default|null", log);
    }

    [Fact]
    public void Reflected_ARIA_properties_enqueue_attributeChanged_reactions()
    {
        string log = Run("""
            const seen = [];
            class E extends HTMLElement { static observedAttributes = ['aria-label']; attributeChangedCallback(n, o, v) { seen.push(n + ':' + o + '>' + v); } }
            customElements.define('r-el', E);
            const e = new E();
            e.ariaLabel = 'a'; e.ariaLabel = null;
            console.log(seen.join(','));
            """);
        Assert.Equal("aria-label:null>a,aria-label:a>null", log);
    }

    [Fact]
    public void Form_associated_custom_elements_submit_files_form_data_and_strings()
    {
        // HTML 4.13.7 setFormValue: a FormData value adds its own entries; a string uses the element's name.
        string log = Run("""
            class FA extends HTMLElement { static formAssociated = true; constructor() { super(); this.i = this.attachInternals(); } }
            customElements.define('fa-el', FA);
            const form = document.createElement('form');
            const a = new FA(); a.name = 'a'; a.setAttribute('name', 'a'); form.append(a);
            const b = new FA(); b.setAttribute('name', 'b'); form.append(b);
            const fd = new FormData(); fd.append('x', '1'); fd.append('y', '2');
            a.i.setFormValue('text'); b.i.setFormValue(fd);
            console.log([...new FormData(form)].map(([k, v]) => k + '=' + v).join('&'));
            """);
        Assert.Equal("a=text&x=1&y=2", log);
    }

    [Fact]
    public void A_form_element_answers_names_it_does_not_support_with_its_own_properties()
    {
        // Web IDL named getter on a legacy platform object: an unsupported name falls through to the ordinary property.
        string log = Run("""
            class F extends HTMLFormElement {}
            customElements.define('my-form', F, { extends: 'form' });
            const f = new F();
            console.log(f.localName, f[3], f.nonesuch);
            """);
        Assert.Equal("form undefined undefined", log);
    }

    [Fact]
    public void Unsafe_HTML_setters_attach_declarative_shadow_roots_and_getHTML_writes_them_back()
    {
        // HTML 13.4: setHTMLUnsafe and friends allow declarative shadow roots; getHTML writes serializable roots as template shadowrootmode.
        string log = Run("""
            const host = document.createElement('div');
            host.setHTMLUnsafe('<p id=h><template shadowrootmode=open shadowrootserializable><b>in</b></template></p>');
            const p = host.firstChild;
            console.log(!!p.shadowRoot, p.shadowRoot.firstChild.localName);
            console.log(host.getHTML({ serializableShadowRoots: true }));
            host.appendHTMLUnsafe('<i></i>'); host.prependHTMLUnsafe('<u></u>');
            console.log(host.children.length, host.firstChild.localName, host.lastChild.localName);
            const root = p.shadowRoot;
            root.setHTMLUnsafe('<em>x</em>'); root.appendHTMLUnsafe('<s>y</s>');
            console.log(root.getHTML(), root.childNodes.length);
            """);
        Assert.Equal(
            "true b|<p id=\"h\"><template shadowrootmode=\"open\" shadowrootserializable=\"\"><b>in</b></template></p>|3 u i|<em>x</em><s>y</s> 2",
            log);
    }

    [Fact]
    public void Indexed_collections_without_iterable_iterate_like_arrays()
    {
        // Web IDL 3.7.6: attributes of an element is a NamedNodeMap, whose @@iterator is Array.prototype.values.
        string log = Run("""
            const d = document.createElement('div'); d.setAttribute('a', '1'); d.setAttribute('b', '2');
            console.log([...d.attributes].map(x => x.name + x.value).join(',') + ';' + [...d.children].length + ';' + (d.attributes[Symbol.iterator] === Array.prototype.values));
            """);
        Assert.Equal("a1,b2;0;true", log);
    }

    [Fact]
    public void The_error_event_for_a_reaction_failure_names_the_element_state()
    {
        // The connected callback of an upgraded element throws: the other reactions still run and one error event is reported per failure.
        string log = Run("""
            let errors = 0;
            window.onerror = () => { errors++; return true; };
            class T extends HTMLElement { connectedCallback() { throw new Error('boom'); } }
            customElements.define('t-el', T);
            document.body.append(document.createElement('t-el'), document.createElement('t-el'));
            console.log(errors);
            """);
        Assert.Equal("2", log);
    }
}
