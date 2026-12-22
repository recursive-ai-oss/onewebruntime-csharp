using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// A JavaScript world of a document: a realm with its own global object, built-ins and wrappers over the one DOM. The main world is the
/// page's own; an isolated world (<see cref="ScriptingContext.GetOrCreateIsolatedWorld"/>) is for a host's scripts, which the page's script
/// neither sees nor can tamper with.
/// </summary>
/// <remarks>
/// <para>A handle to an object of a world is its <see cref="JsValue"/>: hold it for as long as the object is needed.</para>
/// <para>Threading: as <see cref="ScriptingContext"/>, use it on the event-loop thread only.</para>
/// </remarks>
public sealed class ScriptWorld
{
    private readonly ScriptingContext _context;

    internal ScriptWorld(ScriptingContext context, string name, WebRealm realm)
    {
        _context = context;
        Name = name;
        Realm = realm;
        ObjectPrototype = realm.Js.GetPrototypeOf(realm.Js.NewObject())!;
    }

    /// <summary>The name the world was created with; empty for the main world.</summary>
    public string Name { get; }

    /// <summary>True for the page's own world.</summary>
    public bool IsMain => ReferenceEquals(Realm, _context.Realm);

    /// <summary>The world's realm.</summary>
    public WebRealm Realm { get; }

    internal JsObject ObjectPrototype { get; }

    // The copies this world was given of other worlds' values, so that reading one twice gives the same object.
    internal ConditionalWeakTable<JsObject, StrongBox<JsValue>> Copies { get; } = new();

    /// <summary>Runs a classic script in the world, followed by a microtask checkpoint when no script is already running.</summary>
    /// <param name="source">The script.</param>
    /// <param name="name">Its name in stack traces.</param>
    /// <returns>The completion value.</returns>
    /// <exception cref="JsException">The script threw. The error goes to the caller only; it is not reported to the document.</exception>
    public JsValue Evaluate(string source, string name = "evaluate")
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        using IDisposable current = _context.MakeCurrent();
        using var host = _context.EvaluatingForHost();
        return _context.Enter(() => Realm.Js.Evaluate(source, name));
    }

    /// <summary>Calls a function of the world. The receiver and the arguments go through <see cref="Adopt"/> first.</summary>
    /// <param name="function">A function of this world, such as a value <see cref="Evaluate"/> returned.</param>
    /// <param name="thisValue">The <c>this</c> value.</param>
    /// <param name="args">The arguments.</param>
    /// <returns>What the function returned.</returns>
    /// <exception cref="JsException">The function threw, or the value is not a function.</exception>
    /// <exception cref="ArgumentException">The function, the receiver or an argument is a script object of another world.</exception>
    public JsValue Call(JsValue function, JsValue thisValue, params JsValue[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (function.AsObject is { } f && _context.WorldOf(f) is { } owner && owner != this)
        {
            throw new ArgumentException("The function belongs to another world.", nameof(function));
        }

        JsValue self = Adopt(thisValue);
        var adopted = new JsValue[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            adopted[i] = Adopt(args[i]);
        }

        using IDisposable current = _context.MakeCurrent();
        using var host = _context.EvaluatingForHost();
        return _context.Enter(() => Realm.Js.Call(function, self, adopted));
    }

    /// <summary>Waits for a promise (or thenable) of this world. A value that is neither completes with itself after a microtask turn.</summary>
    /// <param name="promiseOrValue">The value.</param>
    /// <param name="cancellationToken">Cancels the wait, not the script.</param>
    /// <returns>A task completing on the loop with the fulfilled value; it faults with the rejection reason.</returns>
    public Task<JsValue> AwaitAsync(JsValue promiseOrValue, CancellationToken cancellationToken = default)
    {
        Task<JsValue> task = _context.Enter(() => _context.Bridge.ToTask(Realm, promiseOrValue, cancellationToken));
        return task;
    }

    /// <summary>The script object of a node (or other platform object) in this world.</summary>
    /// <param name="value">The platform object; null gives script <c>null</c>.</param>
    public JsValue Wrap(PlatformObject? value) => Realm.Wrap(value);

    /// <summary>
    /// Makes a value held in any world usable in this one: a node or other platform object becomes this world's object for it; a primitive
    /// and an object of this world are returned unchanged.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentException">The value is a plain script object or function of another world, which does not cross.</exception>
    public JsValue Adopt(JsValue value)
    {
        if (value.AsObject is not { } o)
        {
            return value;
        }

        if (_context.PlatformObjectOf(o) is { } platform)
        {
            return Realm.Wrap(platform);
        }

        return _context.WorldOf(o) is { } owner && owner != this
            ? throw new ArgumentException("The value belongs to another world.", nameof(value))
            : value;
    }

    /// <summary>Defines a global function of this world that calls the host. Other worlds do not see it.</summary>
    /// <param name="name">The property of the global object.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="function">Runs on the loop thread each time script calls the function.</param>
    public void AddFunction(string name, int length, HostFunction function)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(function);
        JsRealm js = Realm.Js;
        js.DefineData(js.Global, name, JsValue.FromObject(js.NewFunction(name, length, function)), JsAttributes.Method);
    }
}
