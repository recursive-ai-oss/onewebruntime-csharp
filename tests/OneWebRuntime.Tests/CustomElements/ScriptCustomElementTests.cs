using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>What the script tests read from the document under test.</summary>
internal sealed class ScriptDom(MutableDocument document, List<Exception> reported)
{
    public MutableDocument Document { get; } = document;

    public List<Exception> Reported { get; } = reported;

    public MutableNode Find(string id) => Document.Root.GetElementById(id);
}

/// <summary>
/// A real script environment over a real document: the generated DOM and HTML bindings, the event loop and the custom element registry
/// of the page. The helpers the tests call (<c>byId</c>, <c>createElement</c>, <c>append</c>, <c>remove</c>, <c>setAttr</c>, <c>setHtml</c>) are
/// thin script wrappers over <c>document</c> and the elements.
/// </summary>
internal sealed class ScriptWorld
{
    public ScriptWorld(string html)
    {
        var document = MutableDocument.Parse(html);
        Sync = new ManualSynchronizationContext();
        var host = new WebHost { Console = new RecordingConsole(), SynchronizationContext = Sync };
        Context = new ScriptingContext(host, new Uri("https://example.test/"), document);
        // Platform constructors (new CustomElementRegistry()) read the ambient context; a real page's tasks set it, a bare world sets it here.
        _ = Context.MakeCurrent();
        var reported = new List<Exception>();
        Context.Loop.ExceptionObserver = r => reported.Add(r.Exception ?? new InvalidOperationException(r.Message));
        Dom = new ScriptDom(document, reported);
        Engine = Context.Engine;
        Realm = Context.Realm;
        var js = Realm.Js;
        js.DefineData(js.Global, "log", JsValue.FromObject(js.NewFunction("log", 1, (_, args) =>
        {
            var parts = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                parts.Add(args[i].IsString ? args[i].AsString : js.ToDisplayString(args[i]));
            }

            Log.Add(string.Join(' ', parts));
            return JsValue.Undefined;
        })), JsAttributes.Method);
        Engine.Evaluate("""
            globalThis.byId = id => document.getElementById(id);
            globalThis.createElement = (tag, is) => is === undefined ? document.createElement(tag) : document.createElement(tag, { is });
            globalThis.append = (parent, child) => { parent.appendChild(child); };
            globalThis.remove = node => { node.remove(); };
            globalThis.setAttr = (node, name, value) => { node.setAttribute(name, value); };
            globalThis.setHtml = (node, markup) => { node.innerHTML = markup; };
            """);
    }

    public ManualSynchronizationContext Sync { get; }

    public ScriptingContext Context { get; }

    public ScriptDom Dom { get; }

    public ScriptEngine Engine { get; }

    public WebRealm Realm { get; }

    public List<string> Log { get; } = [];

    /// <summary>Runs a classic script as a task of the page's event loop and then everything it queued (promise jobs, microtasks, reactions).</summary>
    public void RunOnLoop(string source)
    {
        Context.Loop.QueueTask(TaskSource.DomManipulation, () => Context.RunClassicScript(source, "test.js"));
        Sync.RunUntilEmpty();
    }

    public string Eval(string source) => Engine.ToDisplayString(Engine.Evaluate(source));
}

public sealed class ScriptCustomElementTests
{
    [Fact]
    public void A_script_class_is_created_from_createElement_with_its_lifecycle_in_order()
    {
        var w = new ScriptWorld("<div id=r></div>");
        Assert.Equal("true|true|true|X", w.Eval("""
            class X extends HTMLElement {
              static observedAttributes = ['a'];
              constructor() { super(); log('ctor', this.constructor.name); }
              connectedCallback() { log('connected', this === byId('r').lastChild); }
              disconnectedCallback() { log('disconnected'); }
              attributeChangedCallback(name, oldValue, newValue, ns) { log('attr', name, oldValue, newValue, ns); }
            }
            customElements.define('x-s', X);
            const e = createElement('x-s');
            [e instanceof X, e instanceof HTMLElement, customElements.get('x-s') === X, e.constructor.name].join('|')
            """));
        Assert.Equal(["ctor X"], w.Log);
        w.Log.Clear();
        w.Engine.Evaluate("setAttr(e, 'a', '1'); setAttr(e, 'b', '2'); append(byId('r'), e); remove(e);");
        Assert.Equal(["attr a null 1 null", "connected true", "disconnected"], w.Log);
    }

    [Fact]
    public void Existing_elements_are_upgraded_and_a_wrapper_made_earlier_gets_the_class_prototype()
    {
        var w = new ScriptWorld("<div id=r><x-u id=a n=1></x-u><x-u id=b></x-u></div>");
        Assert.Equal("false|true", w.Eval("""
            const early = byId('a');
            early.marker = 'kept';
            class U extends HTMLElement {
              static observedAttributes = ['n'];
              constructor() { super(); log('ctor', this.getAttribute?.('id') ?? '?'); }
              connectedCallback() { log('connected'); }
              attributeChangedCallback(n, o, v) { log('attr', n, v); }
            }
            const before = early instanceof U;
            customElements.define('x-u', U);
            [before, early instanceof U].join('|')
            """));
        Assert.Equal(["ctor a", "attr n 1", "connected", "ctor b", "connected"], w.Log);
        Assert.Equal("kept|true", w.Eval("[early.marker, byId('a') === early].join('|')"));
    }

    [Fact]
    public void Define_reads_the_class_in_the_specifications_order_and_rejects_bad_declarations()
    {
        var w = new ScriptWorld("<div></div>");
        w.Engine.Evaluate("""
            class G extends HTMLElement {
              get connectedCallback() { log('get connectedCallback'); return function () {}; }
              get disconnectedCallback() { log('get disconnectedCallback'); return undefined; }
              get adoptedCallback() { log('get adoptedCallback'); return undefined; }
              get attributeChangedCallback() { log('get attributeChangedCallback'); return function () {}; }
              static get observedAttributes() { log('get observedAttributes'); return ['x']; }
              static get disabledFeatures() { log('get disabledFeatures'); return []; }
              static get formAssociated() { log('get formAssociated'); return true; }
              get formAssociatedCallback() { log('get formAssociatedCallback'); return undefined; }
              get formResetCallback() { log('get formResetCallback'); return undefined; }
              get formDisabledCallback() { log('get formDisabledCallback'); return undefined; }
              get formStateRestoreCallback() { log('get formStateRestoreCallback'); return undefined; }
            }
            customElements.define('x-g', G);
            """);
        Assert.Equal(
            [
                "get connectedCallback", "get disconnectedCallback", "get adoptedCallback", "get attributeChangedCallback",
                "get observedAttributes", "get disabledFeatures", "get formAssociated",
                "get formAssociatedCallback", "get formResetCallback", "get formDisabledCallback", "get formStateRestoreCallback",
            ],
            w.Log);

        Assert.Equal("TypeError|undefined", w.Eval("""
            class B extends HTMLElement {}
            B.prototype.connectedCallback = 1;
            let kind;
            try { customElements.define('x-b', B); } catch (e) { kind = e.name; }
            [kind, String(customElements.get('x-b'))].join('|')
            """));
        Assert.Equal("SyntaxError: \"bad\" true", w.Eval("""
            try { customElements.define('bad', class extends HTMLElement {}); } catch (e) { e.name + ': ' + e.message.split(' ')[0] + ' ' + e.message.includes('bad') }
            """));
    }

    [Fact]
    public void Exceptions_from_reactions_are_reported_and_do_not_stop_the_others()
    {
        var w = new ScriptWorld("<div id=r></div>");
        w.Engine.Evaluate("""
            class T extends HTMLElement { connectedCallback() { log('first'); throw new Error('boom'); } }
            class T2 extends HTMLElement { connectedCallback() { log('second'); } }
            customElements.define('x-t1', T);
            customElements.define('x-t2', T2);
            const a = createElement('x-t1'), b = createElement('x-t2');
            setHtml(byId('r'), '<x-t1></x-t1><x-t2></x-t2>');
            """);
        Assert.Equal(["first", "second"], w.Log);
        Assert.IsType<JsException>(Assert.Single(w.Dom.Reported));
    }

    [Fact]
    public void A_constructor_that_constructs_again_during_an_upgrade_hits_the_already_constructed_marker()
    {
        var w = new ScriptWorld("<x-m id=a></x-m>");
        w.Engine.Evaluate("""
            class M extends HTMLElement { constructor() { super(); try { new M(); } catch (e) { log(e.name); throw e; } } }
            customElements.define('x-m', M);
            """);
        Assert.Equal(["TypeError"], w.Log);
        Assert.Equal(CustomElementState.Failed, w.Dom.Document.CustomElements.GetState(w.Dom.Find("a")));
        Assert.Single(w.Dom.Reported);
    }

    [Fact]
    public void Illegal_constructor_calls_are_type_errors()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("TypeError: Illegal constructor|TypeError: Illegal constructor", w.Eval("""
            class NotDefined extends HTMLElement {}
            const one = (() => { try { new HTMLElement(); } catch (e) { return e.name + ': ' + e.message; } })();
            const two = (() => { try { new NotDefined(); } catch (e) { return e.name + ': ' + e.message; } })();
            [one, two].join('|')
            """));
    }

    [Fact]
    public void Customized_built_ins_extend_their_interface_and_are_made_with_the_is_value()
    {
        var w = new ScriptWorld("<div id=r><button id=b is=fancy-b></button></div>");
        Assert.Equal("true|true|fancy-b", w.Eval("""
            class FB extends HTMLButtonElement { connectedCallback() { log('connected'); } }
            customElements.define('fancy-b', FB, { extends: 'button' });
            const made = createElement('button', 'fancy-b');
            [byId('b') instanceof FB, made instanceof FB, 'fancy-b'].join('|')
            """));
        Assert.Equal(["connected"], w.Log);
        // A class that extends the wrong interface cannot construct: the TypeError is reported and the element is created as a failed one.
        Assert.Equal("none", w.Eval("""
            class Wrong extends HTMLElement {}
            customElements.define('wrong-b', Wrong, { extends: 'button' });
            let kind = 'none';
            try { createElement('button', 'wrong-b'); } catch (e) { kind = e.name; }
            kind
            """));
        Assert.Single(w.Dom.Reported);
    }

    [Fact]
    public void Form_associated_script_classes_get_their_form_callbacks_with_arguments()
    {
        var w = new ScriptWorld("<form id=f></form><x-jf id=a form=f></x-jf>");
        w.Engine.Evaluate("""
            class F extends HTMLElement {
              static formAssociated = true;
              formAssociatedCallback(form) { log('formAssociated', form === null ? 'null' : 'form'); }
              formDisabledCallback(d) { log('formDisabled', d); }
            }
            customElements.define('x-jf', F);
            setAttr(byId('a'), 'disabled', '');
            """);
        Assert.Equal(["formAssociated form", "formDisabled true"], w.Log);
    }
}
