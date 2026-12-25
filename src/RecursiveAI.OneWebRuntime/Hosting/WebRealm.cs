using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// A script realm with the web platform installed: the pairing of one OneEcma <see cref="JsRealm"/> with the host seams and the bindings
/// of the registered groups. It is where a platform object and its script wrapper meet.
/// </summary>
/// <remarks>
/// <para>
/// Identity: <see cref="Wrap"/> returns the same script object for the same platform object every time, in this realm; the wrapper is
/// cached weakly against the C# object (the realm's cache keys on the object), so it lives exactly as long as the object does and its
/// expando properties survive while C# holds the object. Another realm wraps the same object to a different script object; a node is the exception and
/// has one wrapper for all realms of a page's own scripts, made by the first that asked, so adoption into another document keeps it (an isolated
/// world has its own).
/// </para>
/// <para>Threading: a realm, its wrappers and the objects it wraps are used on the event-loop thread only.</para>
/// </remarks>
public sealed class WebRealm
{
    private readonly HashSet<BindingGroup> _installed = [];
    private readonly HashSet<InterfaceBinding> _firstInstance = [];
    private readonly Dictionary<InterfaceBinding, JsInterface> _interfaces = [];
    private readonly Dictionary<Type, InterfaceBinding> _byType = [];
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsObject, Dictionary<string, object>> _callbackAdapters = [];
    private JsValue _stringFunction;

    /// <summary>Creates the pairing. Call <see cref="Install"/> for each group the realm should expose.</summary>
    /// <param name="js">The script realm.</param>
    /// <param name="exposure">The single kind of global this realm is (<see cref="Exposure.Window"/>, <see cref="Exposure.DedicatedWorker"/>, …).</param>
    /// <param name="host">The host seams.</param>
    /// <param name="owner">The object the realm belongs to (its document or worker global), or null.</param>
    public WebRealm(JsRealm js, Exposure exposure, WebHost host, object? owner = null)
    {
        ArgumentNullException.ThrowIfNull(js);
        ArgumentNullException.ThrowIfNull(host);
        if (exposure == Exposure.None || (exposure & (exposure - 1)) != 0)
        {
            throw new ArgumentException("A realm is exactly one kind of global.", nameof(exposure));
        }
        Js = js;
        Exposure = exposure;
        Host = host;
        Owner = owner;
    }

    /// <summary>The script realm.</summary>
    public JsRealm Js { get; }

    /// <summary>The one kind of global this realm is.</summary>
    public Exposure Exposure { get; }

    /// <summary>The host seams.</summary>
    public WebHost Host { get; }

    /// <summary>The document or worker global the realm belongs to, or null.</summary>
    public object? Owner { get; }

    /// <summary>The groups installed so far.</summary>
    public IReadOnlyCollection<BindingGroup> InstalledGroups => _installed;

    /// <summary>
    /// Installs a group's interfaces that are exposed to this realm's kind, after the groups it depends on, then its globals. Installing
    /// a group twice does nothing.
    /// </summary>
    public void Install(BindingGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!_installed.Add(group))
        {
            return;
        }
        foreach (var dependency in group.Dependencies)
        {
            Install(dependency);
        }
        foreach (var binding in group.Interfaces)
        {
            if ((binding.Exposure & Exposure) != 0 && binding.IsOffered?.Invoke(this) != false)
            {
                EnsureInterface(binding);
            }
        }
        group.InstallGlobals?.Invoke(this);
    }

    // Web IDL, [LegacyWindowAlias]: the interface object under its old name, on windows only.
    internal void DefineLegacyWindowAlias(string name, string alias)
    {
        if (Exposure == Exposure.Window && Js.Get(Js.Global, name) is { IsObject: true } value)
        {
            Js.DefineData(Js.Global, alias, value, JsAttributes.Method);
        }
    }

    /// <summary>The prototype object of an installed interface in this realm, or null when the interface is not installed here.</summary>
    public JsObject? PrototypeOf(InterfaceBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return _interfaces.TryGetValue(binding, out var i) ? i.Prototype : null;
    }

    /// <summary>The engine-side interface of an installed binding in this realm, or null when it is not installed here.</summary>
    public JsInterface? InterfaceOf(InterfaceBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return _interfaces.TryGetValue(binding, out var i) ? i : null;
    }

    /// <summary>The engine-side interface for a brand in this realm; throws when the interface is not installed (not exposed to this kind of global).</summary>
    public JsInterface InterfaceOf(JsBrand brand)
    {
        ArgumentNullException.ThrowIfNull(brand);
        return Js.GetInterface(brand) ?? throw new InvalidOperationException("The interface " + brand.Name + " is not installed in this realm.");
    }

    /// <summary>Installs one interface and its parents now (the global factory needs the <c>Window</c> chain before the realm has its built-ins).</summary>
    internal void InstallInterface(InterfaceBinding binding) => EnsureInterface(binding);

    private JsInterface EnsureInterface(InterfaceBinding binding)
    {
        if (_interfaces.TryGetValue(binding, out var existing))
        {
            return existing;
        }
        JsInterface? parent = binding.Parent is null ? null : EnsureInterface(binding.Parent);
        var iface = binding.Install(this, parent);
        _interfaces[binding] = iface;
        _byType.TryAdd(binding.ClrType, binding);
        return iface;
    }

    /// <summary>
    /// Returns the script object for a platform object: the same object on every call for the same platform object in this realm.
    /// </summary>
    /// <param name="value">The platform object; null gives script <c>null</c>.</param>
    /// <exception cref="InvalidOperationException">No interface the object's C# type derives from is installed in this realm.</exception>
    public JsValue Wrap(PlatformObject? value)
    {
        if (value is null)
        {
            return JsValue.Null;
        }
        // The common case: the object already refers to the script object the page's realms hand out.
        if (value.Wrapper is { } shared && ReferenceEquals(value.WrapperGroup, WrapperGroup) && ReferenceEquals(shared.Target, value))
        {
            return JsValue.FromObject(shared);
        }
        var node = value as Dom.Node;
        // A window or a node of another document (a frame's, the parent's) is that document's object, whichever document's script asked
        // for it: the window through its navigable's proxy, the node wrapped in its own realm.
        if (Owner is ScriptingContext own && own.Navigable is not null)
        {
            if (value is Html.Window window && !ReferenceEquals(window.Scripting, own) && window.Scripting.Navigable is { } navigable)
            {
                return JsValue.FromObject(navigable.WindowProxyFor(own));
            }

            // A document's global custom element registry goes the same way: a node adopted from here may ask for it, and it must be the
            // object that document's window.customElements gives.
            ScriptingContext? theirs = node is not null ? node.Ctx.Scripting : (value as Html.CustomElementRegistry)?.GlobalOf;
            if (theirs is not null && !ReferenceEquals(theirs, own) && theirs.Navigable is not null
                && ReferenceEquals(own.Realm, this))
            {
                // An object of another engine has no way to script; should one be handed over, it is not given out.
                return ReferenceEquals(theirs.Agent, own.Agent) ? theirs.Realm.Wrap(value) : JsValue.Null;
            }
        }

        // HTML 7.2.2: script always sees a window through its WindowProxy, never the Window object itself.
        if (GlobalProxy is { } proxy && value is Html.Window)
        {
            return JsValue.FromObject(proxy);
        }
        // The engine's table of this realm: the wrappers an isolated world, or a realm that is no document's, made for itself.
        if (Js.TryGetWrapper(value, out JsHostObject? cached))
        {
            return JsValue.FromObject(cached);
        }

        // DOM "create an event": an event belongs to the realm of its target, not of the first listener that happens to see it.
        if (value is Dom.Event { Target: { } target } && Owner is ScriptingContext asking && asking.Navigable is not null && ReferenceEquals(asking.Realm, this))
        {
            ScriptingContext? targets = target switch { Html.Window window => window.Scripting, Dom.Node at => at.Ctx.Scripting, _ => null };
            if (targets is not null && !ReferenceEquals(targets, asking) && ReferenceEquals(targets.Agent, asking.Agent))
            {
                return targets.Realm.Wrap(value);
            }
        }

        JsHostObject fresh = CreateWrapper(value);
        Keep(value, fresh);
        return JsValue.FromObject(fresh);
    }

    // The page realms of an agent (a document and its frames of one origin) hand out one script object for a platform object, so it stays the
    // same object, with its properties, also after a node is adopted or a realm released (Web IDL 3.2, "the same JavaScript object"). Documents
    // of another origin have another agent. A realm that is no document's is a group of its own; an isolated world is in none and uses the
    // engine's table of its realm only.
    private object? WrapperGroup => IsIsolated ? null : Owner is ScriptingContext context ? context.Agent : this;

    /// <summary>The script object already made for <paramref name="value"/> that this realm hands out.</summary>
    internal bool TryGetWrapper(PlatformObject value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsHostObject? wrapper)
    {
        // A copy of an object (MemberwiseClone) carries the reference, but the script object in it stands for the original.
        if (value.Wrapper is { } shared && ReferenceEquals(value.WrapperGroup, WrapperGroup) && ReferenceEquals(shared.Target, value))
        {
            wrapper = shared;
            return true;
        }

        return Js.TryGetWrapper(value, out wrapper);
    }

    // Records a script object just made on its platform object. The first group to make one keeps the place; others rely on their engine's
    // table. A window is never recorded: script sees it through a proxy that depends on who asks.
    internal void Keep(PlatformObject value, JsHostObject wrapper)
    {
        if (value is not Html.Window && (value.Wrapper is null || !ReferenceEquals(value.Wrapper.Target, value)) && WrapperGroup is { } group)
        {
            value.WrapperGroup = group;
            value.Wrapper = wrapper;
        }
    }

    // A constructor made this wrapper itself, without going through Wrap.
    internal void KeepConstructed(JsValue made)
    {
        if (made.AsObject is JsHostObject { Target: PlatformObject value } wrapper)
        {
            Keep(value, wrapper);
        }
    }

    /// <summary>The WindowProxy of a realm whose global object is a <c>Window</c> (HTML 7.2.2), or null.</summary>
    internal JsObject? GlobalProxy { get; set; }

    /// <summary>Creates (or returns) the script object of the realm's own window, the global object itself, without the WindowProxy.</summary>
    internal JsObject WrapGlobal(PlatformObject window) => Js.GetWrapper(window, () => CreateWrapper(window));

    private JsHostObject CreateWrapper(PlatformObject value)
    {
        // The most derived interface the object's C# type derives from that is installed here gives the prototype.
        for (Type? t = value.GetType(); t is not null; t = t.BaseType)
        {
            if (_byType.TryGetValue(t, out var binding))
            {
                JsInterface iface = _interfaces[binding];
                if (binding.OnFirstInstance is { } first && _firstInstance.Add(binding))
                {
                    first(this);
                }

                return iface.NewObject(value);
            }
        }
        throw new InvalidOperationException("No interface that " + value.GetType().Name + " derives from is installed in this realm.");
    }

    /// <summary>The cached adapter for a script callback object: the same object for the same script function or object and the same <paramref name="kind"/>, so listeners compare equal.</summary>
    /// <param name="callback">The script object.</param>
    /// <param name="kind">What it is adapted to, such as <c>EventListener</c>.</param>
    /// <param name="create">Creates the adapter on first use.</param>
    internal T CallbackAdapter<T>(JsObject callback, string kind, Func<T> create)
        where T : class
    {
        var table = _callbackAdapters.GetOrCreateValue(callback);
        if (!table.TryGetValue(kind, out var adapter))
        {
            adapter = create();
            table[kind] = adapter;
        }
        return (T)adapter;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Delegate, JsValue[]> _nativeCallbacks = new();

    /// <summary>The script function that stands for a C# callback delegate in this realm: made once, so handing the same delegate to script twice gives the same function.</summary>
    internal JsValue NativeCallback(Delegate callback, Func<JsValue> create)
    {
        if (_nativeCallbacks.TryGetValue(callback, out JsValue[]? existing))
        {
            return existing[0];
        }

        JsValue made = create();
        _nativeCallbacks.Add(callback, [made]);
        return made;
    }

    /// <summary>
    /// How many generated members are running on this realm's thread right now. Above zero means the code is inside a host function the engine
    /// called, where the engine's marshaling reads (<see cref="JsMarshal.TryMember"/>) are allowed and cheaper than a host operation.
    /// </summary>
    internal int HostCallDepth { get; set; }

    /// <summary>The helper functions of <see cref="Bindings.ScriptValues"/>, made on first use.</summary>
    internal JsValue[]? ValueHelpers { get; set; }

    /// <summary>The global <c>String</c> function, for the ToString conversions of Web IDL.</summary>
    internal JsValue StringFunction => _stringFunction.IsUndefined ? (_stringFunction = Js.Get(Js.Global, "String")) : _stringFunction;

    // Set on the realm of an isolated world.
    internal bool IsIsolated { get; init; }

    // Set on every realm of a document that has isolated worlds: the form in which a stored script value reads in this realm.
    internal Func<JsValue, JsValue>? Localize { get; set; }

    // The promises of this realm that stand for one task, however often script asks (TaskPromiseBridge).
    internal System.Runtime.CompilerServices.ConditionalWeakTable<System.Threading.Tasks.Task, JsPromise> SharedPromises { get; } = new();

    /// <summary>Bridges tasks and promises for promise-returning operations; when null a simple bridge settles on the host's synchronization context.</summary>
    public IPromiseBridge? Promises { get; set; }

    /// <summary>
    /// Called around every member that script invokes: the returned scope is disposed when the member returns. Behaviour that needs the current
    /// settings object (statics and constructors that take no realm, such as <c>AbortSignal.timeout</c> or <c>new Event(...)</c>) sets its ambient host
    /// here; from C# without a realm the same behaviour reads the ambient value the host set itself. Null: nothing happens.
    /// </summary>
    public Func<WebRealm, IDisposable?>? EnterCall { get; set; }

    /// <summary>
    /// Called around every call the platform makes into a script callback (an event listener, an observer callback): the returned scope is
    /// disposed when the callback returns. The host counts the entry so that the microtask checkpoint "clean up after running script" (HTML
    /// §8.1.7.1) runs when the outermost script returns, and never while script is running below a C# frame. Null: nothing happens.
    /// </summary>
    public Func<IDisposable?>? EnterScript { get; set; }

    /// <summary>Calls a script callback inside <see cref="EnterScript"/>.</summary>
    /// <param name="callback">The callback.</param>
    /// <param name="thisValue">The <c>this</c> value.</param>
    /// <param name="args">The arguments.</param>
    public JsValue InvokeCallback(JsCallback callback, JsValue thisValue, params ReadOnlySpan<JsValue> args)
    {
        using IDisposable? scope = EnterScript?.Invoke();
        return callback.Invoke(thisValue, args);
    }

    /// <summary>Calls a script callback that reports its own exceptions, inside <see cref="EnterScript"/>; see <see cref="JsCallback.TryInvoke"/>.</summary>
    public bool TryInvokeCallback(JsCallback callback, JsValue thisValue, ReadOnlySpan<JsValue> args, out JsValue result)
    {
        using IDisposable? scope = EnterScript?.Invoke();
        return callback.TryInvoke(thisValue, args, out result, out _);
    }

    /// <summary>The custom element reactions seam that <c>[CEReactions]</c> members use; null when the document has no custom elements.</summary>
    public ICustomElementReactions? Reactions { get; set; }

    /// <summary>
    /// Creates the C# object for a script <c>new</c> of an <c>[HTMLConstructor]</c> interface (HTML 3.2.3 "HTML element constructors"): given the realm, the
    /// interface constructor that was called and <c>new.target</c>, returns the element to wrap. When null, such constructors throw <c>Illegal constructor</c>.
    /// </summary>
    public Func<WebRealm, JsInterface, JsObject, PlatformObject>? HtmlConstructor { get; set; }

    /// <summary>Returns the platform object a script value wraps, if it is a wrapper of a <typeparamref name="T"/>.</summary>
    public static bool TryUnwrap<T>(JsValue value, out T result)
        where T : PlatformObject
    {
        if (value.AsObject is JsHostObject { Target: T target })
        {
            result = target;
            return true;
        }
        result = null!;
        return false;
    }

    /// <summary>
    /// The brand check of a generated member: returns the platform object of a <typeparamref name="T"/> that <paramref name="value"/>
    /// wraps, or throws a script <c>TypeError</c> that names the C# member (Web IDL "create an interface object" and the attribute
    /// getter steps: "if the this value is not a platform object that implements the interface, throw a TypeError").
    /// </summary>
    /// <param name="value">The <c>this</c> value or the argument.</param>
    /// <param name="member">The C# member, such as <c>Node.NodeType</c>.</param>
    /// <param name="argumentPath">The argument name for an argument, or null for the receiver.</param>
    /// <exception cref="JsException">The value is not a <typeparamref name="T"/> platform object.</exception>
    public T Unwrap<T>(JsValue value, string member, string? argumentPath = null)
        where T : PlatformObject
    {
        if (TryUnwrap<T>(value, out var result))
        {
            return result;
        }
        string expected = typeof(T).Name;
        string message = argumentPath is null
            ? member + ": called on an incompatible receiver (this is " + Js.Describe(value) + "); expected a " + expected + " object"
            : member + ": argument '" + argumentPath + "' must be a " + expected + " object, got " + Js.Describe(value);
        throw new JsException(Js.NewError("TypeError", message));
    }
}
