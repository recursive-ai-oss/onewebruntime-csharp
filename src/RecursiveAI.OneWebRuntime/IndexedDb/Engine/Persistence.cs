using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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
/// <para>Names that contain a lone UTF-16 surrogate are stored escaped, because the SQL text column is UTF-8.</para>
/// </remarks>
internal sealed class OneLitePersistence : IIdbPersistence, IDisposable
{
    private const string FileName = "indexeddb.sqlite";

    private readonly Database _db;
    private readonly RecursiveAI.OneLite.Connection _conn;
    private readonly Dictionary<string, Statement> _statements = new(StringComparer.Ordinal);

    /// <summary>Opens (creating when needed) the database file in the area.</summary>
    public OneLitePersistence(IStorageArea area)
    {
        try
        {
            _db = Database.Open(FileName, new DatabaseOptions { Vfs = new StorageAreaVfs(area), JournalMode = JournalMode.Delete });
            _conn = _db.Connect();
            Exec("CREATE TABLE IF NOT EXISTS owr_db(name TEXT PRIMARY KEY, version INTEGER NOT NULL)");
            Exec("CREATE TABLE IF NOT EXISTS owr_store(db TEXT NOT NULL, name TEXT NOT NULL, keypath TEXT, autoinc INTEGER NOT NULL, gen INTEGER NOT NULL, PRIMARY KEY(db, name))");
            Exec("CREATE TABLE IF NOT EXISTS owr_index(db TEXT NOT NULL, store TEXT NOT NULL, name TEXT NOT NULL, keypath TEXT NOT NULL, uniq INTEGER NOT NULL, multi INTEGER NOT NULL, PRIMARY KEY(db, store, name))");
            Exec("CREATE TABLE IF NOT EXISTS owr_rec(db TEXT NOT NULL, store TEXT NOT NULL, k BLOB NOT NULL, v BLOB NOT NULL, PRIMARY KEY(db, store, k))");
            Exec("CREATE TABLE IF NOT EXISTS owr_irec(db TEXT NOT NULL, store TEXT NOT NULL, idx TEXT NOT NULL, k BLOB NOT NULL, p BLOB NOT NULL, PRIMARY KEY(db, store, idx, k, p))");
        }
        catch (Exception e) when (e is OneLiteException or VfsException or IOException)
        {
            throw new DomError("UnknownError", "The database file could not be opened: " + e.Message);
        }
    }

    /// <inheritdoc />
    public List<DatabaseState> Load()
    {
        try
        {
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
                list.Add(new Entry(Key.Decode((byte[])row[3]!), Key.Decode((byte[])row[4]!), null));
            }
            foreach (var (ix, list) in pendingIx)
            {
                ix.Records.Load(list);
            }
            return result;
        }
        catch (Exception e) when (e is OneLiteException or VfsException or IOException or InvalidDataException or InvalidCastException)
        {
            throw new DomError("UnknownError", "The database could not be read: " + e.Message);
        }
    }

    /// <inheritdoc />
    public void Apply(IReadOnlyList<PersistOp> ops)
    {
        if (ops.Count == 0)
        {
            return;
        }
        try
        {
            Exec("BEGIN IMMEDIATE");
            try
            {
                foreach (var op in ops)
                {
                    Run(op);
                }
                Exec("COMMIT");
            }
            catch
            {
                try
                {
                    Exec("ROLLBACK");
                }
                catch (OneLiteException)
                {
                    // The original failure is the one to report.
                }
                throw;
            }
        }
        catch (OneLiteException e) when (e.Code == VfsCodes.Full)
        {
            throw new DomError("QuotaExceededError", "The storage is full.");
        }
        catch (Exception e) when (e is OneLiteException or VfsException or IOException)
        {
            throw new DomError("UnknownError", "The changes could not be written: " + e.Message);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var s in _statements.Values)
        {
            s.Dispose();
        }
        _statements.Clear();
        _conn.Dispose();
        _db.Dispose();
    }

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
            st = _conn.Prepare(sql);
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
        using var st = _conn.Prepare(sql);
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
