using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Scoped custom element registries (HTML 4.13.4), <c>ElementInternals.shadowRoot</c> and <c>adoptedCallback</c> across documents, from script.</summary>
public sealed class ScopedRegistryTests : System.IDisposable
{
    private System.IDisposable[] _scopes = [];

    // Platform constructors (new CustomElementRegistry()) read the ambient context; a real page's tasks set it, a bare world sets it here
    // and the test class gives it back so no other test on the thread sees it.
    private ScriptWorld World(string html)
    {
        var world = new ScriptWorld(html);
        _scopes = [world.Context.MakeCurrent(), world.Context.Dom!.MakeCurrent()];
        return world;
    }

    public void Dispose()
    {
        for (int i = _scopes.Length - 1; i >= 0; i--)
        {
            _scopes[i].Dispose();
        }
    }

    [Fact]
    public void A_scoped_registry_upgrades_elements_of_its_shadow_root_only()
    {
        var w = World("<div id=h></div><x-s id=g></x-s>");
        Assert.Equal("true|true|false|true|false", w.Eval("""
            const reg = new CustomElementRegistry();
            class S extends HTMLElement { constructor() { super(); log('ctor'); } }
            reg.define('x-s', S);
            const root = byId('h').attachShadow({ mode: 'open', customElementRegistry: reg });
            root.innerHTML = '<x-s id=in></x-s>';
            const inner = root.getElementById('in');
            [root.customElementRegistry === reg, inner instanceof S, byId('g') instanceof S,
             inner.customElementRegistry === reg, reg === customElements].join('|')
            """));
        Assert.Equal(["ctor"], w.Log);
    }

    [Fact]
    public void The_document_and_its_elements_report_the_global_registry_and_a_scoped_one_applies_through_options()
    {
        var w = World("<div id=r></div>");
        Assert.Equal("true|true|true|true|true|true", w.Eval("""
            const reg = new CustomElementRegistry();
            class T extends HTMLElement {}
            reg.define('x-t', T);
            const plain = document.createElement('x-t');
            const scoped = document.createElement('x-t', { customElementRegistry: reg });
            // An element with no registry takes the import's registry (DOM clone a node, fallback registry).
            const tpl = document.createElement('template');
            tpl.innerHTML = '<x-t></x-t>';
            const imported = document.importNode(tpl.content.firstChild, { customElementRegistry: reg });
            [document.customElementRegistry === customElements, plain.customElementRegistry === customElements,
             !(plain instanceof T), scoped instanceof T, scoped.customElementRegistry === reg, imported instanceof T].join('|')
            """));
    }

    [Fact]
    public void Initialize_gives_a_registry_to_a_subtree_and_upgrades_it()
    {
        var w = World("<div id=r></div>");
        Assert.Equal("false|true|true", w.Eval("""
            const reg = new CustomElementRegistry();
            class U extends HTMLElement { constructor() { super(); log('u'); } }
            reg.define('x-u', U);
            // The customelementregistry attribute makes the parser give the elements a null registry.
            const outer = document.createElement('div');
            outer.innerHTML = '<div customelementregistry><x-u></x-u></div>';
            const host = outer.firstChild;
            const child = host.firstChild;
            const before = child instanceof U;
            reg.initialize(host);
            [before, child instanceof U, child.customElementRegistry === reg].join('|')
            """));
    }

    [Fact]
    public void Scoped_when_defined_resolves_for_its_own_definitions()
    {
        var w = World("<div id=r></div>");
        w.RunOnLoop("""
            const reg = new CustomElementRegistry();
            reg.whenDefined('x-w').then(c => log('scoped', c === W));
            customElements.whenDefined('x-w').then(() => log('global'));
            class W extends HTMLElement {}
            reg.define('x-w', W);
            """);
        Assert.Equal(["scoped true"], w.Log);
    }

    [Fact]
    public void A_scoped_registry_refuses_customized_built_ins()
    {
        var w = World("<div></div>");
        Assert.Equal("NotSupportedError", w.Eval("""
            const reg = new CustomElementRegistry();
            try { reg.define('x-b', class extends HTMLElement {}, { extends: 'div' }); 'none' } catch (e) { e.name }
            """));
    }

    [Fact]
    public void Element_internals_expose_a_closed_shadow_root_to_the_element_only()
    {
        var w = World("<div id=r></div>");
        Assert.Equal("true|true|true", w.Eval("""
            class I extends HTMLElement {
              constructor() { super(); this.i = this.attachInternals(); this.attachShadow({ mode: 'closed' }); }
            }
            customElements.define('x-i', I);
            const e = createElement('x-i');
            [e.shadowRoot === null, e.i.shadowRoot !== null, e.i.shadowRoot instanceof ShadowRoot].join('|')
            """));
    }

    [Fact]
    public void Documents_made_without_a_browsing_context_have_a_null_registry()
    {
        var w = World("<div></div>");
        Assert.Equal("true|true|true|true|true", w.Eval("""
            const made = document.implementation.createHTMLDocument('t');
            const parsed = new DOMParser().parseFromString('<x-a id=a></x-a>', 'text/html');
            const xml = document.implementation.createDocument(null, 'r', null);
            [document.customElementRegistry === customElements, made.customElementRegistry === null,
             parsed.customElementRegistry === null, parsed.getElementById('a').customElementRegistry === null,
             xml.customElementRegistry === null].join('|')
            """));
    }

    [Fact]
    public void Elements_of_a_document_without_a_registry_are_not_upgraded_by_the_global_one()
    {
        var w = World("<div></div>");
        Assert.Equal("false", w.Eval("""
            class N extends HTMLElement {}
            customElements.define('x-n', N);
            const parsed = new DOMParser().parseFromString('<x-n id=a></x-n>', 'text/html');
            String(parsed.getElementById('a') instanceof N)
            """));
    }

    [Fact]
    public void Adopting_a_custom_element_into_another_document_runs_adoptedCallback_with_both_documents()
    {
        var w = World("<div id=r></div>");
        w.RunOnLoop("""
            class A extends HTMLElement {
              adoptedCallback(oldDoc, newDoc) { log('adopted', oldDoc === document, newDoc === other); }
            }
            customElements.define('x-a', A);
            const other = document.implementation.createHTMLDocument('t');
            const e = createElement('x-a');
            const back = other.adoptNode(e);
            log([back === e, e.ownerDocument === other].join('|'));
            """);
        Assert.Empty(w.Dom.Reported);
        Assert.Equal(["adopted true true", "true|true"], w.Log);
    }
}

/// <summary>DOM <c>createDocument</c> adopts the doctype it is given and keeps its object.</summary>
public sealed class CreateDocumentDoctypeTests
{
    [Fact]
    public void The_doctype_object_moves_into_the_new_document()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("true|true|true", w.Eval("""
            const dt = document.implementation.createDocumentType('foo', 'a', 'b');
            const d = document.implementation.createDocument(null, null, dt);
            [d.doctype === dt, dt.ownerDocument === d, d.childNodes.length === 1].join('|')
            """));
    }
}
