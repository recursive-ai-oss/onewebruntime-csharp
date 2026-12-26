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
/// <para>Threading: any thread. Documents of one origin share one area object and may run on different threads (a host that gives each
/// tab its own), so every member takes the area's lock and sees a consistent state. Each call is atomic on its own; a script's sequence
/// of calls is not, which HTML §12.2 allows. No script and no event handler runs under the lock.</para>
/// <para>Quota: the sum of the UTF-16 code units of every key and value must stay within <see cref="QuotaUnits"/> (5 Mi code units,
/// the limit browsers apply to a typical origin). A change that would pass it throws <c>QuotaExceededError</c> and changes nothing.</para>
/// <para>Order: entries keep their insertion order, which the specification leaves to the implementation (HTML "reorder").</para>
/// <para>Persistence: a change marks the area dirty and the blob is rewritten in a task on the writer's loop (or at once when it has none).
/// Each writing loop queues its own task, so a loop that is slow or stops does not hold back what others wrote. Saves are serialised, so an
/// older state never overwrites a newer one. A damaged blob loads as far as it can be read and is replaced by the next write: storage never
/// takes the page down.</para>
/// </remarks>
internal sealed class WebStorageArea
{
    /// <summary>The quota in UTF-16 code units of keys plus values.</summary>
    public const long QuotaUnits = 5L * 1024 * 1024;

    private const string BlobName = "webstorage-v1";
    private const int Magic = 0x3153574F; // "OWS1" little endian
    private const int MaxEntries = 1 << 20;
    // A blob may hold somewhat more than the quota (one written while the count of used units was wrong); it is kept, up to this.
    private const long MaxLoadedUnits = 4 * QuotaUnits;

    private readonly IStorageArea? _persist;
    private readonly List<string> _keys = [];
    private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
    private readonly List<Subscription> _subscribers = [];
    private long _units;
    private bool _dirty;

    // _gate guards the entries, the watchers and the flags; it is never held while the host reads or writes. _saveGate is held from the
    // snapshot to the end of the write, and is always taken before _gate.
    private readonly Lock _gate = new();
    private readonly Lock _saveGate = new();

    /// <summary>Creates an area, loading what the host kept for it.</summary>
    /// <param name="persist">The host's blobs for this location, or null for a memory-only area.</param>
    public WebStorageArea(IStorageArea? persist)
    {
        _persist = persist;
        if (persist is not null)
        {
            Load(persist);
        }
    }

    /// <summary>Number of entries (<c>Storage.length</c>).</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _keys.Count;
            }
        }
    }

    /// <summary>The code units counted against the quota.</summary>
    public long UsedUnits
    {
        get
        {
            lock (_gate)
            {
                return _units;
            }
        }
    }

    /// <summary>The key at <paramref name="index"/>, or null.</summary>
    public string? KeyAt(int index)
    {
        lock (_gate)
        {
            return (uint)index < (uint)_keys.Count ? _keys[index] : null;
        }
    }

    /// <summary>A copy of the keys in order (the Storage object's supported property names).</summary>
    public string[] Keys()
    {
        lock (_gate)
        {
            return _keys.ToArray();
        }
    }

    /// <summary>The value for a key, or null.</summary>
    public string? Get(string key)
    {
        lock (_gate)
        {
            return _map.TryGetValue(key, out var v) ? v : null;
        }
    }

    /// <summary>HTML <c>setItem</c>: stores a pair and broadcasts the change to every watcher except <paramref name="source"/>.</summary>
    /// <exception cref="DomError"><c>QuotaExceededError</c> when the new total would pass <see cref="QuotaUnits"/>.</exception>
    public void Set(string key, string value, string url, object? source)
    {
        Action? save;
        lock (_gate)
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
            // A loaded area may already be over the quota; it can still shrink.
            if (delta > 0 && _units + delta > QuotaUnits)
            {
                throw new DomError("QuotaExceededError", "Setting the value of '" + Truncate(key) + "' exceeded the quota.");
            }
            if (old is null)
            {
                _keys.Add(key);
            }
            _map[key] = value;
            _units += delta;
            save = Changed(source);
            Broadcast(new StorageChange(key, old, value, url), source);
        }
        save?.Invoke();
    }

    /// <summary>HTML <c>removeItem</c>.</summary>
    public void Remove(string key, string url, object? source)
    {
        Action? save;
        lock (_gate)
        {
            if (!_map.Remove(key, out var old))
            {
                return;
            }
            _keys.Remove(key);
            _units -= (long)key.Length + old.Length;
            save = Changed(source);
            Broadcast(new StorageChange(key, old, null, url), source);
        }
        save?.Invoke();
    }

    /// <summary>HTML <c>clear</c>.</summary>
    public void Clear(string url, object? source)
    {
        Action? save;
        lock (_gate)
        {
            if (_keys.Count == 0)
            {
                return;
            }
            _keys.Clear();
            _map.Clear();
            _units = 0;
            save = Changed(source);
            Broadcast(new StorageChange(null, null, null, url), source);
        }
        save?.Invoke();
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
        lock (_gate)
        {
            _subscribers.Add(s);
        }
        return s;
    }

    /// <summary>Writes pending changes to the host now. Returns once they are written, waiting for a save another thread is making.</summary>
    public void Flush()
    {
        if (_persist is null)
        {
            return;
        }
        lock (_saveGate)
        {
            using var ms = new MemoryStream();
            lock (_gate)
            {
                if (!_dirty)
                {
                    return;
                }
                _dirty = false;
                Serialize(ms);
            }
            Write(_persist, ms);
        }
    }

    private void Serialize(MemoryStream ms)
    {
        using var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(_keys.Count);
        foreach (var k in _keys)
        {
            WriteString(w, k);
            WriteString(w, _map[k]);
        }
    }

    private static void Write(IStorageArea persist, MemoryStream ms)
    {
        using var stream = StorageWait.Run(persist.OpenAsync(BlobName, StorageMode.Write, CancellationToken.None));
        stream.Write(ms.GetBuffer(), 0, (int)ms.Length);
        stream.Flush();
    }

    // Under _gate. Returns what the writer has to do once it has left the lock to get the change saved, or null.
    private Action? Changed(object? source)
    {
        if (_persist is null)
        {
            return null;
        }
        _dirty = true;
        // The write is flushed by a task of the writer's loop. The area outlives documents, so it keeps the loop of none of them.
        Subscription? writer = null;
        foreach (var s in _subscribers)
        {
            if (ReferenceEquals(s.Owner, source))
            {
                writer = s;
                break;
            }
        }
        if (writer is null || writer.Loop is HtmlEventLoop { IsDiscarded: true })
        {
            return Flush;
        }
        if (writer.FlushQueued)
        {
            return null;
        }
        writer.FlushQueued = true;
        return FlushLater(writer);
    }

    // Apart from Changed, so that a write that queues nothing allocates nothing for it.
    private Action FlushLater(Subscription writer) => () =>
    {
        try
        {
            writer.Loop.QueueTask(TaskSource.Miscellaneous, () =>
            {
                Unqueued(writer);
                Flush();
            });
        }
        catch (Exception)
        {
            // The host's context refuses the post: there is no later, so save now.
            Unqueued(writer);
            Flush();
        }
    };

    private void Unqueued(Subscription writer)
    {
        lock (_gate)
        {
            writer.FlushQueued = false;
        }
    }

    // Under _gate, so that every watcher's tasks are queued in the order of the writes. Queueing runs nothing of the watcher's.
    private void Broadcast(StorageChange change, object? source)
    {
        // HTML "broadcast a Storage object": every other Storage object of the area gets a task on its own loop.
        foreach (var s in _subscribers.ToArray())
        {
            if (!ReferenceEquals(s.Owner, source))
            {
                var handler = s.Handler;
                try
                {
                    s.Loop.QueueTask(TaskSource.DomManipulation, () => handler(change));
                }
                catch (Exception)
                {
                    // A watcher whose thread is gone without its page being closed: the host's context refuses the post. The others still
                    // get the event, and the writer's change is still saved.
                }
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
            // Not our blob, or damaged from here on: what was read before stays.
        }
    }

    // Untrusted bytes: every length is checked against what is left, and the entries and their size against fixed caps. Everything up to
    // the first unreadable entry is kept. The entries themselves decide where the blob ends, not the announced count, which an unguarded
    // writer could get wrong; a key stored twice keeps its first place and its last value.
    private void Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || BitConverter.ToInt32(data) != Magic)
        {
            throw new InvalidDataException("not a web storage blob");
        }
        int pos = 8;
        for (int i = 0; i < MaxEntries && pos < data.Length; i++)
        {
            string k = ReadString(data, ref pos);
            string v = ReadString(data, ref pos);
            bool seen = _map.TryGetValue(k, out var old);
            long units = _units + (seen ? (long)v.Length - old!.Length : (long)k.Length + v.Length);
            if (units > MaxLoadedUnits)
            {
                throw new InvalidDataException("far over quota");
            }
            if (!seen)
            {
                _keys.Add(k);
            }
            _map[k] = v;
            _units = units;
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

        /// <summary>A save is waiting on this watcher's loop. Guarded by the area's lock.</summary>
        public bool FlushQueued { get; set; }

        public void Dispose()
        {
            lock (area._gate)
            {
                area._subscribers.Remove(this);
            }
        }
    }
}

/// <summary>
/// The areas of one host: one per storage key for <c>localStorage</c>, one per (key, session) for <c>sessionStorage</c>. A resolver
/// has one registry, so documents of the same origin in one process see the same area object and receive each other's changes.
/// </summary>
/// <remarks>Threading: any thread. Areas of different locations load independently of each other.</remarks>
internal sealed class WebStorageRegistry
{
    private static readonly ConditionalWeakTable<IStorageResolver, WebStorageRegistry> Registries = new();

    private readonly IStorageResolver _resolver;
    // Guarded by itself; a slot's area is made under the slot's own lock, so one origin never waits for another's host.
    private readonly Dictionary<StorageLocation, Slot> _areas = [];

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
    /// <exception cref="DomError"><c>SecurityError</c> when the origin is opaque or the host provides no storage for the location (HTML §12.2.1).</exception>
    public WebStorageArea Get(StorageKind kind, string origin, string partition)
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
        Slot? slot;
        lock (_areas)
        {
            if (!_areas.TryGetValue(location, out slot))
            {
                _areas[location] = slot = new Slot();
            }
        }
        lock (slot)
        {
            if (slot.Area is { } area)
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
            return slot.Area = new WebStorageArea(host);
        }
    }

    private sealed class Slot
    {
        public WebStorageArea? Area;
    }
}
