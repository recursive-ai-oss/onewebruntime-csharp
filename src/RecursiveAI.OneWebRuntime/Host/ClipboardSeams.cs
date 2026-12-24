using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>One representation of a clipboard item: a MIME type and its bytes (Clipboard API "representation"; <c>text/plain</c> is UTF-8).</summary>
/// <param name="MimeType">The MIME type, lower case: <c>text/plain</c>, <c>text/html</c>, <c>image/png</c>, or a <c>web </c> custom format.</param>
/// <param name="Data">The bytes. A host must not change them after handing them over.</param>
public sealed record ClipboardRepresentation(string MimeType, ReadOnlyMemory<byte> Data);

/// <summary>One clipboard item: the representations of one thing that was copied (Clipboard API "clipboard item").</summary>
/// <param name="Representations">The representations, in the order they were written.</param>
public sealed record ClipboardEntry(IReadOnlyList<ClipboardRepresentation> Representations);

/// <summary>
/// The system clipboard as the host offers it to a page (Clipboard API §6, "system clipboard"). A page never reaches the real clipboard
/// except through this seam, and only after the permission and user-activation checks of the API have passed; <see cref="WebHost.Clipboard"/>
/// is null by default, so a page of a host that supplies none is told the clipboard is not available.
/// </summary>
/// <remarks>Called on the event-loop thread of the page; implementations may complete asynchronously.</remarks>
public interface IClipboardHost
{
    /// <summary>Reads what is on the clipboard now; an empty list when it is empty.</summary>
    /// <param name="cancellationToken">Cancelled when the page goes away.</param>
    ValueTask<IReadOnlyList<ClipboardEntry>> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Replaces the clipboard's contents.</summary>
    /// <param name="entries">The items to put on it.</param>
    /// <param name="cancellationToken">Cancelled when the page goes away.</param>
    ValueTask WriteAsync(IReadOnlyList<ClipboardEntry> entries, CancellationToken cancellationToken);
}

/// <summary>A clipboard that lives in memory: what a test or a headless host uses. Thread-safe.</summary>
public sealed class InMemoryClipboard : IClipboardHost
{
    private readonly object _gate = new();
    private IReadOnlyList<ClipboardEntry> _entries = [];

    /// <summary>What is on the clipboard now.</summary>
    public IReadOnlyList<ClipboardEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries;
            }
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_gate)
            {
                _entries = value;
            }
        }
    }

    /// <summary>The first <c>text/plain</c> representation as text, or null when there is none.</summary>
    public string? Text
    {
        get
        {
            foreach (ClipboardEntry entry in Entries)
            {
                foreach (ClipboardRepresentation r in entry.Representations)
                {
                    if (r.MimeType == "text/plain")
                    {
                        return System.Text.Encoding.UTF8.GetString(r.Data.Span);
                    }
                }
            }

            return null;
        }
        set => Entries = value is null ? [] : [new ClipboardEntry([new ClipboardRepresentation("text/plain", System.Text.Encoding.UTF8.GetBytes(value))])];
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ClipboardEntry>> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Entries);

    /// <inheritdoc />
    public ValueTask WriteAsync(IReadOnlyList<ClipboardEntry> entries, CancellationToken cancellationToken)
    {
        Entries = entries;
        return ValueTask.CompletedTask;
    }
}

/// <summary>A file the user dropped on the page from outside it (HTML §6.11 drag-and-drop processing model, an external drag source).</summary>
/// <param name="Name">The file name without a path.</param>
/// <param name="MimeType">The MIME type the host knows for it, or empty.</param>
/// <param name="Data">The content; the page gets a <c>File</c> over a copy.</param>
/// <param name="LastModified">When the file last changed.</param>
public sealed record HostDroppedFile(string Name, string MimeType, ReadOnlyMemory<byte> Data, DateTimeOffset LastModified);

/// <summary>Text or a link dropped on the page from outside it: one item of the drag data.</summary>
/// <param name="Type">The MIME type, <c>text/plain</c>, <c>text/uri-list</c> or another; lower-cased for the page.</param>
/// <param name="Data">The text. For <c>text/uri-list</c>, one URL a line.</param>
public sealed record HostDroppedString(string Type, string Data);
