using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Workers;

/// <summary>One request and response pair of a cache. Everything but the body is held in memory; bodies are blobs of the storage area.</summary>
internal sealed class CacheEntry
{
    internal required string Url { get; init; }
    internal required HeaderList RequestHeaders { get; init; }
    internal required ResponseType Type { get; init; }
    internal required int Status { get; init; }
    internal required string StatusText { get; init; }
    internal required string[] ResponseUrls { get; init; }
    internal required HeaderList ResponseHeaders { get; init; }

    // The number of the body's blob, or -1 for a response without a body.
    internal int BodyId { get; set; } = -1;

    internal long BodyLength { get; set; }

    // The body itself: until it is written, and for good once its cache is deleted while script may still read it.
    internal byte[]? Body { get; set; }
}

/// <summary>A "request response list" (Service Workers, Caches): what a <see cref="Cache"/> object reads and writes.</summary>
internal sealed class CacheList(int id, string name)
{
    // Kept in the index, so that reading it again gives the same object the entries of a list that script holds.
    internal int Id { get; } = id;

    internal string Name { get; } = name;

    internal List<CacheEntry> Entries { get; } = [];

    // Deleted from the storage: a Cache object opened before still works on the list, which lives in memory only.
    internal bool Detached { get; set; }
}

/// <summary>
/// The caches of one storage key (the "name to cache map"), kept in the host's storage area: an <c>index</c> blob with every entry's
/// metadata and one blob per body. Documents and workers of one host and key share one object; its operations run one at a time.
/// </summary>
// The gate is never waited on through its handle, so there is nothing to dispose, and a store lives as long as its host.
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "SemaphoreSlim without AvailableWaitHandle holds nothing unmanaged.")]
internal sealed class CacheStore
{
    private const string IndexBlob = "index";
    private const int Version = 1;

    private static readonly ConditionalWeakTable<IStorageResolver, Dictionary<(string, string), CacheStore>> s_stores = new();

    private readonly IStorageArea _area;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<CacheList> _lists = [];
    private readonly List<int> _dropped = [];
    private int _nextBody;
    private int _nextList;
    private bool _loaded;

    private CacheStore(IStorageArea area) => _area = area;

    /// <exception cref="InvalidOperationException">The host provides no storage for the location.</exception>
    internal static CacheStore For(IStorageResolver resolver, string origin, string partition)
    {
        Dictionary<(string, string), CacheStore> stores = s_stores.GetValue(resolver, static _ => []);
        lock (stores)
        {
            if (!stores.TryGetValue((origin, partition), out CacheStore? store))
            {
                stores[(origin, partition)] = store = new CacheStore(resolver.Resolve(new StorageLocation(StorageKind.CacheStorage, origin, partition)));
            }

            return store;
        }
    }

    /// <summary>An empty list, to be added inside <see cref="WriteAsync{T}"/>.</summary>
    internal CacheList NewList(string name) => new(_nextList++, name);

    /// <summary>Runs a read of the lists.</summary>
    internal async Task<T> ReadAsync<T>(Func<List<CacheList>, Task<T>> read)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadAsync().ConfigureAwait(false);
            return await read(_lists).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Runs a change of the lists and saves it when it says it changed something.</summary>
    internal async Task<T> WriteAsync<T>(Func<List<CacheList>, Task<(T Result, bool Changed)>> change)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadAsync().ConfigureAwait(false);
            (T result, bool changed) = await change(_lists).ConfigureAwait(false);
            if (changed)
            {
                await SaveAsync().ConfigureAwait(false);
            }

            return result;
        }
        catch (IOException e)
        {
            // What is in memory may no longer match what was written: read it again next time.
            _loaded = false;
            throw WebErrors.Dom("The cache could not be written: " + e.Message, "QuotaExceededError");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The bytes the caches hold: every stored body.</summary>
    internal Task<long> UsageAsync() => ReadAsync(static lists =>
    {
        long total = 0;
        foreach (CacheList list in lists)
        {
            foreach (CacheEntry entry in list.Entries)
            {
                total += entry.BodyLength;
            }
        }

        return Task.FromResult(total);
    });

    /// <summary>The body of an entry, inside <see cref="ReadAsync{T}"/> or <see cref="WriteAsync{T}"/>.</summary>
    internal async Task<byte[]?> BodyAsync(CacheEntry entry)
    {
        if (entry.Body is { } held)
        {
            return held;
        }

        if (entry.BodyId < 0)
        {
            return null;
        }

        using Stream stream = await _area.OpenAsync(BlobName(entry.BodyId), StorageMode.Read, CancellationToken.None).ConfigureAwait(false);
        using MemoryStream bytes = new();
        await stream.CopyToAsync(bytes).ConfigureAwait(false);
        return bytes.ToArray();
    }

    /// <summary>Forgets an entry's stored body; its blob goes once the index no longer names it.</summary>
    internal void Drop(CacheEntry entry)
    {
        if (entry.BodyId >= 0)
        {
            _dropped.Add(entry.BodyId);
        }
    }

    /// <summary>Takes a list out of the storage, keeping its entries in memory for the objects that still hold it.</summary>
    internal async Task DetachAsync(CacheList list)
    {
        foreach (CacheEntry entry in list.Entries)
        {
            entry.Body = await BodyAsync(entry).ConfigureAwait(false);
            Drop(entry);
            entry.BodyId = -1;
        }

        list.Detached = true;
    }

    private static string BlobName(int id) => "body-" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task LoadAsync()
    {
        if (_loaded)
        {
            return;
        }

        // After a failed write the lists that objects hold are filled again from what the storage has.
        Dictionary<int, CacheList> known = [];
        foreach (CacheList list in _lists)
        {
            known[list.Id] = list;
        }

        _lists.Clear();
        _dropped.Clear();
        _nextBody = 0;
        try
        {
            using Stream stream = await _area.OpenAsync(IndexBlob, StorageMode.Read, CancellationToken.None).ConfigureAwait(false);
            using MemoryStream bytes = new();
            await stream.CopyToAsync(bytes).ConfigureAwait(false);
            bytes.Position = 0;
            Read(new BinaryReader(bytes, System.Text.Encoding.UTF8), known);
        }
        catch (FileNotFoundException)
        {
            // Nothing stored yet.
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or InvalidDataException)
        {
            _lists.Clear();
            throw WebErrors.Dom("The stored caches cannot be read.", "UnknownError");
        }

        _loaded = true;
    }

    private void Read(BinaryReader reader, Dictionary<int, CacheList> known)
    {
        if (reader.ReadInt32() != Version)
        {
            throw new InvalidDataException();
        }

        _nextBody = reader.ReadInt32();
        _nextList = Math.Max(_nextList, reader.ReadInt32());
        for (int lists = reader.ReadInt32(); lists > 0; lists--)
        {
            int id = reader.ReadInt32();
            string name = reader.ReadString();
            if (!known.TryGetValue(id, out CacheList? list))
            {
                list = new CacheList(id, name);
            }

            list.Entries.Clear();
            list.Detached = false;
            for (int entries = reader.ReadInt32(); entries > 0; entries--)
            {
                string url = reader.ReadString();
                HeaderList requestHeaders = ReadHeaders(reader);
                ResponseType type = (ResponseType)reader.ReadInt32();
                int status = reader.ReadInt32();
                string statusText = reader.ReadString();
                List<string> urls = [];
                for (int n = reader.ReadInt32(); n > 0; n--)
                {
                    urls.Add(reader.ReadString());
                }

                list.Entries.Add(new CacheEntry
                {
                    Url = url,
                    RequestHeaders = requestHeaders,
                    Type = type,
                    Status = status,
                    StatusText = statusText,
                    ResponseUrls = [.. urls],
                    ResponseHeaders = ReadHeaders(reader),
                    BodyId = reader.ReadInt32(),
                    BodyLength = reader.ReadInt64(),
                });
            }

            _lists.Add(list);
        }
    }

    private static HeaderList ReadHeaders(BinaryReader reader)
    {
        HeaderList headers = new();
        for (int n = reader.ReadInt32(); n > 0; n--)
        {
            string name = reader.ReadString();
            headers.Append(name, reader.ReadString());
        }

        return headers;
    }

    private static void WriteHeaders(BinaryWriter writer, HeaderList headers)
    {
        writer.Write(headers.Count);
        foreach (KeyValuePair<string, string> header in headers.Items)
        {
            writer.Write(header.Key);
            writer.Write(header.Value);
        }
    }

    // New bodies first, then the index that names them, then the bodies nothing names any more.
    private async Task SaveAsync()
    {
        foreach (CacheList list in _lists)
        {
            foreach (CacheEntry entry in list.Entries)
            {
                if (entry.Body is { } body)
                {
                    entry.BodyId = _nextBody++;
                    await WriteBlobAsync(BlobName(entry.BodyId), body).ConfigureAwait(false);
                    entry.Body = null;
                }
            }
        }

        using MemoryStream index = new();
        BinaryWriter writer = new(index, System.Text.Encoding.UTF8);
        writer.Write(Version);
        writer.Write(_nextBody);
        writer.Write(_nextList);
        writer.Write(_lists.Count);
        foreach (CacheList list in _lists)
        {
            writer.Write(list.Id);
            writer.Write(list.Name);
            writer.Write(list.Entries.Count);
            foreach (CacheEntry entry in list.Entries)
            {
                writer.Write(entry.Url);
                WriteHeaders(writer, entry.RequestHeaders);
                writer.Write((int)entry.Type);
                writer.Write(entry.Status);
                writer.Write(entry.StatusText);
                writer.Write(entry.ResponseUrls.Length);
                foreach (string url in entry.ResponseUrls)
                {
                    writer.Write(url);
                }

                WriteHeaders(writer, entry.ResponseHeaders);
                writer.Write(entry.BodyId);
                writer.Write(entry.BodyLength);
            }
        }

        writer.Flush();
        await WriteBlobAsync(IndexBlob, index.ToArray()).ConfigureAwait(false);
        foreach (int id in _dropped)
        {
            await _area.DeleteAsync(BlobName(id), CancellationToken.None).ConfigureAwait(false);
        }

        _dropped.Clear();
    }

    private async Task WriteBlobAsync(string name, byte[] bytes)
    {
        Stream stream = await _area.OpenAsync(name, StorageMode.Write, CancellationToken.None).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(bytes).ConfigureAwait(false);
        }
    }
}
