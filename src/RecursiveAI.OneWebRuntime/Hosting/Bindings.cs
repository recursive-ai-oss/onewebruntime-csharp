using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The kinds of global a Web IDL <c>[Exposed]</c> extended attribute names, as flags. A realm has exactly one kind; an interface is
/// exposed to the union of kinds its <c>[Exposed]</c> lists (Web IDL "exposure set").
/// </summary>
[Flags]
public enum Exposure
{
    /// <summary>No global.</summary>
    None = 0,
    /// <summary>A <c>Window</c>.</summary>
    Window = 1,
    /// <summary>A <c>DedicatedWorkerGlobalScope</c>.</summary>
    DedicatedWorker = 2,
    /// <summary>A <c>SharedWorkerGlobalScope</c>.</summary>
    SharedWorker = 4,
    /// <summary>A <c>ServiceWorkerGlobalScope</c>.</summary>
    ServiceWorker = 8,
    /// <summary>A worklet global scope.</summary>
    Worklet = 16,
    /// <summary>A ShadowRealm global (ECMA-262 proposal; what <c>[Exposed=*]</c> adds).</summary>
    ShadowRealm = 32,
    /// <summary>The IDL name <c>Worker</c>: dedicated, shared and service workers.</summary>
    Worker = DedicatedWorker | SharedWorker | ServiceWorker,
    /// <summary>Every global (<c>[Exposed=*]</c>).</summary>
    All = Window | Worker | Worklet | ShadowRealm,
}

/// <summary>
/// Builds the script-side class for one interface in one realm: defines the interface through the engine's platform-object layer, adds
/// its members and publishes the interface object on the realm's global. Generated code supplies one per interface.
/// </summary>
/// <param name="realm">The realm to install into.</param>
/// <param name="parent">The parent interface in this realm, or <c>null</c> when the interface has none.</param>
/// <returns>The new interface (interface object and prototype object).</returns>
public delegate JsInterface InterfaceInstaller(WebRealm realm, JsInterface? parent);

/// <summary>The description of one Web IDL interface for the script side: its C# type, script name, parent and exposure, and how to install it.</summary>
/// <remarks>Generated; one static instance per interface, reachable only through its <see cref="BindingGroup"/>, so an interface whose group is never referenced is trimmed.</remarks>
public sealed class InterfaceBinding
{
    /// <summary>Creates a binding description.</summary>
    /// <param name="clrType">The C# type of the interface. Platform objects of this type, or a subclass, wrap to instances of the class installed.</param>
    /// <param name="jsName">The interface name in script (<c>HTMLElement</c>).</param>
    /// <param name="brand">The interface's brand, shared by every realm; its parent is the parent interface's brand.</param>
    /// <param name="parent">The binding of the parent interface, or null.</param>
    /// <param name="exposure">The globals the interface is exposed to.</param>
    /// <param name="install">Builds the class in a realm.</param>
    public InterfaceBinding(Type clrType, string jsName, JsBrand brand, InterfaceBinding? parent, Exposure exposure, InterfaceInstaller install)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        ArgumentException.ThrowIfNullOrEmpty(jsName);
        ArgumentNullException.ThrowIfNull(brand);
        ArgumentNullException.ThrowIfNull(install);
        Brand = brand;
        ClrType = clrType;
        JsName = jsName;
        Parent = parent;
        Exposure = exposure;
        Install = install;
    }

    /// <summary>The C# type of the interface.</summary>
    public Type ClrType { get; }

    /// <summary>The interface name in script.</summary>
    public string JsName { get; }

    /// <summary>The brand platform objects of this interface carry in every realm.</summary>
    public JsBrand Brand { get; }

    /// <summary>The parent interface's binding, or null.</summary>
    public InterfaceBinding? Parent { get; }

    /// <summary>The globals this interface is exposed to.</summary>
    public Exposure Exposure { get; }

    /// <summary>Builds the class in a realm.</summary>
    public InterfaceInstaller Install { get; }

    /// <summary>
    /// Defines members that are costly in bulk (the property attributes of <c>CSSStyleProperties</c>) the first time the realm wraps an object of
    /// this interface, instead of when the interface installs. Null for nearly every interface.
    /// </summary>
    public Action<WebRealm>? OnFirstInstance { get; init; }

    // Null for an interface every realm it is exposed to has; else whether this one does.
    internal Func<WebRealm, bool>? IsOffered { get; init; }
}

/// <summary>
/// The bindings of one spec group (<c>Dom</c>, <c>Html</c>, <c>Fetch</c>, …): its interfaces, the global properties it adds (functions,
/// namespaces, attributes of the global) and the groups it needs. Generated code exposes one static group per spec group.
/// </summary>
/// <remarks>
/// Pay for what you use: a group is data plus delegates, created only when something reads its static property. An app that never
/// registers a group never touches it, and the trimmer removes its types, bindings and registration code.
/// </remarks>
public sealed class BindingGroup
{
    /// <summary>Creates a group description.</summary>
    /// <param name="name">The spec group's name (<c>Dom</c>).</param>
    /// <param name="interfaces">Its interfaces, parents before children.</param>
    /// <param name="dependencies">Groups whose interfaces this group's interfaces extend or refer to; installed first.</param>
    /// <param name="installGlobals">Defines the group's global properties in a realm after its interfaces are installed, or null.</param>
    public BindingGroup(string name, IReadOnlyList<InterfaceBinding> interfaces, IReadOnlyList<BindingGroup>? dependencies = null, Action<WebRealm>? installGlobals = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(interfaces);
        Name = name;
        Interfaces = interfaces;
        Dependencies = dependencies ?? [];
        InstallGlobals = installGlobals;
    }

    /// <summary>The spec group's name.</summary>
    public string Name { get; }

    /// <summary>The group's interfaces, parents before children.</summary>
    public IReadOnlyList<InterfaceBinding> Interfaces { get; }

    /// <summary>The groups installed before this one.</summary>
    public IReadOnlyList<BindingGroup> Dependencies { get; }

    /// <summary>Defines the group's global properties in a realm, or null.</summary>
    public Action<WebRealm>? InstallGlobals { get; }
}

/// <summary>The list of groups a host chooses to offer to documents that run script.</summary>
/// <remarks>Not thread-safe; fill it before creating realms.</remarks>
public sealed class BindingRegistry
{
    private readonly List<BindingGroup> _groups = [];

    /// <summary>The registered groups in registration order.</summary>
    public IReadOnlyList<BindingGroup> Groups => _groups;

    /// <summary>Adds a group; adding the same group twice is harmless.</summary>
    public BindingRegistry Add(BindingGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (!_groups.Contains(group))
        {
            _groups.Add(group);
        }
        return this;
    }
}

/// <summary>
/// The seam <c>[CEReactions]</c> members call (HTML 4.13.6 "custom element reactions"): a member that carries the extended attribute pushes a
/// new element queue before its steps run and pops it, running the queued reactions, after they finish. OneHtml's custom element machinery implements it.
/// </summary>
public interface ICustomElementReactions
{
    /// <summary>Pushes a new element queue onto the custom element reactions stack.</summary>
    void Enter();

    /// <summary>Pops the element queue and invokes the reactions in it, in order.</summary>
    void Leave();
}

/// <summary>
/// Implemented by the adapters that turn a script function or callback object into a C# delegate or interface. A platform object that
/// receives such a delegate can recover the script object it came from (HTML <c>customElements.define</c> reads the class's own properties),
/// and a member that returns the delegate to script hands back the same object, so identity survives the round trip.
/// </summary>
public interface IScriptCallable
{
    /// <summary>The realm the script object belongs to.</summary>
    WebRealm Realm { get; }

    /// <summary>The script function or callback object.</summary>
    JsObject ScriptObject { get; }
}
