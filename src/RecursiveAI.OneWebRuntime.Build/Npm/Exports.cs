using System;
using System.Collections.Generic;
using System.Text.Json;

namespace RecursiveAI.OneWebRuntime.Build.Npm;

/// <summary>The parts of a <c>package.json</c> the build reads (npm package.json docs; Node.js package docs for <c>exports</c> and <c>imports</c>).</summary>
internal sealed class PackageManifest : IDisposable
{
    private readonly JsonDocument _doc;

    private PackageManifest(JsonDocument doc) => _doc = doc;

    public JsonElement Root => _doc.RootElement;

    public string? Name => Str("name");

    public string? Version => Str("version");

    /// <summary><c>module</c> or <c>commonjs</c> when the package says; otherwise null.</summary>
    public string? Type => Str("type");

    public string? Main => Str("main");

    public string? ModuleField => Str("module");

    /// <summary>The <c>browser</c> field when it is a string (an alternative entry point).</summary>
    public string? BrowserEntry => Root.TryGetProperty("browser", out JsonElement b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;

    public string? Types => Str("types") ?? Str("typings");

    public string? CustomElements => Str("customElements");

    public JsonElement? Exports => Root.TryGetProperty("exports", out JsonElement e) && e.ValueKind != JsonValueKind.Undefined ? e : null;

    public JsonElement? Imports => Root.TryGetProperty("imports", out JsonElement e) && e.ValueKind == JsonValueKind.Object ? e : null;

    /// <summary>The <c>browser</c> field when it is an object: file or module replacements (null value = <c>false</c> = an empty module).</summary>
    public Dictionary<string, string?> BrowserMap
    {
        get
        {
            var map = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (Root.TryGetProperty("browser", out JsonElement b) && b.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in b.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                    {
                        map[p.Name] = p.Value.GetString();
                    }
                    else if (p.Value.ValueKind == JsonValueKind.False)
                    {
                        map[p.Name] = null;
                    }
                }
            }

            return map;
        }
    }

    public static PackageManifest Parse(ReadOnlyMemory<byte> json)
    {
        // Strings are read with GetString, which throws on invalid UTF-8; reject such a file up front with the typed error.
        if (!System.Text.Unicode.Utf8.IsValid(json.Span))
        {
            throw new NpmBuildException("OWRN002", "package.json is not valid UTF-8.");
        }

        try
        {
            JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw new NpmBuildException("OWRN002", "package.json is not a JSON object.");
            }

            return new PackageManifest(doc);
        }
        catch (JsonException e)
        {
            throw new NpmBuildException("OWRN002", "package.json is not valid JSON: " + e.Message, e);
        }
    }

    public void Dispose() => _doc.Dispose();

    private string? Str(string name) => Root.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
}

/// <summary>Package <c>exports</c> and <c>imports</c> resolution as the Node.js package documentation specifies it (PACKAGE_EXPORTS_RESOLVE, PACKAGE_TARGET_RESOLVE).</summary>
internal static class ExportsResolver
{
    private const string Sentinel = "\u0001";

    /// <summary>Resolves a subpath (<c>.</c> or <c>./x</c>) of an <c>exports</c> value. Returns null when the subpath is not exported under the given conditions.</summary>
    public static string? ResolveExport(JsonElement exports, string subpath, ISet<string> conditions) =>
        ResolveMap(ExportsMap(exports), subpath, conditions);

    /// <summary>Resolves an <c>imports</c> specifier such as <c>#internal</c>. The result may be a package-relative path or a bare specifier.</summary>
    public static string? ResolveImport(JsonElement imports, string specifier, ISet<string> conditions) =>
        ResolveMap(imports, specifier, conditions);

    /// <summary>Every (subpath, target, from a pattern) triple the <c>exports</c> value offers, with patterns expanded against <paramref name="files"/>.</summary>
    public static IEnumerable<(string Subpath, string Target, bool IsPattern)> Expand(JsonElement exports, ISet<string> conditions, IReadOnlyCollection<string> files)
    {
        JsonElement map = ExportsMap(exports);
        if (map.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        foreach (JsonProperty entry in map.EnumerateObject())
        {
            string key = entry.Name;
            int star = key.IndexOf('*', StringComparison.Ordinal);
            if (star < 0)
            {
                string? t = ResolveTarget(entry.Value, null, conditions);
                if (t is not null && t.StartsWith("./", StringComparison.Ordinal))
                {
                    yield return (key, t, false);
                }

                continue;
            }

            string? pattern = ResolveTarget(entry.Value, Sentinel, conditions);
            if (pattern is null || !pattern.StartsWith("./", StringComparison.Ordinal))
            {
                continue;
            }

            int sIdx = pattern.IndexOf(Sentinel, StringComparison.Ordinal);
            if (sIdx < 0)
            {
                continue;
            }

            string prefix = pattern[2..sIdx];
            string suffix = pattern[(sIdx + 1)..];
            if (suffix.Contains(Sentinel, StringComparison.Ordinal))
            {
                continue;
            }

            string keyPrefix = key[..star], keySuffix = key[(star + 1)..];
            foreach (string f in files)
            {
                if (f.Length > prefix.Length + suffix.Length && f.StartsWith(prefix, StringComparison.Ordinal) && f.EndsWith(suffix, StringComparison.Ordinal) && !f.Contains("node_modules/", StringComparison.Ordinal))
                {
                    string middle = f.Substring(prefix.Length, f.Length - prefix.Length - suffix.Length);
                    yield return (keyPrefix + middle + keySuffix, "./" + f, true);
                }
            }
        }
    }

    private static JsonElement ExportsMap(JsonElement exports)
    {
        // Sugar: a string, an array, or an object of conditions is the target of ".".
        if (exports.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in exports.EnumerateObject())
            {
                return p.Name.StartsWith('.') ? exports : Wrap(exports);
            }

            return exports;
        }

        return Wrap(exports);
    }

    private static JsonElement Wrap(JsonElement target)
    {
        using var ms = new System.IO.MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WritePropertyName(".");
            target.WriteTo(w);
            w.WriteEndObject();
        }

        using JsonDocument d = JsonDocument.Parse(ms.ToArray());
        return d.RootElement.Clone();
    }

    private static string? ResolveMap(JsonElement map, string key, ISet<string> conditions)
    {
        if (map.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!key.Contains('*', StringComparison.Ordinal) && map.TryGetProperty(key, out JsonElement exact))
        {
            return ResolveTarget(exact, null, conditions);
        }

        string? bestKey = null;
        JsonElement bestValue = default;
        string bestMatch = "";
        foreach (JsonProperty p in map.EnumerateObject())
        {
            int star = p.Name.IndexOf('*', StringComparison.Ordinal);
            if (star < 0 || star != p.Name.LastIndexOf('*'))
            {
                continue;
            }

            string prefix = p.Name[..star], suffix = p.Name[(star + 1)..];
            if (key.Length >= p.Name.Length && key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith(suffix, StringComparison.Ordinal) && (bestKey is null || ComparePatternKeys(p.Name, bestKey) < 0))
            {
                bestKey = p.Name;
                bestValue = p.Value;
                bestMatch = key.Substring(prefix.Length, key.Length - prefix.Length - suffix.Length);
            }
        }

        return bestKey is null ? null : ResolveTarget(bestValue, bestMatch, conditions);
    }

    // PATTERN_KEY_COMPARE: the key with the longer prefix before '*' wins, then the longer key.
    private static int ComparePatternKeys(string a, string b)
    {
        int ba = a.IndexOf('*', StringComparison.Ordinal) + 1, bb = b.IndexOf('*', StringComparison.Ordinal) + 1;
        if (ba != bb)
        {
            return bb.CompareTo(ba);
        }

        return b.Length.CompareTo(a.Length);
    }

    private static string? ResolveTarget(JsonElement target, string? patternMatch, ISet<string> conditions)
    {
        switch (target.ValueKind)
        {
            case JsonValueKind.String:
                string s = target.GetString()!;
                if (s.Contains("/../", StringComparison.Ordinal) || s.Contains("/./", StringComparison.Ordinal) || s.EndsWith("/..", StringComparison.Ordinal))
                {
                    return null; // an invalid target never resolves (Node: Invalid Package Target)
                }

                return patternMatch is null ? s : s.Replace("*", patternMatch, StringComparison.Ordinal);
            case JsonValueKind.Array:
                foreach (JsonElement item in target.EnumerateArray())
                {
                    string? r = ResolveTarget(item, patternMatch, conditions);
                    if (r is not null)
                    {
                        return r;
                    }
                }

                return null;
            case JsonValueKind.Object:
                foreach (JsonProperty p in target.EnumerateObject())
                {
                    if (p.Name == "default" || conditions.Contains(p.Name))
                    {
                        string? r = ResolveTarget(p.Value, patternMatch, conditions);
                        if (r is not null)
                        {
                            return r;
                        }

                        if (p.Value.ValueKind == JsonValueKind.Null)
                        {
                            return null; // an explicit null blocks the subpath
                        }
                    }
                }

                return null;
            default:
                return null;
        }
    }
}

/// <summary>Package-relative path arithmetic. Paths use <c>/</c>, have no leading slash and never contain <c>..</c> after normalisation.</summary>
internal static class PkgPath
{
    /// <summary>Joins <paramref name="rel"/> onto the directory of <paramref name="fromFile"/> and normalises. Returns null when the result leaves the package.</summary>
    public static string? Resolve(string fromFile, string rel)
    {
        var stack = new List<string>();
        if (!rel.StartsWith('/'))
        {
            string[] dir = fromFile.Split('/');
            for (int i = 0; i < dir.Length - 1; i++)
            {
                stack.Add(dir[i]);
            }
        }

        return Apply(stack, rel);
    }

    /// <summary>Normalises a package-relative path such as <c>./lib/../x.js</c>; null when it leaves the package.</summary>
    public static string? Normalize(string rel) => Apply([], rel);

    private static string? Apply(List<string> stack, string rel)
    {
        foreach (string seg in rel.Split('/'))
        {
            if (seg is "" or ".")
            {
                continue;
            }

            if (seg == "..")
            {
                if (stack.Count == 0)
                {
                    return null;
                }

                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                stack.Add(seg);
            }
        }

        return string.Join('/', stack);
    }

    /// <summary>The relative specifier from <paramref name="fromFile"/> to <paramref name="target"/>, always starting with <c>./</c> or <c>../</c>.</summary>
    public static string Relative(string fromFile, string target)
    {
        string[] from = fromFile.Split('/');
        string[] to = target.Split('/');
        int common = 0;
        while (common < from.Length - 1 && common < to.Length - 1 && from[common] == to[common])
        {
            common++;
        }

        var parts = new List<string>();
        for (int i = common; i < from.Length - 1; i++)
        {
            parts.Add("..");
        }

        for (int i = common; i < to.Length; i++)
        {
            parts.Add(to[i]);
        }

        string r = string.Join('/', parts);
        return r.StartsWith("..", StringComparison.Ordinal) ? r : "./" + r;
    }
}
