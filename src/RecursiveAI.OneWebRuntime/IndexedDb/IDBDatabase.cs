using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.IndexedDb;

/// <summary>
/// <c>IDBFactory</c> (IndexedDB §4.3): <c>window.indexedDB</c>. Opens and deletes databases of the document's storage key and lists
/// them. Every call returns at once; the outcome arrives as events on the returned request, on the document's event loop.
/// </summary>
/// <remarks>
/// Threading: event-loop thread of the document. Version numbers are integers from 1 to 2^53-1; <c>Open</c> with version 0 throws
/// <c>TypeError</c>. The storage location comes from the host's storage resolver.
/// </remarks>
public partial class IDBFactory
{
    private IdbContext? _context;

    internal IDBFactory(IdbContext context)
        : this()
    {
        _context = context;
    }

    private IdbContext Context => _context ?? throw new InvalidOperationException("This IDBFactory is not attached to a document.");

    private const long MaxSafeInteger = 9007199254740991;

    /// <summary>Starts opening the database <paramref name="name"/> at <paramref name="version"/> (the current version, or 1 for a new database, when null).</summary>
    /// <param name="name">The database name; any string.</param>
    /// <param name="version">The version to open, 1 to 2^53-1, or null.</param>
    /// <exception cref="ArgumentException">The version is 0 or above 2^53-1 (<c>TypeError</c> in script).</exception>
    public virtual partial IDBOpenDBRequest Open(string name, ulong? version)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (version is { } v && (v == 0 || v > MaxSafeInteger))
        {
            throw IdbErrors.TypeError("The version must be a number from 1 to 2^53-1.");
        }
        var request = Context.Backend.Open(Context.Client, name, (long?)version);
        return (IDBOpenDBRequest)IDBRequest.For(request);
    }

    /// <summary>Starts deleting the database <paramref name="name"/>; the request's result is null on success.</summary>
    /// <param name="name">The database name.</param>
    public virtual partial IDBOpenDBRequest DeleteDatabase(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return (IDBOpenDBRequest)IDBRequest.For(Context.Backend.Delete(Context.Client, name));
    }

    /// <summary>The names and versions of the databases of the storage key (IndexedDB §4.3 <c>databases()</c>).</summary>
    /// <returns>A task that completes on the document's event loop.</returns>
    public virtual partial Task<IReadOnlyList<IDBDatabaseInfo>> Databases()
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<IDBDatabaseInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ctx = Context;
        ctx.Client.QueueDatabaseTask(() =>
        {
            try
            {
                var infos = new List<IDBDatabaseInfo>();
                foreach (var (name, version) in ctx.Backend.ListDatabases())
                {
                    infos.Add(new IDBDatabaseInfo { Name = name, Version = (ulong)version });
                }
                tcs.SetResult(infos);
            }
            catch (DomError e)
            {
                tcs.SetException(IdbErrors.ToException(e));
            }
        });
        return tcs.Task;
    }

    /// <summary>Compares two keys (IndexedDB §4.3 <c>cmp()</c>): -1, 0 or 1.</summary>
    /// <exception cref="WebDomException"><c>DataError</c> when either value is not a valid key.</exception>
    public virtual partial short Cmp(object? first, object? second)
    {
        var values = IdbValueModels.Current;
        var a = values.ToKey(first);
        var b = values.ToKey(second);
        if (a.IsInvalid || b.IsInvalid)
        {
            throw new WebDomException("The parameter is not a valid key.", "DataError");
        }
        return (short)Math.Sign(Key.Compare(a.Key!, b.Key!));
    }
}

/// <summary>
/// <c>IDBDatabase</c> (IndexedDB §4.4): a connection to a database. Fires <c>abort</c> and <c>error</c> bubbling up from its
/// transactions, <c>versionchange</c> when another context wants to change the database, and <c>close</c> after a forced close.
/// </summary>
/// <remarks>Threading: event-loop thread of the document.</remarks>
public partial class IDBDatabase
{
    private IdbConnection? _connection;

    internal IdbConnection Engine => _connection ?? throw new InvalidOperationException("This database was not opened by a factory.");

    internal static IDBDatabase For(IdbConnection connection)
    {
        if (connection.Wrapper is IDBDatabase existing)
        {
            return existing;
        }
        var wrapper = new IDBDatabase { _connection = connection };
        connection.Wrapper = wrapper;
        return wrapper;
    }

    internal override HostEventTarget CreateHostTarget() => new IdbHostTarget(this, () => _connection);

    /// <summary>The database name.</summary>
    public virtual partial string Name => Engine.Name;

    /// <summary>The version of the connection.</summary>
    public virtual partial ulong Version => (ulong)Engine.Version;

    /// <summary>The names of the object stores, sorted; a snapshot.</summary>
    public virtual partial DOMStringList ObjectStoreNames => IdbConvert.Names(Engine.ObjectStoreNames);

    /// <summary>Starts a transaction over the named stores (IndexedDB §4.4 <c>transaction()</c>).</summary>
    /// <param name="storeNames">One store name or a list of them; duplicates are ignored.</param>
    /// <param name="mode"><c>readonly</c> or <c>readwrite</c>.</param>
    /// <param name="options">The durability hint (advisory).</param>
    /// <exception cref="WebDomException"><c>InvalidStateError</c>, <c>NotFoundError</c> or <c>InvalidAccessError</c> per the steps.</exception>
    /// <exception cref="ArgumentException">The mode is <c>versionchange</c> (<c>TypeError</c> in script).</exception>
    public virtual partial IDBTransaction Transaction(Union<string, IReadOnlyList<string>> storeNames, IDBTransactionMode mode, IDBTransactionOptions? options)
    {
        var engineMode = mode switch
        {
            IDBTransactionMode.Readonly => TransactionMode.ReadOnly,
            IDBTransactionMode.Readwrite => TransactionMode.ReadWrite,
            _ => throw IdbErrors.TypeError("The mode must be \"readonly\" or \"readwrite\"."),
        };
        IReadOnlyList<string> names = storeNames.Is1 ? [storeNames.As1()] : storeNames.As2();
        try
        {
            var tx = Engine.CreateTransaction(names, engineMode, (options?.Durability ?? IDBTransactionDurability.Default).ToIdlString());
            return IDBTransaction.For(tx);
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Closes the connection once its transactions have finished (IndexedDB §4.4 <c>close()</c>).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "The name comes from the IDL naming rules: close() would collide with the Close event.")]
    public virtual partial void Close_() => Engine.Close();

    /// <summary>Creates an object store; only inside a <c>versionchange</c> transaction.</summary>
    /// <param name="name">The store name.</param>
    /// <param name="options">The key path and key generator flag.</param>
    /// <exception cref="WebDomException"><c>InvalidStateError</c>, <c>TransactionInactiveError</c>, <c>ConstraintError</c>, <c>InvalidAccessError</c> or <c>SyntaxError</c> per the steps.</exception>
    public virtual partial IDBObjectStore CreateObjectStore(string name, IDBObjectStoreParameters? options)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            KeyPath? kp = null;
            if (options?.KeyPath is { } path)
            {
                kp = IdbConvert.ParseKeyPath(path) ?? throw new DomError("SyntaxError", "The keyPath option is not a valid key path.");
            }
            return IDBObjectStore.For(Engine.CreateObjectStore(name, kp, options?.AutoIncrement ?? false));
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Deletes an object store; only inside a <c>versionchange</c> transaction.</summary>
    /// <param name="name">The store name.</param>
    public virtual partial void DeleteObjectStore(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            Engine.DeleteObjectStore(name);
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }
}

/// <summary>
/// <c>IDBTransaction</c> (IndexedDB §4.10): a unit of reads and writes. It is active while the task or microtask that made it runs
/// and while its own events dispatch; after that, placing a request throws <c>TransactionInactiveError</c>. It fires <c>complete</c>
/// or <c>abort</c> last; <c>error</c> events of its requests bubble through it.
/// </summary>
/// <remarks>Threading: event-loop thread of the document.</remarks>
public partial class IDBTransaction
{
    private Transaction? _transaction;

    internal Transaction Engine => _transaction ?? throw new InvalidOperationException("This transaction was not made by a database.");

    internal static IDBTransaction For(Transaction transaction)
    {
        if (transaction.Wrapper is IDBTransaction existing)
        {
            return existing;
        }
        var wrapper = new IDBTransaction { _transaction = transaction };
        transaction.Wrapper = wrapper;
        return wrapper;
    }

    internal override HostEventTarget CreateHostTarget() => new IdbHostTarget(this, () => _transaction);

    /// <summary>The names of the stores in the transaction's scope, sorted; a snapshot.</summary>
    public virtual partial DOMStringList ObjectStoreNames => IdbConvert.Names(Engine.ObjectStoreNames);

    /// <summary><c>readonly</c>, <c>readwrite</c> or <c>versionchange</c>.</summary>
    public virtual partial IDBTransactionMode Mode => Engine.Mode switch
    {
        TransactionMode.ReadOnly => IDBTransactionMode.Readonly,
        TransactionMode.ReadWrite => IDBTransactionMode.Readwrite,
        _ => IDBTransactionMode.Versionchange,
    };

    /// <summary>The durability hint the transaction was made with; advisory.</summary>
    public virtual partial IDBTransactionDurability Durability =>
        IDBTransactionDurabilityExtensions.TryParse(Engine.Durability, out var d) ? d : IDBTransactionDurability.Default;

    /// <summary>The connection the transaction belongs to.</summary>
    public virtual partial IDBDatabase Db => IDBDatabase.For(Engine.Connection);

    /// <summary>Why the transaction aborted; null for <c>abort()</c> and for transactions that did not abort.</summary>
    public virtual partial DOMException? Error => IdbErrors.ToObject(Engine.Error);

    /// <summary>The store handle of this transaction for <paramref name="name"/>; the same object on every call.</summary>
    /// <param name="name">The store name.</param>
    /// <exception cref="WebDomException"><c>NotFoundError</c> when the store is not in scope, <c>InvalidStateError</c> after the transaction finished.</exception>
    public virtual partial IDBObjectStore ObjectStore(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            return IDBObjectStore.For(Engine.ObjectStore(name));
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Commits as soon as the outstanding requests are done (IndexedDB §4.10 <c>commit()</c>).</summary>
    /// <exception cref="WebDomException"><c>InvalidStateError</c> when the transaction is not active.</exception>
    public virtual partial void Commit()
    {
        try
        {
            Engine.CommitByScript();
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }

    /// <summary>Aborts the transaction and rolls its changes back.</summary>
    /// <exception cref="WebDomException"><c>InvalidStateError</c> when it is already committing or finished.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "The name comes from the IDL naming rules: abort() would collide with the Abort event.")]
    public virtual partial void Abort_()
    {
        try
        {
            Engine.AbortByScript();
        }
        catch (DomError e)
        {
            throw IdbErrors.ToException(e);
        }
    }
}
