using RecursiveAI.OneWebRuntime.IndexedDb;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The storage members of <c>Window</c>: <c>localStorage</c>, <c>sessionStorage</c>, <c>indexedDB</c> and <c>navigator</c> (HTML §12.2, IndexedDB §4.3).</summary>
public partial class Window
{
    private Navigator? _navigator;

    /// <summary><c>window.localStorage</c>: the origin's persistent string map; the same object on every read.</summary>
    /// <exception cref="Dom.DomException"><c>SecurityError</c> for an opaque origin or when the host provides no storage.</exception>
    public virtual partial Storage LocalStorage => Scripting.DocumentStorage.Local;

    /// <summary><c>window.sessionStorage</c>: a string map that lasts as long as this script environment.</summary>
    /// <exception cref="Dom.DomException"><c>SecurityError</c> for an opaque origin or when the host provides no storage.</exception>
    public virtual partial Storage SessionStorage => Scripting.DocumentStorage.Session;

    /// <summary><c>window.caches</c>: the origin's named request and response stores (Service Workers, the <c>caches</c> attribute).</summary>
    public virtual partial Workers.CacheStorage Caches => Scripting.DocumentStorage.Caches;

    /// <summary><c>window.indexedDB</c>: the factory of the origin's databases.</summary>
    /// <exception cref="Dom.DomException"><c>SecurityError</c> for an opaque origin or when the host provides no storage.</exception>
    public virtual partial IDBFactory IndexedDB => Scripting.DocumentStorage.IndexedDb;

    /// <summary><c>window.navigator</c>.</summary>
    public virtual partial Navigator Navigator => _navigator ??= new Navigator(Scripting);

    internal override RecursiveAI.OneHtml.Events.ListenerToken AddCore(string type, RecursiveAI.OneHtml.Events.EventCallback callback, RecursiveAI.OneHtml.Events.ListenerOptions options, object key)
    {
        HearStorage(type);
        return base.AddCore(type, callback, options, key);
    }

    internal override void SetHandlerCore(string type, RecursiveAI.OneHtml.Events.EventCallback? handler)
    {
        HearStorage(type);
        base.SetHandlerCore(type, handler);
    }

    // A storage event reaches every document of the origin (HTML §12.2.1). An area is only watched once opened, so a
    // document that listens opens localStorage, whether or not it ever reads it.
    private void HearStorage(string type)
    {
        if (type != "storage" || _scripting is null)
        {
            return;
        }

        try
        {
            _ = Scripting.DocumentStorage.Local;
            // Session storage is heard between a tab and its frames. A window a script opened is left alone: the host keeps a session
            // area for as long as it lives, and pop-ups that only listen must not each leave one behind.
            if (Scripting.Navigable?.Top.IsOpenedByScript != true)
            {
                _ = Scripting.DocumentStorage.Session;
            }
        }
        catch (Dom.DomException)
        {
            // An opaque origin, or a host without storage: there is nothing to hear.
        }
    }
}
