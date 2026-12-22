using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>BroadcastChannel</c> (HTML §9.4): one-to-many messaging between the script environments of one origin that share a host's storage
/// resolver, by channel name. The sender does not receive its own message; every other open channel of that name does, in a DOM
/// manipulation task of its own loop.
/// </summary>
/// <remarks>A channel with listeners stays reachable until <see cref="Close"/> (the registry holds it), as the specification asks. Environments with an opaque origin only reach channels of their own environment.</remarks>
public partial class BroadcastChannel
{
    private static readonly ConditionalWeakTable<IStorageResolver, Registry> Registries = new();

    private string _name = "";
    private ScriptingContext _context = null!;
    private Registry _registry = null!;
    private string _key = "";
    private bool _closed;

    private sealed class Registry
    {
        internal readonly List<BroadcastChannel> Channels = [];
    }

    private partial void Construct(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        _context = ScriptingContext.Current ?? throw new InvalidOperationException("No script environment is active on this thread. Create the channel inside a task of the environment's event loop, or call ScriptingContext.MakeCurrent().");
        _name = name;
        _key = _context.StorageKey;
        _registry = Registries.GetValue(_context.Host.Storage, static _ => new Registry());
        lock (_registry)
        {
            _registry.Channels.Add(this);
        }
    }

    // The registry outlives the document: its channels go with it (HTML "unloading document cleanup steps").
    internal static void CloseAll(ScriptingContext context)
    {
        if (Registries.TryGetValue(context.Host.Storage, out Registry? registry))
        {
            lock (registry)
            {
                registry.Channels.RemoveAll(c => ReferenceEquals(c._context, context));
            }
        }
    }

    /// <summary>The channel's name.</summary>
    public virtual partial string Name => _name;

    /// <summary><c>postMessage(message)</c> (§9.4.3): clones the message and queues it on every other open channel of the same name and origin.</summary>
    /// <param name="message">The value to clone.</param>
    /// <exception cref="DomException"><c>InvalidStateError</c> when closed; <c>DataCloneError</c> when the value cannot be cloned.</exception>
    public virtual partial void PostMessage(object? message)
    {
        if (_closed)
        {
            throw WebErrors.Dom("Channel is closed", "InvalidStateError");
        }

        SerializedValue serialized = StructuredClone.Serialize(message, null, _context.Messaging.CloneHost(null));
        string sourceOrigin = _context.OriginString;
        BroadcastChannel[] destinations;
        lock (_registry)
        {
            destinations = _registry.Channels.FindAll(c => !ReferenceEquals(c, this) && !c._closed && c._key == _key && c._name == _name).ToArray();
        }

        foreach (BroadcastChannel destination in destinations)
        {
            // "Queue a global task on the DOM manipulation task source" of the destination's global.
            BroadcastChannel d = destination;
            d._context.Loop.QueueTask(TaskSource.DomManipulation, () => d.Receive(serialized, sourceOrigin));
        }
    }

    private void Receive(SerializedValue serialized, string origin)
    {
        if (_closed)
        {
            return;
        }

        Event ev;
        try
        {
            object? data = StructuredClone.Deserialize(serialized, _context.Messaging.CloneHost(null));
            ev = new MessageEvent("message", new MessageEventInit { Data = data, Origin = origin }).Trust();
        }
        catch (Exception e) when (e is DomException or InvalidOperationException)
        {
            ev = new MessageEvent("messageerror", new MessageEventInit { Origin = origin }).Trust();
        }

        this.DispatchEventReportingErrors(ev, _context.Loop);
    }

    /// <summary><c>close()</c>: the channel stops sending and receiving.</summary>
    public virtual partial void Close()
    {
        _closed = true;
        lock (_registry)
        {
            _registry.Channels.Remove(this);
        }
    }
}
