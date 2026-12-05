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
/// expando properties survive while C# holds the object. Another realm wraps the same object to a different script object.
/// </para>
/// <para>Threading: a realm, its wrappers and the objects it wraps are used on the event-loop thread only.</para>
/// </remarks>
public sealed class WebRealm
{
    private readonly HashSet<BindingGroup> _installed = [];
    private readonly Dictionary<InterfaceBinding, JsObject> _prototypes = [];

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
            if ((binding.Exposure & Exposure) != 0)
            {
                EnsureInterface(binding);
            }
        }
        group.InstallGlobals?.Invoke(this);
    }

    /// <summary>The prototype object of an installed interface in this realm, or null when the interface is not installed here.</summary>
    public JsObject? PrototypeOf(InterfaceBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return _prototypes.TryGetValue(binding, out var p) ? p : null;
    }

    private JsObject EnsureInterface(InterfaceBinding binding)
    {
        if (_prototypes.TryGetValue(binding, out var existing))
        {
            return existing;
        }
        JsObject? parentPrototype = binding.Parent is null ? null : EnsureInterface(binding.Parent);
        // JsRealm.Install keys on the C# type and records the prototype, so Wrap finds it for the type and its subclasses.
        var prototype = Js.Install(new JsHostType(binding.ClrType, binding.JsName, _ => binding.Install(this, parentPrototype)));
        _prototypes[binding] = prototype;
        return prototype;
    }

    /// <summary>
    /// Returns the script object for a platform object: the same object on every call for the same platform object in this realm.
    /// </summary>
    /// <param name="value">The platform object; null gives script <c>null</c>.</param>
    /// <exception cref="InvalidOperationException">No interface the object's C# type derives from is installed in this realm.</exception>
    public JsValue Wrap(PlatformObject? value) => value is null ? JsValue.Null : Js.Wrap(value);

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
