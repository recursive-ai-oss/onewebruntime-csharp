using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// A script realm with the pieces the generated bindings will supply, written by hand and kept to what custom elements need: the
/// <c>HTMLElement</c> and <c>HTMLButtonElement</c> constructors (the HTMLConstructor steps), <c>customElements</c> and a few DOM helpers
/// that run in the <c>[CEReactions]</c> bracket.
/// </summary>
internal sealed class ScriptWorld
{
    public ScriptWorld(string html)
    {
        Dom = new TestDom(html);
        Engine = new ScriptEngine();
        Realm = new WebRealm(Engine.MainRealm, Exposure.Window, new WebHost());
        Realm.Install(Group());
    }

    public TestDom Dom { get; }

    public ScriptEngine Engine { get; }

    public WebRealm Realm { get; }

    public List<string> Log { get; } = [];

    public string Eval(string source) => Engine.ToDisplayString(Engine.Evaluate(source));

    private JsRealm Js => Realm.Js;

    private void SetPrototype(JsObject target, JsObject prototype)
    {
        var objectCtor = Js.Get(Js.Global, "Object").AsObject!;
        Js.Call(Js.Get(objectCtor, "setPrototypeOf"), JsValue.Undefined, JsValue.FromObject(target), JsValue.FromObject(prototype));
    }

    private HTMLElement ElementArg(ReadOnlySpan<JsValue> args, int i) => Realm.Unwrap<HTMLElement>(args[i], "test", "element");

    private void Global(string name, int length, HostFunction function) =>
        Js.DefineData(Js.Global, name, JsValue.FromObject(Js.NewFunction(name, length, function)), JsAttributes.Method);

    private BindingGroup Group()
    {
        IReadOnlyCollection<string>? buttonNames = ["button"];
        JsObject htmlCtor = null!;
        JsObject htmlProto = null!;
        var html = new InterfaceBinding(typeof(HTMLElement), "HTMLElement", null, Exposure.Window, (realm, parentPrototype) =>
        {
            var js = realm.Js;
            htmlCtor = js.NewConstructor("HTMLElement", 0, (_, newTarget) => Construct(realm, newTarget, htmlCtor, null, htmlProto), out htmlProto, parentPrototype);
            js.DefineData(js.Global, "HTMLElement", JsValue.FromObject(htmlCtor), JsAttributes.Method);
            return htmlProto;
        });

        JsObject buttonCtor = null!;
        JsObject buttonProto = null!;
        var button = new InterfaceBinding(typeof(HTMLButtonElement), "HTMLButtonElement", html, Exposure.Window, (realm, parentPrototype) =>
        {
            var js = realm.Js;
            buttonCtor = js.NewConstructor("HTMLButtonElement", 0, (_, newTarget) => Construct(realm, newTarget, buttonCtor, buttonNames, buttonProto), out buttonProto, parentPrototype);
            js.DefineData(js.Global, "HTMLButtonElement", JsValue.FromObject(buttonCtor), JsAttributes.Method);
            return buttonProto;
        });

        return new BindingGroup("TestHtml", [html, button], installGlobals: realm => InstallGlobals());
    }

    // HTML 3.2.8.1: the interface constructor asks the registry for the element, then gives it newTarget's prototype.
    private JsValue Construct(WebRealm realm, JsObject newTarget, JsObject active, IReadOnlyCollection<string>? names, JsObject fallback)
    {
        var element = Dom.Host.ConstructForScript(realm, newTarget, active, names);
        var wrapper = realm.Wrap(element);
        SetPrototype(wrapper.AsObject!, JsRealm.PrototypeFor(newTarget, fallback));
        return wrapper;
    }

    private void InstallGlobals()
    {
        var registry = Js.NewObject();
        Js.DefineData(registry, "define", JsValue.FromObject(Js.NewFunction("define", 2, (_, args) =>
        {
            string name = Js.ToDisplayString(args[0]);
            var ctor = args[1];
            string? extends = args.Length > 2 && args[2].AsObject is { } options && Js.Get(options, "extends") is { IsUndefined: false } e ? Js.ToDisplayString(e) : null;
            try
            {
                Dom.Reactions(() => Dom.Host.DefineFromScript(Realm, name, ctor, extends));
            }
            catch (WebDomException ex)
            {
                throw Js.NewException("Error", ex.Name + ": " + ex.Message);
            }

            return JsValue.Undefined;
        })), JsAttributes.Method);
        Js.DefineData(registry, "get", JsValue.FromObject(Js.NewFunction("get", 1, (_, args) => Dom.Host.GetForScript(Js.ToDisplayString(args[0])))), JsAttributes.Method);
        Js.DefineData(registry, "upgrade", JsValue.FromObject(Js.NewFunction("upgrade", 1, (_, args) =>
        {
            Dom.Registry.Upgrade(ElementArg(args, 0));
            return JsValue.Undefined;
        })), JsAttributes.Method);
        Js.DefineData(Js.Global, "customElements", JsValue.FromObject(registry), JsAttributes.Method);

        Global("log", 1, (_, args) =>
        {
            var parts = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                parts.Add(args[i].IsString ? args[i].AsString : Js.ToDisplayString(args[i]));
            }

            Log.Add(string.Join(' ', parts));
            return JsValue.Undefined;
        });
        Global("byId", 1, (_, args) => Realm.Wrap(Dom.GetElement(Dom.Find(Js.ToDisplayString(args[0])))));
        Global("createElement", 2, (_, args) =>
        {
            MutableNode made = default;
            string tag = Js.ToDisplayString(args[0]);
            string? isValue = args.Length > 1 && !args[1].IsUndefined ? Js.ToDisplayString(args[1]) : null;
            Dom.Reactions(() => made = Dom.Document.CreateElement(tag, ElementNamespace.Html, isValue));
            return Realm.Wrap(Dom.GetElement(made));
        });
        Global("append", 2, (_, args) =>
        {
            var parent = TestDom.NodeOf(ElementArg(args, 0));
            var child = TestDom.NodeOf(ElementArg(args, 1));
            Dom.Reactions(() => parent.AppendChild(child));
            return JsValue.Undefined;
        });
        Global("remove", 1, (_, args) =>
        {
            var node = TestDom.NodeOf(ElementArg(args, 0));
            Dom.Reactions(() => node.Remove());
            return JsValue.Undefined;
        });
        Global("setAttr", 3, (_, args) =>
        {
            var node = TestDom.NodeOf(ElementArg(args, 0));
            string attribute = Js.ToDisplayString(args[1]), value = Js.ToDisplayString(args[2]);
            Dom.Reactions(() => node.SetAttribute(attribute, value));
            return JsValue.Undefined;
        });
        Global("setHtml", 2, (_, args) =>
        {
            var node = TestDom.NodeOf(ElementArg(args, 0));
            string markup = Js.ToDisplayString(args[1]);
            Dom.Reactions(() => node.SetInnerHtml(markup));
            return JsValue.Undefined;
        });
    }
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
        Assert.Equal(["attr a null 1 null", "connected false", "disconnected"], w.Log);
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
        Assert.Equal(["ctor ?", "attr n 1", "connected", "ctor ?", "connected"], w.Log);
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
        Assert.Equal("Error: SyntaxError: true", w.Eval("""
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
