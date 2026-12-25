using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Storage;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.IndexedDb;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The storage of one document, made on first use: its storage key (the serialized origin, HTML §7.5 and Storage Standard §2), the
/// <c>localStorage</c> and <c>sessionStorage</c> objects, <c>indexedDB</c> and <c>navigator.storage</c>, all resolved through the
/// host's <see cref="IStorageResolver"/> and run on the document's event loop.
/// </summary>
/// <remarks>
/// A document with an opaque origin (a <c>file:</c> or <c>data:</c> URL, anything that is not <c>http</c>, <c>https</c>, <c>ws</c>,
/// <c>wss</c> or <c>ftp</c>) has no storage: the accessors throw <c>SecurityError</c> (HTML §12.2.1, IndexedDB §4.3). Session storage
/// belongs to the script environment, so two environments of one origin do not share it. Threading: event-loop thread.
/// </remarks>
internal sealed class DocumentStorage
{
    private static readonly ConditionalWeakTable<IStorageResolver, HashSet<string>> PersistentOrigins = new();
    private static int s_sessions;

    private readonly ScriptingContext _context;
    private readonly WebHost _host;
    private string? _sessionId;
    private Storage? _local;
    private Storage? _session_;
    private IDBFactory? _indexedDb;
    private IdbContext? _idb;
    private StorageManager? _manager;

    public DocumentStorage(ScriptingContext context, WebHost host, Uri documentUrl, string? inheritedOrigin = null)
    {
        _context = context;
        _host = host;
        Origin = inheritedOrigin ?? OriginOf(documentUrl);
        Url = documentUrl.GetComponents(UriComponents.AbsoluteUri, UriFormat.UriEscaped);
    }

    /// <summary>The serialized origin, or <c>"null"</c> for an opaque origin.</summary>
    public string Origin { get; }

    /// <summary>The document URL as storage events report it.</summary>
    public string Url { get; }

    /// <summary>The origin of a URL as a string (HTML §7.5.1 "ASCII serialization of an origin").</summary>
    public static string OriginOf(Uri url)
    {
        if (!url.IsAbsoluteUri)
        {
            return "null";
        }
        return url.Scheme switch
        {
            "http" or "https" or "ws" or "wss" or "ftp" when url.Host.Length > 0 => url.GetLeftPart(UriPartial.Authority).ToLowerInvariant(),
            _ => "null",
        };
    }

    private static Exception Denied(DomError e) => IdbErrors.ToException(e);

    // Service Workers, the caches attribute. The attribute itself always answers; for an opaque origin, or a host without storage for it,
    // the object refuses every operation with a SecurityError.
    public Workers.CacheStorage Caches => _caches ??= new Workers.CacheStorage(FindCaches());

    private Workers.CacheStorage? _caches;

    private Workers.CacheStore? FindCaches()
    {
        if (Origin == "null")
        {
            return null;
        }

        try
        {
            return Workers.CacheStore.For(_host.Storage, Origin, _context.PartitionSite ?? "");
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public Storage Local => _local ??= MakeStorage(StorageKind.LocalStorage, _context.PartitionSite ?? "");

    // One session per top-level traversable: the documents a navigable shows share it (HTML "session storage").
    public Storage Session => _session_ ??= MakeStorage(StorageKind.SessionStorage, _sessionId ??= _context.Navigable?.SessionId ?? NewSessionId());

    internal static string NewSessionId() => "session-" + Interlocked.Increment(ref s_sessions).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool HasDatabaseWork => _idb?.Backend.HasWork(_idb.Client) == true;

    // The writes a document still has queued, when its loop is about to drop them; the areas outlive it and must not hold on to it.
    internal void Release()
    {
        _local?.Area.Flush();
        _session_?.Area.Flush();
        _local?.Detach();
        _session_?.Detach();
        // The backend is the profile's: a connection left in it would keep this document and everything it holds.
        _idb?.Backend.Disconnect(_idb.Client);
    }

    private Storage MakeStorage(StorageKind kind, string partition)
    {
        try
        {
            var area = WebStorageRegistry.For(_host.Storage).Get(kind, Origin, partition);
            return new Storage(area, Url, _context.Loop, OnRemoteChange);
        }
        catch (DomError e)
        {
            throw Denied(e);
        }
    }

    public IDBFactory IndexedDb
    {
        get
        {
            if (_indexedDb is null)
            {
                try
                {
                    var backend = IdbBackend.For(_host.Storage, Origin);
                    _idb = new IdbContext(_context.Loop, backend, new LoopHooks(_context.Loop), _context.Environment.IdbValueModel);
                    _idb.Client.GiveUp = () =>
                    {
                        if (_context.GiveUp is not { } giveUp)
                        {
                            return false;
                        }

                        giveUp();
                        return true;
                    };
                    _indexedDb = new IDBFactory(_idb);
                }
                catch (DomError e)
                {
                    throw Denied(e);
                }
            }
            return _indexedDb;
        }
    }

    public StorageManager Manager => _manager ??= new StorageManager(this);

    /// <summary>HTML §12.2.1 "broadcast": another document changed the area; fire <c>storage</c> at this document's window.</summary>
    private void OnRemoteChange(StorageChange change, Storage storage)
    {
        var e = StorageEvent.Create(change.Key, change.OldValue, change.NewValue, change.Url, storage);
        _context.WindowObject.DispatchWithHooks(e, new LoopHooks(_context.Loop));
    }

    // ---- navigator.storage ---------------------------------------------------------------------------------------------------

    private HashSet<string> Persistent
    {
        get
        {
            lock (PersistentOrigins)
            {
                return PersistentOrigins.GetValue(_host.Storage, static _ => new HashSet<string>(StringComparer.Ordinal));
            }
        }
    }

    public bool IsPersistent => Origin != "null" && Persistent.Contains(Origin);

    /// <summary>Storage Standard §7 <c>persist()</c>: asks the host's permission prompt for <c>persistent-storage</c>.</summary>
    public async Task<bool> RequestPersistAsync()
    {
        if (Origin == "null")
        {
            return false;
        }
        if (IsPersistent)
        {
            return true;
        }
        var state = await _host.Permissions.RequestAsync("persistent-storage", Origin, CancellationToken.None).ConfigureAwait(true);
        if (state != PermissionState.Granted)
        {
            return false;
        }
        Persistent.Add(Origin);
        return true;
    }

    /// <summary>Storage Standard §7 <c>estimate()</c>: the host's answer when its resolver gives one, else the engine's own count.</summary>
    public async Task<StorageEstimate> EstimateAsync()
    {
        ulong usage = 0;
        if (Origin != "null")
        {
            try
            {
                // Web Storage counts UTF-16 code units; two bytes each.
                usage = checked((ulong)WebStorageRegistry.For(_host.Storage).Get(StorageKind.LocalStorage, Origin, "").UsedUnits * 2);
                if (_idb is not null)
                {
                    usage = checked(usage + (ulong)_idb.Backend.EstimateBytes());
                }
            }
            catch (DomError)
            {
                // Storage the host does not provide uses nothing.
            }

            try
            {
                long cached = await Workers.CacheStore.For(_host.Storage, Origin, _context.PartitionSite ?? "").UsageAsync().ConfigureAwait(true);
                usage = checked(usage + (ulong)cached);
            }
            catch (Exception e) when (e is InvalidOperationException or DomException)
            {
                // No cache storage, or one that cannot be read, counts nothing.
            }
        }
        var answer = new StorageUsage(usage, IStorageQuota.DefaultQuota);
        if (_host.Storage is IStorageQuota quota && Origin != "null")
        {
            answer = await quota.EstimateAsync(Origin, usage, CancellationToken.None).ConfigureAwait(true);
        }
        return new StorageEstimate { Usage = answer.Usage, Quota = answer.Quota };
    }

    private sealed class LoopHooks(HtmlEventLoop loop) : EventHostHooks
    {
        public override void ReportException(Exception exception, DomEvent e, EventTargetRef currentTarget) =>
            loop.ReportException(ErrorReport.FromException(exception));
    }
}
