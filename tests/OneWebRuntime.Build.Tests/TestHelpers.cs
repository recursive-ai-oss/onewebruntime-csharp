using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

/// <summary>Reads the archive the build wrote.</summary>
internal sealed class Archive
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public Archive(string zipPath)
    {
        using ZipArchive z = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry e in z.Entries)
        {
            using var ms = new MemoryStream();
            using Stream s = e.Open();
            s.CopyTo(ms);
            _files[e.FullName] = ms.ToArray();
        }
    }

    public IEnumerable<string> Names => _files.Keys;

    public bool Has(string name) => _files.ContainsKey(name);

    public string Text(string name) => System.Text.Encoding.UTF8.GetString(_files[name]);

    public bool TryText(string name, out string text)
    {
        bool ok = _files.TryGetValue(name, out byte[]? b);
        text = ok ? System.Text.Encoding.UTF8.GetString(b!) : "";
        return ok;
    }
}

/// <summary>
/// A module host over the build's archive and import map, so a test can evaluate <c>import ... from "lit"</c> with OneEcma and no DOM.
/// Resolution follows the Import Maps algorithm in the form the build produces: scopes by longest prefix, then top-level imports.
/// </summary>
internal sealed class ImportMapHost : DefaultHost
{
    private readonly Archive _archive;
    private readonly List<(string Scope, Dictionary<string, string> Map)> _scopes = [];
    private readonly Dictionary<string, string> _imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _extra = new(StringComparer.Ordinal);

    public ImportMapHost(Archive archive, string importMapJson)
    {
        _archive = archive;
        using JsonDocument doc = JsonDocument.Parse(importMapJson);
        foreach (JsonProperty p in doc.RootElement.GetProperty("imports").EnumerateObject())
        {
            _imports[p.Name] = p.Value.GetString()!;
        }

        foreach (JsonProperty s in doc.RootElement.GetProperty("scopes").EnumerateObject())
        {
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonProperty p in s.Value.EnumerateObject())
            {
                m[p.Name] = p.Value.GetString()!;
            }

            _scopes.Add((s.Name, m));
        }

        _scopes.Sort((a, b) => b.Scope.Length.CompareTo(a.Scope.Length));
    }

    public ImportMapHost Add(string path, string source)
    {
        _extra[path] = source;
        return this;
    }

    public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
    {
        string? url = null;
        if (specifier.StartsWith('/'))
        {
            url = specifier;
        }
        else if (specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal))
        {
            url = new Uri(new Uri("http://h" + referrerId), specifier).AbsolutePath;
            url = Uri.UnescapeDataString(url);
        }
        else
        {
            foreach (var (scope, map) in _scopes)
            {
                if (referrerId is not null && referrerId.StartsWith(scope, StringComparison.Ordinal) && map.TryGetValue(specifier, out string? hit))
                {
                    url = hit;
                    break;
                }
            }

            if (url is null && !_imports.TryGetValue(specifier, out url))
            {
                return null;
            }
        }

        if (_extra.TryGetValue(url, out string? extra))
        {
            return new HostModule(url, extra);
        }

        return _archive.TryText(url.TrimStart('/'), out string text) ? new HostModule(url, text) : null;
    }
}
