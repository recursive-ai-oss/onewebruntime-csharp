using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>
/// The databases of one storage key (IndexedDB §2.1) and the algorithms that open, upgrade and delete them (§5.1–§5.3), shared by every
/// script context of the key in the process.
/// </summary>
/// <remarks>
/// <para>Threading: every call is on one event-loop thread; contexts on different loops must share a backend only if the host
/// serialises them.</para>
/// <para>Data is held in memory while the page runs and written through <see cref="IIdbPersistence"/> at each commit, so the whole key's
/// databases are read when the first database is opened. That is the limit of the design: it suits an app's own data, not gigabytes.</para>
/// </remarks>
internal sealed class IdbBackend : IDisposable
{
    private static readonly ConditionalWeakTable<IStorageResolver, Dictionary<StorageLocation, IdbBackend>> Registry = new();

    private readonly Func<IIdbPersistence?> _openPersistence;
    private readonly Dictionary<string, DatabaseState> _databases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ConnectionQueue> _queues = new(StringComparer.Ordinal);
    private readonly List<(DatabaseState Db, Func<bool> Ready, Action Then, IdbClient? Opener, Action? Abandon)> _waits = [];
    private IIdbPersistence? _persistence;
    private bool _loaded;
    private long _sequence;

    /// <summary>Creates a backend over a persistence layer opened on first use; null keeps the databases in memory only.</summary>
    public IdbBackend(Func<IIdbPersistence?>? openPersistence = null)
    {
        _openPersistence = openPersistence ?? (() => null);
    }

    /// <summary>The backend of a storage key for a host: one per (resolver, key), persisted through the resolver's area.</summary>
    /// <exception cref="DomError"><c>SecurityError</c> when the origin is opaque or the host provides no storage for it.</exception>
    public static IdbBackend For(IStorageResolver resolver, string origin, string partition = "")
    {
        ArgumentNullException.ThrowIfNull(resolver);
        if (string.IsNullOrEmpty(origin) || origin == "null")
        {
            throw new DomError("SecurityError", "IndexedDB is not available for an opaque origin.");
        }
        var location = new StorageLocation(StorageKind.IndexedDb, origin, partition);
        Dictionary<StorageLocation, IdbBackend> map;
        lock (Registry)
        {
            map = Registry.GetValue(resolver, static _ => []);
        }
        lock (map)
        {
            if (!map.TryGetValue(location, out var backend))
            {
                map[location] = backend = new IdbBackend(() =>
                {
                    try
                    {
                        return new OneLitePersistence(resolver.Resolve(location));
                    }
                    catch (InvalidOperationException e)
                    {
                        throw new DomError("SecurityError", "The host does not allow storage here: " + e.Message);
                    }
                });
            }
            return backend;
        }
    }

    /// <summary>Closes the persistence layer. Open connections are not affected; for hosts that restart a key's storage and for tests.</summary>
    public void Dispose()
    {
        (_persistence as IDisposable)?.Dispose();
        _persistence = null;
        _loaded = false;
    }

    internal long NextTransactionSequence() => ++_sequence;

    // The way out for a damaged file: delete it and write back the other databases held in memory. Not while a transaction is live,
    // whose uncommitted changes memory also holds. When the file could not be read at all, memory has nothing to write back.
    private bool ReplaceDamaged(string deleting)
    {
        if (_persistence is not { Damaged: true } persistence)
        {
            return false;
        }
        var ops = new List<PersistOp>();
        foreach (var d in _databases.Values)
        {
            if (d.Name == deleting || d.Version == 0)
            {
                continue;
            }
            if (d.LiveTransactions.Count > 0)
            {
                return false;
            }
            Snapshot(d, ops);
        }
        persistence.Replace(ops);
        return true;
    }

    private static void Snapshot(DatabaseState d, List<PersistOp> ops)
    {
        ops.Add(new PersistOp(OpKind.CreateDatabase, d.Name) { Number = d.Version });
        foreach (var s in d.Stores)
        {
            ops.Add(new PersistOp(OpKind.CreateStore, d.Name) { Store = s.Name, KeyPath = s.KeyPath?.Encode(), FlagA = s.AutoIncrement, Number = s.CurrentNumber });
            for (int i = 0; i < s.Records.Count; i++)
            {
                ops.Add(new PersistOp(OpKind.PutRecord, d.Name) { Store = s.Name, KeyBytes = s.Records[i].K.Encode(), ValueBytes = s.Records[i].Value });
            }
            foreach (var ix in s.Indexes)
            {
                ops.Add(new PersistOp(OpKind.CreateIndex, d.Name) { Store = s.Name, Index = ix.Name, KeyPath = ix.KeyPath.Encode(), FlagA = ix.Unique, FlagB = ix.MultiEntry });
                for (int i = 0; i < ix.Records.Count; i++)
                {
                    ops.Add(new PersistOp(OpKind.PutIndexRecord, d.Name) { Store = s.Name, Index = ix.Name, KeyBytes = ix.Records[i].K.Encode(), ValueBytes = ix.Records[i].P.Encode() });
                }
            }
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }
        _persistence ??= _openPersistence();
        if (_persistence is not null)
        {
            foreach (var d in _persistence.Load())
            {
                _databases[d.Name] = d;
            }
        }
        _loaded = true;
    }

    /// <summary>The bytes of record values the backend holds in memory, for storage estimates. Databases that are not loaded yet count as zero.</summary>
    public long EstimateBytes()
    {
        long total = 0;
        foreach (var db in _databases.Values)
        {
            foreach (var store in db.Stores)
            {
                for (int i = 0; i < store.Records.Count; i++)
                {
                    total = checked(total + (store.Records[i].Value?.Length ?? 0) + 16);
                }
            }
        }
        return total;
    }

    /// <summary>Writes a transaction's changes; called at commit.</summary>
    internal void Persist(IReadOnlyList<PersistOp> ops)
    {
        if (ops.Count > 0 && _persistence is not null)
        {
            _persistence.Apply(ops);
        }
    }

    /// <summary>The databases with a version above zero, as <c>indexedDB.databases()</c> reports them (IndexedDB §4.3).</summary>
    /// <exception cref="DomError"><c>UnknownError</c> when the stored data cannot be read.</exception>
    public List<(string Name, long Version)> ListDatabases()
    {
        EnsureLoaded();
        var list = new List<(string, long)>();
        foreach (var d in _databases.Values)
        {
            if (d.Version != 0)
            {
                list.Add((d.Name, d.Version));
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return list;
    }

    // ---- connection queues (IndexedDB §2.8.2) -------------------------------------------------------------------------------

    private sealed class ConnectionQueue
    {
        private readonly Queue<Action<Action>> _pending = new();
        private bool _running;

        public void Enqueue(Action<Action> start)
        {
            _pending.Enqueue(start);
            if (!_running)
            {
                Next();
            }
        }

        private void Next()
        {
            if (_pending.Count == 0)
            {
                _running = false;
                return;
            }
            _running = true;
            var start = _pending.Dequeue();
            start(() => Next());
        }
    }

    private ConnectionQueue QueueFor(string name)
    {
        if (!_queues.TryGetValue(name, out var q))
        {
            _queues[name] = q = new ConnectionQueue();
        }
        return q;
    }

    private void WaitUntil(DatabaseState db, Func<bool> ready, Action then, IdbClient? opener = null, Action? abandon = null)
    {
        if (ready())
        {
            then();
            return;
        }
        _waits.Add((db, ready, then, opener, abandon));
    }

    internal void ConnectionClosed(DatabaseState db) => PumpWaits(db);

    private void PumpWaits(DatabaseState db)
    {
        for (int i = 0; i < _waits.Count; i++)
        {
            var w = _waits[i];
            if (w.Db == db && w.Ready())
            {
                _waits.RemoveAt(i);
                i--;
                w.Then();
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="client"/> has something others would wait for if it stopped running now: an open request with no answer,
    /// an unfinished transaction, or a connection that an upgrade or deletion already waits for.
    /// </summary>
    internal bool HasWork(IdbClient client) =>
        client.Opening.Exists(r => !r.Done)
        || _databases.Values.Any(db => db.Connections.Exists(c =>
            c.Client == client && (c.Transactions.Count > 0 || c.VersionChangeAnswer is not null || _waits.Exists(w => w.Db == db))));

    // Documents kept for going back to make way for an upgrade or deletion: they are not asked, as they run nothing.
    private void DropKept(DatabaseState db)
    {
        foreach (var connection in db.Connections.ToArray())
        {
            if (connection.Client.GiveUp?.Invoke() == true)
            {
                Disconnect(connection.Client);
            }
        }
    }

    /// <summary>
    /// The context of <paramref name="client"/> was destroyed (HTML "unloading document cleanup steps"): its connections are closed and
    /// its transactions ended, so that the storage key's other contexts go on and the backend keeps nothing of it.
    /// </summary>
    internal void Disconnect(IdbClient client)
    {
        client.Disconnected = true;
        foreach (var db in new List<DatabaseState>(_databases.Values))
        {
            foreach (var connection in db.Connections.FindAll(c => c.Client == client))
            {
                connection.Close();
                foreach (var tx in connection.Transactions.ToArray())
                {
                    tx.Drop();
                }
                var answer = connection.VersionChangeAnswer;
                connection.VersionChangeAnswer = null;
                answer?.Invoke();
            }
        }
        // An open of its own still waiting for others to close gives up its place in the queue.
        foreach (var wait in _waits.FindAll(w => w.Opener == client))
        {
            if (_waits.Remove(wait))
            {
                wait.Abandon?.Invoke();
            }
        }
    }

    // ---- open (IndexedDB §5.1) ----------------------------------------------------------------------------------------------

    /// <summary>IndexedDB §4.3 <c>open(name, version)</c>: starts opening a connection and returns the request.</summary>
    /// <param name="client">The context asking.</param>
    /// <param name="name">The database name.</param>
    /// <param name="version">The version, or null for the current one (1 for a new database).</param>
    public OpenRequest Open(IdbClient client, string name, long? version)
    {
        var request = new OpenRequest(client);
        client.Opening.RemoveAll(r => r.Done);
        client.Opening.Add(request);
        QueueFor(name).Enqueue(done => RunOpen(request, name, version, done));
        return request;
    }

    private static void FailOpen(OpenRequest request, DomError error, Action done)
    {
        request.Processed = true;
        request.Client.QueueDatabaseTask(() =>
        {
            request.Result = IdbUndefined.Value;
            request.Error = error;
            request.Done = true;
            request.Fire(new IdbEvent("error", true, true));
        });
        done();
    }

    private void RunOpen(OpenRequest request, string name, long? requestedVersion, Action done)
    {
        if (request.Client.Disconnected)
        {
            done();
            return;
        }
        DatabaseState? db;
        try
        {
            EnsureLoaded();
            _databases.TryGetValue(name, out db);
        }
        catch (DomError e)
        {
            FailOpen(request, e, done);
            return;
        }
        // A database whose first upgrade never committed has version zero and counts as absent.
        if (db is { Version: 0 })
        {
            db = null;
        }
        long version = requestedVersion ?? (db is null ? 1 : db.Version);
        if (db is not null && db.Version > version)
        {
            FailOpen(request, new DomError("VersionError", "The requested version (" + version + ") is less than the existing version (" + db.Version + ")."), done);
            return;
        }
        bool created = db is null;
        if (db is null)
        {
            db = new DatabaseState(name);
            _databases[name] = db;
        }
        var connection = new IdbConnection(request.Client, this, db) { Version = version };
        db.Connections.Add(connection);
        if (db.Version >= version)
        {
            FinishOpen(request, connection, done);
            return;
        }
        DropKept(db);
        long oldVersion = db.Version;
        var others = new List<IdbConnection>();
        foreach (var c in db.Connections)
        {
            if (c != connection)
            {
                others.Add(c);
            }
        }
        var toNotify = others.FindAll(c => !c.ClosePending);
        int remaining = toNotify.Count;
        void AfterEvents()
        {
            // The opener may have been discarded while the others were told, before it had a wait that Disconnect could give up.
            if (request.Client.Disconnected)
            {
                Abandon(connection, created, done);
                return;
            }

            if (others.Exists(c => !c.Closed))
            {
                request.Client.QueueDatabaseTask(() =>
                    request.Fire(new IdbEvent("blocked", false, false) { IsVersionChange = true, OldVersion = oldVersion, NewVersion = version }));
            }
            WaitUntil(db, () => others.TrueForAll(c => c.Closed), () => Upgrade(request, connection, version, created, done), request.Client, () => Abandon(connection, created, done));
        }
        if (remaining == 0)
        {
            AfterEvents();
            return;
        }
        foreach (var c in toNotify)
        {
            var target = c;
            target.VersionChangeAnswer = () =>
            {
                if (--remaining == 0)
                {
                    AfterEvents();
                }
            };
            target.Client.QueueDatabaseTask(() =>
            {
                if (target.VersionChangeAnswer is not { } answer)
                {
                    return;
                }
                if (!target.ClosePending)
                {
                    target.Fire(new IdbEvent("versionchange", false, false) { IsVersionChange = true, OldVersion = oldVersion, NewVersion = version });
                }
                // The handler may have destroyed its own context, which answered already.
                if (target.VersionChangeAnswer == answer)
                {
                    target.VersionChangeAnswer = null;
                    answer();
                }
            });
        }
    }

    // The opener was destroyed while its upgrade waited: a database made for it goes again.
    private void Abandon(IdbConnection connection, bool created, Action done)
    {
        if (created && connection.Db.Connections.Count == 0)
        {
            _databases.Remove(connection.Db.Name);
        }
        done();
    }

    private static void FinishOpen(OpenRequest request, IdbConnection connection, Action done)
    {
        request.Processed = true;
        request.Client.QueueDatabaseTask(() =>
        {
            request.Result = connection;
            request.Done = true;
            request.Fire(new IdbEvent("success", false, false));
        });
        done();
    }

    // IndexedDB §5.7 "upgrade a database".
    private void Upgrade(OpenRequest request, IdbConnection connection, long version, bool created, Action done)
    {
        if (request.Client.Disconnected)
        {
            Abandon(connection, created, done);
            return;
        }
        var db = connection.Db;
        var tx = new Transaction(connection, TransactionMode.VersionChange, "default", null, request);
        RegisterTransaction(tx);
        db.UpgradeTransaction = tx;
        tx.State = TransactionState.Inactive;
        tx.Started = true;
        long old = db.Version;
        db.Version = version;
        tx.AddUndo(() =>
        {
            db.Version = old;
            connection.Version = old;
            if (created)
            {
                _databases.Remove(db.Name);
            }
        });
        tx.AddOp(created
            ? new PersistOp(OpKind.CreateDatabase, db.Name) { Number = version }
            : new PersistOp(OpKind.SetVersion, db.Name) { Number = version });
        request.Processed = true;
        tx.FinishedCallback = finished => AfterUpgrade(request, connection, finished, done);
        request.Client.QueueDatabaseTask(() =>
        {
            request.Result = connection;
            request.Transaction = tx;
            request.Done = true;
            tx.State = TransactionState.Active;
            bool threw = request.Fire(new IdbEvent("upgradeneeded", false, false) { IsVersionChange = true, OldVersion = old, NewVersion = version });
            if (tx.State == TransactionState.Active)
            {
                tx.State = TransactionState.Inactive;
                if (threw)
                {
                    tx.Abort(new DomError("AbortError", "An event handler threw an exception."));
                }
            }
            // An upgrade that placed no requests commits as soon as the handler is done.
            if (tx.State == TransactionState.Inactive && tx.PendingRequests == 0)
            {
                tx.Commit();
            }
        });
    }

    private static void AfterUpgrade(OpenRequest request, IdbConnection connection, Transaction tx, Action done)
    {
        if (connection.Closed || tx.Aborted)
        {
            connection.Close();
            FailOpen(request, new DomError("AbortError", "The upgrade transaction was aborted."), done);
            return;
        }
        FinishOpen(request, connection, done);
    }

    // ---- delete (IndexedDB §5.3) --------------------------------------------------------------------------------------------

    /// <summary>IndexedDB §4.3 <c>deleteDatabase(name)</c>: starts deleting and returns the request.</summary>
    public OpenRequest Delete(IdbClient client, string name)
    {
        var request = new OpenRequest(client);
        QueueFor(name).Enqueue(done => RunDelete(request, name, done));
        return request;
    }

    private void RunDelete(OpenRequest request, string name, Action done)
    {
        DatabaseState? db;
        try
        {
            EnsureLoaded();
            _databases.TryGetValue(name, out db);
        }
        catch (DomError e)
        {
            try
            {
                if (!ReplaceDamaged(name))
                {
                    FailOpen(request, e, done);
                    return;
                }
                EnsureLoaded();
            }
            catch (DomError again)
            {
                FailOpen(request, again, done);
                return;
            }
            db = null;
        }
        if (db is null || db.Version == 0)
        {
            Succeeded(request, 0, done);
            return;
        }
        DropKept(db);
        var open = new List<IdbConnection>(db.Connections);
        var toNotify = open.FindAll(c => !c.ClosePending);
        long version = db.Version;
        int remaining = toNotify.Count;
        void AfterEvents()
        {
            if (open.Exists(c => !c.Closed))
            {
                request.Client.QueueDatabaseTask(() =>
                    request.Fire(new IdbEvent("blocked", false, false) { IsVersionChange = true, OldVersion = version, NewVersion = null }));
            }
            WaitUntil(db, () => open.TrueForAll(c => c.Closed), () =>
            {
                try
                {
                    Persist([new PersistOp(OpKind.DeleteDatabase, name)]);
                }
                catch (DomError e)
                {
                    try
                    {
                        if (!ReplaceDamaged(name))
                        {
                            FailOpen(request, e, done);
                            return;
                        }
                    }
                    catch (DomError again)
                    {
                        FailOpen(request, again, done);
                        return;
                    }
                }
                _databases.Remove(name);
                Succeeded(request, version, done);
            });
        }
        if (remaining == 0)
        {
            AfterEvents();
            return;
        }
        foreach (var c in toNotify)
        {
            var target = c;
            target.VersionChangeAnswer = () =>
            {
                if (--remaining == 0)
                {
                    AfterEvents();
                }
            };
            target.Client.QueueDatabaseTask(() =>
            {
                if (target.VersionChangeAnswer is not { } answer)
                {
                    return;
                }
                if (!target.ClosePending)
                {
                    target.Fire(new IdbEvent("versionchange", false, false) { IsVersionChange = true, OldVersion = version, NewVersion = null });
                }
                // The handler may have destroyed its own context, which answered already.
                if (target.VersionChangeAnswer == answer)
                {
                    target.VersionChangeAnswer = null;
                    answer();
                }
            });
        }
    }

    private static void Succeeded(OpenRequest request, long version, Action done)
    {
        request.Processed = true;
        request.Client.QueueDatabaseTask(() =>
        {
            request.Result = IdbUndefined.Value;
            request.Done = true;
            request.Fire(new IdbEvent("success", false, false) { IsVersionChange = true, OldVersion = version, NewVersion = null });
        });
        done();
    }

    // ---- transaction scheduling (IndexedDB §2.7.2) ------------------------------------------------------------------------

    internal static void RegisterTransaction(Transaction tx)
    {
        tx.Db.LiveTransactions.Add(tx);
        tx.Connection.Transactions.Add(tx);
    }

    internal static void TransactionFinished(Transaction tx)
    {
        tx.Db.LiveTransactions.Remove(tx);
        foreach (var handle in tx.HandlesForSync())
        {
            handle.SyncNames();
        }
        StartEligible(tx.Db);
    }

    /// <summary>Starts every waiting transaction whose scope no earlier unfinished transaction conflicts with.</summary>
    internal static void StartEligible(DatabaseState db)
    {
        var live = db.LiveTransactions;
        for (int i = 0; i < live.Count; i++)
        {
            var tx = live[i];
            if (tx.Started)
            {
                continue;
            }
            bool blocked = false;
            for (int j = 0; j < i && !blocked; j++)
            {
                var earlier = live[j];
                if (earlier.State == TransactionState.Finished || !Overlaps(earlier, tx))
                {
                    continue;
                }
                blocked = tx.Mode != TransactionMode.ReadOnly || earlier.Mode != TransactionMode.ReadOnly;
            }
            if (!blocked)
            {
                tx.Start();
            }
        }
    }

    private static bool Overlaps(Transaction a, Transaction b)
    {
        if (a.Scope is null || b.Scope is null)
        {
            return true;
        }
        foreach (var s in a.Scope)
        {
            if (b.Scope.Contains(s))
            {
                return true;
            }
        }
        return false;
    }
}
