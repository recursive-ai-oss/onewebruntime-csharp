using System;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Storage;

/// <summary>
/// <c>StorageManager</c> (Storage Standard §7): <c>navigator.storage</c>. The host decides every answer: whether the storage key is
/// persistent (its permission prompt for <c>persistent-storage</c>) and how much it uses and may use (an optional
/// <see cref="Host.IStorageQuota"/> on its storage resolver; otherwise the engine's own count against a 1 GiB quota).
/// </summary>
/// <remarks>Threading: event-loop thread of the document; the tasks continue on it.</remarks>
public partial class StorageManager
{
    private DocumentStorage? _storage;

    internal StorageManager(DocumentStorage storage)
        : this()
    {
        _storage = storage;
    }

    private DocumentStorage Storage => _storage ?? throw new InvalidOperationException("This StorageManager is not attached to a document.");

    /// <summary>Whether the storage key is persistent: true after a granted <see cref="Persist"/>.</summary>
    public virtual partial Task<bool> Persisted() => Task.FromResult(Storage.IsPersistent);

    /// <summary>Asks the host to make the storage key persistent; true when it is (or already was).</summary>
    public virtual partial Task<bool> Persist() => Storage.RequestPersistAsync();

    /// <summary>The storage key's usage and quota in bytes, approximate.</summary>
    public virtual partial Task<StorageEstimate> Estimate() => Storage.EstimateAsync();
}
