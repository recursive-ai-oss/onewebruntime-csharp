using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneLite;
using RecursiveAI.OneLite.Storage.Pager;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

[CollectionDefinition(nameof(IndexedDbDurabilityTests), DisableParallelization = true)]
public sealed class IndexedDbDurabilityRunsAlone;

/// <summary>What is saved survives a process that stops in the middle of a write, and damaged data fails requests, not the host.</summary>
[Collection(nameof(IndexedDbDurabilityTests))]
public class IndexedDbDurabilityTests
{
    private const string File = "indexeddb.sqlite";

    [Fact]
    public void A_cut_at_any_write_of_a_large_transaction_leaves_the_state_before_or_after_it()
    {
        var (area, ops) = LargeTransaction();
        string before = Digest(area);
        var start = area.Snapshot();
        area.Recording = true;
        Write(area, ops);
        area.Recording = false;
        string after = Digest(area);
        Assert.NotEqual(before, after);

        AssertEveryCut(start, area.Log, [before, after], [start[File], area.Files[File]], tear: true);
    }

    [Fact]
    public void A_cut_at_any_write_while_the_file_is_created_leaves_a_readable_file()
    {
        var area = new MemoryArea { Recording = true };
        Write(area, [new PersistOp(OpKind.CreateDatabase, "db") { Number = 1 }]);
        area.Recording = false;
        string after = Digest(area);

        // Writes stay whole: a process that is killed does not tear one.
        AssertEveryCut([], area.Log, [Digest(new MemoryArea()), after], [area.Files[File]], tear: false);
    }

    [Fact]
    public void A_transaction_too_large_for_the_page_cache_aborts_and_keeps_what_was_there()
    {
        var area = new MemoryArea();
        var resolver = new OneArea(area);
        using var backend = Backend(resolver);
        var h = new IdbHarness(backend);
        var db = h.Open("db", 1, (c, _, _) => c.CreateObjectStore("s", null, false))!;
        h.Loop.RunScript(() => db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default").ObjectStore("s").Put("old", true, 0.0, false));
        string before = Digest(area);

        long memory = GC.GetTotalMemory(forceFullCollection: true);
        var (error, aborted) = PutTooMuch(h, db);
        Assert.Equal("QuotaExceededError", error);
        Assert.True(aborted);
        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - memory, long.MinValue, 40L << 20);
        Assert.Equal(before, Digest(area));

        // The connection goes on working.
        h.Loop.RunScript(() => db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default").ObjectStore("s").Put("new", true, 1.0, false));
        Assert.NotEqual(before, Digest(area));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string? Error, bool Aborted) PutTooMuch(IdbHarness h, IdbConnection db)
    {
        Transaction? tx = null;
        h.Loop.RunScript(() =>
        {
            tx = db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default");
            var value = new byte[1 << 20];
            for (int i = 0; i < 140; i++)
            {
                tx.ObjectStore("s").Put(value, true, 10.0 + i, false);
            }
        });
        return (tx!.Error?.Name, tx.Aborted);
    }

    // A full disk at any point of the write: the host's error, then the rollback.
    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void A_write_the_host_refuses_in_a_large_transaction_leaves_what_was_there(int refusals)
    {
        var (counted, ops) = LargeTransaction();
        var start = counted.Snapshot();
        string before = Digest(counted);
        counted.Recording = true;
        Write(counted, ops);
        int writes = counted.Log.Count(c => c.Kind == ChangeKind.Write);

        var bad = new List<string>();
        for (int at = 0; at < writes && bad.Count < 3; at += 1 + (writes / 60))
        {
            var area = new MemoryArea(start.ToDictionary(f => f.Key, f => (byte[])f.Value.Clone())) { RefuseAfter = at, Refusals = refusals };
            using (var p = new OneLitePersistence(area))
            {
                Assert.Throws<DomError>(() => p.Apply(ops));
            }
            area.RefuseAfter = int.MaxValue;
            try
            {
                if (Digest(area) != before || Integrity(area) != "ok")
                {
                    bad.Add($"write {at}/{writes}: changed");
                }
            }
            catch (Exception e) when (e is DomError or OneLiteException)
            {
                bad.Add($"write {at}/{writes}: {e.Message}");
            }
        }
        Assert.Empty(bad);
    }

    [Theory]
    [InlineData("abort")]
    [InlineData("request error")]
    [InlineData("too large")]
    [InlineData("document gone")]
    [InlineData("upgrade aborted")]
    public void A_large_transaction_that_does_not_complete_leaves_every_row_as_it_was(string end)
    {
        var area = new MemoryArea();
        using var backend = Backend(new OneArea(area));
        var h = new IdbHarness(backend);
        var db = h.Open("db", 1, (c, _, _) => c.CreateObjectStore("s", null, false))!;
        h.Loop.RunScript(() =>
        {
            var store = db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default").ObjectStore("s");
            for (int i = 0; i < 300; i++)
            {
                store.Put(new string((char)('a' + (i % 26)), 6000), true, (double)i, false);
            }
        });
        string before = Digest(area);
        area.Recording = true;

        static void Change(StoreHandle store)
        {
            for (int i = 0; i < 300; i += 2)
            {
                store.Put(new string('z', 7000), true, (double)i, false);
                store.Delete((double)(i + 1));
            }
            for (int i = 300; i < 600; i++)
            {
                store.Put(new string('n', 6000), true, (double)i, false);
            }
        }

        if (end == "upgrade aborted")
        {
            db.Close();
            Assert.Null(h.Open("db", 2, (_, t, _) =>
            {
                Change(t.ObjectStore("s"));
                t.AbortByScript();
            }));
        }
        else
        {
            h.Loop.RunScript(() =>
            {
                var tx = db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default");
                var store = tx.ObjectStore("s");
                Change(store);
                switch (end)
                {
                    case "abort":
                        tx.AbortByScript();
                        break;
                    case "request error":
                        store.Put("taken", true, 0.0, true);
                        break;
                    case "too large":
                        for (int i = 0; i < 140; i++)
                        {
                            store.Put(new byte[1 << 20], true, 1000.0 + i, false);
                        }
                        break;
                    default:
                        backend.Disconnect(h.Client);
                        break;
                }
            });
        }

        // Neither the transaction nor what ended it wrote to the file.
        Assert.DoesNotContain(area.Log, c => c.Name == File && c.Kind is ChangeKind.Write or ChangeKind.Length);
        Assert.Equal(before, Digest(area));
        Assert.Equal("ok", Integrity(area));
        backend.Dispose();
        using var reopened = Backend(new OneArea(area));
        var again = new IdbHarness(reopened);
        var second = again.Open("db", null)!;
        Request? all = null;
        again.Loop.RunScript(() => all = second.CreateTransaction(["s"], TransactionMode.ReadOnly, "default").ObjectStore("s").GetAll(RetrieveKind.Value, null, CursorDirection.Next, 0));
        var rows = Assert.IsAssignableFrom<IReadOnlyList<object?>>(again.Result(all!));
        Assert.Equal(Enumerable.Range(0, 300).Select(i => (object?)new string((char)('a' + (i % 26)), 6000)), rows);
    }

    [Fact]
    public void A_transaction_that_overflows_the_page_cache_fails_before_the_file_is_written()
    {
        var area = new MemoryArea();
        Write(area, [new(OpKind.CreateDatabase, "db") { Number = 1 }, new(OpKind.CreateStore, "db") { Store = "s", Number = 1 }, .. Enumerable.Range(0, 3000).Select(i => Small(i, 1))]);
        byte[] file = area.Files[File];
        string before = Digest(area);

        using (var p = new OneLitePersistence(area) { CacheBytes = (100 << 10) - file.Length })
        {
            area.Recording = true;
            var many = Enumerable.Range(0, 3000).Select(i => Small(i, 2)).ToList();
            Assert.Equal("QuotaExceededError", Assert.Throws<DomError>(() => p.Apply(many)).Name);
        }
        Assert.DoesNotContain(area.Log, c => c.Name == File && c.Kind is ChangeKind.Write or ChangeKind.Length);
        Assert.Equal(file, area.Files[File]);
        Assert.Equal(before, Digest(area));
    }

    [Fact]
    public void Everything_stored_can_be_deleted_even_when_it_is_larger_than_one_transaction_may_write()
    {
        var area = new MemoryArea();
        using (var p = new OneLitePersistence(area))
        {
            p.Apply([new(OpKind.CreateDatabase, "db") { Number = 1 }, new(OpKind.CreateStore, "db") { Store = "s", Number = 1 }]);
            var value = new byte[1 << 20];
            for (int batch = 0; batch < 2; batch++)
            {
                p.Apply(Enumerable.Range(batch * 80, 80).Select(i => new PersistOp(OpKind.PutRecord, "db") { Store = "s", KeyBytes = Key.FromNumber(i).Encode(), ValueBytes = value }).ToList());
            }
        }
        using var second = new OneLitePersistence(area);
        second.Apply([new(OpKind.DeleteDatabase, "db")]);
        Assert.Empty(second.Load());
    }

    public static TheoryData<string> Damage => new() { "garbage", "header", "half", "short", "page" };

    [Theory]
    [MemberData(nameof(Damage))]
    public void A_damaged_file_fails_open_with_UnknownError_and_deleteDatabase_recovers(string damage)
    {
        var area = new MemoryArea();
        var other = new MemoryArea();
        Fill(area);
        Fill(other);
        byte[] bytes = area.Files[File];
        area.Files[File] = damage switch
        {
            "garbage" => Enumerable.Repeat((byte)0x5a, bytes.Length).ToArray(),
            "header" => [.. Enumerable.Repeat((byte)0, 100), .. bytes[100..]],
            "half" => bytes[..(bytes.Length / 2)],
            "short" => bytes[..700],
            _ => [.. bytes[..4096], .. Enumerable.Repeat((byte)0xee, 4096), .. bytes[8192..]],
        };

        using var backend = Backend(new OneArea(area));
        var h = new IdbHarness(backend);
        var request = h.OpenRequest("db", null);
        h.Loop.RunUntilIdle();
        Assert.Equal("UnknownError", request.Error?.Name);
        Assert.Contains("error@open", h.Dispatcher.Log);

        using var unharmed = Backend(new OneArea(other));
        Assert.NotNull(new IdbHarness(unharmed).Open("db", null));

        var delete = backend.Delete(h.Client, "db");
        h.Loop.RunUntilIdle();
        Assert.Null(delete.Error);
        Assert.NotNull(h.Open("db", 1));
    }

    [Fact]
    public void Bytes_flipped_anywhere_never_reach_the_host_as_an_exception()
    {
        var source = new MemoryArea();
        Fill(source);
        byte[] bytes = source.Files[File];
        var random = new Random(3);
        int failed = 0;
        for (int round = 0; round < 600; round++)
        {
            var area = new MemoryArea();
            var damaged = (byte[])bytes.Clone();
            for (int i = 0, n = 1 + random.Next(4); i < n; i++)
            {
                // Half the flips go where the structure is: page headers and cell pointers.
                int at = round % 2 == 0 ? random.Next(damaged.Length) : (random.Next(damaged.Length / 4096) * 4096) + random.Next(120);
                damaged[at] ^= (byte)(1 + random.Next(255));
            }
            area.Files[File] = damaged;
            using var backend = Backend(new OneArea(area));
            var h = new IdbHarness(backend);
            var request = h.OpenRequest("db", null);
            h.Loop.RunUntilIdle();
            var db = request.Error is null ? request.Result as IdbConnection : null;
            if (db is null)
            {
                Assert.NotNull(request.Error);
                failed++;
            }
            else if (db.ObjectStoreNames.Contains("s"))
            {
                // Reading every record and writing over them: damage may show only here, as an error of the request or transaction.
                h.Loop.RunScript(() =>
                {
                    var store = db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default").ObjectStore("s");
                    store.GetAll(RetrieveKind.Value, null, CursorDirection.Next, 0);
                    for (int i = 0; i < 60; i += 3)
                    {
                        store.Put("again " + i, true, (double)i, false);
                    }
                });
                db.Close();
            }
            var delete = backend.Delete(h.Client, "db");
            h.Loop.RunUntilIdle();
            Assert.True(delete.Done);
        }
        Assert.NotEqual(0, failed);
    }

    [Fact]
    public void A_damaged_journal_does_not_reach_the_host_as_an_exception()
    {
        var area = new MemoryArea();
        Fill(area);
        var random = new Random(5);
        foreach (int length in new[] { 1, 27, 512, 4096, 20000 })
        {
            var journal = new byte[length];
            random.NextBytes(journal);
            area.Files[File + "-journal"] = journal;
            using var backend = Backend(new OneArea(area));
            var h = new IdbHarness(backend);
            var request = h.OpenRequest("db", null);
            h.Loop.RunUntilIdle();
            Assert.True(request.Done);
        }
    }

    [Fact]
    public void Damage_found_by_a_later_write_aborts_it_and_deleteDatabase_keeps_the_other_databases()
    {
        var area = new MemoryArea();
        OneLitePersistence? persistence = null;
        using var backend = new IdbBackend(() => persistence = new OneLitePersistence(area));
        var h = new IdbHarness(backend);
        foreach (string name in new[] { "db", "keep" })
        {
            var c = h.Open(name, 1, (c, _, _) => c.CreateObjectStore("s", null, false))!;
            h.Loop.RunScript(() => c.CreateTransaction(["s"], TransactionMode.ReadWrite, "default").ObjectStore("s").Put(name + " value", true, 1.0, false));
            c.Close();
        }
        var db = h.Open("db", null)!;
        byte[] good = area.Files[File];
        area.Files[File] = Enumerable.Repeat((byte)0x5a, good.Length).ToArray();
        // Closes the connection, so that the next write reads the file again.
        persistence!.Dispose();

        Transaction? tx = null;
        h.Loop.RunScript(() =>
        {
            tx = db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default");
            tx.ObjectStore("s").Put("x", true, 2.0, false);
        });
        Assert.Equal("UnknownError", tx!.Error?.Name);
        db.Close();

        var delete = backend.Delete(h.Client, "db");
        h.Loop.RunUntilIdle();
        Assert.Null(delete.Error);
        using var second = new OneLitePersistence(area);
        var left = Assert.Single(second.Load());
        Assert.Equal("keep", left.Name);
        Assert.Equal(1, left.Stores[0].Records.Count);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    // A database of a few megabytes, and a transaction that changes most of it.
    private static (MemoryArea Area, List<PersistOp> Ops) LargeTransaction()
    {
        var area = new MemoryArea();
        var random = new Random(7);
        var live = new List<int>();
        int next = 0;
        var setup = new List<PersistOp>
        {
            new(OpKind.CreateDatabase, "db") { Number = 1 },
            new(OpKind.CreateStore, "db") { Store = "s", Number = 1 },
        };
        for (; next < 500; next++)
        {
            setup.Add(Put(next, random));
            live.Add(next);
        }
        Write(area, setup);
        // Deletes, inserts and rewrites all over the tree, so pages are changed, dropped and read again.
        var ops = new List<PersistOp>();
        for (int round = 0; round < 12; round++)
        {
            int at = random.Next(live.Count - 60);
            switch (random.Next(3))
            {
                case 0:
                    foreach (int k in live.GetRange(at, 40))
                    {
                        ops.Add(new PersistOp(OpKind.DeleteRecord, "db") { Store = "s", KeyBytes = Key.FromNumber(k).Encode() });
                    }
                    live.RemoveRange(at, 40);
                    break;
                case 1:
                    for (int i = 0; i < 80; i++, next++)
                    {
                        ops.Add(Put(next, random));
                        live.Add(next);
                    }
                    break;
                default:
                    foreach (int k in live.GetRange(at, 50))
                    {
                        ops.Add(Put(k, random));
                    }
                    break;
            }
        }
        return (area, ops);
    }

    private static IdbBackend Backend(IStorageResolver resolver) =>
        new(() => new OneLitePersistence(resolver.Resolve(new StorageLocation(StorageKind.IndexedDb, "https://a.test", ""))));

    private static PersistOp Put(int key, Random random)
    {
        var value = new byte[random.Next(12000)];
        random.NextBytes(value);
        return new PersistOp(OpKind.PutRecord, "db") { Store = "s", KeyBytes = Key.FromNumber(key).Encode(), ValueBytes = value };
    }

    private static PersistOp Small(int key, byte fill) =>
        new(OpKind.PutRecord, "db") { Store = "s", KeyBytes = Key.FromNumber(key).Encode(), ValueBytes = Enumerable.Repeat(fill, 100).ToArray() };

    private static void Write(MemoryArea area, IReadOnlyList<PersistOp> ops)
    {
        using var p = new OneLitePersistence(area);
        p.Apply(ops);
    }

    private static void Fill(MemoryArea area)
    {
        using var backend = Backend(new OneArea(area));
        var h = new IdbHarness(backend);
        var db = h.Open("db", 1, (c, _, _) => c.CreateObjectStore("s", null, false).CreateIndex("i", "n", false, false))!;
        h.Loop.RunScript(() =>
        {
            var store = db.CreateTransaction(["s"], TransactionMode.ReadWrite, "default").ObjectStore("s");
            for (int i = 0; i < 60; i++)
            {
                store.Put(IdbHarness.Obj(("n", (double)i), ("text", new string('x', 300 + i))), true, (double)i, false);
            }
        });
        db.Close();
    }

    private static string Digest(MemoryArea area)
    {
        var copy = new MemoryArea(area.Snapshot());
        var text = new StringBuilder();
        using var p = new OneLitePersistence(copy);
        foreach (var db in p.Load())
        {
            text.Append(db.Name).Append(' ').Append(db.Version).Append('\n');
            foreach (var store in db.Stores)
            {
                text.Append(store.Name).Append(' ').Append(store.Records.Count).Append('\n');
                for (int i = 0; i < store.Records.Count; i++)
                {
                    var e = store.Records[i];
                    text.Append(e.K).Append(' ').Append(Convert.ToHexString(SHA256.HashData(e.Value!))).Append('\n');
                }
            }
        }
        return text.ToString();
    }

    private static string Integrity(MemoryArea area)
    {
        if (!area.Files.ContainsKey(File))
        {
            return "ok";
        }
        using var db = Database.Open(File, new DatabaseOptions { Vfs = new StorageAreaVfs(new MemoryArea(area.Snapshot())), JournalMode = JournalMode.Delete });
        using var connection = db.Connect();
        using var statement = connection.Prepare("PRAGMA integrity_check");
        Assert.True(statement.Step());
        return statement.GetString(0)!;
    }

    // Lets the pager recover, as the next open does.
    private static void Recover(MemoryArea area)
    {
        using var db = Database.Open(File, new DatabaseOptions { Vfs = new StorageAreaVfs(area), JournalMode = JournalMode.Delete });
        using var connection = db.Connect();
        using var statement = connection.Prepare("SELECT count(*) FROM sqlite_schema");
        Assert.True(statement.Step());
    }

    // Stops after every logged operation. What was synced is there; of the rest, nothing, everything, or any part. A file that recovers to
    // the bytes of a whole one needs no closer look.
    private static void AssertEveryCut(Dictionary<string, byte[]> start, List<Change> log, string[] allowed, byte[][] whole, bool tear)
    {
        var random = new Random(11);
        var bad = new List<string>();
        var durable = new Dictionary<string, byte[]>(start);
        var pending = new List<Change>();
        bool durableChanged = true;
        for (int cut = 0; cut <= log.Count && bad.Count < 3; cut++)
        {
            if (cut > 0)
            {
                var change = log[cut - 1];
                if (change.Kind == ChangeKind.Sync)
                {
                    var synced = pending.Where(p => p.Name == change.Name).ToList();
                    Apply(durable, synced);
                    durableChanged |= synced.Count > 0;
                    pending.RemoveAll(p => p.Name == change.Name);
                }
                else if (change.Kind == ChangeKind.Delete)
                {
                    pending.RemoveAll(p => p.Name == change.Name);
                    durableChanged |= durable.Remove(change.Name);
                }
                else
                {
                    pending.Add(change);
                }
            }
            foreach (string survives in new[] { "none", "all", "some" })
            {
                // With nothing else surviving, a cut differs from the one before only if something was synced or deleted.
                if (survives == "none" ? !durableChanged : pending.Count == 0)
                {
                    continue;
                }
                var files = new Dictionary<string, byte[]>(durable);
                if (survives == "all")
                {
                    Apply(files, pending);
                }
                else if (survives == "some")
                {
                    Apply(files, pending.SelectMany(p => tear ? p.Sectors() : [p]).Where(_ => random.Next(2) == 0));
                }
                var area = new MemoryArea(files);
                string found;
                try
                {
                    var recovered = new MemoryArea(area.Snapshot());
                    Recover(recovered);
                    found = recovered.Files.TryGetValue(File, out var bytes) && whole.Any(w => w.AsSpan().SequenceEqual(bytes)) ? "ok"
                        : Array.IndexOf(allowed, Digest(area)) >= 0 ? Integrity(area) : "neither state";
                }
                catch (Exception e) when (e is DomError or OneLiteException)
                {
                    found = e.Message;
                }
                if (found != "ok")
                {
                    bad.Add($"cut {cut}/{log.Count} {survives}: {found}");
                }
            }
            durableChanged = false;
        }
        Assert.Empty(bad);
    }

    // Writes and length changes in order, copying each file once. Arrays already in the dictionary are never changed.
    private static void Apply(Dictionary<string, byte[]> files, IEnumerable<Change> changes)
    {
        var open = new Dictionary<string, MemoryStream>();
        foreach (var change in changes)
        {
            if (!open.TryGetValue(change.Name, out var stream))
            {
                open[change.Name] = stream = new MemoryStream();
                stream.Write(files.GetValueOrDefault(change.Name) ?? []);
            }
            if (change.Kind == ChangeKind.Length)
            {
                stream.SetLength(change.Offset);
            }
            else
            {
                stream.Position = change.Offset;
                stream.Write(change.Data!);
            }
        }
        foreach (var (name, stream) in open)
        {
            files[name] = stream.ToArray();
        }
    }

    private enum ChangeKind
    {
        Write,
        Length,
        Sync,
        Delete,
    }

    private sealed record Change(ChangeKind Kind, string Name, long Offset = 0, byte[]? Data = null)
    {
        public IEnumerable<Change> Sectors()
        {
            if (Kind != ChangeKind.Write || Data!.Length <= 512)
            {
                return [this];
            }
            return Enumerable.Range(0, (Data.Length + 511) / 512)
                .Select(i => this with { Offset = Offset + (i * 512), Data = Data[(i * 512)..Math.Min(Data.Length, (i + 1) * 512)] });
        }
    }

    private sealed class OneArea(IStorageArea area) : IStorageResolver
    {
        public IStorageArea Resolve(StorageLocation location) => area;
    }

    /// <summary>Files in memory, written in place, with a log of what was written, cut, synced and deleted.</summary>
    private sealed class MemoryArea : IStorageArea
    {
        public MemoryArea()
        {
        }

        public MemoryArea(Dictionary<string, byte[]> files) => Files = files;

        public Dictionary<string, byte[]> Files { get; } = [];

        public List<Change> Log { get; } = [];

        public bool Recording { get; set; }

        /// <summary>Writes that succeed before the host starts to refuse, and how many it refuses then.</summary>
        public int RefuseAfter { get; set; } = int.MaxValue;

        public int Refusals { get; set; }

        private void BeforeWrite()
        {
            if (RefuseAfter == int.MaxValue)
            {
                return;
            }
            if (RefuseAfter > 0)
            {
                RefuseAfter--;
            }
            else if (Refusals > 0)
            {
                Refusals -= Refusals == int.MaxValue ? 0 : 1;
                throw new IOException("There is not enough space.");
            }
        }

        public Dictionary<string, byte[]> Snapshot() => Files.ToDictionary(f => f.Key, f => (byte[])f.Value.Clone());

        public ValueTask<Stream> OpenAsync(string name, StorageMode mode, CancellationToken cancellationToken)
        {
            if (!Files.ContainsKey(name))
            {
                Files[name] = [];
            }
            return ValueTask.FromResult<Stream>(new FileView(this, name));
        }

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken)
        {
            Record(new Change(ChangeKind.Delete, name));
            return ValueTask.FromResult(Files.Remove(name));
        }

        public async IAsyncEnumerable<string> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var name in Files.Keys.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                yield return name;
            }
            await Task.CompletedTask;
        }

        private void Record(Change change)
        {
            if (Recording)
            {
                Log.Add(change);
            }
        }

        private sealed class FileView(MemoryArea area, string name) : Stream
        {
            private MemoryStream? _data;

            private MemoryStream Data
            {
                get
                {
                    if (_data is null)
                    {
                        _data = new MemoryStream();
                        _data.Write(area.Files.GetValueOrDefault(name) ?? []);
                        _data.Position = 0;
                    }
                    return _data;
                }
            }

            private bool _changed;

            public override bool CanRead => true;

            public override bool CanSeek => true;

            public override bool CanWrite => true;

            public override long Length => Data.Length;

            public override long Position
            {
                get => Data.Position;
                set => Data.Position = value;
            }

            public override int Read(byte[] buffer, int offset, int count) => Data.Read(buffer, offset, count);

            public override long Seek(long offset, SeekOrigin origin) => Data.Seek(offset, origin);

            public override void SetLength(long value)
            {
                area.Record(new Change(ChangeKind.Length, name, value));
                Data.SetLength(value);
                _changed = true;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                area.BeforeWrite();
                area.Record(new Change(ChangeKind.Write, name, Data.Position, buffer.AsSpan(offset, count).ToArray()));
                Data.Write(buffer, offset, count);
                _changed = true;
            }

            public override void Flush()
            {
                area.Record(new Change(ChangeKind.Sync, name));
                Publish();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    Publish();
                }
                base.Dispose(disposing);
            }

            private void Publish()
            {
                if (_changed && area.Files.ContainsKey(name))
                {
                    area.Files[name] = Data.ToArray();
                    _changed = false;
                }
            }
        }
    }
}
