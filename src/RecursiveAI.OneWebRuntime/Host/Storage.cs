using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>Which storage API asks for a location.</summary>
public enum StorageKind
{
    /// <summary><c>localStorage</c> (Web Storage).</summary>
    LocalStorage,
    /// <summary><c>sessionStorage</c> (Web Storage).</summary>
    SessionStorage,
    /// <summary>IndexedDB databases.</summary>
    IndexedDb,
    /// <summary>The Cache API (<c>caches</c>).</summary>
    CacheStorage,
    /// <summary>The Storage Standard's origin private file system and anything else a later API adds.</summary>
    Other,
}

/// <summary>Identifies one storage location: an API and the storage key (Storage Standard §2 "storage key") it is partitioned by.</summary>
/// <param name="Kind">The API.</param>
/// <param name="Origin">The serialized origin of the storage key (<c>https://example.com</c>).</param>
/// <param name="Partition">The top-level site for a partitioned key, or empty.</param>
public readonly record struct StorageLocation(StorageKind Kind, string Origin, string Partition = "");

/// <summary>How a blob in a storage location is opened.</summary>
public enum StorageMode
{
    /// <summary>Read an existing blob; a missing blob is <see cref="FileNotFoundException"/>.</summary>
    Read,
    /// <summary>Create or replace a blob.</summary>
    Write,
    /// <summary>Open a blob for random read and write, creating it when missing. For database files.</summary>
    ReadWrite,
}

/// <summary>A named set of blobs for one <see cref="StorageLocation"/>. IndexedDB and the Cache API keep their database files here; Web Storage keeps one small blob.</summary>
public interface IStorageArea
{
    /// <summary>Opens a blob by name. A stream for <see cref="StorageMode.ReadWrite"/> is seekable.</summary>
    ValueTask<Stream> OpenAsync(string name, StorageMode mode, CancellationToken cancellationToken);

    /// <summary>Deletes a blob; returns whether it existed.</summary>
    ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken);

    /// <summary>Lists blob names that start with <paramref name="prefix"/>.</summary>
    IAsyncEnumerable<string> ListAsync(string prefix, CancellationToken cancellationToken);
}

/// <summary>
/// The one place every storage location resolves. The engine never touches a file system: a host maps each location to a folder, a
/// database, memory, or nothing. Quota and eviction are the host's.
/// </summary>
public interface IStorageResolver
{
    /// <summary>Returns the area for a location. Called on the event-loop thread. The same location returns an equivalent area for the host's lifetime.</summary>
    /// <exception cref="InvalidOperationException">The host provides no storage for this location (the API then reports a <c>SecurityError</c> or behaves as disabled storage).</exception>
    IStorageArea Resolve(StorageLocation location);
}

/// <summary>A storage resolver that keeps everything in memory for the lifetime of the object. The default, and what tests use.</summary>
public sealed class InMemoryStorageResolver : IStorageResolver
{
    private readonly Dictionary<StorageLocation, Area> _areas = [];

    /// <inheritdoc />
    public IStorageArea Resolve(StorageLocation location)
    {
        lock (_areas)
        {
            if (!_areas.TryGetValue(location, out var area))
            {
                _areas[location] = area = new Area();
            }
            return area;
        }
    }

    private sealed class Area : IStorageArea
    {
        private readonly Dictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);

        public ValueTask<Stream> OpenAsync(string name, StorageMode mode, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(name);
            lock (_blobs)
            {
                if (mode == StorageMode.Read)
                {
                    return _blobs.TryGetValue(name, out var data)
                        ? ValueTask.FromResult<Stream>(new MemoryStream(data, writable: false))
                        : ValueTask.FromException<Stream>(new FileNotFoundException("No blob named " + name));
                }
                var stream = new CommitStream(this, name, mode == StorageMode.ReadWrite && _blobs.TryGetValue(name, out var existing) ? existing : []);
                return ValueTask.FromResult<Stream>(stream);
            }
        }

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken)
        {
            lock (_blobs)
            {
                return ValueTask.FromResult(_blobs.Remove(name));
            }
        }

        public async IAsyncEnumerable<string> ListAsync(string prefix, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            string[] names;
            lock (_blobs)
            {
                names = [.. _blobs.Keys];
            }
            Array.Sort(names, StringComparer.Ordinal);
            foreach (var n in names)
            {
                if (n.StartsWith(prefix, StringComparison.Ordinal))
                {
                    yield return n;
                }
            }
            await Task.CompletedTask.ConfigureAwait(false);
        }

        private void Commit(string name, byte[] data)
        {
            lock (_blobs)
            {
                _blobs[name] = data;
            }
        }

        // A stream that publishes its bytes to the area when it is flushed or disposed.
        private sealed class CommitStream : MemoryStream
        {
            private readonly Area _owner;
            private readonly string _name;

            public CommitStream(Area owner, string name, byte[] initial)
            {
                _owner = owner;
                _name = name;
                Write(initial, 0, initial.Length);
                Position = 0;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _owner.Commit(_name, ToArray());
                }
                base.Dispose(disposing);
            }

            public override void Flush()
            {
                _owner.Commit(_name, ToArray());
                base.Flush();
            }
        }
    }
}
