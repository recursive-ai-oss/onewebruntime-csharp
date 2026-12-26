using System;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>Storage</c> (HTML §12.2.1): the <c>localStorage</c> and <c>sessionStorage</c> object of one document, a view of a shared
/// <see cref="WebStorageArea"/>. Other documents of the same storage key see its changes as <c>storage</c> events.
/// </summary>
/// <remarks>
/// Threading: event-loop thread of the owning document; documents on other threads may use the same area at the same time, and each call
/// sees a consistent state. <c>SetItem</c> throws <c>QuotaExceededError</c> past the quota
/// (see <see cref="WebStorageArea.QuotaUnits"/>). The legacy named properties (<c>storage.foo</c>, <c>delete storage.foo</c>,
/// enumeration) come from <see cref="SupportedPropertyNames"/>, <see cref="GetItem"/>, <see cref="SetItem"/> and <see cref="RemoveItem"/>.
/// </remarks>
public partial class Storage
{
    private readonly WebStorageArea? _area;
    private readonly string _documentUrl = "";
    private IDisposable? _subscription;

    internal Storage(WebStorageArea area, string documentUrl, IEventLoop loop, Action<StorageChange, Storage>? onRemoteChange)
        : this()
    {
        _area = area;
        _documentUrl = documentUrl;
        if (onRemoteChange is not null)
        {
            _subscription = area.Subscribe(this, loop, c => onRemoteChange(c, this));
        }
    }

    internal WebStorageArea Area => _area ?? throw new InvalidOperationException("This Storage object was not created by a document.");

    /// <summary>Stops delivering remote changes; call when the document goes away.</summary>
    internal void Detach()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    /// <summary>The names of the stored keys, in order (HTML "supported property names").</summary>
    public override System.Collections.Generic.IReadOnlyList<string> SupportedPropertyNames => Area.Keys();

    /// <summary><c>Storage.length</c>.</summary>
    public virtual partial uint Length => (uint)Area.Count;

    /// <summary><c>Storage.key(index)</c>: the nth key, or null.</summary>
    public virtual partial string? Key(uint index) => index > int.MaxValue ? null : Area.KeyAt((int)index);

    /// <summary><c>Storage.getItem(key)</c>: the value, or null when missing.</summary>
    public virtual partial string? GetItem(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Area.Get(key);
    }

    /// <summary><c>Storage.setItem(key, value)</c>. Throws <c>QuotaExceededError</c> when the value cannot be stored.</summary>
    public virtual partial void SetItem(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        Area.Set(key, value, _documentUrl, this);
    }

    /// <summary><c>Storage.removeItem(key)</c>.</summary>
    public virtual partial void RemoveItem(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        Area.Remove(key, _documentUrl, this);
    }

    /// <summary><c>Storage.clear()</c>.</summary>
    public virtual partial void Clear() => Area.Clear(_documentUrl, this);
}
