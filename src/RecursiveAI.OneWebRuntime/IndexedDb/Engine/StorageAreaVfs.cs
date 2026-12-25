using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using RecursiveAI.OneLite.Storage.Vfs;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>
/// A OneLite VFS whose files are blobs of a host <see cref="IStorageArea"/>. The database file and its rollback journal live in the
/// area the host resolved for the storage key, so the host alone decides where bytes go (a folder, a database, memory). Temporary files
/// the engine asks for (sort runs, statement journals) stay in process memory and never reach the host.
/// </summary>
/// <remarks>
/// Threading: one connection on the event-loop thread; locks are therefore always granted. Every area call is waited for
/// (<see cref="StorageWait"/>): a host area that completes asynchronously blocks the loop for that call. There is no shared memory, so
/// the database runs in rollback-journal mode, which is what keeps a commit atomic through the blob API.
/// </remarks>
internal sealed class StorageAreaVfs(IStorageArea area) : VfsBase
{
    private bool _refusing;

    /// <summary>While on, writes to a database file fail as a full store does; its journal and temporary files are not affected.</summary>
    public void RefuseDatabaseWrites(bool on)
    {
        _refusing = on;
        if (on)
        {
            Refused = false;
        }
    }

    /// <summary>Whether a write was refused since refusing was last turned on.</summary>
    public bool Refused { get; private set; }

    /// <summary>Bytes read from and written to the area's files.</summary>
    public long Traffic { get; set; }

    /// <summary>The length of a file of the area, zero when there is none.</summary>
    public long Length(string path)
    {
        if (!StorageWait.Exists(area, path))
        {
            return 0;
        }
        using var stream = StorageWait.Run(area.OpenAsync(path, StorageMode.Read, CancellationToken.None));
        return stream.CanSeek ? stream.Length : 0;
    }

    /// <inheritdoc />
    public override string Name => "owr-storage-area";

    /// <inheritdoc />
    public override VfsCaps Caps => VfsCaps.Sync;

    /// <inheritdoc />
    public override string FullPathname(string path) => path;

    /// <inheritdoc />
    public override IVfsFile Open(string path, VfsOpenOptions flags)
    {
        const VfsOpenOptions Temporary = VfsOpenOptions.TempDb | VfsOpenOptions.TempJournal | VfsOpenOptions.SubJournal | VfsOpenOptions.DeleteOnClose;
        if ((flags & Temporary) != 0)
        {
            return new StreamFile(new MemoryStream(), null, false);
        }
        bool create = (flags & VfsOpenOptions.Create) != 0;
        bool exists = StorageWait.Exists(area, path);
        if (!exists && !create)
        {
            throw new VfsException(VfsCodes.CantOpen, "no such file: " + path);
        }
        if (exists && create && (flags & VfsOpenOptions.Exclusive) != 0)
        {
            throw new VfsException(VfsCodes.CantOpen, "file exists: " + path);
        }
        bool write = (flags & VfsOpenOptions.ReadWrite) != 0;
        var stream = StorageWait.Run(area.OpenAsync(path, write ? StorageMode.ReadWrite : StorageMode.Read, CancellationToken.None));
        return new StreamFile(stream, this, (flags & VfsOpenOptions.MainDb) != 0);
    }

    /// <inheritdoc />
    public override bool Access(string path, AccessMode mode) => StorageWait.Exists(area, path);

    /// <inheritdoc />
    public override void Delete(string path, bool syncDirectory)
    {
        if (!StorageWait.Run(area.DeleteAsync(path, CancellationToken.None)))
        {
            throw new VfsException(VfsCodes.IoErrDeleteNoEnt, "no such file: " + path);
        }
    }

    private sealed class StreamFile(Stream stream, StorageAreaVfs? vfs, bool database) : VfsFileBase
    {
        public override VfsCaps Caps => VfsCaps.Sync;

        public override int SectorSize => 4096;

        public override DeviceCharacteristics Device => DeviceCharacteristics.None;

        public override int Read(long offset, Span<byte> dst)
        {
            if (offset >= stream.Length)
            {
                return 0;
            }
            stream.Seek(offset, SeekOrigin.Begin);
            int total = 0;
            while (total < dst.Length)
            {
                int n = stream.Read(dst[total..]);
                if (n == 0)
                {
                    break;
                }
                total += n;
            }
            if (vfs is not null)
            {
                vfs.Traffic += total;
            }
            return total;
        }

        private void CheckWritable()
        {
            if (database && vfs is { _refusing: true })
            {
                vfs.Refused = true;
                throw new VfsException(VfsCodes.Full, "the transaction does not fit in the page cache");
            }
        }

        public override void Write(long offset, ReadOnlySpan<byte> src)
        {
            CheckWritable();
            if (vfs is not null)
            {
                vfs.Traffic += src.Length;
            }
            if (offset > stream.Length)
            {
                stream.SetLength(offset);
            }
            stream.Seek(offset, SeekOrigin.Begin);
            stream.Write(src);
        }

        public override void Sync(SyncMode mode) => stream.Flush();

        public override void SyncDirectory()
        {
        }

        public override void Truncate(long size)
        {
            CheckWritable();
            stream.SetLength(size);
        }

        public override long FileSize() => stream.Length;

        public override bool Lock(LockLevel level) => true;

        public override void Unlock(LockLevel level)
        {
        }

        public override bool CheckReservedLock() => false;

        public override void Dispose() => stream.Dispose();
    }
}
