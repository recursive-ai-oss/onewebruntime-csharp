using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

/// <summary>Pages of one origin, each on a thread of its own, and a page's workers share that origin's databases.</summary>
public sealed class IndexedDbThreadingTests
{
    private const int Records = 60;

    // Writes Records records, one transaction each, into the database everybody uses and into one of its own.
    private const string Writer = """
        function write(id, report) {
            let done = 0;
            for (const name of ['shared', 'own' + id]) {
                const open = indexedDB.open(name, 1);
                open.onupgradeneeded = () => { open.result.createObjectStore('s'); open.transaction.onabort = e => report('upgrade ' + open.transaction.error?.message); };
                open.onerror = () => report('open ' + name + ' ' + open.error.name + ' ' + open.error.message);
                open.onsuccess = () => {
                    const db = open.result;
                    let i = 0;
                    const next = () => {
                        const tx = db.transaction('s', 'readwrite');
                        tx.objectStore('s').put('v'.repeat(300) + id, id + ':' + i);
                        tx.onabort = () => report('abort ' + tx.error.name + ' ' + tx.error.message);
                        tx.oncomplete = () => {
                            if (++i < RECORDS) next();
                            else {
                                const count = db.transaction('s').objectStore('s').count(IDBKeyRange.bound(id + ':', id + ';'));
                                count.onsuccess = () => {
                                    if (count.result !== RECORDS) report(name + ' has ' + count.result);
                                    if (++done === 2) report('done');
                                };
                            }
                        };
                    };
                    next();
                };
            }
        }
        """;

    // The worker's script: the same writer, as the second of the two.
    private sealed class Script : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Code() + "write(1, m => postMessage(m));")))
            {
                Headers = [new("Content-Type", "text/javascript")],
            });

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static string Code() => Writer.Replace("RECORDS", Records.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private sealed class Page : IConsoleSink
    {
        private readonly ManualSynchronizationContext _loop = new();
        private int _thread;

        public Page(IStorageResolver storage)
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var host = new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _loop, Storage = storage, Console = this, Resolver = new Script() };
            Context = new ScriptingContext(host, new Uri("https://app.test/"), MutableDocument.Parse(""));
        }

        public ScriptingContext Context { get; }

        public List<string> Said { get; } = [];

        public void Write(ConsoleMessage message)
        {
            lock (Said)
            {
                if (_thread != 0 && _thread != Environment.CurrentManagedThreadId)
                {
                    Said.Add("called on another page's thread");
                }

                Said.Add(message.Text);
            }
        }

        public bool Has(string text)
        {
            lock (Said)
            {
                return Said.Contains(text);
            }
        }

        // The page's thread: runs the script, then its loop until the script says it is done or something goes wrong.
        public void Run(string script, Barrier start, Func<bool>? others = null, Func<bool>? after = null, bool drain = true)
        {
            _thread = Environment.CurrentManagedThreadId;
            try
            {
                start.SignalAndWait();
                SpinWait.SpinUntil(() => after?.Invoke() != false, TimeSpan.FromSeconds(10));
                using var current = Context.MakeCurrent();
                Context.RunClassicScript(Code() + script, "t.js");
                var time = Stopwatch.StartNew();
                // A page that is done goes on running its loop while others work: its transactions have to finish for theirs to start.
                while ((!Has("done") || others?.Invoke() == false) && time.Elapsed < TimeSpan.FromSeconds(10))
                {
                    if (!_loop.RunNext())
                    {
                        Thread.Yield();
                    }
                }

                // Not for a script that never stops.
                if (drain)
                {
                    _loop.RunUntilEmpty();
                }
            }
            catch (Exception e)
            {
                lock (Said)
                {
                    Said.Add(e.GetType().Name + ": " + e.Message);
                }
            }
        }
    }

    private static void Together(params (Page Page, string Script)[] pages)
    {
        using var start = new Barrier(pages.Length);
        var threads = pages.Select(p => new Thread(() => p.Page.Run(p.Script, start, () => pages.All(o => o.Page.Has("done"))))).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
    }

    [Fact]
    public void An_upgrade_asks_and_waits_for_a_page_on_another_thread()
    {
        for (int round = 0; round < 5; round++)
        {
            var storage = new InMemoryStorageResolver();
            var old = new Page(storage);
            var newer = new Page(storage);
            using var start = new Barrier(2);
            var first = new Thread(() => old.Run("""
                const open = indexedDB.open('db', 1);
                open.onupgradeneeded = () => open.result.createObjectStore('s');
                open.onsuccess = () => {
                    const db = open.result;
                    let i = 0, closing = false;
                    db.onversionchange = e => { closing = true; db.close(); console.log('versionchange ' + e.oldVersion + ' ' + e.newVersion); console.log('done'); };
                    const next = () => {
                        if (closing) return;
                        const tx = db.transaction('s', 'readwrite');
                        tx.objectStore('s').put(i, i);
                        tx.oncomplete = () => { if (++i === 5) console.log('open'); next(); };
                    };
                    next();
                };
                """, start, () => newer.Has("done")));
            var second = new Thread(() => newer.Run("""
                const open = indexedDB.open('db', 2);
                open.onupgradeneeded = () => open.result.createObjectStore('t');
                open.onsuccess = () => { console.log('upgraded ' + open.result.objectStoreNames.length); console.log('done'); };
                """, start, () => old.Has("done"), after: () => old.Has("open")));
            first.Start();
            second.Start();
            first.Join();
            second.Join();

            Assert.Equal(["open", "versionchange 1 2", "done"], old.Said);
            Assert.Equal(["upgraded 2", "done"], newer.Said);
        }
    }

    [Fact]
    public void Clearing_the_storage_while_pages_write_closes_their_connections()
    {
        for (int round = 0; round < 5; round++)
        {
            var storage = new InMemoryStorageResolver();
            var pages = new[] { new Page(storage), new Page(storage), new Page(storage) };
            const string Endless = """
                const open = indexedDB.open('db', 1);
                open.onupgradeneeded = () => open.result.createObjectStore('s');
                open.onerror = () => { console.log(open.error.name); console.log('done'); };
                open.onsuccess = () => {
                    const db = open.result;
                    let i = 0, over = false;
                    const end = () => { if (!over) { over = true; console.log('done'); } };
                    db.onclose = end;
                    const next = () => {
                        let tx;
                        try { tx = db.transaction('s', 'readwrite'); } catch (e) { console.log(e.name); end(); return; }
                        tx.objectStore('s').put('v'.repeat(100), i);
                        tx.onabort = () => { console.log(tx.error.name); end(); };
                        tx.oncomplete = () => { if (++i === 3) console.log('writing'); if (i < 3000) next(); else end(); };
                    };
                    next();
                };
                """;
            var host = new Thread(() =>
            {
                SpinWait.SpinUntil(() => pages.Any(p => p.Has("writing")), TimeSpan.FromSeconds(10));
                IndexedDb.Engine.IdbBackend.Forget(storage, new StorageLocation(StorageKind.IndexedDb, "https://app.test", ""));
            });
            host.Start();
            Together(pages.Select(p => (p, Endless)).ToArray());
            host.Join();

            // A page that had not opened yet may go on as if nothing had happened; none may be told of anything but its database going.
            Assert.All(pages, p => Assert.Subset(new HashSet<string> { "writing", "AbortError", "InvalidStateError", "done" }, p.Said.ToHashSet()));
            Assert.All(pages, p => Assert.Contains("done", p.Said));
        }
    }

    [Fact]
    public void A_page_that_goes_away_in_a_transaction_lets_the_others_on()
    {
        var storage = new InMemoryStorageResolver();
        var going = new Page(storage);
        var staying = new Page(storage);
        using var start = new Barrier(2);
        bool gone = false;
        var first = new Thread(() =>
        {
            // Keeps a transaction busy until the other waits for it, then is destroyed in it.
            going.Run("""
                const open = indexedDB.open('db', 1);
                open.onupgradeneeded = () => open.result.createObjectStore('s');
                open.onsuccess = () => {
                    const store = open.result.transaction('s', 'readwrite').objectStore('s');
                    const again = () => { store.get(1).onsuccess = again; };
                    again();
                    console.log('done');
                };
                """, start, drain: false);
            SpinWait.SpinUntil(() => staying.Has("waiting"), TimeSpan.FromSeconds(10));
            going.Context.Discard();
            gone = true;
        });
        var second = new Thread(() => staying.Run("""
            const open = indexedDB.open('db');
            open.onsuccess = () => {
                const tx = open.result.transaction('s', 'readwrite');
                tx.objectStore('s').put('x', 1);
                tx.oncomplete = () => { console.log('complete'); console.log('done'); };
                console.log('waiting');
            };
            """, start, after: () => going.Has("done")));
        first.Start();
        second.Start();
        first.Join();
        second.Join();

        Assert.True(gone);
        Assert.Equal(["waiting", "complete", "done"], staying.Said);
    }

    // Using the engine wrongly says nothing about the file, which must not be replaced for it.
    [Fact]
    public void A_failure_that_is_not_the_files_does_not_count_as_damage()
    {
        var storage = new InMemoryStorageResolver();
        using var file = new IndexedDb.Engine.OneLitePersistence(storage.Resolve(new StorageLocation(StorageKind.IndexedDb, "https://app.test", "")));
        file.Apply([new(IndexedDb.Engine.OpKind.CreateDatabase, "db") { Number = 1 }]);

        // A change that names no store fails in the statement, as a misuse of the engine does.
        Assert.Throws<DomError>(() => file.Apply([new(IndexedDb.Engine.OpKind.PutRecord, "db")]));
        Assert.False(file.Damaged);
    }

    // What the file holds, read afresh.
    private static string Stored(IStorageResolver storage, params string[] names)
    {
        IndexedDb.Engine.IdbBackend.Forget(storage, new StorageLocation(StorageKind.IndexedDb, "https://app.test", ""));
        var page = new Page(storage);
        using var start = new Barrier(1);
        page.Run("""
            const names = [NAMES];
            let left = names.length;
            const counts = [];
            names.forEach((name, i) => {
                const open = indexedDB.open(name);
                open.onerror = () => console.log('open ' + open.error.message);
                open.onsuccess = () => {
                    const count = open.result.transaction('s').objectStore('s').count();
                    count.onsuccess = () => { counts[i] = name + '=' + count.result; if (--left === 0) { console.log(counts.join(' ')); console.log('done'); } };
                };
            });
            """.Replace("NAMES", string.Join(",", names.Select(n => "'" + n + "'"))), start);
        return page.Said.FirstOrDefault(s => s != "done") ?? "nothing";
    }

    [Fact]
    public void Pages_on_their_own_threads_lose_and_mix_nothing()
    {
        for (int round = 0; round < 5; round++)
        {
            var storage = new InMemoryStorageResolver();
            var pages = Enumerable.Range(0, 4).Select(_ => new Page(storage)).ToArray();
            Together(pages.Select((p, id) => (p, "write(" + id + ", m => console.log(m));")).ToArray());

            Assert.All(pages, p => Assert.Equal(["done"], p.Said));
            Assert.Equal(
                "shared=" + (4 * Records) + " own0=" + Records + " own3=" + Records,
                Stored(storage, "shared", "own0", "own3"));
        }
    }

    // Two tabs of a site that has its database already.
    [Fact]
    public void Pages_of_an_existing_database_keep_what_they_were_told_was_committed()
    {
        var storage = new InMemoryStorageResolver();
        for (int id = 0; id < 4; id++)
        {
            Together((new Page(storage), "write(" + id + ", m => console.log(m));"));
        }

        for (int round = 0; round < 10; round++)
        {
            IndexedDb.Engine.IdbBackend.Forget(storage, new StorageLocation(StorageKind.IndexedDb, "https://app.test", ""));
            var pages = Enumerable.Range(0, 4).Select(_ => new Page(storage)).ToArray();
            Together(pages.Select((p, id) => (p, "write(" + id + ", m => console.log(m));")).ToArray());
            string stored = Stored(storage, "shared", "own0", "own1", "own2", "own3");
            Assert.All(pages, p => Assert.Equal(["done"], p.Said));
            Assert.Equal("shared=240 own0=60 own1=60 own2=60 own3=60", stored);
        }
    }

    // The backend outlives the pages of its origin; a destroyed page's open requests must not stay in it and keep the page alive.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_destroyed_pages_open_requests_are_not_kept(bool answered)
    {
        var storage = new InMemoryStorageResolver();
        var page = new Page(storage);
        using var start = new Barrier(1);
        if (answered)
        {
            page.Run("indexedDB.open('db').onsuccess = () => console.log('done');", start);
        }
        else
        {
            using var current = page.Context.MakeCurrent();
            page.Context.RunClassicScript("indexedDB.open('db')", "t.js");
        }

        page.Context.ReleaseStorage();

        var backend = IndexedDb.Engine.IdbBackend.For(storage, "https://app.test");
        var asked = backend.GetType().GetField("_asked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(backend)!;
        Assert.Empty((System.Collections.IEnumerable)asked);
    }

    [Fact]
    public void A_page_and_its_worker_lose_and_mix_nothing()
    {
        for (int round = 0; round < 5; round++)
        {
            var storage = new InMemoryStorageResolver();
            var page = new Page(storage);
            Together((page, """
                const worker = new Worker('/w.js');
                let parts = 0;
                const part = m => { if (m !== 'done') console.log(m); else if (++parts === 2) { worker.terminate(); console.log('done'); } };
                worker.onmessage = e => part(e.data);
                worker.onerror = e => console.log('worker ' + e.message);
                write(0, part);
                """));

            Assert.Equal(["done"], page.Said);
            Assert.Equal("shared=" + (2 * Records) + " own0=" + Records + " own1=" + Records, Stored(storage, "shared", "own0", "own1"));
        }
    }
}
