using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Build.Npm;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

/// <summary>An in-memory npm registry: packuments in the registry's abbreviated form and real <c>.tgz</c> tarballs with correct integrity.</summary>
internal sealed class FakeRegistry : IPackageSource
{
    private readonly Dictionary<string, SortedDictionary<string, Entry>> _packages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _tarballs = new(StringComparer.Ordinal);

    public int PackumentRequests { get; private set; }

    public int TarballRequests { get; private set; }

    /// <summary>Replaces the bytes served for a tarball URL after its integrity was recorded.</summary>
    public Func<string, byte[], byte[]>? Tamper { get; set; }

    private sealed record Entry(string Version, string Tarball, string Integrity, Dictionary<string, string> Deps, Dictionary<string, string> Optional, Dictionary<string, string> Peers, HashSet<string> OptionalPeers, bool PlatformRestricted);

    public void Add(string name, string version, IDictionary<string, string>? files = null, IDictionary<string, string>? deps = null, string? manifestExtra = null,
        IDictionary<string, string>? optional = null, IDictionary<string, string>? peers = null, IEnumerable<string>? optionalPeers = null, bool platformRestricted = false)
    {
        var all = new Dictionary<string, string>(files ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        if (!all.ContainsKey("package.json"))
        {
            var sb = new StringBuilder("{\"name\":" + JsonSerializer.Serialize(name) + ",\"version\":\"" + version + "\"");
            if (manifestExtra is not null)
            {
                sb.Append(',').Append(manifestExtra);
            }

            sb.Append('}');
            all["package.json"] = sb.ToString();
        }

        byte[] tgz = MakeTarball(all.Select(kv => (kv.Key, System.Text.Encoding.UTF8.GetBytes(kv.Value))));
        AddRaw(name, version, tgz, deps, optional, peers, optionalPeers, platformRestricted);
    }

    public void AddRaw(string name, string version, byte[] tgz, IDictionary<string, string>? deps = null, IDictionary<string, string>? optional = null,
        IDictionary<string, string>? peers = null, IEnumerable<string>? optionalPeers = null, bool platformRestricted = false)
    {
        string url = "https://registry.test/" + name + "/-/" + version + ".tgz";
        string integrity = "sha512-" + Convert.ToBase64String(SHA512.HashData(tgz));
        _tarballs[url] = tgz;
        if (!_packages.TryGetValue(name, out SortedDictionary<string, Entry>? versions))
        {
            _packages[name] = versions = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        }

        versions[version] = new Entry(version, url, integrity, new(deps ?? new Dictionary<string, string>()), new(optional ?? new Dictionary<string, string>()),
            new(peers ?? new Dictionary<string, string>()), [.. optionalPeers ?? []], platformRestricted);
    }

    public Task<byte[]> GetPackumentAsync(string name, CancellationToken cancellationToken)
    {
        PackumentRequests++;
        if (!_packages.TryGetValue(name, out SortedDictionary<string, Entry>? versions))
        {
            throw new NpmBuildException("OWRN012", "The registry has no '" + name + "' (404).");
        }

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("name", name);
            SemVer? latest = null;
            foreach (string v in versions.Keys)
            {
                SemVer sv = SemVer.Parse(v);
                if (!sv.IsPrerelease && (latest is null || sv.CompareTo(latest) > 0))
                {
                    latest = sv;
                }
            }

            w.WriteStartObject("dist-tags");
            if (latest is not null)
            {
                w.WriteString("latest", latest.ToString());
            }

            w.WriteEndObject();
            w.WriteStartObject("versions");
            foreach (var (v, e) in versions)
            {
                w.WriteStartObject(v);
                w.WriteString("name", name);
                w.WriteString("version", v);
                WriteMap(w, "dependencies", e.Deps);
                WriteMap(w, "optionalDependencies", e.Optional);
                WriteMap(w, "peerDependencies", e.Peers);
                if (e.OptionalPeers.Count > 0)
                {
                    w.WriteStartObject("peerDependenciesMeta");
                    foreach (string p in e.OptionalPeers)
                    {
                        w.WriteStartObject(p);
                        w.WriteBoolean("optional", true);
                        w.WriteEndObject();
                    }

                    w.WriteEndObject();
                }

                if (e.PlatformRestricted)
                {
                    w.WriteStartArray("os");
                    w.WriteStringValue("plan9");
                    w.WriteEndArray();
                }

                w.WriteStartObject("dist");
                w.WriteString("tarball", e.Tarball);
                w.WriteString("integrity", e.Integrity);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Task.FromResult(ms.ToArray());
    }

    public Task<byte[]> GetTarballAsync(string url, string cacheKey, CancellationToken cancellationToken)
    {
        TarballRequests++;
        byte[] data = _tarballs[url];
        return Task.FromResult(Tamper is null ? data : Tamper(url, data));
    }

    private static void WriteMap(Utf8JsonWriter w, string name, Dictionary<string, string> map)
    {
        if (map.Count == 0)
        {
            return;
        }

        w.WriteStartObject(name);
        foreach (var (k, v) in map)
        {
            w.WriteString(k, v);
        }

        w.WriteEndObject();
    }

    /// <summary>A gzip tarball with the entries under <c>package/</c>.</summary>
    public static byte[] MakeTarball(IEnumerable<(string Path, byte[] Data)> files, string top = "package/")
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var tar = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var (path, data) in files)
            {
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, top + path) { DataStream = new MemoryStream(data) });
            }
        }

        return ms.ToArray();
    }

    /// <summary>A gzip tarball built from raw entries, including hostile ones.</summary>
    public static byte[] MakeRawTarball(params TarEntry[] entries)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var tar = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (TarEntry e in entries)
            {
                tar.WriteEntry(e);
            }
        }

        return ms.ToArray();
    }
}
