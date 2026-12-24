using System;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// What the documents of one origin that can reach each other share (HTML §8.1.2 "similar-origin window agent"): one script engine with a
/// realm per document, so their objects pass between them directly, and one microtask queue. A document of another origin has another
/// agent, and so another engine: nothing of it can be referenced from here.
/// </summary>
internal sealed class ScriptAgent
{
    private readonly ConditionalWeakTable<JsRealm, ScriptingContext> _documents = [];

    // The navigables that keep a window proxy made for one of these documents; held weakly, as a closed window must not stay for it.
    internal ConditionalWeakTable<Navigation.Navigable, object?> Proxied { get; } = [];

    internal ScriptAgent(MicrotaskQueue microtasks) => Microtasks = microtasks;

    internal MicrotaskQueue Microtasks { get; }

    internal ScriptEngine Engine { get; set; } = null!;

    internal WebScriptHost? Host { get; set; }

    /// <summary>The documents not yet discarded.</summary>
    internal int LiveDocuments { get; set; }

    internal void Add(JsRealm realm, ScriptingContext document) => _documents.AddOrUpdate(realm, document);

    /// <summary>The document whose realm <paramref name="realm"/> is; null for a realm that is not a document's main one.</summary>
    internal ScriptingContext? DocumentOf(JsRealm realm) => _documents.TryGetValue(realm, out ScriptingContext? document) ? document : null;

    /// <summary>The document whose realm a function was made in, or null.</summary>
    internal ScriptingContext? DocumentOfFunction(JsObject function) =>
        RealmOfOrNull(Engine!.MainRealm, function) is { } realm ? DocumentOf(realm) : null;

    /// <summary>
    /// The document whose realm a promise comes from, found through its constructor, when that is not <paramref name="first"/>, the
    /// document the engine was made for; else null.
    /// </summary>
    /// <remarks>
    /// This runs inside the engine's rejection tracker (ECMA-262 HostPromiseRejectionTracker), which must neither run page script nor
    /// throw. The walk reads plain data properties only and ends at a getter, a proxy or any other exotic object.
    /// </remarks>
    internal ScriptingContext? DocumentOfPromise(JsRealm asking, JsObject promise, ScriptingContext? first)
    {
        JsObject? prototype = asking.GetPrototypeOf(promise);
        for (int depth = 0; prototype is not null && depth < 8; depth++, prototype = asking.GetPrototypeOf(prototype))
        {
            // True means the prototype is an ordinary object, so asking for its own prototype next runs no trap.
            if (!asking.TryGetData(prototype, "constructor", out JsValue constructor))
            {
                return null;
            }

            if (constructor.AsObject is { } function && JsRealm.IsCallable(constructor) && RealmOfOrNull(asking, function) is { } realm
                && DocumentOf(realm) is { } document)
            {
                return ReferenceEquals(document, first) ? null : document;
            }
        }

        return null;
    }

    // A revoked proxy has no realm and asking for it throws (ECMA-262 GetFunctionRealm).
    private static JsRealm? RealmOfOrNull(JsRealm asking, JsObject function)
    {
        try
        {
            return asking.RealmOf(function);
        }
        catch (JsException)
        {
            return null;
        }
    }

    /// <summary>A document of this agent that has not been discarded, if there is one.</summary>
    internal ScriptingContext? AnyLiveDocument()
    {
        foreach ((_, ScriptingContext document) in _documents)
        {
            if (!document.IsDiscarded)
            {
                return document;
            }
        }

        return null;
    }

    /// <summary>The running document when it is one of this agent's, else <paramref name="fallback"/>.</summary>
    internal ScriptingContext Running(ScriptingContext fallback) =>
        ScriptingContext.Current is { } current && ReferenceEquals(current.Agent, this) ? current : fallback;
}
