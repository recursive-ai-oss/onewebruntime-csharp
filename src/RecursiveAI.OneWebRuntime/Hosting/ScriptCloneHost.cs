using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using EngineValue = RecursiveAI.OneEcma.SerializedValue;
using SerializedValue = RecursiveAI.OneWebRuntime.Html.SerializedValue;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>A script value serialized by the engine (HTML §2.7.3 StructuredSerializeInternal over script objects), carried as one record of a message.</summary>
internal sealed record ScriptPayload(EngineValue Value);

/// <summary>
/// The script half of structured cloning for one script environment (HTML §2.7). It plugs two seams: <see cref="IForeignCloneHost"/>, which
/// the C# serializer asks about values it cannot look inside (an object graph of the realm), and the engine's <see cref="IStructuredCloneHost"/>,
/// which the engine asks about platform objects it meets in such a graph. <c>structuredClone</c>, <c>postMessage</c>, <c>MessageChannel</c>,
/// <c>BroadcastChannel</c>, <c>history.state</c> and IndexedDB values all pass through here, so one set of rules says which platform objects clone.
/// </summary>
/// <remarks>Threading: the environment's event-loop thread.</remarks>
internal sealed class ScriptCloneHost(ScriptingContext context) : IForeignCloneHost, IStructuredCloneHost
{
    /// <summary>The tag of a transferred <c>MessagePort</c>; its live state travels as the native object, not in the bytes.</summary>
    private const string PortTag = "MessagePort";

    // The ports the message being deserialized transferred, by state: the receiving side made the objects before the graph is read.
    private IReadOnlyDictionary<PortState, MessagePort>? _ports;

    private WebRealm Realm => context.Realm;

    /// <inheritdoc />
    public bool IsTransferable(object value) =>
        // HTML §2.7.1 "structured serialize with transfer" step 2.1: an object that is neither an ArrayBuffer nor a [Transferable] platform object
        // is a DataCloneError.
        value is JsValue { IsObject: true } v && (JsRealm.IsArrayBuffer(v.AsObject!) || (v.AsObject is JsHostObject { Target: MessagePort }));

    /// <inheritdoc />
    public SerializedValue? Serialize(object value, StructuredSerializer serializer)
    {
        if (value is not JsValue script)
        {
            return null;
        }

        var transfer = new List<JsObject>();
        foreach (object item in serializer.TransferList)
        {
            if (item is JsValue { IsObject: true } v)
            {
                transfer.Add(v.AsObject!);
            }
            else if (item is MessagePort port)
            {
                transfer.Add(Realm.Wrap(port).AsObject!);
            }
        }

        // HTML StructuredSerializeInternal: shared memory is a DataCloneError unless the environment is cross-origin isolated, and always
        // when the value is for storage.
        var options = new StructuredCloneOptions { Host = this, Transfer = transfer, AllowSharedMemory = context.CrossOriginIsolated && !serializer.ForStorage };
        try
        {
            return new SerializedForeign(new ScriptPayload(context.Engine.Serialize(script, options)));
        }
        catch (JsException e) when (AsDataCloneError(e) is { } dom)
        {
            throw dom;
        }
    }

    /// <inheritdoc />
    public object? Deserialize(SerializedForeign value, StructuredDeserializer deserializer) => Deserialize(value, deserializer, null);

    /// <inheritdoc />
    public object? Deserialize(SerializedForeign value, StructuredDeserializer deserializer, IReadOnlyDictionary<PortState, MessagePort>? ports)
    {
        if (value.Payload is not ScriptPayload payload)
        {
            return null;
        }

        IReadOnlyDictionary<PortState, MessagePort>? previous = _ports;
        _ports = ports;
        try
        {
            return Realm.Js.Deserialize(payload.Value, new StructuredCloneOptions { Host = this });
        }
        catch (JsException e) when (AsDataCloneError(e) is { } dom)
        {
            throw dom;
        }
        finally
        {
            _ports = previous;
        }
    }

    // ---- the engine's host hook: platform objects inside a script graph ----

    /// <inheritdoc />
    public HostObjectState? Serialize(JsHostObject platformObject) =>
        platformObject.Target is PlatformObject target && PlatformCloneState.Serialize(target) is { } state ? new HostObjectState(state.Tag, state.Payload) : null;

    /// <inheritdoc />
    public HostObjectState? Transfer(JsHostObject platformObject) =>
        platformObject.Target is MessagePort { State: { } state } ? new HostObjectState(PortTag, default, state) : null;

    /// <inheritdoc />
    public JsObject? Deserialize(HostObjectState state, JsRealm realm) =>
        PlatformCloneState.Deserialize(state.Tag, state.Payload.Span) is PlatformObject created ? Realm.Wrap(created).AsObject : null;

    /// <inheritdoc />
    public JsObject? ReceiveTransfer(HostObjectState state, JsRealm realm) =>
        state is { Tag: PortTag, Native: PortState port } && _ports is not null && _ports.TryGetValue(port, out MessagePort? received) ? Realm.Wrap(received).AsObject : null;

    // The engine's DataCloneError is a plain Error; the platform's is a DOMException (HTML §2.7 "throw a DataCloneError DOMException").
    private DomException? AsDataCloneError(JsException e)
    {
        if (e.Value.AsObject is not { } error || !Realm.Js.Get(error, "name").IsString || Realm.Js.Get(error, "name").AsString != "DataCloneError")
        {
            return null;
        }

        JsValue message = Realm.Js.Get(error, "message");
        return new DomException(message.IsString ? message.AsString : "The object could not be cloned.", "DataCloneError");
    }
}
