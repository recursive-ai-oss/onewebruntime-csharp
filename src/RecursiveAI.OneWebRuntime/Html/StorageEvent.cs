using System;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary><c>StorageEvent</c> (HTML §12.2.4): fired at the window of every other document that shares a <c>Storage</c> area when it changes.</summary>
public partial class StorageEvent
{
    private string? _key;
    private string? _oldValue;
    private string? _newValue;
    private string _url = "";
    private Storage? _storageArea;

    internal static StorageEvent Create(string? key, string? oldValue, string? newValue, string url, Storage area)
    {
        var e = new StorageEvent { _key = key, _oldValue = oldValue, _newValue = newValue, _url = url, _storageArea = area };
        e.Inner = new DomEvent("storage", false, false, false);
        e.Inner.HostData = e;
        return e;
    }

    private partial void Construct(string type, StorageEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _key = eventInitDict?.Key;
        _oldValue = eventInitDict?.OldValue;
        _newValue = eventInitDict?.NewValue;
        _url = eventInitDict?.Url ?? "";
        _storageArea = eventInitDict?.StorageArea;
    }

    /// <summary>The changed key; null when the area was cleared.</summary>
    public virtual partial string? Key => _key;

    /// <summary>The value before the change; null for a new key or a clear.</summary>
    public virtual partial string? OldValue => _oldValue;

    /// <summary>The value after the change; null for a removal or a clear.</summary>
    public virtual partial string? NewValue => _newValue;

    /// <summary>The URL of the document that made the change.</summary>
    public virtual partial string Url => _url;

    /// <summary>The <c>Storage</c> object of the receiving document that changed.</summary>
    public virtual partial Storage? StorageArea => _storageArea;

    /// <summary>Initializes the event again (legacy, HTML §12.2.4); does nothing while it is being dispatched.</summary>
    public virtual partial void InitStorageEvent(string type, bool bubbles, bool cancelable, string? key, string? oldValue, string? newValue, string url, Storage? storageArea)
    {
        if (Inner.IsDispatching)
        {
            return;
        }
        InitEvent(type, bubbles, cancelable);
        _key = key;
        _oldValue = oldValue;
        _newValue = newValue;
        _url = url;
        _storageArea = storageArea;
    }
}
