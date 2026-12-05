using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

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
    /// <returns>The resolved URL, or <c>null</c> when the specifier is a bare specifier no map entry covers.</returns>
    Uri? Resolve(string specifier, Uri referrer);
}

/// <summary>
/// Fetches modules for a document or worker (HTML §8.1.5 "Module scripts", "fetch a module script graph") and owns its module map.
/// </summary>
/// <remarks>
/// <para>The loader resolves every network request through the host's resolver. A module graph is fetched completely, with every
/// dependency, before it is handed to the engine, because the engine's module host interface resolves imports synchronously; dynamic
/// <c>import()</c> awaits a graph fetch and then evaluates.</para>
/// <para>Threading: event-loop thread only; the returned tasks complete on the loop's context.</para>
/// </remarks>
public interface IModuleLoader
{
    /// <summary>The import map in effect, or null before one is registered. Registering is allowed until the first module load (HTML "register an import map").</summary>
    IImportMap? ImportMap { get; }

    /// <summary>Registers an import map from its JSON text and base URL. Returns the warnings the parse produced (reported to the console by the caller).</summary>
    IReadOnlyList<string> RegisterImportMap(string json, Uri baseUrl);

    /// <summary>
    /// Fetches the module script and all of its static dependencies, recursively, filling the module map.
    /// A failure of the root or any dependency is reported on the returned script's <see cref="ModuleScript.Error"/>.
    /// </summary>
    /// <param name="root">The module to fetch.</param>
    /// <param name="destination">What the graph is for.</param>
    /// <param name="referrer">The URL of the importing script, or the document's URL.</param>
    /// <param name="cancellationToken">Cancels pending fetches.</param>
    ValueTask<ModuleScript> FetchModuleGraphAsync(ModuleRequest root, ModuleDestination destination, Uri referrer, CancellationToken cancellationToken);

    /// <summary>
    /// Returns an already fetched module from the module map, or null. The engine's synchronous import resolution reads this.
    /// </summary>
    ModuleScript? TryGetFetched(ModuleRequest request);
}
