using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Build.Npm;

/// <summary>One published version of a package, from the registry's abbreviated metadata (npm registry API).</summary>
internal sealed class VersionInfo
{
    public required string Name { get; init; }

    public required string VersionText { get; init; }

    public required SemVer Version { get; init; }

    public SortedDictionary<string, string> Dependencies { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, string> OptionalDependencies { get; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, string> PeerDependencies { get; } = new(StringComparer.Ordinal);

    public SortedSet<string> OptionalPeers { get; } = new(StringComparer.Ordinal);

    /// <summary>True when the version names an <c>os</c> or <c>cpu</c> list: a platform-specific binary, not usable here.</summary>
    public bool PlatformRestricted { get; set; }

    public string? Tarball { get; set; }

    public string? Integrity { get; set; }


    public string Key => Name + "@" + VersionText;
}

/// <summary>The registry document of one package: dist-tags and versions.</summary>
internal sealed class Packument
{
    public required string Name { get; init; }

    public Dictionary<string, string> DistTags { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, VersionInfo> Versions { get; } = new(StringComparer.Ordinal);

    public const int MaxBytes = 128 * 1024 * 1024;

    public static Packument Parse(string name, ReadOnlyMemory<byte> json)
    {
        if (!System.Text.Unicode.Utf8.IsValid(json.Span))
        {
            throw new NpmBuildException("OWRN010", "The registry returned text for '" + name + "' that is not valid UTF-8.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException e)
        {
            throw new NpmBuildException("OWRN010", "The registry returned invalid JSON for '" + name + "': " + e.Message, e);
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new NpmBuildException("OWRN010", "The registry document for '" + name + "' is not an object.");
            }

            var p = new Packument { Name = name };
            if (root.TryGetProperty("dist-tags", out JsonElement tags) && tags.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty t in tags.EnumerateObject())
                {
                    if (t.Value.ValueKind == JsonValueKind.String)
                    {
                        p.DistTags[t.Name] = t.Value.GetString()!;
                    }
                }
            }

            if (root.TryGetProperty("versions", out JsonElement versions) && versions.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty v in versions.EnumerateObject())
                {
                    if (v.Value.ValueKind != JsonValueKind.Object || !SemVer.TryParse(v.Name, out SemVer sv))
                    {
                        continue;
                    }

                    var info = new VersionInfo { Name = name, VersionText = v.Name, Version = sv };
                    ReadMap(v.Value, "dependencies", info.Dependencies);
                    ReadMap(v.Value, "optionalDependencies", info.OptionalDependencies);
                    ReadMap(v.Value, "peerDependencies", info.PeerDependencies);
                    if (v.Value.TryGetProperty("peerDependenciesMeta", out JsonElement meta) && meta.ValueKind == JsonValueKind.Object)
                    {
                        foreach (JsonProperty m in meta.EnumerateObject())
                        {
                            if (m.Value.ValueKind == JsonValueKind.Object && m.Value.TryGetProperty("optional", out JsonElement o) && o.ValueKind == JsonValueKind.True)
                            {
                                info.OptionalPeers.Add(m.Name);
                            }
                        }
                    }

                    info.PlatformRestricted = v.Value.TryGetProperty("os", out _) || v.Value.TryGetProperty("cpu", out _);
                    if (v.Value.TryGetProperty("dist", out JsonElement dist) && dist.ValueKind == JsonValueKind.Object)
                    {
                        info.Tarball = Str(dist, "tarball");
                        info.Integrity = Str(dist, "integrity");
                    }

                    p.Versions[v.Name] = info;
                }
            }

            return p;
        }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static void ReadMap(JsonElement o, string name, SortedDictionary<string, string> into)
    {
        if (o.TryGetProperty(name, out JsonElement m) && m.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty d in m.EnumerateObject())
            {
                if (d.Value.ValueKind == JsonValueKind.String)
                {
                    into[d.Name] = d.Value.GetString()!;
                }
            }
        }
    }
}

/// <summary>Where packuments and tarballs come from: the registry, a cache, or a test fixture.</summary>
internal interface IPackageSource
{
    /// <summary>Fetches the metadata document of a package as JSON bytes.</summary>
    /// <exception cref="NpmBuildException">The package does not exist, or the source cannot be reached (OWRN010) or lacks it offline (OWRN011).</exception>
    Task<byte[]> GetPackumentAsync(string name, CancellationToken cancellationToken);

    /// <summary>Fetches a tarball by URL. The caller verifies integrity.</summary>
    Task<byte[]> GetTarballAsync(string url, string cacheKey, CancellationToken cancellationToken);
}

/// <summary>Subresource-integrity strings (<c>sha512-&lt;base64&gt;</c>) as the registry publishes them in <c>dist.integrity</c>.</summary>
internal static class Integrity
{
    /// <summary>The integrity to record for a version: its SRI value. Versions that only carry the legacy SHA-1 <c>shasum</c> are refused by the caller, because SHA-1 is not a sufficient check.</summary>
    public static string? For(VersionInfo v) => string.IsNullOrEmpty(v.Integrity) ? null : v.Integrity;

    /// <summary>Checks <paramref name="data"/> against an SRI string. With several hashes the strongest known algorithm decides (SRI §3.3.3).</summary>
    public static bool Verify(ReadOnlySpan<byte> data, string integrity)
    {
        string? bestAlg = null;
        string? bestValue = null;
        int bestRank = -1;
        foreach (string token in integrity.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int dash = token.IndexOf('-', StringComparison.Ordinal);
            if (dash <= 0)
            {
                continue;
            }

            string alg = token[..dash];
            int rank = alg switch { "sha512" => 3, "sha384" => 2, "sha256" => 1, _ => -1 };
            if (rank > bestRank)
            {
                bestRank = rank;
                bestAlg = alg;
                bestValue = token[(dash + 1)..];
            }
        }

        if (bestAlg is null || bestValue is null)
        {
            return false;
        }

        // Options after '?' are not part of the digest.
        int q = bestValue.IndexOf('?', StringComparison.Ordinal);
        if (q >= 0)
        {
            bestValue = bestValue[..q];
        }

        byte[] actual = bestAlg switch
        {
            "sha512" => SHA512.HashData(data),
            "sha384" => SHA384.HashData(data),
            _ => SHA256.HashData(data),
        };
        try
        {
            return CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(bestValue));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>A file-system-safe name for an integrity value, used as the tarball cache key.</summary>
    public static string CacheKey(string integrity)
    {
        byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes(integrity));
        return Convert.ToHexStringLower(h);
    }
}

/// <summary>Talks to an npm registry over HTTP (registry API: <c>GET /{name}</c> with the abbreviated-metadata media type, tarballs from <c>dist.tarball</c>).</summary>
internal sealed class HttpPackageSource : IPackageSource, IDisposable
{
    private const long MaxTarballBytes = 512L * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly Uri _registry;

    public HttpPackageSource(string registry, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(registry.EndsWith('/') ? registry : registry + "/", UriKind.Absolute, out Uri? uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
        {
            throw new NpmBuildException("OWRN010", "The registry '" + registry + "' is not an http(s) URL.");
        }

        _registry = uri;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("OneWebRuntime-Build/1");
    }

    public async Task<byte[]> GetPackumentAsync(string name, CancellationToken cancellationToken)
    {
        // Scoped names keep the '@' and encode the '/' (registry API).
        var url = new Uri(_registry, name.Replace("/", "%2f", StringComparison.Ordinal));
        return await GetBytesAsync(url, "application/vnd.npm.install-v1+json; q=1.0, application/json; q=0.8", Packument.MaxBytes, "'" + name + "'", cancellationToken).ConfigureAwait(false);
    }

    public Task<byte[]> GetTarballAsync(string url, string cacheKey, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
        {
            throw new NpmBuildException("OWRN010", "The tarball URL '" + url + "' is not an http(s) URL.");
        }

        return GetBytesAsync(uri, "application/octet-stream", MaxTarballBytes, url, cancellationToken);
    }

    private async Task<byte[]> GetBytesAsync(Uri url, string accept, long maxBytes, string what, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Accept", accept);
                using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    throw new NpmBuildException("OWRN012", "The registry has no " + what + " (404).");
                }

                if ((int)resp.StatusCode >= 500)
                {
                    last = new HttpRequestException("HTTP " + (int)resp.StatusCode);
                    await Task.Delay(TimeSpan.FromMilliseconds(300 * (attempt + 1)), ct).ConfigureAwait(false);
                    continue;
                }

                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentLength > maxBytes)
                {
                    throw new NpmBuildException("OWRN031", "The response for " + what + " is larger than the limit of " + maxBytes + " bytes.");
                }

                using Stream s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var ms = new MemoryStream();
                byte[] buf = new byte[81920];
                int n;
                while ((n = await s.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    if (ms.Length + n > maxBytes)
                    {
                        throw new NpmBuildException("OWRN031", "The response for " + what + " is larger than the limit of " + maxBytes + " bytes.");
                    }

                    ms.Write(buf, 0, n);
                }

                return ms.ToArray();
            }
            catch (HttpRequestException e)
            {
                last = e;
                await Task.Delay(TimeSpan.FromMilliseconds(300 * (attempt + 1)), ct).ConfigureAwait(false);
            }
            catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
            {
                last = e;
            }
        }

        throw new NpmBuildException("OWRN010", "Could not fetch " + what + " from the registry: " + last?.Message + ". Use offline mode with a warm cache to build without the network.", last!);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// A directory cache in front of another source. Packuments are stored as fetched; tarballs are stored by integrity, so a cache
/// entry is only ever served for the bytes it was fetched for. In offline mode nothing goes to the network and a miss is an error.
/// </summary>
internal sealed class CachingPackageSource : IPackageSource
{
    private readonly IPackageSource? _inner;
    private readonly string _dir;
    private readonly bool _offline;

    public CachingPackageSource(IPackageSource? inner, string cacheDirectory, bool offline)
    {
        _inner = inner;
        _dir = cacheDirectory;
        _offline = offline;
        Directory.CreateDirectory(Path.Combine(_dir, "packuments"));
        Directory.CreateDirectory(Path.Combine(_dir, "tarballs"));
    }

    public async Task<byte[]> GetPackumentAsync(string name, CancellationToken cancellationToken)
    {
        string file = Path.Combine(_dir, "packuments", SafeName(name) + ".json");
        if (_offline || _inner is null)
        {
            if (!File.Exists(file))
            {
                throw new NpmBuildException("OWRN011", "Offline mode: the cache has no metadata for '" + name + "'. Build once online, or commit the lock file and fill the cache.");
            }

            return await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
        }

        // Online: always ask the registry (a new version matters to a range) and keep the answer for offline rebuilds.
        byte[] raw = await _inner.GetPackumentAsync(name, cancellationToken).ConfigureAwait(false);
        await WriteAtomicAsync(file, raw, cancellationToken).ConfigureAwait(false);
        return raw;
    }

    public async Task<byte[]> GetTarballAsync(string url, string cacheKey, CancellationToken cancellationToken)
    {
        string file = Path.Combine(_dir, "tarballs", cacheKey + ".tgz");
        if (File.Exists(file))
        {
            return await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
        }

        if (_offline || _inner is null)
        {
            throw new NpmBuildException("OWRN011", "Offline mode: the cache has no tarball for " + url + ".");
        }

        byte[] data = await _inner.GetTarballAsync(url, cacheKey, cancellationToken).ConfigureAwait(false);
        return data;
    }

    /// <summary>Stores a tarball whose integrity has been verified.</summary>
    public Task StoreTarballAsync(string cacheKey, byte[] data, CancellationToken ct)
    {
        string file = Path.Combine(_dir, "tarballs", cacheKey + ".tgz");
        return File.Exists(file) ? Task.CompletedTask : WriteAtomicAsync(file, data, ct);
    }

    /// <summary>Removes a cache entry whose content failed verification.</summary>
    public void Evict(string cacheKey)
    {
        string file = Path.Combine(_dir, "tarballs", cacheKey + ".tgz");
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }

    private static string SafeName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name)
        {
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '%');
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            {
                sb.Append(((int)c).ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    private static async Task WriteAtomicAsync(string file, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        string tmp = file + "." + Environment.ProcessId + ".tmp";
        await File.WriteAllBytesAsync(tmp, data, ct).ConfigureAwait(false);
        File.Move(tmp, file, overwrite: true);
    }
}
