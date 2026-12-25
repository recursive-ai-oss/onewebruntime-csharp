using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>The worlds of a document: the page's own and the host's isolated ones.</summary>
public sealed partial class ScriptingContext
{
    private readonly List<ScriptWorld> _isolated = [];
    private ScriptWorld? _mainWorld;

    /// <summary>The page's own world.</summary>
    public ScriptWorld MainWorld => _mainWorld ??= new ScriptWorld(this, "", Realm);

    /// <summary>The isolated worlds created so far, in creation order.</summary>
    public IReadOnlyList<ScriptWorld> IsolatedWorlds => _isolated;

    /// <summary>
    /// The isolated world of this name, created on first use. It shares the document and the event loop with the page and has its own global
    /// object, built-ins, wrappers, expandos and event handler attributes (<c>onclick</c> and the like). It lives as long as this environment.
    /// </summary>
    /// <param name="name">A name the host chooses; not empty.</param>
    /// <exception cref="InvalidOperationException">The environment is a worker's.</exception>
    public ScriptWorld GetOrCreateIsolatedWorld(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        foreach (ScriptWorld existing in _isolated)
        {
            if (existing.Name == name)
            {
                return existing;
            }
        }

        if (IsDiscarded)
        {
            throw new InvalidOperationException("The document has been unloaded.");
        }

        Window window = WindowObject;
        ScriptWorld main = MainWorld;
        WebRealm? created = null;
        JsRealm js = Engine.CreateRealm(r =>
        {
            created = new WebRealm(r, Exposure.Window, _host, this) { IsIsolated = true };
            created.InstallInterface(WindowJs.Binding);
            return created.WrapGlobal(window);
        });
        WebRealm realm = created!;
        foreach (BindingGroup group in WindowGroups())
        {
            realm.Install(group);
        }

        JsObject proxy = js.NewWindowProxy(js.Global);
        js.SetGlobalThisValue(proxy);
        realm.GlobalProxy = proxy;
        realm.Promises = Bridge;
        realm.EnterScript = EnterCallbackScope;
        if (Dom is { } dom)
        {
            realm.EnterCall = _ => EnterMemberCall(dom);
        }

        InstallGlobals(js);
        InstallConsole(js);
        HideSharedMemory(js);
        CompileStringTimersIn(realm);
        // Definitions are the page's: an isolated world has no registry, so it cannot add behaviour to the page's elements.
        js.DefineData(js.Global, "customElements", JsValue.Null, JsAttributes.All);

        var world = new ScriptWorld(this, name, realm);
        if (_isolated.Count == 0)
        {
            Realm.Localize = v => Localize(main, v);
            Loop.HiddenFromPage = v => v.AsObject is { } o && WorldOf(o) is { IsMain: false };
        }

        realm.Localize = v => Localize(world, v);
        _isolated.Add(world);
        return world;
    }

    // HTML "timer initialization steps": a string handler is compiled and run by the global that set the timer, here the world's.
    private static void CompileStringTimersIn(WebRealm realm)
    {
        JsRealm js = realm.Js;
        foreach (string name in (ReadOnlySpan<string>)["setTimeout", "setInterval"])
        {
            JsValue original = js.Get(js.Global, name);
            js.DefineData(js.Global, name, JsValue.FromObject(js.NewFunction(name, 1, (thisValue, args) =>
            {
                JsValue[] forwarded = args.ToArray();
                if (forwarded.Length > 0 && !JsRealm.IsCallable(forwarded[0]))
                {
                    string source = js.Call(realm.StringFunction, JsValue.Undefined, forwarded[0]).AsString;
                    forwarded[0] = JsValue.FromObject(js.NewFunction("", 0, (_, _) =>
                    {
                        js.Evaluate(source, "timer handler");
                        return JsValue.Undefined;
                    }));
                }

                return js.Call(original, thisValue, forwarded);
            })), JsAttributes.Method);
        }
    }

    /// <summary>The platform object a script object stands for, seeing through the window proxies; null for a plain script object.</summary>
    internal PlatformObject? PlatformObjectOf(JsObject o)
    {
        if (o is JsHostObject { Target: PlatformObject target })
        {
            return target;
        }

        if (ReferenceEquals(o, Realm.GlobalProxy))
        {
            return _window;
        }

        foreach (ScriptWorld world in _isolated)
        {
            if (ReferenceEquals(o, world.Realm.GlobalProxy))
            {
                return _window;
            }
        }

        return null;
    }

    /// <summary>The world whose <c>Object.prototype</c> ends the object's prototype chain; null when none does (a null-prototype object).</summary>
    internal ScriptWorld? WorldOf(JsObject o)
    {
        ScriptWorld main = MainWorld;
        JsRealm js = Realm.Js;
        try
        {
            // Bounded: a proxy's trap can answer with an endless chain.
            JsObject? current = o;
            for (int depth = 0; current is not null && depth < 1000; depth++)
            {
                if (ReferenceEquals(current, main.ObjectPrototype))
                {
                    return main;
                }

                foreach (ScriptWorld world in _isolated)
                {
                    if (ReferenceEquals(current, world.ObjectPrototype))
                    {
                        return world;
                    }
                }

                current = js.GetPrototypeOf(current);
            }
        }
        catch (JsException)
        {
            // A revoked proxy, or a trap that threw.
        }

        return null;
    }

    // A value a platform object holds (event detail, history state, a message's data) read from a world other than its own: that world gets
    // a structured clone, so no script object, and through it no built-in, passes between worlds. What cannot be cloned reads as null.
    private JsValue Localize(ScriptWorld world, JsValue value)
    {
        if (value.AsObject is not { } o)
        {
            return value;
        }

        if (PlatformObjectOf(o) is { } platform)
        {
            return world.Realm.Wrap(platform);
        }

        if (WorldOf(o) is not { } owner || owner == world)
        {
            return value;
        }

        if (world.Copies.TryGetValue(o, out StrongBox<JsValue>? known))
        {
            return known.Value;
        }

        JsValue copy;
        try
        {
            var options = new StructuredCloneOptions { Host = new CrossWorldCloneHost(world.Realm), AllowSharedMemory = CrossOriginIsolated };
            copy = world.Realm.Js.Deserialize(Engine.Serialize(value, options), options);
        }
        catch (JsException)
        {
            copy = JsValue.Null;
        }

        world.Copies.AddOrUpdate(o, new StrongBox<JsValue>(copy));
        return copy;
    }

    // Platform objects inside a cloned graph stay the same objects, seen through the receiving world's wrappers.
    private sealed class CrossWorldCloneHost(WebRealm realm) : IStructuredCloneHost
    {
        public HostObjectState? Serialize(JsHostObject platformObject) =>
            platformObject.Target is PlatformObject target ? new HostObjectState("PlatformObject", default, target) : null;

        public HostObjectState? Transfer(JsHostObject platformObject) => null;

        public JsObject? Deserialize(HostObjectState state, JsRealm js) => state.Native is PlatformObject target ? realm.Wrap(target).AsObject : null;

        public JsObject? ReceiveTransfer(HostObjectState state, JsRealm js) => null;
    }
}
