using RecursiveAI.OneWebRuntime.Storage;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary><c>Navigator</c> (HTML §8.9.1): this part holds <c>storage</c> (Storage Standard §7); other members are implemented where their areas are.</summary>
public partial class Navigator
{
    private readonly DocumentStorage? _storage;

    internal Navigator(DocumentStorage storage)
        : this()
    {
        _storage = storage;
    }

    /// <summary><c>navigator.storage</c>: persistence and quota of the origin's storage.</summary>
    public virtual partial StorageManager Storage => (_storage ?? throw new System.InvalidOperationException("This Navigator has no document.")).Manager;
}
