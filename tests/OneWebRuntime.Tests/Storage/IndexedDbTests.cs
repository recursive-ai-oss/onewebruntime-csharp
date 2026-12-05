using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

public class IndexedDbKeyTests
{
    private static Key N(double d) => Key.FromNumber(d);

    private static Key S(string s) => Key.FromString(s);

    private static Key B(params byte[] b) => Key.FromBinary(b);

    private static Key A(params Key[] k) => Key.FromArray(k);

    [Fact]
    public void Keys_order_by_type_then_value()
    {
        var ascending = new[]
        {
            N(double.NegativeInfinity), N(-1), N(0), N(1.5), N(double.PositiveInfinity),
            Key.FromDate(-5), Key.FromDate(0), Key.FromDate(1e12),
            S(""), S("a"), S("ab"), S("b"),
            B(), B(0), B(0, 1), B(1),
            A(), A(N(1)), A(N(1), N(2)), A(N(2)), A(S("a")), A(A(N(0))),
        };
        for (int i = 0; i < ascending.Length; i++)
        {
            for (int j = 0; j < ascending.Length; j++)
            {
                Assert.Equal(Math.Sign(i.CompareTo(j)), Math.Sign(Key.Compare(ascending[i], ascending[j])));
            }
        }
    }

    [Fact]
    public void Strings_compare_by_utf16_code_unit_not_code_point()
    {
        // U+1F600 is the surrogate pair D83D DE00, which sorts before U+FFFF by code unit.
        Assert.True(Key.Compare(S("\uD83D\uDE00"), S("\uFFFF")) < 0);
    }

    [Fact]
    public void Zero_and_negative_zero_are_the_same_key()
    {
        Assert.Equal(0, Key.Compare(N(0.0), N(-0.0)));
        Assert.Equal(N(0.0).GetHashCode(), N(-0.0).GetHashCode());
    }

    [Fact]
    public void Encoding_round_trips_and_rejects_hostile_bytes()
    {
        var k = A(N(1), S("x\uD800"), B(1, 2, 3), A(Key.FromDate(5)));
        Assert.Equal(0, Key.Compare(k, Key.Decode(k.Encode())));
        Assert.Throws<InvalidDataException>(() => Key.Decode([5, 255, 255, 255, 127]));        // huge count
        Assert.Throws<InvalidDataException>(() => Key.Decode([3, 10, 0, 0, 0, 1]));             // string longer than data
        Assert.Throws<InvalidDataException>(() => Key.Decode([9]));                             // unknown type
        Assert.Throws<InvalidDataException>(() => Key.Decode([1, 0, 0, 0, 0, 0, 0, 0xF8, 0x7F])); // NaN
        var deep = new byte[(Key.MaxDepth + 5) * 5 + 1];
        for (int i = 0; i < deep.Length - 1; i += 5)
        {
            deep[i] = 5;
            deep[i + 1] = 1;
        }
        Assert.Throws<InvalidDataException>(() => Key.Decode(deep));
    }

    [Fact]
    public void Key_ranges_follow_the_open_flags_and_reject_inverted_bounds()
    {
        var r = KeyRange.Bound(N(1), N(3), lowerOpen: true, upperOpen: false);
        Assert.False(r.Contains(N(1)));
        Assert.True(r.Contains(N(2)));
        Assert.True(r.Contains(N(3)));
        Assert.False(r.Contains(N(4)));
        Assert.Equal("DataError", Assert.Throws<DomError>(() => KeyRange.Bound(N(3), N(1), false, false)).Name);
        Assert.Equal("DataError", Assert.Throws<DomError>(() => KeyRange.Bound(N(1), N(1), true, false)).Name);
        Assert.True(KeyRange.Only(S("a")).Contains(S("a")));
        Assert.False(KeyRange.LowerBound(N(5), true).Contains(N(5)));
        Assert.True(KeyRange.UpperBound(N(5), false).Contains(N(5)));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("a", true)]
    [InlineData("a.b.c", true)]
    [InlineData("$x._y", true)]
    [InlineData("\u00E9t\u00E9", true)]
    [InlineData("a..b", false)]
    [InlineData(".a", false)]
    [InlineData("a.", false)]
    [InlineData("1a", false)]
    [InlineData("a b", false)]
    [InlineData("a-b", false)]
    public void Key_path_syntax(string path, bool valid)
    {
        Assert.Equal(valid, KeyPath.IsValidString(path));
    }
}

public class IndexedDbTests
{
    private static readonly List<string> AB = ["a", "b"];

    private static readonly List<string> ABC = ["a", "b.c"];

    private static readonly double[] Shuffled = [5.0, 1.0, 3.0, 2.0, 4.0];

    private static readonly byte[] Bytes123 = [1, 2, 3];

    private static Key N(double d) => Key.FromNumber(d);

    private static List<object?> L(params object?[] x) => [.. x];

    private static Dictionary<string, object?> O(params (string, object?)[] p) => IdbHarness.Obj(p);

    private static IdbConnection NewDb(IdbHarness h, Action<IdbConnection, Transaction>? upgrade = null, string name = "db", long version = 1)
    {
        var c = h.Open(name, version, (c, t, _) => upgrade?.Invoke(c, t));
        Assert.NotNull(c);
        return h.Named("db", c);
    }

    private static Transaction Tx(IdbConnection db, TransactionMode mode, params string[] stores) => db.CreateTransaction(stores, mode, "default");

    private static Request Put(StoreHandle s, object? value, object? key = null) => s.Put(value, key is not null, key, false);

    private static object? Done(IdbHarness h, Request r) => h.Result(r);

    /// <summary>Runs a script that returns a request, then the loop, and returns the request's result.</summary>
    private static object? Do(IdbHarness h, IdbConnection db, TransactionMode mode, string store, Func<StoreHandle, Request> op)
    {
        Request? r = null;
        h.Loop.RunScript(() => r = op(Tx(db, mode, store).ObjectStore(store)));
        return Done(h, r!);
    }

    // ---- open, upgrade, events -------------------------------------------------------------------------------------------

    [Fact]
    public void First_open_runs_the_upgrade_then_complete_then_success()
    {
        var h = new IdbHarness();
        long? oldV = null, newV = null;
        TransactionMode? mode = null;
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        h.Dispatcher.Log.Clear();
        var c2 = h.Open("fresh", 3, (c, t, e) =>
        {
            oldV = e.OldVersion;
            newV = e.NewVersion;
            mode = t.Mode;
            c.CreateObjectStore("b", null, false);
            c.CreateObjectStore("a", KeyPath.FromString("id"), true);
        });
        Assert.Equal(["upgradeneeded@open", "complete@Transaction", "success@open"], h.Dispatcher.Log);
        Assert.Equal((0L, 3L, TransactionMode.VersionChange), (oldV, newV, mode));
        Assert.Equal(3, c2!.Version);
        Assert.Equal(["a", "b"], c2.ObjectStoreNames);
        Assert.Equal(["s"], db.ObjectStoreNames);
    }

    [Fact]
    public void Open_without_a_version_gives_version_one_then_the_current_one()
    {
        var h = new IdbHarness();
        var first = h.Open("d", null)!;
        Assert.Equal(1, first.Version);
        first.Close();
        h.Open("d", 4)!.Close();
        Assert.Equal(4, h.Open("d", null)!.Version);
    }

    [Fact]
    public void Opening_a_lower_version_fails_with_VersionError()
    {
        var h = new IdbHarness();
        NewDb(h, null, "d", 5);
        var req = h.OpenRequest("d", 2, null, "low");
        h.Loop.RunUntilIdle();
        Assert.Equal("VersionError", req.Error!.Name);
        Assert.Contains("error@low", h.Dispatcher.Log);
    }

    [Fact]
    public void A_connection_that_ignores_versionchange_blocks_the_upgrade_until_it_closes()
    {
        var h = new IdbHarness();
        var c1 = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        var seen = new List<(long, long?)>();
        h.Dispatcher.On(c1, "versionchange", e => seen.Add((e.OldVersion, e.NewVersion)));
        h.Dispatcher.Log.Clear();
        var req = h.OpenRequest("db", 2, (c, t, e) => c.CreateObjectStore("t", null, false), "open2");
        h.Loop.RunUntilIdle();
        Assert.Equal([(1L, (long?)2)], seen);
        Assert.Equal(["versionchange@db", "blocked@open2"], h.Dispatcher.Log);
        Assert.False(req.Done);
        c1.Close();
        h.Loop.RunUntilIdle();
        Assert.Equal(["versionchange@db", "blocked@open2", "upgradeneeded@open2", "complete@Transaction", "success@open2"], h.Dispatcher.Log);
        Assert.Equal(["s", "t"], ((IdbConnection)req.Result!).ObjectStoreNames);
        // The first connection's view does not follow later upgrades once it is closed.
        Assert.Equal(["s"], c1.ObjectStoreNames);
    }

    [Fact]
    public void Closing_inside_versionchange_avoids_blocked()
    {
        var h = new IdbHarness();
        var c1 = NewDb(h);
        h.Dispatcher.On(c1, "versionchange", _ => c1.Close());
        h.Dispatcher.Log.Clear();
        h.Open("db", 2, null, "open2");
        Assert.Equal(["versionchange@db", "upgradeneeded@open2", "complete@Transaction", "success@open2"], h.Dispatcher.Log);
    }

    [Fact]
    public void A_second_open_waits_for_the_upgrade_before_it_runs()
    {
        var h = new IdbHarness();
        h.Dispatcher.Log.Clear();
        var r1 = h.OpenRequest("q", 1, null, "o1");
        var r2 = h.OpenRequest("q", 1, null, "o2");
        h.Loop.RunUntilIdle();
        Assert.Equal(["upgradeneeded@o1", "complete@Transaction", "success@o1", "success@o2"], h.Dispatcher.Log);
        Assert.NotSame(r1.Result, r2.Result);
    }

    [Fact]
    public void Aborting_the_upgrade_fails_the_open_with_AbortError_and_leaves_no_database()
    {
        var h = new IdbHarness();
        var req = h.OpenRequest("gone", 1, (c, t, e) =>
        {
            c.CreateObjectStore("s", null, false);
            t.AbortByScript();
        });
        h.Loop.RunUntilIdle();
        Assert.Equal("AbortError", req.Error!.Name);
        Assert.Equal(["upgradeneeded@open", "abort@Transaction", "error@open"], h.Dispatcher.Log);
        Assert.Empty(h.Backend.ListDatabases());
        long? oldV = null;
        h.Open("gone", 1, (c, t, e) => oldV = e.OldVersion);
        Assert.Equal(0, oldV);
    }

    [Fact]
    public void Aborting_an_upgrade_of_an_existing_database_restores_version_and_stores()
    {
        var h = new IdbHarness();
        var c1 = NewDb(h, (c, t) => c.CreateObjectStore("keep", null, false));
        c1.Close();
        var req = h.OpenRequest("db", 2, (c, t, e) =>
        {
            c.CreateObjectStore("temp", null, false);
            c.DeleteObjectStore("keep");
            t.AbortByScript();
        });
        h.Loop.RunUntilIdle();
        Assert.Equal("AbortError", req.Error!.Name);
        var c2 = h.Open("db", null)!;
        Assert.Equal(1, c2.Version);
        Assert.Equal(["keep"], c2.ObjectStoreNames);
    }

    [Fact]
    public void An_exception_in_upgradeneeded_aborts_the_upgrade()
    {
        var h = new IdbHarness();
        var req = h.OpenRequest("t", 1, (c, t, e) => throw new ScriptThrow());
        h.Loop.RunUntilIdle();
        Assert.Equal("AbortError", req.Error!.Name);
        Assert.Contains("abort@Transaction", h.Dispatcher.Log);
    }

    [Fact]
    public void Delete_database_notifies_open_connections_and_waits_for_them()
    {
        var h = new IdbHarness();
        var c1 = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        (long, long?)? vc = null;
        h.Dispatcher.On(c1, "versionchange", e => vc = (e.OldVersion, e.NewVersion));
        h.Dispatcher.Log.Clear();
        long? deletedVersion = null;
        var del = h.Named("del", h.Backend.Delete(h.Client, "db"));
        h.Dispatcher.On(del, "success", e => deletedVersion = e.OldVersion);
        h.Loop.RunUntilIdle();
        Assert.Equal((1L, (long?)null), vc);
        Assert.Equal(["versionchange@db", "blocked@del"], h.Dispatcher.Log);
        Assert.Equal([("db", 1L)], h.Backend.ListDatabases());
        c1.Close();
        h.Loop.RunUntilIdle();
        Assert.Equal(1L, deletedVersion);
        Assert.Empty(h.Backend.ListDatabases());
        Assert.Equal(1, h.Open("db", null, (c, t, e) => Assert.Equal(0, e.OldVersion))!.Version);
    }

    [Fact]
    public void Deleting_a_database_that_does_not_exist_succeeds_with_version_zero()
    {
        var h = new IdbHarness();
        long? v = -1;
        var del = h.Backend.Delete(h.Client, "nothing");
        h.Dispatcher.On(del, "success", e => v = e.OldVersion);
        h.Loop.RunUntilIdle();
        Assert.Equal(0L, v);
    }

    [Fact]
    public void Database_list_skips_unfinished_and_sorts_by_name()
    {
        var h = new IdbHarness();
        h.Open("b", 2);
        h.Open("a", 7);
        Assert.Equal([("a", 7L), ("b", 2L)], h.Backend.ListDatabases());
    }

    // ---- transactions and the loop ------------------------------------------------------------------------------------------

    [Fact]
    public void Transactions_commit_when_the_task_ends_and_the_requests_are_done()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        h.Dispatcher.Log.Clear();
        Transaction? tx = null;
        StoreHandle? store = null;
        h.Loop.RunScript(() =>
        {
            tx = Tx(db, TransactionMode.ReadWrite, "s");
            store = tx.ObjectStore("s");
            Put(store, "a");
            Put(store, "b");
            Assert.Equal(TransactionState.Active, tx.State);
        });
        Assert.Equal(["success@Request", "success@Request", "complete@Transaction"], h.Dispatcher.Log);
        Assert.Equal(TransactionState.Finished, tx!.State);
        var err = Assert.Throws<DomError>(() => Put(store!, "c"));
        Assert.Equal("TransactionInactiveError", err.Name);
    }

    [Fact]
    public void A_transaction_stays_active_for_microtasks_of_the_same_task_only()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        int placed = 0;
        string? laterError = null;
        h.Loop.RunScript(() =>
        {
            var store = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s");
            Put(store, 1);
            h.Loop.Enqueue(() =>
            {
                Put(store, 2);
                placed++;
            });
            h.Loop.QueueScript(() => laterError = Assert.Throws<DomError>(() => Put(store, 3)).Name);
        });
        Assert.Equal(1, placed);
        Assert.Equal("TransactionInactiveError", laterError);
        Assert.Equal(2.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
    }

    [Fact]
    public void A_request_made_in_a_success_handler_keeps_the_transaction_alive()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        var order = new List<string>();
        h.Loop.RunScript(() =>
        {
            var tx = Tx(db, TransactionMode.ReadWrite, "s");
            var store = tx.ObjectStore("s");
            var r1 = Put(store, "one");
            h.Dispatcher.On(r1, "success", _ =>
            {
                order.Add("r1");
                var r2 = Put(store, "two");
                h.Dispatcher.On(r2, "success", _ => order.Add("r2"));
            });
            h.Dispatcher.On(tx, "complete", _ => order.Add("complete"));
        });
        Assert.Equal(["r1", "r2", "complete"], order);
    }

    [Fact]
    public void A_transaction_with_no_requests_completes()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        h.Dispatcher.Log.Clear();
        h.Loop.RunScript(() => Tx(db, TransactionMode.ReadOnly, "s"));
        Assert.Equal(["complete@Transaction"], h.Dispatcher.Log);
    }

    [Fact]
    public void Explicit_commit_finishes_without_waiting_for_the_handlers()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        h.Dispatcher.Log.Clear();
        h.Loop.RunScript(() =>
        {
            var tx = Tx(db, TransactionMode.ReadWrite, "s");
            var r = Put(tx.ObjectStore("s"), "x");
            h.Dispatcher.On(r, "success", _ => Assert.Equal(TransactionState.Committing, tx.State));
            tx.CommitByScript();
            Assert.Equal(TransactionState.Committing, tx.State);
            Assert.Equal("TransactionInactiveError", Assert.Throws<DomError>(() => Put(tx.ObjectStore("s"), "y")).Name);
        });
        Assert.Equal(["success@Request", "complete@Transaction"], h.Dispatcher.Log);
        Assert.Equal(1.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
    }

    [Fact]
    public void Abort_fails_pending_requests_with_AbortError()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        h.Dispatcher.Log.Clear();
        Request? r1 = null, r2 = null;
        h.Loop.RunScript(() =>
        {
            var tx = Tx(db, TransactionMode.ReadWrite, "s");
            var s = tx.ObjectStore("s");
            r1 = Put(s, "a");
            r2 = Put(s, "b");
            tx.AbortByScript();
            Assert.Equal("InvalidStateError", Assert.Throws<DomError>(() => tx.AbortByScript()).Name);
        });
        Assert.Equal("AbortError", r1!.Error!.Name);
        Assert.Equal("AbortError", r2!.Error!.Name);
        Assert.Equal(["error@Request", "error@Request", "abort@Transaction"], h.Dispatcher.Log);
    }

    [Fact]
    public void Abort_after_the_writes_ran_reverts_them_and_the_key_generator()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        h.Loop.RunScript(() =>
        {
            var tx = Tx(db, TransactionMode.ReadWrite, "s");
            var s = tx.ObjectStore("s");
            Put(s, "a");
            var last = Put(s, "b");
            h.Dispatcher.On(last, "success", _ => tx.AbortByScript());
        });
        Assert.Equal(0.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
        Assert.Equal(1.0, Do(h, db, TransactionMode.ReadWrite, "s", s => Put(s, "c")));
    }

    [Fact]
    public void A_throwing_success_handler_aborts_with_AbortError()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        Transaction? tx = null;
        h.Loop.RunScript(() =>
        {
            tx = Tx(db, TransactionMode.ReadWrite, "s");
            h.Dispatcher.On(Put(tx.ObjectStore("s"), "x"), "success", _ => throw new ScriptThrow());
        });
        Assert.Equal("AbortError", tx!.Error!.Name);
        Assert.Equal(0.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
    }

    [Fact]
    public void A_failed_request_aborts_the_transaction_unless_its_error_is_cancelled()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        Do(h, db, TransactionMode.ReadWrite, "s", s => Put(s, "v", 1.0));
        h.Dispatcher.Log.Clear();
        Transaction? tx1 = null;
        h.Loop.RunScript(() =>
        {
            tx1 = Tx(db, TransactionMode.ReadWrite, "s");
            var s = tx1.ObjectStore("s");
            s.Put("dup", true, 1.0, true);
            Put(s, "z", 2.0);
        });
        Assert.Equal("ConstraintError", tx1!.Error!.Name);
        Assert.Equal(["error@Request", "error@Request", "abort@Transaction"], h.Dispatcher.Log);
        Assert.Equal(1.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));

        h.Dispatcher.Log.Clear();
        Transaction? tx2 = null;
        h.Loop.RunScript(() =>
        {
            tx2 = Tx(db, TransactionMode.ReadWrite, "s");
            var s = tx2.ObjectStore("s");
            var bad = s.Put("dup", true, 1.0, true);
            h.Dispatcher.On(bad, "error", e => e.Canceled = true);
            Put(s, "z", 2.0);
        });
        Assert.Null(tx2!.Error);
        Assert.Equal(["error@Request", "success@Request", "complete@Transaction"], h.Dispatcher.Log);
        Assert.Equal(2.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
    }

    [Fact]
    public void Transactions_with_overlapping_scope_run_one_after_another()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) =>
        {
            c.CreateObjectStore("s", null, true);
            c.CreateObjectStore("other", null, true);
        });
        var log = new List<string>();
        h.Loop.RunScript(() =>
        {
            var w = Tx(db, TransactionMode.ReadWrite, "s");
            var r = Tx(db, TransactionMode.ReadOnly, "s");
            var unrelated = Tx(db, TransactionMode.ReadWrite, "other");
            h.Dispatcher.On(Put(w.ObjectStore("s"), "x"), "success", _ => log.Add("write"));
            h.Dispatcher.On(r.ObjectStore("s").Count(null), "success", e => log.Add("count"));
            h.Dispatcher.On(Put(unrelated.ObjectStore("other"), "y"), "success", _ => log.Add("unrelated"));
            Assert.True(w.Started);
            Assert.False(r.Started);
            Assert.True(unrelated.Started);
        });
        Assert.True(log.IndexOf("write") < log.IndexOf("count"));
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public void The_count_a_later_transaction_sees_includes_the_earlier_writes()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        object? count = null;
        h.Loop.RunScript(() =>
        {
            var w = Tx(db, TransactionMode.ReadWrite, "s");
            Put(w.ObjectStore("s"), 1);
            Put(w.ObjectStore("s"), 2);
            var r = Tx(db, TransactionMode.ReadOnly, "s");
            var c = r.ObjectStore("s").Count(null);
            h.Dispatcher.On(c, "success", _ => count = c.Result);
        });
        Assert.Equal(2.0, count);
    }

    [Fact]
    public void Closing_a_connection_waits_for_its_transactions()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        h.Loop.RunScript(() =>
        {
            var tx = Tx(db, TransactionMode.ReadWrite, "s");
            Put(tx.ObjectStore("s"), 1);
            db.Close();
            Assert.False(db.Closed);
            Assert.True(db.ClosePending);
            Assert.Equal("InvalidStateError", Assert.Throws<DomError>(() => Tx(db, TransactionMode.ReadOnly, "s")).Name);
        });
        Assert.True(db.Closed);
    }

    [Fact]
    public void Transaction_creation_checks_names_and_scope()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        h.Loop.RunScript(() =>
        {
            Assert.Equal("NotFoundError", Assert.Throws<DomError>(() => Tx(db, TransactionMode.ReadOnly, "nope")).Name);
            Assert.Equal("InvalidAccessError", Assert.Throws<DomError>(() => db.CreateTransaction([], TransactionMode.ReadOnly, "default")).Name);
            var tx = Tx(db, TransactionMode.ReadOnly, "s", "s");
            Assert.Equal(["s"], tx.ObjectStoreNames);
            Assert.Same(tx.ObjectStore("s"), tx.ObjectStore("s"));
            Assert.Equal("ReadOnlyError", Assert.Throws<DomError>(() => Put(tx.ObjectStore("s"), 1)).Name);
        });
    }

    // ---- object stores, keys, generators ------------------------------------------------------------------------------------

    [Fact]
    public void Store_operations_in_the_upgrade_transaction_check_the_state_and_names()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) =>
        {
            c.CreateObjectStore("s", KeyPath.FromString("id"), false);
            Assert.Equal("ConstraintError", Assert.Throws<DomError>(() => c.CreateObjectStore("s", null, false)).Name);
            Assert.Equal("InvalidAccessError", Assert.Throws<DomError>(() => c.CreateObjectStore("t", KeyPath.FromString(""), true)).Name);
            Assert.Equal("NotFoundError", Assert.Throws<DomError>(() => c.DeleteObjectStore("zzz")).Name);
        });
        Assert.Equal("InvalidStateError", Assert.Throws<DomError>(() => db.CreateObjectStore("x", null, false)).Name);
    }

    [Fact]
    public void Out_of_line_and_in_line_keys_are_checked()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) =>
        {
            c.CreateObjectStore("out", null, false);
            c.CreateObjectStore("in", KeyPath.FromString("id"), false);
        });
        h.Loop.RunScript(() =>
        {
            var tx = Tx(db, TransactionMode.ReadWrite, "out", "in");
            var o = tx.ObjectStore("out");
            var i = tx.ObjectStore("in");
            Assert.Equal("DataError", Assert.Throws<DomError>(() => Put(o, "v")).Name);
            Assert.Equal("DataError", Assert.Throws<DomError>(() => Put(o, "v", double.NaN)).Name);
            Assert.Equal("DataError", Assert.Throws<DomError>(() => Put(i, O(("id", 1.0)), N(1))).Name);
            Assert.Equal("DataError", Assert.Throws<DomError>(() => Put(i, O(("other", 1.0)))).Name);
            Assert.Equal("DataError", Assert.Throws<DomError>(() => Put(i, O(("id", O())))).Name);
            Assert.Equal("DataCloneError", Assert.Throws<DomError>(() => Put(o, new object(), 1.0)).Name);
        });
    }

    [Fact]
    public void Key_generator_fills_in_line_keys_and_follows_explicit_numbers()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) =>
        {
            c.CreateObjectStore("g", KeyPath.FromString("foo.bar"), true);
            c.CreateObjectStore("o", null, true);
        });
        Assert.Equal(1.0, Do(h, db, TransactionMode.ReadWrite, "g", s => Put(s, O(("foo", O())))));
        Assert.Equal(10.0, Do(h, db, TransactionMode.ReadWrite, "g", s => Put(s, O(("foo", O(("bar", 10.0)))))));
        Assert.Equal(11.0, Do(h, db, TransactionMode.ReadWrite, "g", s => Put(s, O(("zip", O())))));
        var stored = (Dictionary<string, object?>)Do(h, db, TransactionMode.ReadOnly, "g", s => s.Get(11.0))!;
        Assert.Equal(11.0, ((Dictionary<string, object?>)stored["foo"]!)["bar"]);
        Assert.Equal("DataError", Assert.Throws<DomError>(() => Do(h, db, TransactionMode.ReadWrite, "g", s => Put(s, 4.0))).Name);

        Assert.Equal(1.0, Do(h, db, TransactionMode.ReadWrite, "o", s => Put(s, "a")));
        Assert.Equal(5.5, Do(h, db, TransactionMode.ReadWrite, "o", s => Put(s, "b", 5.5)));
        Assert.Equal(6.0, Do(h, db, TransactionMode.ReadWrite, "o", s => Put(s, "c")));
        Assert.Equal("x", Do(h, db, TransactionMode.ReadWrite, "o", s => Put(s, "d", "x")));
        Assert.Equal(7.0, Do(h, db, TransactionMode.ReadWrite, "o", s => Put(s, "e")));
        // Deleting everything does not rewind the generator.
        Do(h, db, TransactionMode.ReadWrite, "o", s => s.Clear());
        Assert.Equal(8.0, Do(h, db, TransactionMode.ReadWrite, "o", s => Put(s, "f")));
    }

    [Fact]
    public void Add_refuses_an_existing_key_and_put_replaces_it()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        Do(h, db, TransactionMode.ReadWrite, "s", s => Put(s, "one", 1.0));
        var err = Assert.Throws<DomError>(() => Do(h, db, TransactionMode.ReadWrite, "s", s => s.Put("two", true, 1.0, true)));
        Assert.Equal("ConstraintError", err.Name);
        Do(h, db, TransactionMode.ReadWrite, "s", s => Put(s, "three", 1.0));
        Assert.Equal("three", Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(1.0)));
    }

    [Fact]
    public void Get_getKey_delete_clear_and_count_with_ranges()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s");
            for (int i = 1; i <= 10; i++)
            {
                Put(s, "v" + i, (double)i);
            }
        });
        Assert.Equal("v3", Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(3.0)));
        Assert.Equal(IdbUndefined.Value, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(99.0)));
        Assert.Equal("v4", Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(KeyRange.LowerBound(N(3.5), false))));
        Assert.Equal(4.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.GetKey(KeyRange.Bound(N(4), N(6), false, false))));
        Assert.Equal(3.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(KeyRange.Bound(N(4), N(6), false, false))));
        Assert.Equal(1.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(KeyRange.Only(N(2)))));
        Assert.Equal(10.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
        Assert.Equal("DataError", Assert.Throws<DomError>(() => Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(null))).Name);
        Do(h, db, TransactionMode.ReadWrite, "s", s => s.Delete(KeyRange.Bound(N(2), N(5), false, true)));
        Assert.Equal(7.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
        Assert.Equal("v5", Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(5.0)));
        Do(h, db, TransactionMode.ReadWrite, "s", s => s.Clear());
        Assert.Equal(0.0, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Count(null)));
    }

    [Fact]
    public void GetAll_returns_values_keys_and_records_in_order_with_count_and_direction()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s");
            for (int i = 1; i <= 6; i++)
            {
                Put(s, "v" + i, (double)i);
            }
        });
        Assert.Equal(["v1", "v2", "v3", "v4", "v5", "v6"], (List<object?>)Do(h, db, TransactionMode.ReadOnly, "s", s => s.GetAll(RetrieveKind.Value, null, CursorDirection.Next, 0))!);
        Assert.Equal([2.0, 3.0], (List<object?>)Do(h, db, TransactionMode.ReadOnly, "s", s => s.GetAll(RetrieveKind.Key, KeyRange.LowerBound(N(2), false), CursorDirection.Next, 2))!);
        Assert.Equal([6.0, 5.0], (List<object?>)Do(h, db, TransactionMode.ReadOnly, "s", s => s.GetAll(RetrieveKind.Key, null, CursorDirection.Prev, 2))!);
        var rec = (RecordSnapshot)((List<object?>)Do(h, db, TransactionMode.ReadOnly, "s", s => s.GetAll(RetrieveKind.Record, null, CursorDirection.Next, 1))!)[0]!;
        Assert.Equal((1.0, 1.0, "v1"), (rec.Key, rec.PrimaryKey, rec.Value));
    }

    [Fact]
    public void Values_are_copied_on_the_way_in_and_out()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, true));
        var original = O(("a", L(1.0, 2.0)));
        Do(h, db, TransactionMode.ReadWrite, "s", s => Put(s, original));
        ((List<object?>)original["a"]!).Add(3.0);
        var got = (Dictionary<string, object?>)Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(1.0))!;
        Assert.Equal(2, ((List<object?>)got["a"]!).Count);
        Assert.NotSame(got, Do(h, db, TransactionMode.ReadOnly, "s", s => s.Get(1.0)));
    }

    [Fact]
    public void Rename_store_and_index_in_the_upgrade()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) =>
        {
            var s = c.CreateObjectStore("old", KeyPath.FromString("id"), false);
            s.CreateIndex("i", "x", false, false);
            s.Rename("new");
            s.Index("i").Rename("j");
            c.CreateObjectStore("other", null, false);
            Assert.Equal("ConstraintError", Assert.Throws<DomError>(() => s.Rename("other")).Name);
        });
        Assert.Equal(["new", "other"], db.ObjectStoreNames);
        h.Loop.RunScript(() => Assert.Equal(["j"], Tx(db, TransactionMode.ReadOnly, "new").ObjectStore("new").IndexNames));
    }

    // ---- indexes --------------------------------------------------------------------------------------------------------------

    private static IdbConnection PeopleDb(IdbHarness h, bool uniqueEmail = false)
    {
        var db = NewDb(h, (c, t) =>
        {
            var s = c.CreateObjectStore("people", KeyPath.FromString("id"), false);
            s.CreateIndex("city", "city", false, false);
            s.CreateIndex("email", "email", uniqueEmail, false);
            s.CreateIndex("tags", "tags", false, true);
        });
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadWrite, "people").ObjectStore("people");
            Put(s, O(("id", 1.0), ("city", "Oslo"), ("email", "a@x"), ("tags", L("red", "blue", "red"))));
            Put(s, O(("id", 2.0), ("city", "Rome"), ("email", "b@x"), ("tags", L("blue"))));
            Put(s, O(("id", 3.0), ("city", "Oslo"), ("email", "c@x"), ("tags", L())));
            Put(s, O(("id", 4.0), ("city", "Bern"), ("email", "d@x")));
            Put(s, O(("id", 5.0), ("city", "Oslo"), ("tags", "notanarray")));
        });
        return db;
    }

    private static List<(object? Key, object? Primary)> WalkIndex(IdbHarness h, IdbConnection db, string index, CursorDirection dir, KeyRange? range = null, Action<Cursor>? step = null, bool keyOnly = false)
    {
        var seen = new List<(object?, object?)>();
        h.Loop.RunScript(() =>
        {
            var ix = Tx(db, TransactionMode.ReadOnly, "people").ObjectStore("people").Index(index);
            var req = ix.OpenCursor(range, dir, keyOnly);
            h.Dispatcher.On(req, "success", _ =>
            {
                if (req.Result is Cursor c)
                {
                    seen.Add((h.Client.Values.FromKey(c.CurrentKey!), h.Client.Values.FromKey(c.EffectiveKey!)));
                    if (step is null)
                    {
                        c.Continue(false, null);
                    }
                    else
                    {
                        step(c);
                    }
                }
            });
        });
        return seen;
    }

    [Fact]
    public void Index_cursor_walks_in_index_key_then_primary_key_order_in_every_direction()
    {
        var h = new IdbHarness();
        var db = PeopleDb(h);
        Assert.Equal([("Bern", 4.0), ("Oslo", 1.0), ("Oslo", 3.0), ("Oslo", 5.0), ("Rome", 2.0)],
            WalkIndex(h, db, "city", CursorDirection.Next));
        Assert.Equal([("Rome", 2.0), ("Oslo", 5.0), ("Oslo", 3.0), ("Oslo", 1.0), ("Bern", 4.0)],
            WalkIndex(h, db, "city", CursorDirection.Prev));
        Assert.Equal([("Bern", 4.0), ("Oslo", 1.0), ("Rome", 2.0)],
            WalkIndex(h, db, "city", CursorDirection.NextUnique));
        Assert.Equal([("Rome", 2.0), ("Oslo", 1.0), ("Bern", 4.0)],
            WalkIndex(h, db, "city", CursorDirection.PrevUnique));
    }

    [Fact]
    public void Index_cursor_respects_the_range()
    {
        var h = new IdbHarness();
        var db = PeopleDb(h);
        Assert.Equal([("Oslo", 1.0), ("Oslo", 3.0), ("Oslo", 5.0)],
            WalkIndex(h, db, "city", CursorDirection.Next, KeyRange.Only(Key.FromString("Oslo"))));
        Assert.Equal([("Oslo", 1.0), ("Oslo", 3.0), ("Oslo", 5.0), ("Rome", 2.0)],
            WalkIndex(h, db, "city", CursorDirection.Next, KeyRange.LowerBound(Key.FromString("Bern"), true)));
    }

    [Fact]
    public void Cursor_continue_to_a_key_and_continuePrimaryKey_and_advance()
    {
        var h = new IdbHarness();
        var db = PeopleDb(h);
        Assert.Equal([("Bern", 4.0), ("Rome", 2.0)],
            WalkIndex(h, db, "city", CursorDirection.Next, null, c =>
            {
                if (c.CurrentKey!.Text == "Bern")
                {
                    c.Continue(true, "Pa");
                }
                else
                {
                    c.Continue(false, null);
                }
            }));
        // continuePrimaryKey jumps inside a run of equal index keys.
        Assert.Equal([("Bern", 4.0), ("Oslo", 3.0), ("Oslo", 5.0), ("Rome", 2.0)],
            WalkIndex(h, db, "city", CursorDirection.Next, null, c =>
            {
                if (c.CurrentKey!.Text == "Bern")
                {
                    c.ContinuePrimaryKey("Oslo", 2.0);
                }
                else
                {
                    c.Continue(false, null);
                }
            }));
        Assert.Equal([("Bern", 4.0), ("Oslo", 3.0), ("Rome", 2.0)],
            WalkIndex(h, db, "city", CursorDirection.Next, null, c => c.Advance(c.CurrentKey!.Text == "Rome" ? 1u : 2u)));
        Assert.Equal([("Rome", 2.0), ("Oslo", 1.0)],
            WalkIndex(h, db, "city", CursorDirection.Prev, null, c =>
            {
                if (c.CurrentKey!.Text == "Rome")
                {
                    c.ContinuePrimaryKey("Oslo", 1.0);
                }
            }));
    }

    [Fact]
    public void Cursor_continue_rejects_keys_that_do_not_move_forward()
    {
        var h = new IdbHarness();
        var db = PeopleDb(h);
        var errors = new List<string>();
        WalkIndex(h, db, "city", CursorDirection.Next, null, c =>
        {
            errors.Add(Assert.Throws<DomError>(() => c.Continue(true, "Bern")).Name);
            errors.Add(Assert.Throws<DomError>(() => c.Continue(true, double.NaN)).Name);
            c.Continue(false, null);
            errors.Add(Assert.Throws<DomError>(() => c.Continue(false, null)).Name);
            errors.Add(Assert.Throws<DomError>(() => c.Update("x")).Name);
        });
        Assert.Equal(["DataError", "DataError", "InvalidStateError", "ReadOnlyError"], errors.Take(4));
    }

    [Fact]
    public void Store_cursor_walks_every_direction_and_key_only_cursors_have_no_value()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", null, false));
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s");
            foreach (var k in Shuffled)
            {
                Put(s, "v" + k, k);
            }
        });
        List<object?> Walk(CursorDirection d, KeyRange? r, bool keyOnly)
        {
            var keys = new List<object?>();
            h.Loop.RunScript(() =>
            {
                var req = Tx(db, TransactionMode.ReadOnly, "s").ObjectStore("s").OpenCursor(r, d, keyOnly);
                h.Dispatcher.On(req, "success", _ =>
                {
                    if (req.Result is Cursor c)
                    {
                        keys.Add(keyOnly ? c.Value : c.Value is string v ? v + "/" + c.CurrentKey!.Number : null);
                        keys.Add(c.CurrentKey!.Number);
                        c.Continue(false, null);
                    }
                });
            });
            return keys;
        }
        Assert.Equal(["v1/1", 1.0, "v2/2", 2.0, "v3/3", 3.0, "v4/4", 4.0, "v5/5", 5.0], Walk(CursorDirection.Next, null, false).Select(x => x is double d ? (object)d : x).ToList());
        Assert.Equal([5.0, 4.0, 3.0], Walk(CursorDirection.Prev, KeyRange.LowerBound(N(3), false), false).Where(x => x is double).ToList());
        Assert.Equal([2.0, 3.0, 4.0], Walk(CursorDirection.NextUnique, KeyRange.Bound(N(2), N(4), false, false), true).Where(x => x is double).ToList());
        Assert.Equal([null, 4.0, null, 3.0], Walk(CursorDirection.PrevUnique, KeyRange.Bound(N(3), N(4), false, false), true));
    }

    [Fact]
    public void Cursor_update_and_delete_change_the_record_the_cursor_is_on()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", KeyPath.FromString("id"), false));
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s");
            for (int i = 1; i <= 4; i++)
            {
                Put(s, O(("id", (double)i), ("n", (double)i)));
            }
        });
        h.Loop.RunScript(() =>
        {
            var req = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s").OpenCursor(null, CursorDirection.Next, false);
            h.Dispatcher.On(req, "success", _ =>
            {
                if (req.Result is not Cursor c)
                {
                    return;
                }
                var v = (Dictionary<string, object?>)c.Value!;
                if ((double)v["id"]! == 2.0)
                {
                    c.Delete();
                }
                else if ((double)v["id"]! == 3.0)
                {
                    v["n"] = 300.0;
                    c.Update(v);
                    Assert.Equal("DataError", Assert.Throws<DomError>(() => c.Update(O(("id", 9.0)))).Name);
                }
                c.Continue(false, null);
            });
        });
        var all = (List<object?>)Do(h, db, TransactionMode.ReadOnly, "s", s => s.GetAll(RetrieveKind.Value, null, CursorDirection.Next, 0))!;
        Assert.Equal([1.0, 3.0, 4.0], all.Select(x => ((Dictionary<string, object?>)x!)["id"]).ToList());
        Assert.Equal(300.0, ((Dictionary<string, object?>)all[1]!)["n"]);
    }

    [Fact]
    public void Index_get_getAll_count_and_multiEntry()
    {
        var h = new IdbHarness();
        var db = PeopleDb(h);
        var results = new Dictionary<string, Request>();
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadOnly, "people").ObjectStore("people");
            var city = s.Index("city");
            var tags = s.Index("tags");
            results["get"] = city.Get("Oslo");
            results["key"] = city.GetKey("Oslo");
            results["count"] = city.Count(null);
            results["keys"] = city.GetAll(RetrieveKind.Key, "Oslo", CursorDirection.Next, 0);
            results["blue"] = tags.GetAll(RetrieveKind.Key, "blue", CursorDirection.Next, 0);
            results["tagcount"] = tags.Count(null);
            results["uniq"] = city.GetAll(RetrieveKind.Key, null, CursorDirection.NextUnique, 0);
            results["puniq"] = city.GetAll(RetrieveKind.Key, null, CursorDirection.PrevUnique, 2);
        });
        Assert.Equal(1.0, ((Dictionary<string, object?>)results["get"].Result!)["id"]);
        Assert.Equal(1.0, results["key"].Result);
        Assert.Equal(5.0, results["count"].Result);
        Assert.Equal([1.0, 3.0, 5.0], (List<object?>)results["keys"].Result!);
        Assert.Equal([1.0, 2.0], (List<object?>)results["blue"].Result!);
        // red and blue of person 1 (the duplicate red counts once), blue of person 2, and person 5's plain string.
        Assert.Equal(4.0, results["tagcount"].Result);
        Assert.Equal([1.0, 2.0, 4.0], ((List<object?>)results["uniq"].Result!).OrderBy(x => (double)x!).ToList());
        Assert.Equal(2, ((List<object?>)results["puniq"].Result!).Count);
    }

    [Fact]
    public void Unique_index_violation_fails_the_request_with_ConstraintError_and_rolls_it_back()
    {
        var h = new IdbHarness();
        var db = PeopleDb(h, uniqueEmail: true);
        Request? bad = null;
        Transaction? tx = null;
        h.Loop.RunScript(() =>
        {
            tx = Tx(db, TransactionMode.ReadWrite, "people");
            var s = tx.ObjectStore("people");
            bad = Put(s, O(("id", 10.0), ("city", "Oslo"), ("email", "a@x")));
            h.Dispatcher.On(bad, "error", e => e.Canceled = true);
        });
        Assert.Equal("ConstraintError", bad!.Error!.Name);
        Assert.Null(tx!.Error);
        Assert.Equal(IdbUndefined.Value, Do(h, db, TransactionMode.ReadOnly, "people", s => s.Get(10.0)));
        Assert.Equal(5.0, Do(h, db, TransactionMode.ReadOnly, "people", s => s.Count(null)));
        // Replacing a record with the same unique value is fine.
        Do(h, db, TransactionMode.ReadWrite, "people", s => Put(s, O(("id", 1.0), ("city", "Nice"), ("email", "a@x"))));
        Assert.Equal(1.0, Do(h, db, TransactionMode.ReadOnly, "people", s => s.Index("city").Count(Key.FromString("Nice") is var k ? KeyRange.Only(k) : null)));
    }

    [Fact]
    public void Updating_or_deleting_a_record_updates_its_index_entries()
    {
        var h = new IdbHarness();
        var db = PeopleDb(h);
        Do(h, db, TransactionMode.ReadWrite, "people", s => Put(s, O(("id", 1.0), ("city", "Nice"), ("email", "a@x"), ("tags", L("green")))));
        Do(h, db, TransactionMode.ReadWrite, "people", s => s.Delete(3.0));
        Assert.Equal([("Bern", 4.0), ("Nice", 1.0), ("Oslo", 5.0), ("Rome", 2.0)], WalkIndex(h, db, "city", CursorDirection.Next));
        Assert.Equal([("blue", 2.0), ("green", 1.0), ("notanarray", 5.0)], WalkIndex(h, db, "tags", CursorDirection.Next));
        Do(h, db, TransactionMode.ReadWrite, "people", s => s.Clear());
        Assert.Empty(WalkIndex(h, db, "city", CursorDirection.Next));
    }

    [Fact]
    public void Creating_a_unique_index_over_duplicate_data_aborts_the_upgrade()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", KeyPath.FromString("id"), false));
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s");
            Put(s, O(("id", 1.0), ("k", "same")));
            Put(s, O(("id", 2.0), ("k", "same")));
        });
        db.Close();
        h.Loop.RunUntilIdle();
        var req = h.OpenRequest("db", 2, (c, t, e) => t.ObjectStore("s").CreateIndex("byK", "k", true, false), "up");
        h.Loop.RunUntilIdle();
        Assert.Equal("AbortError", req.Error!.Name);
        var again = h.Open("db", null)!;
        Assert.Equal(1, again.Version);
        h.Loop.RunScript(() => Assert.Empty(Tx(again, TransactionMode.ReadOnly, "s").ObjectStore("s").IndexNames));
    }

    [Fact]
    public void Creating_an_index_fills_it_from_existing_records_and_orders_it_after_earlier_requests()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) => c.CreateObjectStore("s", KeyPath.FromString("id"), false));
        h.Loop.RunScript(() => Put(Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s"), O(("id", 1.0), ("k", "b"))));
        db.Close();
        h.Loop.RunUntilIdle();
        Request? count = null;
        h.Open("db", 2, (c, t, e) =>
        {
            var s = t.ObjectStore("s");
            // Queued before createIndex: runs before the index exists, so it must not fail its uniqueness.
            Put(s, O(("id", 2.0), ("k", "a")));
            var ix = s.CreateIndex("byK", "k", true, false);
            Put(s, O(("id", 3.0), ("k", "c")));
            count = ix.Count(null);
        });
        Assert.Equal(3.0, count!.Result);
    }

    [Fact]
    public void Index_errors_follow_the_spec_order()
    {
        var h = new IdbHarness();
        h.Open("db", 1, (c, t, e) =>
        {
            var s = c.CreateObjectStore("s", null, false);
            s.CreateIndex("i", "a", false, false);
            Assert.Equal("ConstraintError", Assert.Throws<DomError>(() => s.CreateIndex("i", "b", false, false)).Name);
            Assert.Equal("SyntaxError", Assert.Throws<DomError>(() => s.CreateIndex("j", "a b", false, false)).Name);
            Assert.Equal("InvalidAccessError", Assert.Throws<DomError>(() => s.CreateIndex("j", AB, false, true)).Name);
            Assert.Equal("NotFoundError", Assert.Throws<DomError>(() => s.DeleteIndex("zzz")).Name);
            Assert.Equal("NotFoundError", Assert.Throws<DomError>(() => s.Index("zzz")).Name);
            s.CreateIndex("compound", ABC, false, false);
            s.DeleteIndex("i");
            Assert.Equal(["compound"], s.IndexNames);
        });
    }

    [Fact]
    public void Compound_index_keys_sort_as_arrays()
    {
        var h = new IdbHarness();
        var db = NewDb(h, (c, t) =>
        {
            var s = c.CreateObjectStore("s", KeyPath.FromString("id"), false);
            s.CreateIndex("ab", AB, false, false);
        });
        h.Loop.RunScript(() =>
        {
            var s = Tx(db, TransactionMode.ReadWrite, "s").ObjectStore("s");
            Put(s, O(("id", 1.0), ("a", 2.0), ("b", "x")));
            Put(s, O(("id", 2.0), ("a", 1.0), ("b", "z")));
            Put(s, O(("id", 3.0), ("a", 1.0), ("b", "y")));
            Put(s, O(("id", 4.0), ("a", 1.0)));   // no b: not indexed
        });
        var got = (List<object?>)Do(h, db, TransactionMode.ReadOnly, "s", s => s.Index("ab").GetAll(RetrieveKind.Key, null, CursorDirection.Next, 0))!;
        Assert.Equal([3.0, 2.0, 1.0], got);
    }

    // ---- persistence -----------------------------------------------------------------------------------------------------------

    private static string ScratchDir(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "owr-idb-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Data_survives_a_restart_on_a_OneLite_file_in_a_folder()
    {
        string dir = ScratchDir("persist");
        try
        {
            using (var first = IdbBackendFor(new DirectoryStorageResolver(dir)))
            {
                var h = new IdbHarness(first);
                var db = h.Open("app", 3, (c, t, e) =>
                {
                    var s = c.CreateObjectStore("people", KeyPath.FromString("id"), true);
                    s.CreateIndex("city", "city", false, false);
                    c.CreateObjectStore("blobs", null, false);
                })!;
                h.Loop.RunScript(() =>
                {
                    var tx = Tx(db, TransactionMode.ReadWrite, "people", "blobs");
                    var p = tx.ObjectStore("people");
                    Put(p, O(("name", "Ada"), ("city", "London")));
                    Put(p, O(("name", "Bob"), ("city", "Paris")));
                    Put(p, O(("name", "Cy"), ("city", "London")));
                    Put(tx.ObjectStore("blobs"), Bytes123, L("a", 1.0));
                    Put(tx.ObjectStore("blobs"), "gone", "tmp");
                    tx.ObjectStore("blobs").Delete("tmp");
                });
                // A transaction that aborts leaves nothing behind.
                h.Loop.RunScript(() =>
                {
                    var tx = Tx(db, TransactionMode.ReadWrite, "people");
                    Put(tx.ObjectStore("people"), O(("name", "Ghost"), ("city", "Nowhere")));
                    tx.AbortByScript();
                });
                db.Close();
                h.Loop.RunUntilIdle();
            }

            using var second = IdbBackendFor(new DirectoryStorageResolver(dir));
            var h2 = new IdbHarness(second);
            Assert.Equal([("app", 3L)], second.ListDatabases());
            bool upgraded = false;
            var db2 = h2.Open("app", null, (c, t, e) => upgraded = true)!;
            Assert.False(upgraded);
            Assert.Equal(3, db2.Version);
            Assert.Equal(["blobs", "people"], db2.ObjectStoreNames);
            Assert.Equal(3.0, Do(h2, db2, TransactionMode.ReadOnly, "people", s => s.Count(null)));
            Assert.Equal(["London", "Paris", "London"], ((List<object?>)Do(h2, db2, TransactionMode.ReadOnly, "people", s => s.GetAll(RetrieveKind.Value, null, CursorDirection.Next, 0))!)
                .Select(v => ((Dictionary<string, object?>)v!)["city"]).ToList());
            Assert.Equal([1.0, 3.0], (List<object?>)Do(h2, db2, TransactionMode.ReadOnly, "people", s => s.Index("city").GetAll(RetrieveKind.Key, "London", CursorDirection.Next, 0))!);
            Assert.Equal(Bytes123, (byte[])Do(h2, db2, TransactionMode.ReadOnly, "blobs", s => s.Get(L("a", 1.0)))!);
            Assert.Equal(IdbUndefined.Value, Do(h2, db2, TransactionMode.ReadOnly, "blobs", s => s.Get("tmp")));
            // The key generator continues where it was (the aborted put does not count).
            Assert.Equal(4.0, Do(h2, db2, TransactionMode.ReadWrite, "people", s => Put(s, O(("name", "Di"), ("city", "Oslo")))));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Deleted_and_renamed_things_stay_deleted_and_renamed_after_a_restart()
    {
        var resolver = new InMemoryStorageResolver();
        using (var first = IdbBackendFor(resolver))
        {
            var h = new IdbHarness(first);
            h.Open("keep", 1, (c, t, e) => c.CreateObjectStore("s", null, false))!.Close();
            h.Open("drop", 1, (c, t, e) => c.CreateObjectStore("s", null, false))!.Close();
            var del = first.Delete(h.Client, "drop");
            h.Loop.RunUntilIdle();
            Assert.True(del.Done);
            var c2 = h.Open("keep", 2, (c, t, e) =>
            {
                var s = t.ObjectStore("s");
                s.CreateIndex("i", "x", false, false);
                s.Rename("renamed");
                s.Index("i").Rename("j");
            })!;
            h.Loop.RunScript(() => Put(Tx(c2, TransactionMode.ReadWrite, "renamed").ObjectStore("renamed"), O(("x", 5.0)), 1.0));
            c2.Close();
            h.Loop.RunUntilIdle();
        }
        using var second = IdbBackendFor(resolver);
        var h2 = new IdbHarness(second);
        Assert.Equal([("keep", 2L)], second.ListDatabases());
        var db = h2.Open("keep", null)!;
        Assert.Equal(["renamed"], db.ObjectStoreNames);
        Assert.Equal([1.0], (List<object?>)Do(h2, db, TransactionMode.ReadOnly, "renamed", s => s.Index("j").GetAll(RetrieveKind.Key, 5.0, CursorDirection.Next, 0))!);
    }

    [Fact]
    public void Backend_for_a_host_is_shared_per_storage_key_and_refuses_opaque_origins()
    {
        var resolver = new InMemoryStorageResolver();
        Assert.Same(IdbBackend.For(resolver, "https://a.test"), IdbBackend.For(resolver, "https://a.test"));
        Assert.NotSame(IdbBackend.For(resolver, "https://a.test"), IdbBackend.For(resolver, "https://b.test"));
        Assert.Equal("SecurityError", Assert.Throws<DomError>(() => IdbBackend.For(resolver, "null")).Name);
    }

    [Fact]
    public void Two_contexts_of_one_key_see_each_others_versionchange()
    {
        var resolver = new InMemoryStorageResolver();
        var backend = IdbBackend.For(resolver, "https://a.test");
        var a = new IdbHarness(backend);
        var b = new IdbHarness(backend, a.Loop);
        var ca = a.Open("shared", 1, (c, t, e) => c.CreateObjectStore("s", null, false))!;
        bool sawVersionChange = false;
        a.Dispatcher.On(ca, "versionchange", e =>
        {
            sawVersionChange = true;
            ca.Close();
        });
        var cb = b.Open("shared", 2, (c, t, e) => Assert.Equal(1, e.OldVersion));
        Assert.True(sawVersionChange);
        Assert.Equal(2, cb!.Version);
    }

    private static IdbBackend IdbBackendFor(IStorageResolver resolver)
    {
        var location = new StorageLocation(StorageKind.IndexedDb, "https://a.test");
        return new IdbBackend(() => new OneLitePersistence(resolver.Resolve(location)));
    }
}
