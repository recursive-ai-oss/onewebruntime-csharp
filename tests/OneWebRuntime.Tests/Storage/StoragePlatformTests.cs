using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.IndexedDb;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

/// <summary>The public IndexedDB and Web Storage classes driven the way C# code uses them, on the real event loop.</summary>
public sealed class StoragePlatformTests
{
    private sealed class Prompt(PermissionState answer) : IPermissionPrompt
    {
        public List<string> Asked { get; } = [];

        public ValueTask<PermissionState> QueryAsync(string name, string origin, CancellationToken cancellationToken) =>
            ValueTask.FromResult(PermissionState.Prompt);

        public ValueTask<PermissionState> RequestAsync(string name, string origin, CancellationToken cancellationToken)
        {
            Asked.Add(name + "@" + origin);
            return ValueTask.FromResult(answer);
        }
    }

    private sealed class Quota : InMemoryStorageResolverWrapper, IStorageQuota
    {
        public ValueTask<StorageUsage> EstimateAsync(string origin, ulong engineUsage, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new StorageUsage(engineUsage + 1, 12345));
    }

    private class InMemoryStorageResolverWrapper : IStorageResolver
    {
        private readonly InMemoryStorageResolver _inner = new();

        public IStorageArea Resolve(StorageLocation location) => _inner.Resolve(location);
    }

    private sealed class Page
    {
        public Page(string url = "https://app.test/index.html", IStorageResolver? storage = null, IPermissionPrompt? prompt = null)
        {
            Sync = new ManualSynchronizationContext();
            var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Host = new WebHost
            {
                Clock = clock,
                Scheduler = clock,
                SynchronizationContext = Sync,
                Storage = storage ?? new InMemoryStorageResolver(),
                Permissions = prompt ?? DenyPermissions.Instance,
            };
            Context = new ScriptingContext(Host, new Uri(url));
            Window = Context.WindowObject;
        }

        public ManualSynchronizationContext Sync { get; }

        public WebHost Host { get; }

        public ScriptingContext Context { get; }

        public Window Window { get; }

        public List<string> Log { get; } = [];

        public void Run() => Sync.RunUntilEmpty();

        public void Task(Action steps)
        {
            Context.Loop.QueueTask(TaskSource.Miscellaneous, steps);
            Run();
        }
    }

    private static Dictionary<string, object?> Person(double id, string name, double age) =>
        new() { ["id"] = id, ["name"] = name, ["age"] = age };

    [Fact]
    public void Open_upgrade_write_read_and_walk_a_cursor_through_the_public_classes()
    {
        var p = new Page();
        var log = p.Log;
        IDBDatabase? db = null;
        var open = p.Window.IndexedDB.Open("app", 1);
        Assert.Equal(IDBRequestReadyState.Pending, open.ReadyState);
        Assert.Throws<DomException>(() => open.Result);
        open.Upgradeneeded += e =>
        {
            var ev = Assert.IsType<IDBVersionChangeEvent>(e);
            log.Add("upgradeneeded " + ev.OldVersion + "->" + ev.NewVersion);
            var d = (IDBDatabase)open.Result!;
            var store = d.CreateObjectStore("people", new IDBObjectStoreParameters { KeyPath = new Union<string, IReadOnlyList<string>>("id") });
            store.CreateIndex("byName", new Union<string, IReadOnlyList<string>>("name"), new IDBIndexParameters { Unique = true });
            Assert.Same(store, open.Transaction!.ObjectStore("people"));
            Assert.Equal(IDBTransactionMode.Versionchange, open.Transaction!.Mode);
            store.Put(Person(1, "Ada", 36));
            store.Put(Person(2, "Brian", 40));
        };
        open.Success += _ => { db = (IDBDatabase)open.Result!; log.Add("open success"); };
        p.Run();
        Assert.NotNull(db);
        Assert.Equal(["upgradeneeded 0->1", "open success"], log);
        Assert.Equal(1UL, db.Version);
        Assert.Equal(["people"], db.ObjectStoreNames);
        Assert.Null(open.Transaction);

        // A readwrite transaction adds a record; complete fires after the request's success.
        var tx = db.Transaction(new Union<string, IReadOnlyList<string>>("people"), IDBTransactionMode.Readwrite);
        tx.Complete += _ => log.Add("complete");
        var people = tx.ObjectStore("people");
        Assert.Same(people, tx.ObjectStore("people"));
        Assert.Same(db, tx.Db);
        var add = people.Add(Person(3, "Cleo", 29));
        add.Success += _ => log.Add("add success " + add.Result);
        p.Run();
        Assert.Equal(["upgradeneeded 0->1", "open success", "add success 3", "complete"], log);

        // Walk an index cursor in order.
        var names = new List<string>();
        var tx2 = db.Transaction(new Union<string, IReadOnlyList<string>>("people"));
        var cursorRequest = tx2.ObjectStore("people").Index("byName").OpenCursor();
        cursorRequest.Success += _ =>
        {
            if (cursorRequest.Result is IDBCursorWithValue c)
            {
                var value = (Dictionary<string, object?>)c.Value!;
                names.Add(c.Key + ":" + c.PrimaryKey + ":" + value["age"]);
                c.Continue();
            }
            else
            {
                names.Add("end");
            }
        };
        p.Run();
        Assert.Equal(["Ada:1:36", "Brian:2:40", "Cleo:3:29", "end"], names);

        // getAll with a range and records.
        object? all = null;
        var tx3 = db.Transaction(new Union<string, IReadOnlyList<string>>("people"));
        var r = tx3.ObjectStore("people").GetAllKeys(IDBKeyRange.LowerBound(2.0));
        r.Success += _ => all = r.Result;
        var rec = tx3.ObjectStore("people").GetAllRecords(new IDBGetAllOptions { Query = IDBKeyRange.Only(1.0) });
        IDBRecord? first = null;
        rec.Success += _ => first = ((List<object?>)rec.Result!)[0] as IDBRecord;
        p.Run();
        Assert.Equal([2.0, 3.0], (List<object?>)all!);
        Assert.Equal(1.0, first!.PrimaryKey);
        Assert.Equal("Ada", ((Dictionary<string, object?>)first.Value!)["name"]);
    }

    [Fact]
    public void Request_errors_bubble_through_the_transaction_to_the_database_and_capture_listeners_see_them_first()
    {
        var p = new Page();
        var log = p.Log;
        p.Context.Loop.ExceptionObserver = r => log.Add("REPORTED " + r.Message);
        IDBDatabase? db = null;
        var open = p.Window.IndexedDB.Open("bubbles", 1);
        open.Upgradeneeded += _ => ((IDBDatabase)open.Result!).CreateObjectStore("s");
        open.Success += _ => db = (IDBDatabase)open.Result!;
        open.ErrorEvent += _ => log.Add("OPEN ERR " + open.Error!.Name + open.Error.Message);
        p.Run();
        Assert.Empty(log);

        var tx = db!.Transaction(new Union<string, IReadOnlyList<string>>("s"), IDBTransactionMode.Readwrite);
        var s = tx.ObjectStore("s");
        var capture = new CaptureListener(e => log.Add("db capture " + e.Type + " phase " + e.EventPhase));
        db.AddEventListener("error", capture, new Union<AddEventListenerOptions, bool>(true));
        tx.AddEventListener("error", new CaptureListener(_ => log.Add("transaction error")), null);
        db.Error += e => { log.Add("db error"); e.PreventDefault(); };
        s.Add("a", 1.0);
        var dup = s.Add("b", 1.0);
        dup.ErrorEvent += e => log.Add("request error " + dup.Error!.Name + " bubbles=" + e.Bubbles);
        tx.Complete += _ => log.Add("complete");
        tx.AbortEvent += _ => log.Add("abort");
        p.Run();
        Assert.Equal(
            [
                "db capture error phase 1",
                "request error ConstraintError bubbles=True",
                "transaction error",
                "db error",
                "complete",
            ],
            log);
    }

    [Fact]
    public void A_listener_that_throws_aborts_the_transaction_and_the_exception_is_reported()
    {
        var p = new Page();
        var log = p.Log;
        var reported = new List<string>();
        p.Context.Loop.ExceptionObserver = r => reported.Add(r.Message);
        IDBDatabase? db = null;
        var open = p.Window.IndexedDB.Open("throws", 1);
        open.Upgradeneeded += _ => ((IDBDatabase)open.Result!).CreateObjectStore("s");
        open.Success += _ => db = (IDBDatabase)open.Result!;
        p.Run();

        var tx = db!.Transaction(new Union<string, IReadOnlyList<string>>("s"), IDBTransactionMode.Readwrite);
        tx.AbortEvent += _ => log.Add("abort error=" + tx.Error?.Name);
        tx.Complete += _ => log.Add("complete");
        db.Abort += _ => log.Add("db abort");
        var put = tx.ObjectStore("s").Put("v", 1.0);
        put.Success += _ => throw new InvalidOperationException("boom");
        p.Run();
        Assert.Equal(["abort error=AbortError", "db abort"], log);
        Assert.Contains(reported, m => m.Contains("boom", StringComparison.Ordinal));

        // The write did not survive.
        var tx2 = db.Transaction(new Union<string, IReadOnlyList<string>>("s"));
        var count = tx2.ObjectStore("s").Count();
        object? n = null;
        count.Success += _ => n = count.Result;
        p.Run();
        Assert.Equal(0.0, Convert.ToDouble(n, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Public_members_throw_the_spec_named_errors()
    {
        var p = new Page();
        IDBDatabase? db = null;
        var open = p.Window.IndexedDB.Open("errs", 1);
        open.Upgradeneeded += _ => ((IDBDatabase)open.Result!).CreateObjectStore("s");
        open.Success += _ => db = (IDBDatabase)open.Result!;
        p.Run();
        Assert.Throws<ArgumentException>(() => p.Window.IndexedDB.Open("x", 0));
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => db!.Transaction(new Union<string, IReadOnlyList<string>>("nope"))).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => db!.CreateObjectStore("t")).Name);
        IDBTransaction? tx = null;
        IDBObjectStore? held = null;
        p.Task(() =>
        {
            tx = db!.Transaction(new Union<string, IReadOnlyList<string>>("s"));
            Assert.Equal("ReadOnlyError", Assert.Throws<DomException>(() => tx.ObjectStore("s").Put("v", 1.0)).Name);
            Assert.Equal("DataError", Assert.Throws<DomException>(() => tx.ObjectStore("s").Get(null)).Name);
            Assert.Equal("DataError", Assert.Throws<DomException>(() => IDBKeyRange.Bound(2.0, 1.0)).Name);
            held = tx.ObjectStore("s");
        });
        Assert.Equal("TransactionInactiveError", Assert.Throws<DomException>(() => held!.Get(1.0)).Name);
        Assert.Equal(-1, p.Window.IndexedDB.Cmp(1.0, "a"));
        Assert.Equal(0, p.Window.IndexedDB.Cmp("a", "a"));
        Assert.Equal("DataError", Assert.Throws<DomException>(() => p.Window.IndexedDB.Cmp(new object(), 1.0)).Name);
    }

    [Fact]
    public async Task Databases_lists_what_was_opened_and_delete_removes_it()
    {
        var p = new Page();
        var open = p.Window.IndexedDB.Open("listed", 3);
        p.Run();
        ((IDBDatabase)open.Result!).Close();
        Task<IReadOnlyList<IDBDatabaseInfo>>? listing = null;
        p.Context.Loop.QueueTask(TaskSource.Miscellaneous, () => listing = p.Window.IndexedDB.Databases());
        p.Run();
        // The list is produced inside a loop task, so the task is complete once the loop has run; no wall-clock wait.
        Assert.True(listing!.IsCompleted);
        IReadOnlyList<IDBDatabaseInfo> infos = await listing;
        Assert.Equal("listed", Assert.Single(infos).Name);
        Assert.Equal(3UL, infos[0].Version);

        var del = p.Window.IndexedDB.DeleteDatabase("listed");
        bool ok = false;
        del.Success += _ => ok = true;
        p.Run();
        Assert.True(ok);
        Assert.Null(del.Result);
    }

    [Fact]
    public void Data_persists_through_the_host_resolver_across_pages()
    {
        var resolver = new InMemoryStorageResolver();
        var a = new Page(storage: resolver);
        var open = a.Window.IndexedDB.Open("keep", 1);
        open.Upgradeneeded += _ =>
        {
            var s = ((IDBDatabase)open.Result!).CreateObjectStore("s");
            s.Put("hello", "k");
        };
        a.Run();
        ((IDBDatabase)open.Result!).Close();
        a.Run();
        IdbBackendReset(resolver);

        var b = new Page(storage: resolver);
        var o2 = b.Window.IndexedDB.Open("keep");
        object? got = null;
        o2.Success += _ =>
        {
            var d = (IDBDatabase)o2.Result!;
            var g = d.Transaction(new Union<string, IReadOnlyList<string>>("s")).ObjectStore("s").Get("k");
            g.Success += _ => got = g.Result;
        };
        b.Run();
        Assert.Equal("hello", got);
    }

    private static void IdbBackendReset(IStorageResolver resolver) =>
        RecursiveAI.OneWebRuntime.IndexedDb.Engine.IdbBackend.For(resolver, "https://app.test").Dispose();

    [Fact]
    public void Local_and_session_storage_work_through_the_window_and_other_windows_see_storage_events()
    {
        var resolver = new InMemoryStorageResolver();
        var a = new Page(storage: resolver);
        var b = new Page(storage: resolver);
        Assert.Same(a.Window.LocalStorage, a.Window.LocalStorage);
        a.Window.LocalStorage.SetItem("k", "v");
        Assert.Equal("v", b.Window.LocalStorage.GetItem("k"));
        a.Window.SessionStorage.SetItem("k", "mine");
        Assert.Null(b.Window.SessionStorage.GetItem("k"));
        Assert.Equal(1u, a.Window.LocalStorage.Length);

        var events = new List<string>();
        b.Window.AddEventListener("storage", new CaptureListener(e =>
        {
            var se = (StorageEvent)e;
            events.Add(se.Key + ":" + se.OldValue + "->" + se.NewValue + " " + se.Url);
            Assert.Same(b.Window.LocalStorage, se.StorageArea);
        }), null);
        a.Window.LocalStorage.SetItem("k", "w");
        a.Run();
        b.Run();
        Assert.Equal(["k:v->w https://app.test/index.html"], events);
    }

    [Fact]
    public void Opaque_origins_have_no_storage()
    {
        var p = new Page("file:///tmp/page.html");
        Assert.Equal("SecurityError", Assert.Throws<DomException>(() => p.Window.LocalStorage).Name);
        Assert.Equal("SecurityError", Assert.Throws<DomException>(() => p.Window.IndexedDB).Name);
    }

    [Fact]
    public async Task Storage_manager_answers_come_from_the_host()
    {
        var prompt = new Prompt(PermissionState.Granted);
        var p = new Page(prompt: prompt);
        p.Window.LocalStorage.SetItem("abc", "defg");
        var manager = p.Window.Navigator.Storage;
        Assert.Same(manager, p.Window.Navigator.Storage);
        Assert.False(await manager.Persisted());
        Assert.True(await manager.Persist());
        Assert.True(await manager.Persisted());
        Assert.Equal(["persistent-storage@https://app.test"], prompt.Asked);
        var estimate = await manager.Estimate();
        Assert.Equal(14UL, estimate.Usage);
        Assert.Equal(1UL << 30, estimate.Quota);

        var denied = new Page(prompt: new Prompt(PermissionState.Denied));
        Assert.False(await denied.Window.Navigator.Storage.Persist());
        Assert.False(await denied.Window.Navigator.Storage.Persisted());

        var hosted = new Page(storage: new Quota());
        hosted.Window.LocalStorage.SetItem("k", "v");
        var e2 = await hosted.Window.Navigator.Storage.Estimate();
        Assert.Equal(5UL, e2.Usage);
        Assert.Equal(12345UL, e2.Quota);
    }

    [Fact]
    public void Name_lists_are_snapshots_with_item_and_contains()
    {
        var list = DOMStringList.Of(["a", "b"]);
        Assert.Equal(2u, list.Length);
        Assert.Equal("b", list.Item(1));
        Assert.Null(list.Item(2));
        Assert.True(list.Contains("a"));
        Assert.False(list.Contains("A"));
        Assert.Equal(["a", "b"], list);
    }

    private sealed class CaptureListener(Action<Event> action) : EventListener
    {
        public void HandleEvent(Event @event) => action(@event);
    }
}
