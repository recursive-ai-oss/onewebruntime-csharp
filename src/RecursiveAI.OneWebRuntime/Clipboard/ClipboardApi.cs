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
        return type is "text/plain" or "text/html" or "image/png" or "image/svg+xml" || type.StartsWith("web ", StringComparison.Ordinal) && type.Length > 4;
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
        if (Scripting.Dom!.Activation.HasTransient)
        {
            return;
        }

        PermissionState state = await Scripting.Host.Permissions.QueryAsync("clipboard-write", Scripting.OriginString, CancellationToken.None).ConfigureAwait(true);
        if (state != PermissionState.Granted)
        {
            throw new DomException("Write permission denied.", "NotAllowedError");
        }
    }

    /// <summary>Implements <c>read()</c>: the items on the clipboard, each with its representations as blobs.</summary>
    /// <exception cref="DomException"><c>NotAllowedError</c> when reading is not permitted or there is no clipboard.</exception>
    public virtual partial async Task<IReadOnlyList<ClipboardItem>> Read(ClipboardUnsanitizedFormats? formats)
    {
        IClipboardHost clipboard = HostClipboard;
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

                Blob blob = ClipboardItem.ToBlob(await kv.Value.ConfigureAwait(true), kv.Key);
                if (blob.Type != kv.Key && !kv.Key.StartsWith("web ", StringComparison.Ordinal))
                {
                    throw new DomException("Type " + kv.Key + " does not match the blob's type: " + blob.Type + ".", "NotAllowedError");
                }

                representations.Add(new ClipboardRepresentation(kv.Key, blob.Bytes_.ToArray()));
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
}
