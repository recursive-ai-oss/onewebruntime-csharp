using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>What one change to a Web Storage area looked like (HTML "broadcast a Storage object": key, old value and new value).</summary>
/// <param name="Key">The changed key, or null for <c>clear()</c>.</param>
/// <param name="OldValue">The value before, or null.</param>
/// <param name="NewValue">The value after, or null.</param>
/// <param name="Url">The URL of the document that made the change.</param>
internal readonly record struct StorageChange(string? Key, string? OldValue, string? NewValue, string Url);

/// <summary>
/// The map behind one Web Storage area (HTML §12.2): ordered string pairs, one quota, persisted as one small blob through the host's
/// <see cref="IStorageArea"/>, and a list of the <c>Storage</c> objects that watch it so a change can be broadcast to the others.
/// </summary>
/// <remarks>
/// <para>Threading: event-loop thread only, like every other platform object. Several documents of one process share one area object, so
/// they are all on the same loop or the host serialises them.</para>
/// <para>Quota: the sum of the UTF-16 code units of every key and value must stay within <see cref="QuotaUnits"/> (5 Mi code units,
/// the limit browsers apply to a typical origin). A change that would pass it throws <c>QuotaExceededError</c> and changes nothing.</para>
/// <para>Order: entries keep their insertion order, which the specification leaves to the implementation (HTML "reorder").</para>
/// <para>Persistence: a change marks the area dirty and the blob is rewritten once, in a task on the area's loop (or at once when no loop
/// was given). A blob that fails to parse is ignored and replaced by the next write: storage never takes the page down.</para>
/// </remarks>
internal sealed class WebStorageArea
{
    /// <summary>The quota in UTF-16 code units of keys plus values.</summary>
    public const long QuotaUnits = 5L * 1024 * 1024;

    private const string BlobName = "webstorage-v1";
    private const int Magic = 0x3153574F; // "OWS1" little endian
    private const int MaxEntries = 1 << 20;

    private readonly IStorageArea? _persist;
    private readonly IEventLoop? _loop;
    private readonly List<string> _keys = [];
    private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
    private readonly List<Subscription> _subscribers = [];
    private long _units;
    private bool _flushQueued;
    private bool _dirty;

    /// <summary>Creates an area, loading what the host kept for it.</summary>
    /// <param name="persist">The host's blobs for this location, or null for a memory-only area.</param>
    /// <param name="loop">The loop that flushes writes; null flushes at once.</param>
    public WebStorageArea(IStorageArea? persist, IEventLoop? loop)
    {
        _persist = persist;
        _loop = loop;
        if (persist is not null)
        {
            Load(persist);
        }
    }

    /// <summary>Number of entries (<c>Storage.length</c>).</summary>
    public int Count => _keys.Count;

    /// <summary>The code units counted against the quota.</summary>
    public long UsedUnits => _units;

    /// <summary>The key at <paramref name="index"/>, or null.</summary>
    public string? KeyAt(int index) => (uint)index < (uint)_keys.Count ? _keys[index] : null;

    /// <summary>A copy of the keys in order (the Storage object's supported property names).</summary>
    public string[] Keys() => _keys.ToArray();

    /// <summary>The value for a key, or null.</summary>
    public string? Get(string key) => _map.TryGetValue(key, out var v) ? v : null;

    /// <summary>HTML <c>setItem</c>: stores a pair and broadcasts the change to every watcher except <paramref name="source"/>.</summary>
    /// <exception cref="DomError"><c>QuotaExceededError</c> when the new total would pass <see cref="QuotaUnits"/>.</exception>
    public void Set(string key, string value, string url, object? source)
    {
        string? old = null;
        long delta;
        if (_map.TryGetValue(key, out old))
        {
            if (string.Equals(old, value, StringComparison.Ordinal))
            {
                return;
            }
            delta = (long)value.Length - old.Length;
        }
        else
        {
            delta = (long)key.Length + value.Length;
        }
        if (_units + delta > QuotaUnits)
        {
            throw new DomError("QuotaExceededError", "Setting the value of '" + Truncate(key) + "' exceeded the quota.");
        }
        if (old is null)
        {
            _keys.Add(key);
        }
        _map[key] = value;
        _units += delta;
        Changed();
        Broadcast(new StorageChange(key, old, value, url), source);
    }

    /// <summary>HTML <c>removeItem</c>.</summary>
    public void Remove(string key, string url, object? source)
    {
        if (!_map.Remove(key, out var old))
        {
            return;
        }
        _keys.Remove(key);
        _units -= (long)key.Length + old.Length;
        Changed();
        Broadcast(new StorageChange(key, old, null, url), source);
    }

    /// <summary>HTML <c>clear</c>.</summary>
    public void Clear(string url, object? source)
    {
        if (_keys.Count == 0)
        {
            return;
        }
        _keys.Clear();
        _map.Clear();
        _units = 0;
        Changed();
        Broadcast(new StorageChange(null, null, null, url), source);
    }

    /// <summary>
    /// Registers a watcher: <paramref name="handler"/> runs as a task of <paramref name="loop"/> (DOM manipulation task source) for every change
    /// made through another owner. Dispose the result when the document goes away.
    /// </summary>
    /// <param name="owner">Identifies the watcher; changes made with this object as source are not sent to it.</param>
    /// <param name="loop">The watcher's event loop.</param>
    /// <param name="handler">Runs on that loop.</param>
    public IDisposable Subscribe(object owner, IEventLoop loop, Action<StorageChange> handler)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(handler);
        var s = new Subscription(this, owner, loop, handler);
        _subscribers.Add(s);
        return s;
    }

    /// <summary>Writes pending changes to the host now.</summary>
    public void Flush()
    {
        _flushQueued = false;
        if (!_dirty || _persist is null)
        {
            return;
        }
        _dirty = false;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(_keys.Count);
            foreach (var k in _keys)
            {
                WriteString(w, k);
                WriteString(w, _map[k]);
            }
        }
        using var stream = StorageWait.Run(_persist.OpenAsync(BlobName, StorageMode.Write, CancellationToken.None));
        stream.Write(ms.GetBuffer(), 0, (int)ms.Length);
        stream.Flush();
    }

    private void Changed()
    {
        _dirty = true;
        if (_persist is null)
        {
            return;
        }
        // The area outlives the document that made it; that document's loop takes no more tasks.
        if (_loop is null or HtmlEventLoop { IsDiscarded: true })
        {
            Flush();
        }
        else if (!_flushQueued)
        {
            _flushQueued = true;
            _loop.QueueTask(TaskSource.Miscellaneous, Flush);
        }
    }

    private void Broadcast(StorageChange change, object? source)
    {
        // HTML "broadcast a Storage object": every other Storage object of the area gets a task on its own loop.
        foreach (var s in _subscribers.ToArray())
        {
            if (!ReferenceEquals(s.Owner, source))
            {
                var handler = s.Handler;
                s.Loop.QueueTask(TaskSource.DomManipulation, () => handler(change));
            }
        }
    }

    private void Load(IStorageArea persist)
    {
        try
        {
            using var stream = StorageWait.Run(persist.OpenAsync(BlobName, StorageMode.Read, CancellationToken.None));
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            Parse(ms.GetBuffer().AsSpan(0, (int)ms.Length));
        }
        catch (FileNotFoundException)
        {
        }
        catch (InvalidDataException)
        {
            _keys.Clear();
            _map.Clear();
            _units = 0;
        }
    }

    // Untrusted bytes: every length is checked against what is left, and the entry count against a fixed cap.
    private void Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || BitConverter.ToInt32(data) != Magic)
        {
            throw new InvalidDataException("not a web storage blob");
        }
        int count = BitConverter.ToInt32(data[4..]);
        if (count < 0 || count > MaxEntries)
        {
            throw new InvalidDataException("bad entry count");
        }
        int pos = 8;
        for (int i = 0; i < count; i++)
        {
            string k = ReadString(data, ref pos);
            string v = ReadString(data, ref pos);
            if (_map.ContainsKey(k))
            {
                throw new InvalidDataException("duplicate key");
            }
            _keys.Add(k);
            _map[k] = v;
            _units += (long)k.Length + v.Length;
        }
        if (_units > QuotaUnits)
        {
            throw new InvalidDataException("over quota");
        }
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int pos)
    {
        if (data.Length - pos < 4)
        {
            throw new InvalidDataException("truncated");
        }
        int len = BitConverter.ToInt32(data[pos..]);
        pos += 4;
        if (len < 0 || len > (data.Length - pos) / 2)
        {
            throw new InvalidDataException("bad string length");
        }
        // Lossless for lone surrogates: the blob keeps UTF-16 code units, not UTF-8.
        string s = string.Create(len, data.Slice(pos, len * 2).ToArray(), static (span, bytes) =>
        {
            for (int j = 0; j < span.Length; j++)
            {
                span[j] = (char)(bytes[2 * j] | (bytes[2 * j + 1] << 8));
            }
        });
        pos += len * 2;
        return s;
    }

    private static void WriteString(BinaryWriter w, string s)
    {
        w.Write(s.Length);
        foreach (char c in s)
        {
            w.Write((ushort)c);
        }
    }

    private static string Truncate(string s) => s.Length <= 40 ? s : s[..40] + "…";

    private sealed class Subscription(WebStorageArea area, object owner, IEventLoop loop, Action<StorageChange> handler) : IDisposable
    {
        public object Owner { get; } = owner;

        public IEventLoop Loop { get; } = loop;

        public Action<StorageChange> Handler { get; } = handler;

        public void Dispose() => area._subscribers.Remove(this);
    }
}

/// <summary>
/// The areas of one host: one per storage key for <c>localStorage</c>, one per (key, session) for <c>sessionStorage</c>. A resolver
/// has one registry, so documents of the same origin in one process see the same area object and receive each other's changes.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class WebStorageRegistry
{
    private static readonly ConditionalWeakTable<IStorageResolver, WebStorageRegistry> Registries = new();

    private readonly IStorageResolver _resolver;
    private readonly Dictionary<StorageLocation, WebStorageArea> _areas = [];

    private WebStorageRegistry(IStorageResolver resolver) => _resolver = resolver;

    /// <summary>The registry for a host's storage resolver.</summary>
    public static WebStorageRegistry For(IStorageResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        lock (Registries)
        {
            return Registries.GetValue(resolver, static r => new WebStorageRegistry(r));
        }
    }

    /// <summary>The area of a storage key.</summary>
    /// <param name="kind">Local or session storage.</param>
    /// <param name="origin">The serialized origin of the storage key.</param>
    /// <param name="partition">The top-level site of a partitioned key, or for session storage the session id; empty otherwise.</param>
    /// <param name="loop">The loop of the document asking; used for deferred flushes.</param>
    /// <exception cref="DomError"><c>SecurityError</c> when the origin is opaque or the host provides no storage for the location (HTML §12.2.1).</exception>
    public WebStorageArea Get(StorageKind kind, string origin, string partition, IEventLoop? loop)
    {
        if (kind is not (StorageKind.LocalStorage or StorageKind.SessionStorage))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        if (string.IsNullOrEmpty(origin) || origin == "null")
        {
            throw new DomError("SecurityError", "Storage is not available for an opaque origin.");
        }
        var location = new StorageLocation(kind, origin, partition);
        if (_areas.TryGetValue(location, out var area))
        {
            return area;
        }
        IStorageArea host;
        try
        {
            host = _resolver.Resolve(location);
        }
        catch (InvalidOperationException e)
        {
            throw new DomError("SecurityError", "The host does not allow storage here: " + e.Message);
        }
        return _areas[location] = new WebStorageArea(host, loop);
    }
}
