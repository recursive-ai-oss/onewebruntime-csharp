using System;
using System.Collections.Generic;
using System.Text.Json;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// A module specifier could not be resolved (HTML §8.1.5.3 "resolve a module specifier": the algorithm throws a <c>TypeError</c>).
/// A script sees it as a <c>TypeError</c> with this message.
/// </summary>
public sealed class ModuleResolutionException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed to resolve and why.</param>
    public ModuleResolutionException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public ModuleResolutionException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed to resolve and why.</param>
    /// <param name="inner">The cause.</param>
    public ModuleResolutionException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// An import map (HTML §8.1.5.3, Import Maps): <c>imports</c> and <c>scopes</c> that rewrite module specifiers. Instances are the parsed,
/// normalised and sorted form; <see cref="Parse"/> never throws for a bad map, it reports warnings and ignores what it cannot use.
/// </summary>
/// <remarks>
/// URLs are <see cref="Uri"/> values, so normalisation (percent-encoding, dot segments) follows .NET's rules where they differ from the
/// URL Standard's in corner cases; resolution of ordinary absolute, root-relative and dot-relative specifiers agrees.
/// </remarks>
public sealed class ImportMap : IImportMap
{
    /// <summary>The largest import map text accepted, in UTF-16 code units; a bound on untrusted input.</summary>
    public const int MaxLength = 16 * 1024 * 1024;

    private readonly List<KeyValuePair<string, Uri?>> _imports;
    private readonly List<KeyValuePair<string, List<KeyValuePair<string, Uri?>>>> _scopes;

    private ImportMap(List<KeyValuePair<string, Uri?>> imports, List<KeyValuePair<string, List<KeyValuePair<string, Uri?>>>> scopes)
    {
        _imports = imports;
        _scopes = scopes;
    }

    /// <summary>An import map with no entries.</summary>
    public static ImportMap Empty => new([], []);

    /// <summary>True when the map has no <c>imports</c> and no <c>scopes</c>.</summary>
    public bool IsEmpty => _imports.Count == 0 && _scopes.Count == 0;

    /// <summary>The top-level specifier keys, longest first, as resolution tries them.</summary>
    public IEnumerable<string> ImportKeys
    {
        get
        {
            foreach (KeyValuePair<string, Uri?> e in _imports)
            {
                yield return e.Key;
            }
        }
    }

    /// <summary>The scope prefixes, longest first.</summary>
    public IEnumerable<string> ScopePrefixes
    {
        get
        {
            foreach (KeyValuePair<string, List<KeyValuePair<string, Uri?>>> e in _scopes)
            {
                yield return e.Key;
            }
        }
    }

    /// <summary>
    /// Parses an import map (HTML "parse an import map string", then "create an import map parse result"). A text that is not JSON, not an
    /// object, or whose <c>imports</c> or <c>scopes</c> are not objects gives an empty map and a warning; a bad entry is dropped with a warning.
    /// </summary>
    /// <param name="json">The map text.</param>
    /// <param name="baseUrl">The URL relative addresses resolve against: the document's base URL for an inline map.</param>
    /// <param name="warnings">Receives the warnings, in order.</param>
    public static ImportMap Parse(string json, Uri baseUrl, IList<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentNullException.ThrowIfNull(warnings);
        if (json.Length > MaxLength)
        {
            warnings.Add("The import map is larger than " + MaxLength + " characters and was ignored.");
            return Empty;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException e)
        {
            warnings.Add("The import map is not valid JSON: " + e.Message);
            return Empty;
        }
        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                warnings.Add("The import map must be a JSON object.");
                return Empty;
            }
            var imports = new List<KeyValuePair<string, Uri?>>();
            var scopes = new List<KeyValuePair<string, List<KeyValuePair<string, Uri?>>>>();
            foreach (JsonProperty p in root.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "imports":
                        if (p.Value.ValueKind != JsonValueKind.Object)
                        {
                            warnings.Add("The \"imports\" of an import map must be an object.");
                            return Empty;
                        }
                        imports = SortAndNormalize(p.Value, baseUrl, warnings);
                        break;
                    case "scopes":
                        if (p.Value.ValueKind != JsonValueKind.Object)
                        {
                            warnings.Add("The \"scopes\" of an import map must be an object.");
                            return Empty;
                        }
                        scopes = SortAndNormalizeScopes(p.Value, baseUrl, warnings);
                        break;
                    case "integrity":
                        break;
                    default:
                        warnings.Add("The import map has an unknown top-level key \"" + p.Name + "\".");
                        break;
                }
            }
            return new ImportMap(imports, scopes);
        }
    }

    // HTML "parse a URL-like import specifier": a path starting with /, ./ or ../ against the base, or an absolute URL; else null.
    private static Uri? ParseUrlLike(string specifier, Uri baseUrl)
    {
        if (specifier.StartsWith('/') || specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal))
        {
            return Uri.TryCreate(baseUrl, specifier, out Uri? rel) ? rel : null;
        }
        return Uri.TryCreate(specifier, UriKind.Absolute, out Uri? abs) ? abs : null;
    }

    private static List<KeyValuePair<string, Uri?>> SortAndNormalize(JsonElement obj, Uri baseUrl, IList<string> warnings)
    {
        var normalized = new Dictionary<string, Uri?>(StringComparer.Ordinal);
        foreach (JsonProperty p in obj.EnumerateObject())
        {
            if (p.Name.Length == 0)
            {
                warnings.Add("The import map has an empty specifier key.");
                continue;
            }
            string key = ParseUrlLike(p.Name, baseUrl)?.AbsoluteUri ?? p.Name;
            if (p.Value.ValueKind != JsonValueKind.String)
            {
                warnings.Add("The address of \"" + p.Name + "\" must be a string.");
                normalized[key] = null;
                continue;
            }
            Uri? address = ParseUrlLike(p.Value.GetString()!, baseUrl);
            if (address is null)
            {
                warnings.Add("The address \"" + p.Value.GetString() + "\" of \"" + p.Name + "\" is not a valid URL.");
                normalized[key] = null;
                continue;
            }
            if (key.EndsWith('/') && !address.AbsoluteUri.EndsWith('/'))
            {
                warnings.Add("The address of \"" + p.Name + "\" must end with a slash because the specifier does.");
                normalized[key] = null;
                continue;
            }
            normalized[key] = address;
        }
        var list = new List<KeyValuePair<string, Uri?>>(normalized);
        list.Sort(static (a, b) => string.CompareOrdinal(b.Key, a.Key));
        return list;
    }

    private static List<KeyValuePair<string, List<KeyValuePair<string, Uri?>>>> SortAndNormalizeScopes(JsonElement obj, Uri baseUrl, IList<string> warnings)
    {
        var normalized = new Dictionary<string, List<KeyValuePair<string, Uri?>>>(StringComparer.Ordinal);
        foreach (JsonProperty p in obj.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object)
            {
                warnings.Add("The scope \"" + p.Name + "\" must be an object.");
                return [];
            }
            if (!Uri.TryCreate(baseUrl, p.Name, out Uri? prefix))
            {
                warnings.Add("The scope prefix \"" + p.Name + "\" is not a valid URL.");
                continue;
            }
            normalized[prefix.AbsoluteUri] = SortAndNormalize(p.Value, baseUrl, warnings);
        }
        var list = new List<KeyValuePair<string, List<KeyValuePair<string, Uri?>>>>(normalized);
        list.Sort(static (a, b) => string.CompareOrdinal(b.Key, a.Key));
        return list;
    }

    private static bool IsSpecial(Uri u) => u.Scheme is "http" or "https" or "ws" or "wss" or "ftp" or "file";

    /// <summary>
    /// Resolves a module specifier (HTML "resolve a module specifier" steps 3–13): the first scope whose prefix matches the referrer, then
    /// the top-level imports, then the specifier itself when it is a URL.
    /// </summary>
    /// <param name="specifier">The specifier as written in the import.</param>
    /// <param name="referrer">The URL of the importing script (its base URL).</param>
    /// <returns>The module's URL.</returns>
    /// <exception cref="ModuleResolutionException">The specifier is bare and unmapped, or maps to nothing usable.</exception>
    public Uri Resolve(string specifier, Uri referrer)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        ArgumentNullException.ThrowIfNull(referrer);
        Uri? asUrl = ParseUrlLike(specifier, referrer);
        string normalized = asUrl?.AbsoluteUri ?? specifier;
        string referrerText = referrer.AbsoluteUri;
        foreach (KeyValuePair<string, List<KeyValuePair<string, Uri?>>> scope in _scopes)
        {
            if (scope.Key == referrerText || (scope.Key.EndsWith('/') && referrerText.StartsWith(scope.Key, StringComparison.Ordinal)))
            {
                Uri? hit = ResolveImportsMatch(normalized, asUrl, scope.Value);
                if (hit is not null)
                {
                    return hit;
                }
            }
        }
        Uri? top = ResolveImportsMatch(normalized, asUrl, _imports);
        if (top is not null)
        {
            return top;
        }
        if (asUrl is not null)
        {
            return asUrl;
        }
        throw new ModuleResolutionException("Failed to resolve module specifier '" + specifier + "'. Relative references must start with \"/\", \"./\" or \"../\", and a bare specifier needs an import map entry.");
    }

    // HTML "resolve an imports match".
    private static Uri? ResolveImportsMatch(string normalized, Uri? asUrl, List<KeyValuePair<string, Uri?>> map)
    {
        foreach (KeyValuePair<string, Uri?> entry in map)
        {
            if (entry.Key == normalized)
            {
                return entry.Value ?? throw new ModuleResolutionException("The import map blocks the specifier '" + normalized + "' (its address is invalid).");
            }
            if (entry.Key.EndsWith('/') && normalized.StartsWith(entry.Key, StringComparison.Ordinal) && (asUrl is null || IsSpecial(asUrl)))
            {
                Uri address = entry.Value ?? throw new ModuleResolutionException("The import map blocks the specifier prefix '" + entry.Key + "' (its address is invalid).");
                string afterPrefix = normalized[entry.Key.Length..];
                if (!Uri.TryCreate(address, afterPrefix, out Uri? url))
                {
                    throw new ModuleResolutionException("The specifier '" + normalized + "' does not resolve against the address of '" + entry.Key + "'.");
                }
                if (!url.AbsoluteUri.StartsWith(address.AbsoluteUri, StringComparison.Ordinal))
                {
                    throw new ModuleResolutionException("The specifier '" + normalized + "' backtracks out of the address of '" + entry.Key + "'.");
                }
                return url;
            }
        }
        return null;
    }

    /// <summary>
    /// Merges a later import map into this one (HTML "merge existing and new import maps"): an entry the page has already used to
    /// resolve a specifier, or that the existing map already has, is ignored with a warning; the rest are added.
    /// </summary>
    /// <param name="added">The map to add; consumed.</param>
    /// <param name="resolved">The (referrer URL, normalised specifier) pairs resolved so far.</param>
    /// <param name="warnings">Receives a warning for each ignored entry.</param>
    /// <returns>The merged map.</returns>
    public ImportMap Merge(ImportMap added, IReadOnlyCollection<(string Referrer, string Specifier)> resolved, IList<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(added);
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(warnings);
        var scopes = new Dictionary<string, List<KeyValuePair<string, Uri?>>>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, List<KeyValuePair<string, Uri?>>> s in _scopes)
        {
            scopes[s.Key] = [.. s.Value];
        }
        foreach (KeyValuePair<string, List<KeyValuePair<string, Uri?>>> scope in added._scopes)
        {
            var newEntries = new List<KeyValuePair<string, Uri?>>(scope.Value);
            foreach ((string referrer, string specifier) in resolved)
            {
                if (referrer == scope.Key || (scope.Key.EndsWith('/') && referrer.StartsWith(scope.Key, StringComparison.Ordinal)))
                {
                    DropUsed(newEntries, specifier, warnings);
                }
            }
            if (scopes.TryGetValue(scope.Key, out List<KeyValuePair<string, Uri?>>? existing))
            {
                MergeInto(existing, newEntries, warnings);
            }
            else
            {
                scopes[scope.Key] = newEntries;
            }
        }
        var imports = new List<KeyValuePair<string, Uri?>>(_imports);
        var addedImports = new List<KeyValuePair<string, Uri?>>(added._imports);
        foreach ((_, string specifier) in resolved)
        {
            DropUsed(addedImports, specifier, warnings);
        }
        MergeInto(imports, addedImports, warnings);
        var scopeList = new List<KeyValuePair<string, List<KeyValuePair<string, Uri?>>>>();
        foreach (KeyValuePair<string, List<KeyValuePair<string, Uri?>>> s in scopes)
        {
            s.Value.Sort(static (a, b) => string.CompareOrdinal(b.Key, a.Key));
            scopeList.Add(s);
        }
        scopeList.Sort(static (a, b) => string.CompareOrdinal(b.Key, a.Key));
        imports.Sort(static (a, b) => string.CompareOrdinal(b.Key, a.Key));
        return new ImportMap(imports, scopeList);
    }

    private static void DropUsed(List<KeyValuePair<string, Uri?>> entries, string resolvedSpecifier, IList<string> warnings)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            string key = entries[i].Key;
            if (key == resolvedSpecifier || (key.EndsWith('/') && resolvedSpecifier.StartsWith(key, StringComparison.Ordinal)))
            {
                warnings.Add("An import map rule for '" + key + "' was ignored because a module with that specifier was already resolved.");
                entries.RemoveAt(i);
            }
        }
    }

    private static void MergeInto(List<KeyValuePair<string, Uri?>> existing, List<KeyValuePair<string, Uri?>> added, IList<string> warnings)
    {
        foreach (KeyValuePair<string, Uri?> e in added)
        {
            bool present = false;
            foreach (KeyValuePair<string, Uri?> x in existing)
            {
                if (x.Key == e.Key)
                {
                    present = true;
                    break;
                }
            }
            if (present)
            {
                warnings.Add("An import map rule for '" + e.Key + "' was ignored because an earlier import map already has it.");
            }
            else
            {
                existing.Add(e);
            }
        }
    }
}
