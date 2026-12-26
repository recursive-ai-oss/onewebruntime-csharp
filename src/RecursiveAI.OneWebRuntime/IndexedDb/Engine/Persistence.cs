using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using RecursiveAI.OneLite;
using RecursiveAI.OneLite.Storage.Pager;
using RecursiveAI.OneLite.Storage.Vfs;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>What a persisted change does.</summary>
internal enum OpKind
{
    CreateDatabase,
    SetVersion,
    DeleteDatabase,
    CreateStore,
    DeleteStore,
    RenameStore,
    SetKeyGenerator,
    CreateIndex,
    DeleteIndex,
    RenameIndex,
    PutRecord,
    DeleteRecord,
    ClearStore,
    PutIndexRecord,
    DeleteIndexRecord,
    ClearIndex,
}

/// <summary>One change a transaction made, in the order it made it. A commit hands the list to the persistence layer, which writes it atomically.</summary>
internal sealed class PersistOp
{
    public PersistOp(OpKind kind, string db)
    {
        Kind = kind;
        Db = db;
    }

    public OpKind Kind { get; }

    public string Db { get; }

    /// <summary>Store name (the old name for a rename).</summary>
    public string? Store { get; init; }

    /// <summary>Index name (the old name for a rename).</summary>
    public string? Index { get; init; }

    /// <summary>The new name of a rename.</summary>
    public string? NewName { get; init; }

    /// <summary>Encoded key (record key, or index key).</summary>
    public byte[]? KeyBytes { get; init; }

    /// <summary>Encoded primary key (index records) or serialized value (records).</summary>
    public byte[]? ValueBytes { get; init; }

    /// <summary>Version or key generator number.</summary>
    public long Number { get; init; }

    /// <summary>Encoded key path.</summary>
    public string? KeyPath { get; init; }

    /// <summary>autoIncrement or unique.</summary>
    public bool FlagA { get; init; }

    /// <summary>multiEntry.</summary>
    public bool FlagB { get; init; }
}

/// <summary>The databases of one storage key as the persistence layer found them.</summary>
internal interface IIdbPersistence
{
    /// <summary>Reads every database. Throws <see cref="DomError"/> (<c>UnknownError</c>) when the data cannot be read.</summary>
    List<DatabaseState> Load();

    /// <summary>Writes a list of changes atomically. Throws <see cref="DomError"/> (<c>QuotaExceededError</c> or <c>UnknownError</c>) when it cannot.</summary>
    void Apply(IReadOnlyList<PersistOp> ops);

    /// <summary>Whether the last failure was because the stored data is damaged, as opposed to a full or failing store.</summary>
    bool Damaged { get; }

    /// <summary>Deletes damaged data and writes <paramref name="ops"/> into a new file. Throws as <see cref="Apply"/> does.</summary>
    void Replace(IReadOnlyList<PersistOp> ops);
}

/// <summary>
/// Persists the databases of one storage key in one OneLite database file kept in the host's <see cref="IStorageArea"/>. The in-memory
/// model is authoritative while the page runs; a committed transaction's changes are written in one SQL transaction, so a crash leaves
/// the last committed state.
/// </summary>
/// <remarks>
/// <para>Threading: event-loop thread (see <see cref="StorageAreaVfs"/> for blocking). The schema is five tables (database, store,
/// index, record, index record); keys are stored in their self-describing encoding (<see cref="Key.Encode"/>) and values as the bytes the
/// value model produced.</para>
/// <para>No page may reach the database file before the commit: OneLite 1.0.1 can leave a file damaged when a process is killed after
/// its page cache has overflowed into the file. So one transaction may write 128 MiB of records and index entries, the cache is sized to
/// hold that, and the file refuses writes while the statements run. A transaction over either limit fails as a full store does and leaves
/// what was saved.</para>
/// <para>Names that contain a lone UTF-16 surrogate are stored escaped, because the SQL text column is UTF-8.</para>
/// </remarks>
internal sealed class OneLitePersistence : IIdbPersistence, IDisposable
{
    private const string FileName = "indexeddb.sqlite";

    // The keys and values one transaction may write, with 64 bytes for each record or index entry. Deleting does not count, so that
    // what is stored can always be deleted.
    private const long TransactionBytes = 128L << 20;

    // After this much file traffic the connection is closed, which gives the page cache's memory back.
    private const long RecycleBytes = 8L << 20;

    private readonly IStorageArea _area;
    private readonly StorageAreaVfs _vfs;
    private readonly Dictionary<string, Statement> _statements = new(StringComparer.Ordinal);
    private Database? _db;
    private RecursiveAI.OneLite.Connection? _conn;

    /// <summary>Uses the database file in the area; it is opened, and created when needed, by the first load or write.</summary>
    public OneLitePersistence(IStorageArea area)
    {
        _area = area;
        _vfs = new StorageAreaVfs(area);
    }

    /// <inheritdoc />
    public bool Damaged { get; private set; }

    // The page cache beyond as many bytes as the file already has. It grows only as pages are touched. Three times the write limit
    // leaves room for the second B-tree that holds each key and for half-full pages.
    internal long CacheBytes { get; init; } = 3 * TransactionBytes;

    private void Open()
    {
        if (_conn is not null)
        {
            return;
        }
        _vfs.Traffic = 0;
        long cache = CacheBytes + _vfs.Length(FileName);
        _db = Database.Open(FileName, new DatabaseOptions { Vfs = _vfs, JournalMode = JournalMode.Delete, CacheSize = (int)-Math.Min(cache / 1024, int.MaxValue) });
        _conn = _db.Connect();
        if (Rows("PRAGMA page_count") is [[0L]])
        {
            // OneLite 1.0.1 does not journal the first commit of a new file, so that commit writes one page only.
            Exec("PRAGMA user_version = 1");
        }
        Exec("CREATE TABLE IF NOT EXISTS owr_db(name TEXT PRIMARY KEY, version INTEGER NOT NULL)");
        Exec("CREATE TABLE IF NOT EXISTS owr_store(db TEXT NOT NULL, name TEXT NOT NULL, keypath TEXT, autoinc INTEGER NOT NULL, gen INTEGER NOT NULL, PRIMARY KEY(db, name))");
        Exec("CREATE TABLE IF NOT EXISTS owr_index(db TEXT NOT NULL, store TEXT NOT NULL, name TEXT NOT NULL, keypath TEXT NOT NULL, uniq INTEGER NOT NULL, multi INTEGER NOT NULL, PRIMARY KEY(db, store, name))");
        Exec("CREATE TABLE IF NOT EXISTS owr_rec(db TEXT NOT NULL, store TEXT NOT NULL, k BLOB NOT NULL, v BLOB NOT NULL, PRIMARY KEY(db, store, k))");
        Exec("CREATE TABLE IF NOT EXISTS owr_irec(db TEXT NOT NULL, store TEXT NOT NULL, idx TEXT NOT NULL, k BLOB NOT NULL, p BLOB NOT NULL, PRIMARY KEY(db, store, idx, k, p))");
    }

    private void Close()
    {
        try
        {
            foreach (var s in _statements.Values)
            {
                s.Dispose();
            }
            _conn?.Dispose();
            _db?.Dispose();
        }
        catch (Exception e) when (e is OneLiteException or VfsException or IOException)
        {
            // Nothing is uncommitted here; the next open recovers from whatever is left.
        }
        finally
        {
            _statements.Clear();
            _conn = null;
            _db = null;
        }
    }

    // What says the file does not hold what was written to it: the engine's own words for a broken file, or a table of the fixed SQL gone.
    // A misuse of the engine is none of these, and must never have a sound file replaced.
    private static bool IsDamage(Exception e) => e is OneLiteException o
        && (ResultCode.Primary(o.Code) is ResultCode.Corrupt or ResultCode.NotADb
            || (ResultCode.Primary(o.Code) == ResultCode.Error
                && (o.Message.Contains("no such table", StringComparison.Ordinal) || o.Message.Contains("no such column", StringComparison.Ordinal))));

    // The same, or rows that are not the ones written.
    private static bool IsDamagedRead(Exception e) => IsDamage(e)
        || e is InvalidDataException or InvalidCastException or NullReferenceException or IndexOutOfRangeException or ArgumentException or FormatException or OverflowException;

    /// <inheritdoc />
    public List<DatabaseState> Load()
    {
        try
        {
            Open();
            var result = new List<DatabaseState>();
            var byName = new Dictionary<string, DatabaseState>(StringComparer.Ordinal);
            foreach (var row in Rows("SELECT name, version FROM owr_db"))
            {
                var d = new DatabaseState(Unescape((string)row[0]!)) { Version = (long)row[1]! };
                byName[(string)row[0]!] = d;
                result.Add(d);
            }
            var stores = new Dictionary<(string, string), StoreState>();
            foreach (var row in Rows("SELECT db, name, keypath, autoinc, gen FROM owr_store ORDER BY db, name"))
            {
                if (!byName.TryGetValue((string)row[0]!, out var d))
                {
                    continue;
                }
                KeyPath? kp = null;
                if (row[2] is string kps && (kp = KeyPath.Decode(kps)) is null)
                {
                    throw new InvalidDataException("bad key path");
                }
                var s = new StoreState(Unescape((string)row[1]!), kp, (long)row[3]! != 0) { CurrentNumber = (long)row[4]! };
                d.Stores.Add(s);
                stores[((string)row[0]!, (string)row[1]!)] = s;
            }
            foreach (var d in result)
            {
                d.Stores.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            }
            var indexes = new Dictionary<(string, string, string), IndexState>();
            foreach (var row in Rows("SELECT db, store, name, keypath, uniq, multi FROM owr_index ORDER BY db, store, name"))
            {
                if (!stores.TryGetValue(((string)row[0]!, (string)row[1]!), out var s))
                {
                    continue;
                }
                var kp = KeyPath.Decode((string)row[3]!) ?? throw new InvalidDataException("bad index key path");
                var ix = new IndexState(s, Unescape((string)row[2]!), kp, (long)row[4]! != 0, (long)row[5]! != 0);
                s.Indexes.Add(ix);
                indexes[((string)row[0]!, (string)row[1]!, (string)row[2]!)] = ix;
            }
            var pending = new Dictionary<StoreState, List<Entry>>();
            foreach (var row in Rows("SELECT db, store, k, v FROM owr_rec"))
            {
                if (!stores.TryGetValue(((string)row[0]!, (string)row[1]!), out var s))
                {
                    continue;
                }
                var k = Key.Decode((byte[])row[2]!);
                if (!pending.TryGetValue(s, out var list))
                {
                    pending[s] = list = [];
                }
                list.Add(new Entry(k, k, (byte[])row[3]!));
            }
            foreach (var (s, list) in pending)
            {
                s.Records.Load(list);
            }
            var pendingIx = new Dictionary<IndexState, List<Entry>>();
            foreach (var row in Rows("SELECT db, store, idx, k, p FROM owr_irec"))
            {
                if (!indexes.TryGetValue(((string)row[0]!, (string)row[1]!, (string)row[2]!), out var ix))
                {
                    continue;
                }
                if (!pendingIx.TryGetValue(ix, out var list))
                {
                    pendingIx[ix] = list = [];
                }
                var primary = Key.Decode((byte[])row[4]!);
                // An entry whose record is gone is dropped: nothing could be read through it.
                if (ix.Store.Records.Find(primary) is not null)
                {
                    list.Add(new Entry(Key.Decode((byte[])row[3]!), primary, null));
                }
            }
            foreach (var (ix, list) in pendingIx)
            {
                ix.Records.Load(list);
            }
            if (_vfs.Traffic > RecycleBytes)
            {
                Close();
            }
            return result;
        }
        catch (Exception e)
        {
            // Everything is caught: the bytes are the host's, and a damaged file must fail the request, not the event loop.
            Damaged = IsDamagedRead(e);
            Close();
            throw new DomError("UnknownError", "The database could not be read: " + e.Message);
        }
    }

    /// <inheritdoc />
    public void Apply(IReadOnlyList<PersistOp> ops)
    {
        long written = 0;
        foreach (var op in ops)
        {
            if (op.Kind is OpKind.PutRecord or OpKind.PutIndexRecord)
            {
                written += 64 + (op.KeyBytes?.Length ?? 0) + (op.ValueBytes?.Length ?? 0);
            }
        }
        if (written > TransactionBytes)
        {
            throw new DomError("QuotaExceededError", "The transaction writes more than " + (TransactionBytes >> 20) + " MiB.");
        }
        Write(ops);
    }

    private void Write(IReadOnlyList<PersistOp> ops)
    {
        if (ops.Count == 0)
        {
            return;
        }
        try
        {
            Open();
            Exec("BEGIN IMMEDIATE");
            _vfs.RefuseDatabaseWrites(true);
            foreach (var op in ops)
            {
                Run(op);
            }
            _vfs.RefuseDatabaseWrites(false);
            Exec("COMMIT");
            if (_vfs.Traffic > RecycleBytes)
            {
                Close();
            }
        }
        catch (Exception e)
        {
            bool tooLarge = _vfs.Refused;
            _vfs.RefuseDatabaseWrites(false);
            try
            {
                if (_conn is not null)
                {
                    Exec("ROLLBACK");
                }
            }
            catch (Exception)
            {
                // The original failure is the one to report. The next open recovers from the journal.
            }
            Close();
            if (tooLarge)
            {
                throw new DomError("QuotaExceededError", "The transaction changes too much data at once.");
            }
            if (e is OneLiteException full && ResultCode.Primary(full.Code) == ResultCode.Full)
            {
                throw new DomError("QuotaExceededError", "The storage is full.");
            }
            Damaged = IsDamage(e);
            throw new DomError("UnknownError", "The changes could not be written: " + e.Message);
        }
    }

    /// <inheritdoc />
    public void Replace(IReadOnlyList<PersistOp> ops)
    {
        Close();
        try
        {
            // The journal first: left beside a new file it would be played into it.
            StorageWait.Run(_area.DeleteAsync(FileName + "-journal", CancellationToken.None));
            StorageWait.Run(_area.DeleteAsync(FileName, CancellationToken.None));
        }
        catch (Exception e)
        {
            throw new DomError("UnknownError", "The damaged data could not be deleted: " + e.Message);
        }
        Damaged = false;
        // What was stored may be more than one transaction is allowed to write; the cache for a new file has to hold it all.
        Write(ops);
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    private void Run(PersistOp o)
    {
        string db = Escape(o.Db);
        string? store = o.Store is null ? null : Escape(o.Store);
        switch (o.Kind)
        {
            case OpKind.CreateDatabase:
                Exec("INSERT OR REPLACE INTO owr_db(name, version) VALUES(?, ?)", db, o.Number);
                break;
            case OpKind.SetVersion:
                Exec("UPDATE owr_db SET version = ? WHERE name = ?", o.Number, db);
                break;
            case OpKind.DeleteDatabase:
                Exec("DELETE FROM owr_irec WHERE db = ?", db);
                Exec("DELETE FROM owr_rec WHERE db = ?", db);
                Exec("DELETE FROM owr_index WHERE db = ?", db);
                Exec("DELETE FROM owr_store WHERE db = ?", db);
                Exec("DELETE FROM owr_db WHERE name = ?", db);
                break;
            case OpKind.CreateStore:
                Exec("INSERT OR REPLACE INTO owr_store(db, name, keypath, autoinc, gen) VALUES(?, ?, ?, ?, ?)", db, store, o.KeyPath, o.FlagA ? 1L : 0L, o.Number);
                break;
            case OpKind.DeleteStore:
                Exec("DELETE FROM owr_irec WHERE db = ? AND store = ?", db, store);
                Exec("DELETE FROM owr_rec WHERE db = ? AND store = ?", db, store);
                Exec("DELETE FROM owr_index WHERE db = ? AND store = ?", db, store);
                Exec("DELETE FROM owr_store WHERE db = ? AND name = ?", db, store);
                break;
            case OpKind.RenameStore:
                {
                    string to = Escape(o.NewName!);
                    Exec("UPDATE owr_irec SET store = ? WHERE db = ? AND store = ?", to, db, store);
                    Exec("UPDATE owr_rec SET store = ? WHERE db = ? AND store = ?", to, db, store);
                    Exec("UPDATE owr_index SET store = ? WHERE db = ? AND store = ?", to, db, store);
                    Exec("UPDATE owr_store SET name = ? WHERE db = ? AND name = ?", to, db, store);
                    break;
                }
            case OpKind.SetKeyGenerator:
                Exec("UPDATE owr_store SET gen = ? WHERE db = ? AND name = ?", o.Number, db, store);
                break;
            case OpKind.CreateIndex:
                Exec("INSERT OR REPLACE INTO owr_index(db, store, name, keypath, uniq, multi) VALUES(?, ?, ?, ?, ?, ?)", db, store, Escape(o.Index!), o.KeyPath, o.FlagA ? 1L : 0L, o.FlagB ? 1L : 0L);
                break;
            case OpKind.DeleteIndex:
                Exec("DELETE FROM owr_irec WHERE db = ? AND store = ? AND idx = ?", db, store, Escape(o.Index!));
                Exec("DELETE FROM owr_index WHERE db = ? AND store = ? AND name = ?", db, store, Escape(o.Index!));
                break;
            case OpKind.RenameIndex:
                {
                    string to = Escape(o.NewName!);
                    Exec("UPDATE owr_irec SET idx = ? WHERE db = ? AND store = ? AND idx = ?", to, db, store, Escape(o.Index!));
                    Exec("UPDATE owr_index SET name = ? WHERE db = ? AND store = ? AND name = ?", to, db, store, Escape(o.Index!));
                    break;
                }
            case OpKind.PutRecord:
                Exec("INSERT OR REPLACE INTO owr_rec(db, store, k, v) VALUES(?, ?, ?, ?)", db, store, o.KeyBytes, o.ValueBytes);
                break;
            case OpKind.DeleteRecord:
                Exec("DELETE FROM owr_rec WHERE db = ? AND store = ? AND k = ?", db, store, o.KeyBytes);
                break;
            case OpKind.ClearStore:
                Exec("DELETE FROM owr_irec WHERE db = ? AND store = ?", db, store);
                Exec("DELETE FROM owr_rec WHERE db = ? AND store = ?", db, store);
                break;
            case OpKind.PutIndexRecord:
                Exec("INSERT OR REPLACE INTO owr_irec(db, store, idx, k, p) VALUES(?, ?, ?, ?, ?)", db, store, Escape(o.Index!), o.KeyBytes, o.ValueBytes);
                break;
            case OpKind.DeleteIndexRecord:
                Exec("DELETE FROM owr_irec WHERE db = ? AND store = ? AND idx = ? AND k = ? AND p = ?", db, store, Escape(o.Index!), o.KeyBytes, o.ValueBytes);
                break;
            case OpKind.ClearIndex:
                Exec("DELETE FROM owr_irec WHERE db = ? AND store = ? AND idx = ?", db, store, Escape(o.Index!));
                break;
            default:
                throw new InvalidOperationException("unknown persist op");
        }
    }

    private Statement Prepared(string sql)
    {
        if (!_statements.TryGetValue(sql, out var st))
        {
            st = _conn!.Prepare(sql);
            _statements[sql] = st;
        }
        else
        {
            st.Reset();
            // Workaround: OneLite Statement.ClearBindings() throws "column index out of range" on a statement without parameters.
            if (st.ParameterCount > 0)
            {
                st.ClearBindings();
            }
        }
        return st;
    }

    private void Exec(string sql, params object?[] args)
    {
        var st = Prepared(sql);
        Bind(st, args);
        while (st.Step())
        {
        }
        st.Reset();
    }

    private List<object?[]> Rows(string sql)
    {
        var rows = new List<object?[]>();
        using var st = _conn!.Prepare(sql);
        while (st.Step())
        {
            var row = new object?[st.ColumnCount];
            for (int i = 0; i < row.Length; i++)
            {
                row[i] = st.ColumnType(i) switch
                {
                    ColumnType.Null => null,
                    ColumnType.Integral => st.GetInt64(i),
                    ColumnType.Real => st.GetDouble(i),
                    ColumnType.Text => st.GetString(i),
                    _ => st.GetBlob(i).ToArray(),
                };
            }
            rows.Add(row);
        }
        return rows;
    }

    private static void Bind(Statement st, object?[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case null: st.BindNull(i + 1); break;
                case long l: st.Bind(i + 1, l); break;
                case string s: st.Bind(i + 1, s); break;
                case byte[] b: st.Bind(i + 1, b); break;
                default: throw new InvalidOperationException("unsupported bind type");
            }
        }
    }

    // The text column is UTF-8; a name with a lone surrogate would not survive it, so such names are stored as U+0001 + hex code units.
    internal static string Escape(string s)
    {
        bool bad = false;
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(s[i]) || s[i] == '\u0001')
            {
                bad = true;
                break;
            }
        }
        if (!bad)
        {
            return s;
        }
        var sb = new StringBuilder("\u0001");
        foreach (char c in s)
        {
            sb.Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    internal static string Unescape(string s)
    {
        if (s.Length == 0 || s[0] != '\u0001')
        {
            return s;
        }
        if ((s.Length - 1) % 4 != 0)
        {
            throw new InvalidDataException("bad escaped name");
        }
        var chars = new char[(s.Length - 1) / 4];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)Convert.ToInt32(s.Substring(1 + 4 * i, 4), 16);
        }
        return new string(chars);
    }
}
