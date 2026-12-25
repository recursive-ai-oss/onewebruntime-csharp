using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;
using RecursiveAI.OneWebRuntime.Workers;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>Worker</c> (HTML §10.2.4): a dedicated worker with its own thread, script engine and event loop. Messages go through an implicit
/// message channel; an uncaught error in the worker fires <c>error</c> here; <see cref="Terminate"/> stops the worker, even one that never
/// returns from a loop.
/// </summary>
/// <remarks>
/// The constructor needs an active script environment: call it inside a task of the environment's loop, or under
/// <see cref="ScriptingContext.MakeCurrent"/>. Threading: the <c>Worker</c> object is used on the thread of its environment; the worker's
/// own code runs on the worker's thread and only serialized messages cross. The script URL goes through the host resolver as a
/// <see cref="Host.ResourceKind.Worker"/> request, so a host can serve worker scripts from embedded assets.
/// </remarks>
public partial class Worker
{
    private MessagePort _outside = null!;
    private WorkerAgent _agent = null!;

    private partial void Construct(string scriptURL, WorkerOptions? options)
    {
        ArgumentNullException.ThrowIfNull(scriptURL);
        ScriptingContext parent = ScriptingContext.Current ?? throw new InvalidOperationException("No script environment is active on this thread. Create the worker inside a task of the environment's event loop, or call ScriptingContext.MakeCurrent().");
        WorkerSpec spec = WorkerLaunch.Describe(parent, scriptURL, options, shared: false, "Worker", out PreloadedBody? preloaded);

        // HTML §10.2.4 steps 7-8: the implicit message channel; the outside port's queue is enabled at once and its events fire at this object.
        var outsideState = new PortState();
        var insideState = new PortState { Remote = outsideState };
        outsideState.Remote = insideState;
        _outside = new MessagePort(parent.Messaging, outsideState) { DeliveryTarget = this };
        _outside.Start();
        _agent = WorkerAgent.StartDedicated(parent.HostForWorkers(), parent.Host.Resolver, spec, preloaded, insideState, parent.Loop, this);
    }

    /// <summary>
    /// Implements <c>postMessage(message, transfer)</c> (HTML §10.2.4): clones <paramref name="message"/> and queues it on the worker's global scope.
    /// </summary>
    /// <param name="message">The value to clone.</param>
    /// <param name="transfer">Objects to move instead of copy: ports and buffers.</param>
    /// <exception cref="DomException"><c>DataCloneError</c> when the value or the transfer list cannot be cloned.</exception>
    public virtual partial void PostMessage(object? message, IReadOnlyList<object> transfer)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        _outside.PostMessage(message, transfer);
    }

    /// <summary>Implements <c>postMessage(message, options)</c>.</summary>
    public virtual partial void PostMessage(object? message, StructuredSerializeOptions? options) => PostMessage(message, options?.Transfer ?? []);

    /// <summary>
    /// Implements <c>terminate()</c> (HTML §10.2.6 "terminate a worker"): stops the worker's script at its next check, drops its queued tasks and
    /// ends its thread. Messages in either direction that have not been delivered are lost. Calling it again does nothing.
    /// </summary>
    public virtual partial void Terminate()
    {
        _agent.Terminate();
        _outside.Close();
    }
}

/// <summary>
/// <c>SharedWorker</c> (HTML §10.2.4): a worker that every environment of the same origin can reach by script URL and name. The first
/// client starts it; the others connect to the running one. Each client has its own <see cref="Port"/>, and the worker sees a
/// <c>connect</c> event for each.
/// </summary>
/// <remarks>Same constructor requirements as <see cref="Worker"/>. Sharing is among environments that use the same host storage resolver.</remarks>
public partial class SharedWorker
{
    private MessagePort _port = null!;
    private WorkerAgent _agent = null!;

    private partial void Construct(string scriptURL, Union<string, SharedWorkerOptions>? options)
    {
        ArgumentNullException.ThrowIfNull(scriptURL);
        ScriptingContext parent = ScriptingContext.Current ?? throw new InvalidOperationException("No script environment is active on this thread. Create the worker inside a task of the environment's event loop, or call ScriptingContext.MakeCurrent().");
        WorkerOptions? worker = options switch
        {
            { } u when u.Is1 => new WorkerOptions { Name = u.As1() },
            { } u => u.As2(),
            _ => null,
        };
        WorkerSpec spec = WorkerLaunch.Describe(parent, scriptURL, worker, shared: true, "SharedWorker", out PreloadedBody? preloaded);

        // HTML §10.2.4 steps 8-9: a channel whose second port goes to the worker; this object's port is the first.
        var clientState = new PortState();
        var workerState = new PortState { Remote = clientState };
        clientState.Remote = workerState;
        _port = new MessagePort(parent.Messaging, clientState);
        _agent = WorkerAgent.ConnectShared(parent.HostForWorkers(), parent.Host.Resolver, spec, preloaded, parent.StorageKey, workerState, parent.Loop, this);
    }

    /// <summary>Implements <c>port</c>: this client's end of the connection. Like any message port, it delivers nothing until <c>start()</c> or <c>onmessage</c>.</summary>
    public virtual partial MessagePort Port => _port;
}

/// <summary>Turns the arguments of a worker constructor into a <see cref="WorkerSpec"/> (HTML §10.2.4 constructor steps 1-6).</summary>
internal static class WorkerLaunch
{
    internal static WorkerSpec Describe(ScriptingContext parent, string scriptUrl, WorkerOptions? options, bool shared, string interfaceName, out PreloadedBody? preloaded)
    {
        // Step 1-3: parse the script URL against the outside settings object's base URL; a failure is a SyntaxError.
        UrlRecord? baseRecord = UrlParser.Parse(parent.DocumentObject is { } document ? document.BaseUrl : parent.DocumentUrl.AbsoluteUri, null);
        UrlRecord? record = UrlParser.Parse(scriptUrl, baseRecord);
        if (record is null || !Uri.TryCreate(record.Serialize(), UriKind.Absolute, out Uri? url))
        {
            throw WebErrors.Dom("Failed to construct '" + interfaceName + "': The URL '" + scriptUrl + "' is invalid.", "SyntaxError");
        }

        // A blob: URL names an entry of the creating environment's blob URL store, which only that environment's thread may read: take its bytes now.
        preloaded = null;
        if (record.Scheme == "blob")
        {
            Files.Blob? blob = parent.Environment.BlobUrls.Resolve(record.Serialize());
            preloaded = blob is null ? new PreloadedBody(url, null, "") : new PreloadedBody(url, blob.Bytes_.Memory.ToArray(), blob.Type);
        }

        WorkerOptions o = options ?? new WorkerOptions();
        string credentials = o.Credentials switch
        {
            Fetch.RequestCredentials.Omit => "omit",
            Fetch.RequestCredentials.Include => "include",
            _ => "same-origin",
        };
        string origin = parent.OriginString;
        return new WorkerSpec(
            url,
            shared ? Exposure.SharedWorker : Exposure.DedicatedWorker,
            o.Name ?? "",
            o.Type == WorkerType.Module,
            credentials,
            parent.DocumentUrl,
            origin == "null" ? null : origin)
        {
            ParentSecure = parent.ProhibitsMixedContent,
            ParentUpgrades = parent.UpgradesInsecureRequests,
            ParentPolicy = url.Scheme is "data" or "blob" ? parent.PolicyCopy() : null,
            Refused = url.Scheme is "data" or "blob" && !parent.Csp.AllowsUrl(Csp.Destinations.Worker, url),
        };
    }
}
