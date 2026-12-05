using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A platform object standing in for a generated interface type: not constructible from script.</summary>
public class TestNode : PlatformObject
{
    public TestNode(string name) => Name = name;

    public string Name { get; }
}

/// <summary>A platform object script can construct and subclass, as custom elements need.</summary>
public sealed class TestElement : TestNode
{
    public TestElement() : base("element")
    {
    }
}

/// <summary>A second, unrelated interface, for wrong-receiver checks.</summary>
public sealed class TestOther : PlatformObject
{
}

/// <summary>
/// The hand-written equivalent of what the binding generator will emit for three interfaces, built only on the public host API of the
/// script engine. If these pass, the wrapper contract is implementable on the engine as it is today.
/// </summary>
internal static class TestBindings
{
    public static TestNode? LastReceived;
    public static readonly TestNode Shared = new("shared");

    public static InterfaceBinding Node { get; } = new(typeof(TestNode), "TestNode", null, Exposure.Window, (realm, parentPrototype) =>
    {
        var js = realm.Js;
        var ctor = js.NewConstructor("TestNode", 0,
            (_, _) => throw new JsException(js.NewError("TypeError", "Illegal constructor")),
            out var proto, parentPrototype);
        js.DefineAccessor(proto, "name",
            js.NewFunction("get name", 0, (self, _) => JsValue.FromString(realm.Unwrap<TestNode>(self, "TestNode.Name").Name)),
            setter: null, JsAttributes.Configurable);
        js.DefineData(proto, "boom",
            JsValue.FromObject(js.NewFunction("boom", 0, (self, _) =>
            {
                realm.Unwrap<TestNode>(self, "TestNode.Boom");
                throw new InvalidOperationException("boom from C#");
            })), JsAttributes.Method);
        js.DefineData(js.Global, "TestNode", JsValue.FromObject(ctor), JsAttributes.Method);
        return proto;
    });

    public static InterfaceBinding Element { get; } = new(typeof(TestElement), "TestElement", Node, Exposure.Window, (realm, parentPrototype) =>
    {
        var js = realm.Js;
        JsObject elementPrototype = null!;
        var ctor = js.NewConstructor("TestElement", 0, (_, newTarget) =>
        {
            // new.target decides the prototype, so a script subclass's instance has the subclass's members (HTML "HTMLConstructor").
            var host = js.NewHostObject(new TestElement(), JsRealm.PrototypeFor(newTarget, elementPrototype));
            return JsValue.FromObject(host);
        }, out var proto, parentPrototype);
        elementPrototype = proto;
        js.DefineData(js.Global, "TestElement", JsValue.FromObject(ctor), JsAttributes.Method);
        return proto;
    });

    public static InterfaceBinding Other { get; } = new(typeof(TestOther), "TestOther", null, Exposure.Window, (realm, parentPrototype) =>
    {
        var js = realm.Js;
        var ctor = js.NewConstructor("TestOther", 0, (_, _) => throw new JsException(js.NewError("TypeError", "Illegal constructor")), out var proto, parentPrototype);
        js.DefineData(js.Global, "TestOther", JsValue.FromObject(ctor), JsAttributes.Method);
        return proto;
    });

    public static BindingGroup Group { get; } = new("Test", [Node, Element, Other], installGlobals: realm =>
    {
        var js = realm.Js;
        js.DefineData(js.Global, "sharedNode", JsValue.FromObject(js.NewFunction("sharedNode", 0, (_, _) => realm.Wrap(Shared))), JsAttributes.Method);
        js.DefineData(js.Global, "makeOther", JsValue.FromObject(js.NewFunction("makeOther", 0, (_, _) => realm.Wrap(new TestOther()))), JsAttributes.Method);
        js.DefineData(js.Global, "receive", JsValue.FromObject(js.NewFunction("receive", 1, (_, args) =>
        {
            LastReceived = realm.Unwrap<TestNode>(args[0], "Receive", "node");
            return JsValue.Undefined;
        })), JsAttributes.Method);
    });
}

public sealed class WrapperFeasibilityTests
{
    private static (ScriptEngine Engine, WebRealm Realm) NewRealm()
    {
        var engine = new ScriptEngine();
        var realm = new WebRealm(engine.MainRealm, Exposure.Window, new WebHost());
        realm.Install(TestBindings.Group);
        return (engine, realm);
    }

    private static string Eval(ScriptEngine engine, string source) => engine.ToDisplayString(engine.Evaluate(source));

    [Fact]
    public void One_object_has_one_wrapper_per_realm_and_comes_back_as_the_same_instance()
    {
        var (engine, realm) = NewRealm();
        Assert.Equal("true", Eval(engine, "sharedNode() === sharedNode()"));
        TestBindings.LastReceived = null;
        engine.Evaluate("receive(sharedNode())");
        Assert.Same(TestBindings.Shared, TestBindings.LastReceived);
        Assert.Equal(realm.Wrap(TestBindings.Shared).AsObject, realm.Wrap(TestBindings.Shared).AsObject);
    }

    [Fact]
    public void Expandos_live_on_the_wrapper_and_survive_while_C_sharp_holds_the_object()
    {
        var (engine, _) = NewRealm();
        engine.Evaluate("sharedNode().marker = 42; sharedNode().list = [1, 2, 3];");
        // Nothing in script refers to the wrapper any more; the C# object is alive, so the wrapper and its expandos are too.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal("42", Eval(engine, "sharedNode().marker"));
        Assert.Equal("3", Eval(engine, "sharedNode().list.length"));
    }

    [Fact]
    public void Another_realm_wraps_the_same_object_to_a_different_script_object()
    {
        var (engineA, realmA) = NewRealm();
        var (engineB, realmB) = NewRealm();
        var a = realmA.Wrap(TestBindings.Shared).AsObject;
        var b = realmB.Wrap(TestBindings.Shared).AsObject;
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.NotSame(a, b);
        engineA.Evaluate("sharedNode().only = 'a'");
        Assert.Equal("undefined", Eval(engineB, "typeof sharedNode().only"));
    }

    [Fact]
    public void A_getter_on_the_wrong_this_is_a_TypeError_naming_the_C_sharp_member()
    {
        var (engine, _) = NewRealm();
        string text = Eval(engine, """
            const get = Object.getOwnPropertyDescriptor(TestNode.prototype, 'name').get;
            const out = [];
            for (const bad of [{}, 5, makeOther(), undefined]) {
              try { get.call(bad); out.push('no error'); }
              catch (e) { out.push(e.name + ': ' + e.message); }
            }
            out.join('|')
            """);
        string[] parts = text.Split('|');
        Assert.Equal(4, parts.Length);
        Assert.All(parts, p => Assert.StartsWith("TypeError: TestNode.Name: called on an incompatible receiver (this is ", p));
        Assert.EndsWith("expected a TestNode object", parts[0]);
        Assert.Contains("number 5", parts[1]);
    }

    [Fact]
    public void A_bad_argument_names_the_member_and_the_argument()
    {
        var (engine, _) = NewRealm();
        string text = Eval(engine, "try { receive({}); 'no error' } catch (e) { e.name + ': ' + e.message }");
        Assert.StartsWith("TypeError: Receive: argument 'node' must be a TestNode object, got ", text);
    }

    [Fact]
    public void Illegal_constructor_and_script_subclassing_through_new_target()
    {
        var (engine, realm) = NewRealm();
        Assert.Equal("TypeError: Illegal constructor", Eval(engine, "try { new TestNode(); } catch (e) { e.name + ': ' + e.message }"));
        // A class extending a constructible interface gets instances that are platform objects with the subclass's prototype.
        Assert.Equal("true|true|7|element", Eval(engine, """
            class MyElement extends TestElement { constructor() { super(); this.seven = 7; } }
            const e = new MyElement();
            [e instanceof MyElement, e instanceof TestNode, e.seven, e.name].join('|')
            """));
        Assert.True(WebRealm.TryUnwrap<TestElement>(engine.Evaluate("new TestElement()"), out _));
    }

    [Fact]
    public void A_C_sharp_exception_reaches_script_with_its_type_and_stays_catchable()
    {
        var (engine, _) = NewRealm();
        Assert.Equal("Error|System.InvalidOperationException|true", Eval(engine, """
            try { sharedNode().boom(); 'no error' }
            catch (e) { [e.name, e.dotnetType, e.message.includes('boom from C#')].join('|') }
            """));
    }

    [Fact]
    public void A_subclass_instance_wraps_through_its_base_interface()
    {
        var (engine, realm) = NewRealm();
        engine.MainRealm.DefineData(engine.Global, "sub", realm.Wrap(new TestSubNode()), JsAttributes.Method);
        Assert.Equal("derived|true", Eval(engine, "[sub.name, sub instanceof TestNode].join('|')"));
    }

    [Fact]
    public void Promise_jobs_and_host_microtasks_can_share_one_first_in_first_out_queue()
    {
        // The workaround this relies on: a host microtask is a reaction on an already resolved promise, which is the same queue as
        // promise jobs. A direct host hook into the engine's job queue would make this a one-liner.
        var (engine, realm) = NewRealm();
        var order = new List<string>();
        var js = realm.Js;
        js.DefineData(js.Global, "log", JsValue.FromObject(js.NewFunction("log", 1, (_, args) =>
        {
            order.Add(js.ToDisplayString(args[0]));
            return JsValue.Undefined;
        })), JsAttributes.Method);
        js.DefineData(js.Global, "hostMicrotask", JsValue.FromObject(js.NewFunction("hostMicrotask", 0, (_, _) =>
        {
            var resolved = js.NewPromise();
            resolved.Resolve(JsValue.Undefined);
            var then = js.Get(resolved.Value.AsObject!, "then");
            js.Call(then, resolved.Value, JsValue.FromObject(js.NewFunction("job", 0, (_, _) =>
            {
                order.Add("host");
                return JsValue.Undefined;
            })));
            return JsValue.Undefined;
        })), JsAttributes.Method);
        engine.Evaluate("Promise.resolve().then(() => log('p1')); hostMicrotask(); Promise.resolve().then(() => log('p2'));");
        engine.RunJobs();
        Assert.Equal(["p1", "host", "p2"], order);
    }

    [Fact]
    public void Upgrading_an_existing_wrapper_to_a_script_subclass_works_through_set_prototype_of()
    {
        // Custom element upgrade (HTML "upgrade an element"): the element object already exists, then its class is defined.
        var (engine, _) = NewRealm();
        Assert.Equal("true|true|shared", Eval(engine, """
            class Upgraded extends TestNode { hello() { return this.name; } }
            const n = sharedNode();
            Object.setPrototypeOf(n, Upgraded.prototype);
            [n instanceof Upgraded, sharedNode() === n, n.hello()].join('|')
            """));
    }

    [Fact]
    public void A_proxy_over_a_wrapper_is_not_the_wrapper()
    {
        // Exotic indexed and named objects (NodeList, DOMStringMap, Storage) have no host hook today; a Proxy is the only way to fake
        // them, and it breaks the one-wrapper rule and the brand check.
        var (engine, realm) = NewRealm();
        string text = Eval(engine, """
            const p = new Proxy(sharedNode(), {});
            let brand;
            try { p.name; brand = 'passes'; } catch (e) { brand = 'fails'; }
            [p === sharedNode(), brand].join('|')
            """);
        Assert.Equal("false|fails", text);
        Assert.NotNull(realm);
    }

    [Fact]
    public void No_engine_realm_or_binding_exists_until_a_document_runs_script()
    {
        var created = 0;
        var host = new RealmHost<object>(new WebHost(), new BindingRegistry().Add(TestBindings.Group), engineFactory: () =>
        {
            created++;
            return new ScriptEngine();
        });
        var docA = new object();
        var docB = new object();
        Assert.False(host.EngineCreated);
        Assert.False(host.HasRealm(docA));
        Assert.Equal(0, created);

        var realmA = host.GetOrCreate(docA);
        Assert.Same(realmA, host.GetOrCreate(docA));
        Assert.Equal(1, created);
        Assert.False(host.HasRealm(docB));

        var realmB = host.GetOrCreate(docB);
        Assert.NotSame(realmA, realmB);
        Assert.Equal(1, created);
        Assert.Equal("true", realmB.Js.Engine.ToDisplayString(realmB.Js.Evaluate("typeof TestNode === 'function' && TestNode !== undefined")));
    }
}

/// <summary>A C# subclass of an interface type, as an implementation class derived from a generated one would be.</summary>
public sealed class TestSubNode : TestNode
{
    public TestSubNode() : base("derived")
    {
    }
}
