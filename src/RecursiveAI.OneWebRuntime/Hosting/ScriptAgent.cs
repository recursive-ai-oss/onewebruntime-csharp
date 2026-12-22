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

    internal ScriptAgent(MicrotaskQueue microtasks) => Microtasks = microtasks;

    internal MicrotaskQueue Microtasks { get; }

    internal ScriptEngine Engine { get; set; } = null!;

    /// <summary>Documents the engine has held, and those not yet discarded. The engine keeps every realm it made until it is collected.</summary>
    internal int Documents { get; set; }

    internal int LiveDocuments { get; set; }

    internal void Add(JsRealm realm, ScriptingContext document) => _documents.AddOrUpdate(realm, document);

    /// <summary>The document whose realm <paramref name="realm"/> is; null for a realm that is not a document's main one.</summary>
    internal ScriptingContext? DocumentOf(JsRealm realm) => _documents.TryGetValue(realm, out ScriptingContext? document) ? document : null;

    /// <summary>The running document when it is one of this agent's, else <paramref name="fallback"/>.</summary>
    internal ScriptingContext Running(ScriptingContext fallback) =>
        ScriptingContext.Current is { } current && ReferenceEquals(current.Agent, this) ? current : fallback;
}
