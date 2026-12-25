using System;
using System.Collections.Generic;
using System.Linq;

using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Clipboard;

/// <summary>
/// Behaviour of <c>ClipboardItem</c> (Clipboard API §7.1.2): the representations of one thing, each one a string or a blob, possibly still being made.
/// </summary>
public partial class ClipboardItem
{
    private readonly List<KeyValuePair<string, Task<Union<string, Blob>>>> _items = [];
    private PresentationStyle _style;

    /// <summary>An item over representations that exist already (what the host's clipboard holds).</summary>
    internal ClipboardItem(IEnumerable<KeyValuePair<string, Blob>> blobs)
        : this()
    {
        foreach (KeyValuePair<string, Blob> b in blobs)
        {
            _items.Add(new(b.Key, Task.FromResult(new Union<string, Blob>(b.Value))));
        }
    }

    private partial void Construct(IReadOnlyDictionary<string, Task<Union<string, Blob>>> items, ClipboardItemOptions? options)
    {
        ArgumentNullException.ThrowIfNull(items);
        // Clipboard API §7.1.2 constructor, step 1: an item with no representation is a TypeError.
        if (items.Count == 0)
        {
            throw WebErrors.TypeError("Failed to construct 'ClipboardItem': at least one type is required.");
        }

        foreach (KeyValuePair<string, Task<Union<string, Blob>>> kv in items)
        {
            // A type is a MIME type essence, optionally behind the "web " prefix of a custom format.
            string essence = kv.Key.StartsWith("web ", StringComparison.Ordinal) ? kv.Key[4..] : kv.Key;
            if (!IsMimeEssence(essence))
            {
                throw WebErrors.TypeError("Failed to construct 'ClipboardItem': type " + kv.Key + " is not a valid MIME type.");
            }

            _items.Add(new(kv.Key, kv.Value));
        }

        _style = options?.PresentationStyle ?? PresentationStyle.Unspecified;
    }

    /// <summary>Implements <c>presentationStyle</c>.</summary>
    public virtual partial PresentationStyle PresentationStyle => _style;

    /// <summary>Implements <c>types</c>: the representation types, in the order they were given.</summary>
    public virtual partial IReadOnlyList<string> Types => _items.Select(i => i.Key).ToList();

    /// <summary>Implements <c>getType()</c>: the representation as a blob of that type; a string becomes a blob.</summary>
    /// <exception cref="DomException"><c>NotFoundError</c> when the item has no representation of the type.</exception>
#pragma warning disable CA1707 // The generator names IDL getType() GetType_ because GetType is taken by object; the underscore is its rule.
    public virtual partial async Task<Blob> GetType_(string type)
#pragma warning restore CA1707
    {
        ArgumentNullException.ThrowIfNull(type);
        foreach (KeyValuePair<string, Task<Union<string, Blob>>> kv in _items)
        {
            if (kv.Key == type)
            {
                return ToBlob(await kv.Value.ConfigureAwait(true), type);
            }
        }

        throw new DomException("The type '" + type + "' was not found", "NotFoundError");
    }

    /// <summary>Implements the static <c>supports()</c>: the types the clipboard carries without a prefix, and <c>web </c> custom formats.</summary>
    public static partial bool Supports(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type is "text/plain" or "text/html" or "image/png" or "image/svg+xml" || type.StartsWith("web ", StringComparison.Ordinal) && IsMimeEssence(type[4..]);
    }

    // A MIME type essence: a token, a slash and a token (RFC 9110 token characters), with no parameters.
    private static bool IsMimeEssence(string text)
    {
        int slash = text.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && slash < text.Length - 1 && IsToken(text.AsSpan(0, slash)) && IsToken(text.AsSpan(slash + 1));
    }

    private static bool IsToken(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return text.Length > 0;
    }

    internal IReadOnlyList<KeyValuePair<string, Task<Union<string, Blob>>>> Representations => _items;

    internal static Blob ToBlob(Union<string, Blob> value, string type)
    {
        if (value.Value is Blob blob)
        {
            return blob;
        }

        byte[] bytes = System.Text.Encoding.UTF8.GetBytes((string)value.Value!);
        return new Blob(new BlobBytes(bytes, 0, bytes.Length), type);
    }
}

/// <summary>
/// Behaviour of <c>Clipboard</c> (Clipboard API §7.1.1), <c>navigator.clipboard</c>: reads and writes the host's clipboard after the permission and user
/// activation checks the specification asks for.
/// </summary>
/// <remarks>Threading: event-loop thread of the document; the tasks continue on it.</remarks>
public partial class Clipboard
{
    private readonly ScriptingContext? _context;

    internal Clipboard(ScriptingContext context)
        : this()
    {
        _context = context;
    }

    private ScriptingContext Scripting => _context ?? throw new InvalidOperationException("This Clipboard has no document.");

    private IClipboardHost HostClipboard =>
        Scripting.Host.Clipboard ?? throw new DomException("The clipboard is not available.", "NotAllowedError");

    // Clipboard API §7.1.1 read steps: "clipboard-read" must be granted; the host decides, prompting when it has not been asked.
    private async Task RequireReadAsync()
    {
        IPermissionPrompt prompt = Scripting.Host.Permissions;
        string origin = Scripting.OriginString;
        PermissionState state = await prompt.QueryAsync("clipboard-read", origin, CancellationToken.None).ConfigureAwait(true);
        if (state == PermissionState.Prompt)
        {
            state = await prompt.RequestAsync("clipboard-read", origin, CancellationToken.None).ConfigureAwait(true);
        }

        if (state != PermissionState.Granted)
        {
            throw new DomException("Read permission denied.", "NotAllowedError");
        }
    }

    // Clipboard API §7.1.1 write steps: "clipboard-write" is granted, or the document has transient activation (HTML §6.4.3).
    private async Task RequireWriteAsync()
    {
        PermissionState state = await Scripting.Host.Permissions.QueryAsync("clipboard-write", Scripting.OriginString, CancellationToken.None).ConfigureAwait(true);
        if (state == PermissionState.Granted || state == PermissionState.Prompt && Scripting.Dom!.Activation.HasTransient)
        {
            return;
        }

        throw new DomException("Write permission denied.", "NotAllowedError");
    }

    /// <summary>Implements <c>read()</c>: the items on the clipboard, each with its representations as blobs.</summary>
    /// <exception cref="DomException"><c>NotAllowedError</c> when reading is not permitted or there is no clipboard.</exception>
    public virtual partial async Task<IReadOnlyList<ClipboardItem>> Read(ClipboardUnsanitizedFormats? formats)
    {
        IClipboardHost clipboard = HostClipboard;
        // Clipboard API §7.1.1 read(): only text/html may be requested unsanitized.
        if (formats?.Unsanitized is { } unsanitized && unsanitized.Any(f => f != "text/html"))
        {
            throw new DomException("Unsanitized read of a format other than text/html is not allowed.", "NotAllowedError");
        }

        await RequireReadAsync().ConfigureAwait(true);
        IReadOnlyList<ClipboardEntry> entries = await clipboard.ReadAsync(CancellationToken.None).ConfigureAwait(true);
        var items = new List<ClipboardItem>();
        foreach (ClipboardEntry entry in entries)
        {
            items.Add(new ClipboardItem(entry.Representations.Select(r => new KeyValuePair<string, Blob>(
                r.MimeType, new Blob(new BlobBytes(r.Data.ToArray(), 0, r.Data.Length), r.MimeType)))));
        }

        return items;
    }

    /// <summary>Implements <c>readText()</c>: the first <c>text/plain</c> representation, or the empty string.</summary>
    /// <exception cref="DomException"><c>NotAllowedError</c> when reading is not permitted or there is no clipboard.</exception>
    public virtual partial async Task<string> ReadText()
    {
        IClipboardHost clipboard = HostClipboard;
        await RequireReadAsync().ConfigureAwait(true);
        IReadOnlyList<ClipboardEntry> entries = await clipboard.ReadAsync(CancellationToken.None).ConfigureAwait(true);
        foreach (ClipboardEntry entry in entries)
        {
            foreach (ClipboardRepresentation r in entry.Representations)
            {
                if (r.MimeType == "text/plain")
                {
                    return Encodings.Decode(r.Data.Span);
                }
            }
        }

        return string.Empty;
    }

    /// <summary>Implements <c>write()</c>: replaces the clipboard with the items; every representation must be a supported type with a matching blob.</summary>
    /// <exception cref="DomException"><c>NotAllowedError</c> for an unsupported type, a blob of another type, no permission or no clipboard.</exception>
    public virtual partial async Task Write(IReadOnlyList<ClipboardItem> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        IClipboardHost clipboard = HostClipboard;
        await RequireWriteAsync().ConfigureAwait(true);
        // One item at a time, as browsers write: a second item is refused.
        if (data.Count > 1)
        {
            throw new DomException("Writing more than one ClipboardItem is not supported.", "NotAllowedError");
        }

        var entries = new List<ClipboardEntry>();
        foreach (ClipboardItem item in data)
        {
            var representations = new List<ClipboardRepresentation>();
            foreach (KeyValuePair<string, Task<Union<string, Blob>>> kv in item.Representations)
            {
                if (!ClipboardItem.Supports(kv.Key))
                {
                    throw new DomException("Type " + kv.Key + " not supported on write.", "NotAllowedError");
                }

                Union<string, Blob> value = await kv.Value.ConfigureAwait(true);
                string essence = kv.Key.StartsWith("web ", StringComparison.Ordinal) ? kv.Key[4..] : kv.Key;
                if (value.Value is string && essence.StartsWith("image/", StringComparison.Ordinal))
                {
                    throw new DomException("Type " + kv.Key + " needs a blob.", "NotAllowedError");
                }

                Blob blob = ClipboardItem.ToBlob(value, essence);
                if (blob.Type != essence)
                {
                    throw new DomException("Type " + kv.Key + " does not match the blob's type: " + blob.Type + ".", "NotAllowedError");
                }

                // An image/png whose bytes are not a PNG is malformed data (Clipboard API §7.1.1 write, "DataError").
                if (essence == "image/png" && !IsPng(blob.Bytes_.Span))
                {
                    throw new DomException("The data is not a PNG image.", "DataError");
                }

                representations.Add(new ClipboardRepresentation(kv.Key, blob.Bytes_.ToArray()));
            }

            if (representations.Count(r => r.MimeType.StartsWith("web ", StringComparison.Ordinal)) > 100)
            {
                throw new DomException("More than 100 custom formats.", "NotAllowedError");
            }

            entries.Add(new ClipboardEntry(representations));
        }

        await clipboard.WriteAsync(entries, CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>Implements <c>writeText()</c>: replaces the clipboard with the text as <c>text/plain</c>.</summary>
    /// <exception cref="DomException"><c>NotAllowedError</c> when writing is not permitted or there is no clipboard.</exception>
    public virtual partial async Task WriteText(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        IClipboardHost clipboard = HostClipboard;
        await RequireWriteAsync().ConfigureAwait(true);
        await clipboard.WriteAsync([TextEntry(data)], CancellationToken.None).ConfigureAwait(true);
    }

    private static bool IsPng(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

    internal static ClipboardEntry TextEntry(string text) => new([new ClipboardRepresentation("text/plain", System.Text.Encoding.UTF8.GetBytes(text))]);
}

internal static class Encodings
{
    internal static string Decode(ReadOnlySpan<byte> utf8) => RecursiveAI.OneWebRuntime.Encoding.WebEncoding.Utf8Decode(utf8);
}

public partial class ClipboardEvent
{
    private DataTransfer? _clipboardData;

    private partial void Construct(string type, ClipboardEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new H.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _clipboardData = eventInitDict?.ClipboardData;
    }

    /// <summary>Implements <c>clipboardData</c> (Clipboard API §7.2): the data a copy or cut writes, or a paste reads.</summary>
    public virtual partial DataTransfer? ClipboardData => _clipboardData;

    /// <summary>The renderer's event this one stands for, null for an event of script or of the platform.</summary>
    internal object? EngineEvent { get; private set; }

    /// <summary>
    /// Makes the platform object of a renderer's <c>copy</c>, <c>cut</c> or <c>paste</c> as it is first heard: on <c>paste</c> the data can
    /// be read, on <c>copy</c> and <c>cut</c> what script writes goes to the renderer's data. When the dispatch is over the data is empty and
    /// read-only.
    /// </summary>
    internal static void StandFor(H.DomEvent inner, object engineEvent, Events.IEngineClipboardData data, DomHost host)
    {
        var store = new DragDataStore { EffectAllowed = "none" };
        var transfer = new DataTransfer(host.Scripting, store);
        bool paste = inner.Type == "paste";
        foreach ((string type, string text) in data.Read())
        {
            store.Items.Add(new DataItem { IsFile = false, Type = type, Text = text });
        }

        store.Mode = paste ? DataStoreMode.ReadOnly : DataStoreMode.ReadWrite;
        store.Over = () => inner.EventPhase == 0;
        if (!paste)
        {
            // At each change: the renderer reads its data as soon as the dispatch ends.
            store.Changed = () => data.Write(store.Items.Where(i => !i.IsFile).Select(i => (i.Type, i.Text)));
        }

        var snapshot = new H.DomEvent(inner.Type, inner.Bubbles, inner.Cancelable, inner.Composed) { IsTrusted = true };
        var made = new ClipboardEvent(inner.Type, new ClipboardEventInit { ClipboardData = transfer }) { EngineEvent = engineEvent };
        made.Inner = inner;
        snapshot.TimeStamp = inner.TimeStamp;
        made.Snapshot = snapshot;
        made.BindHost(host);
        inner.HostData = made;
    }

    /// <summary>
    /// The renderer raises its event object again: the object made for the last dispatch keeps nothing, and the renderer's is given back.
    /// </summary>
    internal object EndStanding()
    {
        DragDataStore store = _clipboardData!.Store;
        store.Changed = null;
        store.Over = null;
        store.Mode = DataStoreMode.Disabled;
        return EngineEvent!;
    }
}
