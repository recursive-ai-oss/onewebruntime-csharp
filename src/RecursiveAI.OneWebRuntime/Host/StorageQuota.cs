using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>How much storage a storage key uses and may use, in bytes (Storage Standard §7 "storage estimate").</summary>
/// <param name="Usage">Bytes in use, an approximation.</param>
/// <param name="Quota">Bytes the key may use, an approximation.</param>
public readonly record struct StorageUsage(ulong Usage, ulong Quota);

/// <summary>
/// Optional: an <see cref="IStorageResolver"/> that also implements this interface decides what <c>navigator.storage.estimate()</c>
/// reports. Without it the answer is the engine's own count of what it holds, against <see cref="DefaultQuota"/>.
/// </summary>
public interface IStorageQuota
{
    /// <summary>The usage and quota of the storage key, as the host knows them.</summary>
    /// <param name="origin">The serialized origin of the storage key.</param>
    /// <param name="engineUsage">What the engine itself counts as used by this key (Web Storage and loaded IndexedDB data).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    ValueTask<StorageUsage> EstimateAsync(string origin, ulong engineUsage, CancellationToken cancellationToken);

    /// <summary>The quota reported when the host does not implement this interface: 1 GiB.</summary>
    public const ulong DefaultQuota = 1UL << 30;
}
