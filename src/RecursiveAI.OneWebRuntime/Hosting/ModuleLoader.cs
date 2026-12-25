using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>The kind of a module script (HTML "module type").</summary>
public enum ModuleType
{
    /// <summary>A JavaScript module.</summary>
    JavaScript,
    /// <summary>A JSON module (<c>with { type: "json" }</c>).</summary>
    Json,
    /// <summary>A CSS module script (<c>with { type: "css" }</c>); evaluates to a <c>CSSStyleSheet</c>.</summary>
    Css,
}

/// <summary>What a module graph fetch is for (Fetch "destination" of the request that starts it).</summary>
public enum ModuleDestination
{
    /// <summary>A <c>&lt;script type="module"&gt;</c> or a <c>import()</c>.</summary>
    Script,
    /// <summary>A worker's module script.</summary>
    Worker,
    /// <summary>A shared worker's module script.</summary>
    SharedWorker,
    /// <summary>A worklet's module script.</summary>
    Worklet,
}

/// <summary>A module request (HTML "ModuleRequest Record"): the specifier already resolved to a URL, and the import attributes.</summary>
/// <param name="Url">The resolved absolute URL.</param>
/// <param name="Type">The module type the import attributes ask for.</param>
/// <param name="Attributes">All import attributes in the order written (<c>type</c> among them).</param>
public sealed record ModuleRequest(Uri Url, ModuleType Type, IReadOnlyList<KeyValuePair<string, string>> Attributes);

/// <summary>A fetched module script, parsed or failed (HTML "module script").</summary>
/// <remarks>Instances are created by the loader and put in the module map; one per (URL, type) per module map.</remarks>
public sealed class ModuleScript
{
    // A JavaScript module's parse, under way or done.
    internal Host.PreparedScriptCache.Parsing? Parse { get; init; }

    /// <summary>Creates a module script record.</summary>
    public ModuleScript(ModuleRequest request, string? source, Exception? error)
    {
        ArgumentNullException.ThrowIfNull(request);
        Request = request;
        Source = source;
        Error = error;
    }

    /// <summary>The request that produced it.</summary>
    public ModuleRequest Request { get; }

    /// <summary>The module's source text (for a JSON or CSS module, the text the type's evaluation reads), or null when fetching failed.</summary>
    public string? Source { get; }

    /// <summary>Why the fetch or parse failed (a network error, a MIME type error, a syntax error), or null.</summary>
    public Exception? Error { get; }
}

/// <summary>
/// An import map (Import Maps specification): the mapping that "resolve a module specifier" consults. Immutable once parsed.
/// </summary>
public interface IImportMap
{
    /// <summary>
    /// Resolves a specifier against a referrer URL (HTML "resolve a module specifier" with this import map).
    /// </summary>
    /// <returns>The resolved URL.</returns>
    /// <exception cref="ModuleResolutionException">A bare specifier no entry covers, or an entry that blocks it.</exception>
    Uri Resolve(string specifier, Uri referrer);
}

/// <summary>What a module fetch carries beyond its URL (HTML "script fetch options" that this engine honours).</summary>
public sealed class ModuleFetchOptions
{
    /// <summary>The <c>integrity</c> metadata (Subresource Integrity): hash tokens the fetched bytes must match. Empty for none.</summary>
    public string Integrity { get; init; } = "";

    /// <summary>The <c>crossorigin</c> state: <c>anonymous</c> or <c>use-credentials</c>, or empty for no-cors. A module is always a CORS request; <c>use-credentials</c> sends credentials to other origins.</summary>
    public string CrossOrigin { get; init; } = "";

    // The script element's referrerpolicy.
    internal string? ReferrerPolicy { get; init; }

    internal string? Nonce { get; init; }

    internal bool ParserInserted { get; init; }
}

/// <summary>
/// Fetches modules for a document or worker (HTML §8.1.5 "Module scripts", "fetch a single module script") and owns its module map and
/// import map.
/// </summary>
/// <remarks>
/// <para>Every network request goes through the host's resolver. The script engine walks a module graph itself: it asks the loader for
/// each module a <c>import</c> names (<see cref="WebModuleLoader"/> answers it) and evaluates when the whole graph has arrived, so the
/// loader fetches single modules and the map memoises them by URL and type.</para>
/// <para>Threading: event-loop thread only; the returned tasks complete on any thread, and callers go back to the loop through a task.</para>
/// </remarks>
public interface IModuleLoader
{
    /// <summary>The import map in effect: the first registered map merged with the later ones, or null before one is registered.</summary>
    IImportMap? ImportMap { get; }

    /// <summary>
    /// Registers an import map from its JSON text (HTML "register an import map"): the first becomes the map, later ones merge into it
    /// without overriding what was already resolved or defined. Returns the warnings the parse and merge produced.
    /// </summary>
    /// <param name="json">The map text.</param>
    /// <param name="baseUrl">The base URL for relative addresses.</param>
    IReadOnlyList<string> RegisterImportMap(string json, Uri baseUrl);

    /// <summary>Resolves a module specifier against a referrer (HTML "resolve a module specifier"), recording it in the resolved module set.</summary>
    /// <param name="specifier">The specifier as written.</param>
    /// <param name="referrer">The importing script's URL.</param>
    /// <exception cref="ModuleResolutionException">The specifier cannot be resolved.</exception>
    Uri ResolveModuleSpecifier(string specifier, Uri referrer);

    /// <summary>
    /// Fetches one module (HTML "fetch a single module script"), memoised in the module map by URL and type. A failure (network error,
    /// bad status, wrong MIME type, integrity mismatch) is on the returned script's <see cref="ModuleScript.Error"/>, never thrown.
    /// </summary>
    /// <param name="request">The module.</param>
    /// <param name="destination">What the module is for.</param>
    /// <param name="referrer">The importing script's URL, sent as the referrer.</param>
    /// <param name="options">Fetch options; the first fetch of a module decides them.</param>
    /// <param name="cancellationToken">Cancels the caller's wait; the shared fetch continues.</param>
    ValueTask<ModuleScript> FetchModuleAsync(ModuleRequest request, ModuleDestination destination, Uri referrer, ModuleFetchOptions? options = null, CancellationToken cancellationToken = default);
}
