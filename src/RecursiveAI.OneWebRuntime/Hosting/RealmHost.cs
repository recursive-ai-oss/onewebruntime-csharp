using System;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// Owns the one-realm-per-document rule. No script engine, realm or binding exists until a document first needs script; the first
/// call to <see cref="GetOrCreate"/> for a document creates its realm and installs the registered groups, and every later call returns
/// that realm. A document that never runs script never costs a realm.
/// </summary>
/// <typeparam name="TOwner">The document type (or worker global) that owns a realm.</typeparam>
/// <remarks>Threading: event-loop thread only. All realms made by one host share one <see cref="ScriptEngine"/>, which is one agent with one job queue.</remarks>
public sealed class RealmHost<TOwner>
    where TOwner : class
{
    private readonly WebHost _host;
    private readonly BindingRegistry _registry;
    private readonly Exposure _kind;
    private readonly Func<ScriptEngine> _engineFactory;
    private readonly ConditionalWeakTable<TOwner, WebRealm> _realms = new();
    private ScriptEngine? _engine;
    private bool _mainRealmTaken;

    /// <summary>Creates the host. Nothing is created until a realm is requested.</summary>
    /// <param name="host">The host seams every realm gets.</param>
    /// <param name="registry">The binding groups installed into each realm.</param>
    /// <param name="kind">The kind of global the realms are; default <see cref="Exposure.Window"/>.</param>
    /// <param name="engineFactory">Creates the shared engine on first use; default a new <see cref="ScriptEngine"/> with the limits of <see cref="WebHost.ScriptLimits"/>, or no fuel and allocation budgets when the host sets none (a realm that lives as long as its page must not be ended by a lifetime budget).</param>
    public RealmHost(WebHost host, BindingRegistry registry, Exposure kind = Exposure.Window, Func<ScriptEngine>? engineFactory = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(registry);
        _host = host;
        _registry = registry;
        _kind = kind;
        _engineFactory = engineFactory ?? (() => new ScriptEngine(new ScriptEngineOptions { Limits = host.ScriptLimits ?? RealmLimits.ForApplicationScript() }));
    }

    /// <summary>Raised after a realm is created and its groups are installed, before <see cref="GetOrCreate"/> returns it.</summary>
    public event Action<TOwner, WebRealm>? RealmCreated;

    /// <summary>True once the shared engine exists, which is once any document has run script.</summary>
    public bool EngineCreated => _engine is not null;

    /// <summary>Whether <paramref name="owner"/> has a realm yet. Never creates one.</summary>
    public bool HasRealm(TOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return _realms.TryGetValue(owner, out _);
    }

    /// <summary>Returns the document's realm, creating it (and the engine, on first use) when the document is about to run script.</summary>
    public WebRealm GetOrCreate(TOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (_realms.TryGetValue(owner, out var existing))
        {
            return existing;
        }
        _engine ??= _engineFactory();
        var js = _mainRealmTaken ? _engine.CreateRealm() : _engine.MainRealm;
        _mainRealmTaken = true;
        var realm = new WebRealm(js, _kind, _host, owner);
        _realms.Add(owner, realm);
        foreach (var group in _registry.Groups)
        {
            realm.Install(group);
        }
        RealmCreated?.Invoke(owner, realm);
        return realm;
    }
}
