using RecursiveAI.OneWebRuntime.IndexedDb;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The storage members of <c>Window</c>: <c>localStorage</c>, <c>sessionStorage</c>, <c>indexedDB</c> and <c>navigator</c> (HTML §12.2, IndexedDB §4.3).</summary>
public partial class Window
{
    private Navigator? _navigator;

    /// <summary><c>window.localStorage</c>: the origin's persistent string map; the same object on every read.</summary>
    /// <exception cref="Dom.WebDomException"><c>SecurityError</c> for an opaque origin or when the host provides no storage.</exception>
    public virtual partial Storage LocalStorage => Scripting.DocumentStorage.Local;

    /// <summary><c>window.sessionStorage</c>: a string map that lasts as long as this script environment.</summary>
    /// <exception cref="Dom.WebDomException"><c>SecurityError</c> for an opaque origin or when the host provides no storage.</exception>
    public virtual partial Storage SessionStorage => Scripting.DocumentStorage.Session;

    /// <summary><c>window.indexedDB</c>: the factory of the origin's databases.</summary>
    /// <exception cref="Dom.WebDomException"><c>SecurityError</c> for an opaque origin or when the host provides no storage.</exception>
    public virtual partial IDBFactory IndexedDB => Scripting.DocumentStorage.IndexedDb;

    /// <summary><c>window.navigator</c>.</summary>
    public virtual partial Navigator Navigator => _navigator ??= new Navigator(Scripting.DocumentStorage);
}
