using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Hosting;
using File = RecursiveAI.OneWebRuntime.Files.File;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The modes of a drag data store (HTML §6.11.2): what a <c>DataTransfer</c> may read and change at this moment.</summary>
internal enum DataStoreMode
{
    /// <summary>No store: the object outlived its event, so it reads as empty and refuses changes.</summary>
    Disabled,

    /// <summary>Items may be read and changed (<c>dragstart</c>, <c>copy</c>, <c>cut</c>, and a constructed <c>DataTransfer</c>).</summary>
    ReadWrite,

    /// <summary>Items may be read but not changed (<c>drop</c>, <c>paste</c>).</summary>
    ReadOnly,

    /// <summary>Items may not be read; only their kinds and types are known (the other drag events).</summary>
    Protected,
}

/// <summary>One item of the drag data store: a string of one type, or a file (HTML §6.11.2 "drag data store item").</summary>
internal sealed class DataItem
{
    public required bool IsFile { get; init; }

    /// <summary>The lower-case type of a string item, or the file's type.</summary>
    public required string Type { get; init; }

    public string Text { get; init; } = string.Empty;

    public File? FileData { get; init; }
}

/// <summary>
/// The drag data store (HTML §6.11.2) behind <see cref="DataTransfer"/>: the item list, the allowed and chosen effects and the mode. One store
/// serves a whole drag operation, or the clipboard data of one clipboard event; its mode changes from event to event.
/// </summary>
internal sealed class DragDataStore
{
    public List<DataItem> Items { get; } = [];

    private DataStoreMode _mode = DataStoreMode.ReadWrite;

    public DataStoreMode Mode
    {
        // Over says that the event the store belongs to has ended, where nothing else tells.
        get => Over?.Invoke() == true ? DataStoreMode.Disabled : _mode;
        set => _mode = value;
    }

    public Func<bool>? Over { get; set; }

    /// <summary>Called after script changed the items, for a store that stands for another one.</summary>
    public Action? Changed { get; set; }

    public string EffectAllowed { get; set; } = "none";

    public string DropEffect { get; set; } = "none";

    public Element? DragImage { get; set; }

    /// <summary>HTML: the types of the items, in order, with "Files" last when there is a file (<c>DataTransfer.types</c>).</summary>
    public IReadOnlyList<string> Types()
    {
        var types = new List<string>();
        foreach (DataItem item in Items)
        {
            if (!item.IsFile)
            {
                types.Add(item.Type);
            }
        }

        if (Items.Any(i => i.IsFile))
        {
            types.Add("Files");
        }

        return types;
    }

    /// <summary>Maps the legacy format names <c>text</c> and <c>url</c> to their types and lower-cases the rest (HTML "getData" step 1).</summary>
    public static string NormalizeFormat(string format)
    {
        string f = format.ToLowerInvariant();
        return f switch
        {
            "text" => "text/plain",
            "url" => "text/uri-list",
            _ => f,
        };
    }
}

/// <summary>
/// Behaviour of <c>DataTransfer</c> (HTML §6.11.2). A <see cref="DataTransfer"/> made by script has its own read/write store; the one a drag or a
/// clipboard event carries shares the platform's store, and after the event it is disabled.
/// </summary>
public partial class DataTransfer
{
    private readonly DragDataStore _store = new();
    private DataTransferItemList? _items;
    private ScriptingContext? _context;

    internal DataTransfer(ScriptingContext? context, DragDataStore store)
        : this()
    {
        _context = context;
        _store = store;
    }

    /// <summary>The store this object reads and changes.</summary>
    internal DragDataStore Store => _store;

    internal ScriptingContext? Context => _context;

    private partial void Construct()
    {
        // HTML "DataTransfer() constructor": an empty read/write store; both effects "none".
        _store.Mode = DataStoreMode.ReadWrite;
        _context = ScriptingContext.Current;
    }

    private bool Readable => _store.Mode is DataStoreMode.ReadWrite or DataStoreMode.ReadOnly;

    /// <summary>Implements <c>dropEffect</c>.</summary>
    public virtual partial string DropEffect
    {
        get => _store.DropEffect;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            // HTML: only the four keywords are accepted; anything else is ignored.
            if (value is "none" or "copy" or "link" or "move")
            {
                _store.DropEffect = value;
            }
        }
    }

    /// <summary>Implements <c>effectAllowed</c>.</summary>
    public virtual partial string EffectAllowed
    {
        get => _store.EffectAllowed;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            // HTML: setting is ignored unless the store is in read/write mode and the value is one of the keywords.
            if (_store.Mode == DataStoreMode.ReadWrite && value is "none" or "copy" or "copyLink" or "copyMove" or "link" or "linkMove" or "move" or "all" or "uninitialized")
            {
                _store.EffectAllowed = value;
            }
        }
    }

    /// <summary>Implements <c>items</c>: one list object for the life of the <c>DataTransfer</c>.</summary>
    public virtual partial DataTransferItemList Items => _items ??= new DataTransferItemList(this);

    /// <summary>Implements <c>types</c>: empty when the store is disabled.</summary>
    public virtual partial IReadOnlyList<string> Types => _store.Mode == DataStoreMode.Disabled ? [] : _store.Types();

    /// <summary>Implements <c>files</c>: the file items, none in protected or disabled mode.</summary>
    public virtual partial FileList Files => new(Readable ? _store.Items.Where(i => i.IsFile).Select(i => i.FileData!) : []);

    /// <summary>Implements <c>setDragImage()</c>: remembers the image for a host that draws one.</summary>
    public virtual partial void SetDragImage(Element image, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_store.Mode == DataStoreMode.ReadWrite)
        {
            _store.DragImage = image;
        }
    }

    /// <summary>Implements <c>getData()</c> (HTML §6.11.2): the first string item of the type, "" when there is none or the store is protected.</summary>
    public virtual partial string GetData(string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (!Readable)
        {
            return string.Empty;
        }

        string type = DragDataStore.NormalizeFormat(format);
        DataItem? item = _store.Items.FirstOrDefault(i => !i.IsFile && i.Type == type);
        if (item is null)
        {
            return string.Empty;
        }

        if (type == "text/uri-list")
        {
            // HTML: for a URL list, the first line that is not a comment.
            foreach (string line in item.Text.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.Length > 0 && trimmed[0] != '#')
                {
                    return trimmed;
                }
            }

            return string.Empty;
        }

        return item.Text;
    }

    /// <summary>Implements <c>setData()</c>: replaces the string item of the type; ignored unless the store is read/write.</summary>
    public virtual partial void SetData(string format, string data)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(data);
        if (_store.Mode != DataStoreMode.ReadWrite)
        {
            return;
        }

        string type = DragDataStore.NormalizeFormat(format);
        int at = _store.Items.FindIndex(i => !i.IsFile && i.Type == type);
        var item = new DataItem { IsFile = false, Type = type, Text = data };
        if (at >= 0)
        {
            _store.Items.RemoveAt(at);
            _store.Items.Insert(at, item);
        }
        else
        {
            _store.Items.Add(item);
        }

        _store.Changed?.Invoke();
    }

    /// <summary>Implements <c>clearData()</c>: removes the string items of the format (or all of them); files stay.</summary>
    public virtual partial void ClearData(string? format)
    {
        if (_store.Mode != DataStoreMode.ReadWrite)
        {
            return;
        }

        if (format is null)
        {
            _store.Items.RemoveAll(i => !i.IsFile);
            _store.Changed?.Invoke();
            return;
        }

        string type = DragDataStore.NormalizeFormat(format);
        _store.Items.RemoveAll(i => !i.IsFile && i.Type == type);
        _store.Changed?.Invoke();
    }
}

/// <summary>Behaviour of <c>DataTransferItemList</c> (HTML §6.11.2): a live view of the store's items.</summary>
public partial class DataTransferItemList
{
    private readonly DataTransfer? _owner;
    private readonly List<(DataItem Item, DataTransferItem Wrapper)> _wrappers = [];

    internal DataTransferItemList(DataTransfer owner)
        : this()
    {
        _owner = owner;
    }

    private DragDataStore Store => _owner?.Store ?? throw new InvalidOperationException("This list has no DataTransfer.");

    private DataTransferItem WrapperOf(DataItem item)
    {
        foreach ((DataItem key, DataTransferItem wrapper) in _wrappers)
        {
            if (ReferenceEquals(key, item))
            {
                return wrapper;
            }
        }

        var made = new DataTransferItem(_owner!, item);
        _wrappers.Add((item, made));
        return made;
    }

    /// <summary>Implements <c>length</c>: 0 when the store is disabled.</summary>
    public virtual partial uint Length => Store.Mode == DataStoreMode.Disabled ? 0 : (uint)Store.Items.Count;

    /// <summary>Implements the indexed getter: the item at the index, or null past the end.</summary>
    public virtual partial DataTransferItem this[uint index] =>
        Store.Mode != DataStoreMode.Disabled && index < Store.Items.Count ? WrapperOf(Store.Items[(int)index]) : null!;

    /// <summary>Implements <c>add(data, type)</c>: a string item; null unless the store is read/write.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> when a string item of that type is already there.</exception>
    public virtual partial DataTransferItem? Add(string data, string type)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(type);
        if (Store.Mode != DataStoreMode.ReadWrite)
        {
            return null;
        }

        string lower = type.ToLowerInvariant();
        if (Store.Items.Any(i => !i.IsFile && i.Type == lower))
        {
            throw new DomException("An item of type " + lower + " already exists.", "NotSupportedError");
        }

        var item = new DataItem { IsFile = false, Type = lower, Text = data };
        Store.Items.Add(item);
        Store.Changed?.Invoke();
        return WrapperOf(item);
    }

    /// <summary>Implements <c>add(file)</c>: a file item; null unless the store is read/write.</summary>
    public virtual partial DataTransferItem? Add(File data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (Store.Mode != DataStoreMode.ReadWrite)
        {
            return null;
        }

        var item = new DataItem { IsFile = true, Type = data.Type.ToLowerInvariant(), FileData = data };
        Store.Items.Add(item);
        Store.Changed?.Invoke();
        return WrapperOf(item);
    }

    /// <summary>Implements <c>remove(index)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the store is not read/write.</exception>
    public virtual partial void Remove(uint index)
    {
        if (Store.Mode != DataStoreMode.ReadWrite)
        {
            throw new DomException("The data transfer is not in read/write mode.", "InvalidStateError");
        }

        if (index < Store.Items.Count)
        {
            DataItem gone = Store.Items[(int)index];
            Store.Items.RemoveAt((int)index);
            _wrappers.RemoveAll(w => ReferenceEquals(w.Item, gone));
            Store.Changed?.Invoke();
        }
    }

    /// <summary>Implements <c>clear()</c>: removes every item; ignored unless the store is read/write.</summary>
    public virtual partial void Clear()
    {
        if (Store.Mode == DataStoreMode.ReadWrite)
        {
            Store.Items.Clear();
            _wrappers.Clear();
            Store.Changed?.Invoke();
        }
    }
}

/// <summary>Behaviour of <c>DataTransferItem</c> (HTML §6.11.2).</summary>
public partial class DataTransferItem
{
    private readonly DataTransfer? _owner;
    private readonly DataItem? _item;

    internal DataTransferItem(DataTransfer owner, DataItem item)
        : this()
    {
        _owner = owner;
        _item = item;
    }

    private bool Live => _owner is not null && _owner.Store.Mode != DataStoreMode.Disabled && _owner.Store.Items.Contains(_item!);

    /// <summary>Implements <c>kind</c>: <c>string</c> or <c>file</c>; empty when the item left the list.</summary>
    public virtual partial string Kind => !Live ? string.Empty : _item!.IsFile ? "file" : "string";

    /// <summary>Implements <c>type</c>: the lower-case type; empty when the item left the list.</summary>
    public virtual partial string Type => Live ? _item!.Type : string.Empty;

    /// <summary>Implements <c>getAsString()</c>: calls back with the text in a later task; nothing in protected mode or for a file.</summary>
    public virtual partial void GetAsString(FunctionStringCallback? callback)
    {
        if (callback is null || !Live || _item!.IsFile || _owner!.Store.Mode == DataStoreMode.Protected)
        {
            return;
        }

        string text = _item.Text;
        if (_owner.Context is { } context)
        {
            context.Loop.QueueTask(TaskSource.Miscellaneous, () => callback(text));
        }
        else
        {
            callback(text);
        }
    }

    /// <summary>Implements <c>getAsFile()</c>: the file of a file item; null for a string, in protected mode, or when the item left the list.</summary>
    public virtual partial File? GetAsFile() => Live && _item!.IsFile && _owner!.Store.Mode != DataStoreMode.Protected ? _item.FileData : null;
}
