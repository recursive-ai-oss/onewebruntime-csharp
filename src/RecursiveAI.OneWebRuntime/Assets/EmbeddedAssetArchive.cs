using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Assets;

/// <summary>One file served from an <see cref="EmbeddedAssetArchive"/>.</summary>
public sealed class EmbeddedAsset
{
    internal EmbeddedAsset(string path, string contentType, byte[] content)
    {
        Path = path;
        ContentType = contentType;
        Content = content;
    }

    /// <summary>The URL path of the file, such as <c>/_npm/lit@3.3.3/index.js</c>.</summary>
    public string Path { get; }

    /// <summary>The media type to answer with, such as <c>text/javascript</c>.</summary>
    public string ContentType { get; }

    /// <summary>The file bytes. The array is shared; do not modify it.</summary>
    public ReadOnlyMemory<byte> Content { get; }

    /// <summary>Opens a new read-only stream over <see cref="Content"/>.</summary>
    public Stream OpenRead() => new MemoryStream(Content.ToArray(), writable: false);
}

/// <summary>
/// The npm packages and assets the build step embedded in an assembly: module files, CSS, fonts, images and JSON under one virtual
/// path layout (<c>/_npm/&lt;package&gt;@&lt;version&gt;/&lt;file&gt;</c>), plus the import map that resolves bare specifiers to them.
/// A host serves these files through its resource resolver, so a page that imports <c>"lit"</c> never touches the network.
/// </summary>
/// <remarks>
/// <para>Layout and the import map are described in <c>docs/npm-build.md</c>. The archive is data written by the build; it is still bounded here (entry count and sizes)
/// and every requested path is checked before it is looked up.</para>
/// <para>Thread safety: instances are safe to use from any thread.</para>
/// </remarks>
public sealed class EmbeddedAssetArchive : IDisposable
{
    /// <summary>The name of the manifest resource the build embeds the archive as.</summary>
    public const string ResourceName = "RecursiveAI.OneWebRuntime.Assets/npm.zip";

    /// <summary>The name of the archive entry holding the import map, relative to <see cref="BasePath"/>.</summary>
    public const string ImportMapEntry = "importmap.json";

    private const int MaxEntries = 500_000;
    private const long MaxEntryBytes = 256L * 1024 * 1024;

    private readonly ZipArchive _zip;
    private readonly List<ZipArchiveEntry> _entries = [];
    private readonly Dictionary<string, (int Index, long Length)> _index = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _loaded = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private EmbeddedAssetArchive(byte[] zip)
    {
        _zip = new ZipArchive(new MemoryStream(zip, writable: false), ZipArchiveMode.Read);
        int i = 0;
        foreach (ZipArchiveEntry e in _zip.Entries)
        {
            if (i >= MaxEntries)
            {
                throw new InvalidDataException("The asset archive has more than " + MaxEntries + " entries.");
            }

            if (e.Length > MaxEntryBytes)
            {
                throw new InvalidDataException("The asset archive entry '" + e.FullName + "' is larger than " + MaxEntryBytes + " bytes.");
            }

            if (NormalizeKey("/" + e.FullName) is string key)
            {
                _index[key] = (i, e.Length);
            }

            _entries.Add(e);
            i++;
        }

        string? map = null;
        foreach (string k in _index.Keys)
        {
            if (k.EndsWith("/" + ImportMapEntry, StringComparison.Ordinal) && (map is null || k.Length < map.Length))
            {
                map = k;
            }
        }

        BasePath = map is null ? throw new InvalidDataException("The asset archive has no import map entry.") : "/" + map[..^ImportMapEntry.Length];
    }

    /// <summary>The URL path prefix every file lives under, with leading and trailing slash (default <c>/_npm/</c>).</summary>
    public string BasePath { get; }

    /// <summary>The number of files in the archive.</summary>
    public int Count => _index.Count;

    /// <summary>The import map JSON (Import Maps: <c>imports</c> and <c>scopes</c>), with URLs that are root-relative paths under <see cref="BasePath"/>.</summary>
    public string ImportMapJson => System.Text.Encoding.UTF8.GetString(Read(NormalizeKey(BasePath + ImportMapEntry)!));

    /// <summary>All file paths, as URL paths with a leading slash, in ordinal order.</summary>
    public IEnumerable<string> Paths
    {
        get
        {
            var list = new List<string>(_index.Count);
            foreach (string k in _index.Keys)
            {
                list.Add("/" + k);
            }

            list.Sort(StringComparer.Ordinal);
            return list;
        }
    }

    /// <summary>Opens the archive the build embedded in <paramref name="assembly"/>.</summary>
    /// <exception cref="InvalidOperationException">The assembly has no embedded archive (the project declares no <c>JsPackage</c>).</exception>
    public static EmbeddedAssetArchive FromAssembly(Assembly assembly) =>
        TryFromAssembly(assembly) ?? throw new InvalidOperationException("The assembly '" + assembly?.GetName().Name + "' has no embedded npm archive. Add <JsPackage> items to the project that builds it.");

    /// <summary>Opens the archive embedded in <paramref name="assembly"/>, or returns null when there is none.</summary>
    public static EmbeddedAssetArchive? TryFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        using Stream? s = assembly.GetManifestResourceStream(ResourceName);
        return s is null ? null : FromStream(s);
    }

    /// <summary>Reads an archive from a stream (copied into memory).</summary>
    /// <exception cref="InvalidDataException">The stream is not an archive written by the build, or exceeds the bounds (entry count, entry size).</exception>
    public static EmbeddedAssetArchive FromStream(Stream zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        using var ms = new MemoryStream();
        zip.CopyTo(ms);
        byte[] bytes = ms.ToArray();
        return new EmbeddedAssetArchive(bytes);
    }

    /// <summary>Releases the archive.</summary>
    public void Dispose() => _zip.Dispose();

    /// <summary>Looks up a file by the path of a request URL. Query and fragment are ignored; percent-escapes are decoded.</summary>
    /// <param name="urlPath">An absolute URL path such as <c>/_npm/lit@3.3.3/index.js</c>.</param>
    /// <param name="asset">The file when found.</param>
    /// <returns>False when no file has that path, or the path is not a plain absolute path (it contains <c>..</c>, a backslash or a NUL).</returns>
    public bool TryGet(string urlPath, out EmbeddedAsset asset)
    {
        asset = null!;
        ArgumentNullException.ThrowIfNull(urlPath);
        string? key = NormalizeKey(urlPath);
        if (key is null || !_index.ContainsKey(key))
        {
            return false;
        }

        asset = new EmbeddedAsset("/" + key, ContentTypeOf(key), Read(key));
        return true;
    }

    /// <summary>Looks up a file by absolute URL; the host and scheme are not checked (the resolver decides which origin it serves).</summary>
    public bool TryGet(Uri url, out EmbeddedAsset asset)
    {
        ArgumentNullException.ThrowIfNull(url);
        return TryGet(url.AbsolutePath, out asset);
    }

    /// <summary>The media type for a file name, by extension.</summary>
    public static string ContentTypeOf(string path)
    {
        int dot = path.LastIndexOf('.');
        string ext = dot < 0 ? "" : path[(dot + 1)..].ToLowerInvariant();
        return ext switch
        {
            "js" or "mjs" or "cjs" or "svelte" => "text/javascript",
            "json" or "map" => "application/json",
            "css" => "text/css",
            "html" or "htm" => "text/html",
            "svg" => "image/svg+xml",
            "png" => "image/png",
            "jpg" or "jpeg" => "image/jpeg",
            "gif" => "image/gif",
            "webp" => "image/webp",
            "avif" => "image/avif",
            "ico" => "image/x-icon",
            "woff" => "font/woff",
            "woff2" => "font/woff2",
            "ttf" => "font/ttf",
            "otf" => "font/otf",
            "wasm" => "application/wasm",
            "txt" or "md" => "text/plain",
            _ => "application/octet-stream",
        };
    }

    private byte[] Read(string key)
    {
        lock (_gate)
        {
            if (_loaded.TryGetValue(key, out byte[]? hit))
            {
                return hit;
            }

            (int index, long length) = _index[key];
            ZipArchiveEntry entry = _entries[index];
            var buffer = new byte[length];
            using Stream s = entry.Open();
            s.ReadExactly(buffer);
            _loaded[key] = buffer;
            return buffer;
        }
    }

    private static string? NormalizeKey(string urlPath)
    {
        int cut = urlPath.IndexOfAny(['?', '#']);
        string p = cut >= 0 ? urlPath[..cut] : urlPath;
        if (!p.StartsWith('/'))
        {
            return null;
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(p);
        }
        catch (UriFormatException)
        {
            return null;
        }

        if (decoded.Contains('\\', StringComparison.Ordinal) || decoded.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        foreach (string seg in decoded.Split('/'))
        {
            if (seg is ".." or ".")
            {
                return null;
            }
        }

        return decoded[1..];
    }
}
