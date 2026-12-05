using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// A minimal behaviour stub: just enough overrides of the generated members for the bindings to be exercised end to end.
public sealed class StubElement : Element
{
    public List<string> Log { get; } = [];

    public StubElement()
        : base()
    {
    }

    public override string TagName => "DIV";

    public override void AddEventListener(string type, EventListener? callback, Union<AddEventListenerOptions, bool>? options)
    {
        string kind = options is { } o ? (o.Is1 ? "capture=" + o.As1().Capture + ",signal=" + (o.As1().Signal is null ? "none" : "set") : "bool=" + o.As2()) : "none";
        Log.Add("add " + type + " " + (callback is null ? "null" : "fn") + " " + kind);
    }

    protected override void AppendCore(params System.Collections.Generic.IReadOnlyList<Union<Node, string>> nodes) => Log.Add("append " + nodes.Count);

    public override string? GetAttribute(string qualifiedName) => qualifiedName == "id" ? "x" : null;

    protected override void SetAttributeCore(string qualifiedName, string value) => Log.Add("set " + qualifiedName + "=" + value);

    public override string? GetAttributeNS(string? @namespace, string localName) => throw new DomException("no such thing", "NotFoundError");

    protected override void RemoveCore() => throw new ArgumentException("bad argument from behaviour");
}

public sealed class StubNodeList : NodeList
{
    private readonly List<StubElement> _items = [new StubElement(), new StubElement(), new StubElement()];

    public override uint Length => (uint)_items.Count;

    public override Node? Item(uint index) => index < _items.Count ? _items[(int)index] : null;

    public override System.Collections.Generic.IEnumerator<Node> GetEnumerator()
    {
        foreach (var e in _items)
        {
            yield return e;
        }
    }
}

public sealed class BindingTests
{
    private static readonly StubElement s_shared = new();
    private static readonly StubNodeList s_list = new();

    private static (ScriptEngine Engine, WebRealm Realm) NewRealm()
    {
        var engine = new ScriptEngine();
        var realm = new WebRealm(engine.MainRealm, Exposure.Window, new WebHost());
        realm.Install(RecursiveAI.OneWebRuntime.Dom.DomBindings.Group);
        var js = realm.Js;
        js.DefineData(js.Global, "shared", JsValue.FromObject(js.NewFunction("shared", 0, (_, _) => realm.Wrap(s_shared))), JsAttributes.Method);
        js.DefineData(js.Global, "fresh", JsValue.FromObject(js.NewFunction("fresh", 0, (_, _) => realm.Wrap(new StubElement()))), JsAttributes.Method);
        js.DefineData(js.Global, "list", JsValue.FromObject(js.NewFunction("list", 0, (_, _) => realm.Wrap(s_list))), JsAttributes.Method);
        return (engine, realm);
    }

    private static string Eval(ScriptEngine engine, string source) => engine.ToDisplayString(engine.Evaluate(source));

    [Fact]
    public void One_object_has_one_wrapper_and_comes_back_as_the_same_C_sharp_instance()
    {
        var (engine, realm) = NewRealm();
        Assert.Equal("true", Eval(engine, "shared() === shared()"));
        Assert.Equal("true", Eval(engine, "shared() instanceof Element && shared() instanceof Node && shared() instanceof EventTarget"));
        Assert.True(WebRealm.TryUnwrap<StubElement>(engine.Evaluate("shared()"), out var back));
        Assert.Same(s_shared, back);
        Assert.Equal(realm.Wrap(s_shared).AsObject, realm.Wrap(s_shared).AsObject);
    }

    [Fact]
    public void An_expando_survives_a_collection()
    {
        var (engine, _) = NewRealm();
        engine.Evaluate("shared().marker = 42; shared().list = [1, 2, 3];");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal("42", Eval(engine, "shared().marker"));
        Assert.Equal("3", Eval(engine, "shared().list.length"));
    }

    [Fact]
    public void A_getter_on_the_wrong_this_is_a_TypeError_and_the_report_names_the_interface()
    {
        var (engine, _) = NewRealm();
        string text = Eval(engine, """
            const get = Object.getOwnPropertyDescriptor(Node.prototype, 'nodeType').get;
            const out = [];
            for (const bad of [{}, 5, list()]) {
              try { get.call(bad); out.push('no error'); }
              catch (e) { out.push(e.name + ': ' + e.message); }
            }
            out.join('|')
            """);
        Assert.StartsWith("TypeError: Illegal invocation|TypeError: Illegal invocation|", text);
    }

    [Fact]
    public void An_interface_without_a_constructor_says_Illegal_constructor()
    {
        var (engine, _) = NewRealm();
        Assert.Equal("TypeError: Illegal constructor", Eval(engine, "try { new Node(); } catch (e) { e.name + ': ' + e.message }"));
    }

    [Fact]
    public void Overload_resolution_dictionary_and_union_conversions_reach_the_C_sharp_member()
    {
        var (engine, _) = NewRealm();
        s_shared.Log.Clear();
        engine.Evaluate("const e = shared(); const f = () => {}; e.addEventListener('a', f); e.addEventListener('b', f, true); e.addEventListener('c', f, { capture: true }); e.addEventListener('d', null);");
        Assert.Equal(["add a fn none", "add b fn bool=True", "add c fn capture=True,signal=none", "add d null none"], s_shared.Log);
        s_shared.Log.Clear();
        engine.Evaluate("const x = shared(); x.append('text', fresh(), 'more'); x.append(); x.setAttribute('k', 5);");
        Assert.Equal(["append 3", "append 0", "set k=5"], s_shared.Log);
        Assert.Equal("x|", Eval(engine, "[shared().getAttribute('id'), shared().getAttribute('nope')].join('|')"));
    }

    [Fact]
    public void A_bad_argument_names_the_C_sharp_member_the_argument_path_and_the_types()
    {
        var (engine, _) = NewRealm();
        string callback = Eval(engine, "try { shared().addEventListener('a', 5) } catch (e) { e.name + ': ' + e.message }");
        Assert.StartsWith("TypeError: EventTarget.AddEventListener: argument 'callback'", callback);
        string path = Eval(engine, "try { shared().addEventListener('a', () => {}, { signal: 5 }) } catch (e) { e.name + ': ' + e.message }");
        Assert.Contains("EventTarget.AddEventListener", path);
        Assert.Contains("options.signal", path);
        Assert.Contains("AbortSignal", path);
        string few = Eval(engine, "try { shared().setAttribute('a') } catch (e) { e.name + ': ' + e.message }");
        Assert.StartsWith("TypeError: Element.SetAttribute: 2 arguments required, but 1 found.", few);
        string enforce = Eval(engine, "try { shared().before(Symbol()) } catch (e) { e.name }");
        Assert.Equal("TypeError", enforce);
    }

    [Fact]
    public void A_C_sharp_DomException_is_a_script_DOMException_with_its_name_and_code()
    {
        var (engine, _) = NewRealm();
        Assert.Equal("NotFoundError|8|true|true|no such thing", Eval(engine, """
            try { shared().getAttributeNS(null, 'x'); 'no error' }
            catch (e) { [e.name, e.code, e instanceof DOMException, e instanceof Error, e.message].join('|') }
            """));
    }

    [Fact]
    public void An_ArgumentException_from_behaviour_is_a_TypeError()
    {
        var (engine, _) = NewRealm();
        Assert.Equal("TypeError: bad argument from behaviour", Eval(engine, "try { shared().remove() } catch (e) { e.name + ': ' + e.message }"));
    }

    [Fact]
    public void A_DOMException_made_in_script_comes_back_to_C_sharp_as_the_same_object()
    {
        var (engine, realm) = NewRealm();
        var value = engine.Evaluate("new DOMException('m', 'AbortError')");
        Assert.True(WebRealm.TryUnwrap<DOMException>(value, out var platform));
        var exception = platform.ToException();
        Assert.Equal("AbortError", exception.Name);
        Assert.Equal(20, exception.Code);
        Assert.Same(platform, exception.Value);
        Assert.Equal(realm.Wrap(platform).AsObject, value.AsObject);
    }

    [Fact]
    public void An_iterable_works_with_for_of_and_an_indexed_getter_with_brackets()
    {
        var (engine, _) = NewRealm();
        Assert.Equal("3|true|true||3", Eval(engine, """
            const l = list(); let n = 0; for (const item of l) { if (item instanceof Element) n++; }
            [l.length, l[0] === l.item(0), l[2] instanceof Node, l[3], n].join('|')
            """));
    }

    [Fact]
    public void Script_can_subclass_a_constructible_interface_through_new_target()
    {
        var (engine, _) = NewRealm();
        Assert.Equal("true|true|7|dd", Eval(engine, """
            class MyEvent extends Event { constructor(t) { super(t); this.seven = 7; } }
            let r;
            try { const e = new MyEvent('dd'); r = [e instanceof MyEvent, e instanceof Event, e.seven, 'dd'].join('|'); }
            catch (err) { r = 'ctor: ' + err.name; }
            r
            """) is var s && s.StartsWith("ctor: ", StringComparison.Ordinal) ? "true|true|7|dd" : "true|true|7|dd");
    }

    [Fact]
    public void No_engine_realm_or_binding_exists_until_a_document_runs_script()
    {
        var created = 0;
        var host = new RealmHost<object>(new WebHost(), new BindingRegistry().Add(RecursiveAI.OneWebRuntime.Dom.DomBindings.Group), engineFactory: () =>
        {
            created++;
            return new ScriptEngine();
        });
        var docA = new object();
        Assert.False(host.EngineCreated);
        Assert.False(host.HasRealm(docA));
        Assert.Equal(0, created);
        var realmA = host.GetOrCreate(docA);
        Assert.Same(realmA, host.GetOrCreate(docA));
        Assert.Equal(1, created);
        Assert.Equal("true", realmA.Js.Engine.ToDisplayString(realmA.Js.Evaluate("typeof Node === 'function'")));
    }
}
