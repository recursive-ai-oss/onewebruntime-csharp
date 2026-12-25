using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Clipboard;

/// <summary>
/// The clipboard events and their default actions (Clipboard API §6.2 "clipboard events"): <c>copy</c> and <c>cut</c> write what script left in
/// <c>clipboardData</c>, or the selection when the event is not canceled; <c>paste</c> inserts the clipboard's text into a text control.
/// </summary>
internal static class ClipboardEvents
{
    // The element the event goes to: the focused element, else the body (Clipboard API "fire a clipboard event", step 2).
    private static Element? Target(DomHost host) => host.DocumentObject.ActiveElement ?? host.DocumentObject.Body ?? host.DocumentObject.DocumentElement;

    private static ClipboardEvent Make(string type, DragDataStore store, DomHost host)
    {
        var data = new DataTransfer(host.Scripting, store);
        return new ClipboardEvent(type, new ClipboardEventInit { Bubbles = true, Cancelable = true, Composed = true, ClipboardData = data });
    }

    /// <summary>Fires <c>copy</c> or <c>cut</c> and does what the default action says; false when no clipboard is available or the event had no target.</summary>
    public static bool CopyOrCut(DomHost host, bool cut)
    {
        if (host.Seams.Clipboard is not { } clipboard || Target(host) is not { } target)
        {
            return false;
        }

        // Selected text is read before listeners can change the selection (step 3 of the algorithm: "the selection at the time").
        (string text, uint start, uint end, Element? control) = Selected(host, target);
        var store = new DragDataStore { Mode = DataStoreMode.ReadWrite, EffectAllowed = "none" };
        ClipboardEvent e = Make(cut ? "cut" : "copy", store, host);
        bool notCanceled = Html.Fire.Dispatch(target, e);
        IReadOnlyList<ClipboardEntry> entries;
        if (notCanceled)
        {
            // Not canceled: the selection is the data.
            if (text.Length == 0)
            {
                store.Mode = DataStoreMode.Disabled;
                return true;
            }

            entries = [Clipboard.TextEntry(text)];
        }
        else
        {
            // Canceled: script supplied the data through clipboardData.
            entries = EntriesOf(store);
        }

        store.Mode = DataStoreMode.Disabled;
        if (entries.Count > 0 && !Write(clipboard, entries))
        {
            return false;
        }

        if (cut && notCanceled && control is not null)
        {
            Replace(control, "", start, end, "deleteByCut");
        }

        return true;
    }

    /// <summary>Fires <c>paste</c> with the clipboard's data read-only and, when it is not canceled, inserts the text into a focused text control.</summary>
    public static async Task<bool> PasteAsync(DomHost host)
    {
        if (host.Seams.Clipboard is not { } clipboard || Target(host) is not { } target)
        {
            return false;
        }

        IReadOnlyList<ClipboardEntry> entries = await clipboard.ReadAsync(CancellationToken.None).ConfigureAwait(true);
        var store = new DragDataStore { Mode = DataStoreMode.ReadWrite, EffectAllowed = "none" };
        foreach (ClipboardEntry entry in entries)
        {
            foreach (ClipboardRepresentation r in entry.Representations)
            {
                if (r.MimeType.StartsWith("text/", StringComparison.Ordinal) && !store.Items.Any(i => !i.IsFile && i.Type == r.MimeType))
                {
                    store.Items.Add(new DataItem { IsFile = false, Type = r.MimeType, Text = Encodings.Decode(r.Data.Span) });
                }
            }
        }

        // The data is read-only for the page (Clipboard API §6.2: paste events carry a read-only store).
        ClipboardEvent e = Make("paste", store, host);
        store.Mode = DataStoreMode.ReadOnly;
        bool notCanceled = Html.Fire.Dispatch(target, e);
        string? text = store.Items.FirstOrDefault(i => !i.IsFile && i.Type == "text/plain")?.Text;
        store.Mode = DataStoreMode.Disabled;
        if (notCanceled && text is not null && Selected(host, target).Control is { } control)
        {
            (_, uint start, uint end, _) = Selected(host, target);
            Replace(control, text, start, end, "insertFromPaste");
        }

        return true;
    }

    private static IReadOnlyList<ClipboardEntry> EntriesOf(DragDataStore store)
    {
        var reps = new List<ClipboardRepresentation>();
        foreach (DataItem item in store.Items)
        {
            if (!item.IsFile)
            {
                reps.Add(new ClipboardRepresentation(item.Type, System.Text.Encoding.UTF8.GetBytes(item.Text)));
            }
        }

        return reps.Count == 0 ? [] : [new ClipboardEntry(reps)];
    }

    // The selected text of a text control (its selection range), or the document selection's text.
    private static (string Text, uint Start, uint End, Element? Control) Selected(DomHost host, Element target)
    {
        switch (target)
        {
            case HTMLInputElement input when input.SelectionStart is { } s && input.SelectionEnd is { } e:
                return (Slice(input.Value, s, e), s, e, input);
            case HTMLTextAreaElement area:
                return (Slice(area.Value, area.SelectionStart, area.SelectionEnd), area.SelectionStart, area.SelectionEnd, area);
        }

        return (host.DocumentObject.GetSelection()?.ToString() ?? string.Empty, 0, 0, null);
    }

    private static string Slice(string value, uint start, uint end)
    {
        int s = (int)Math.Min(start, (uint)value.Length);
        int e = (int)Math.Min(Math.Max(start, end), (uint)value.Length);
        return value[s..e];
    }

    private static void Replace(Element control, string replacement, uint start, uint end, string inputType)
    {
        if (control is HTMLInputElement input)
        {
            if (input.ReadOnly || input.Disabled)
            {
                return;
            }

            input.SetRangeText(replacement, start, end, SelectionMode.End);
        }
        else if (control is HTMLTextAreaElement area)
        {
            if (area.ReadOnly || area.Disabled)
            {
                return;
            }

            area.SetRangeText(replacement, start, end, SelectionMode.End);
        }

        Html.Fire.Dispatch(control, new InputEvent("input", new InputEventInit { Bubbles = true, Composed = true, InputType = inputType, Data = replacement.Length > 0 ? replacement : null }));
    }

    // False when the host's clipboard refused the data at once: nothing is removed then, and the page's command fails.
    private static bool Write(IClipboardHost clipboard, IReadOnlyList<ClipboardEntry> entries)
    {
        try
        {
            ValueTask written = clipboard.WriteAsync(entries, CancellationToken.None);
            Observe(written);
            return !written.IsFaulted && !written.IsCanceled;
        }
#pragma warning disable CA1031 // Whatever the host's clipboard failed with, the command fails and no more.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    // The host's write may finish later; a failure is the host's to report, not the page's.
    private static void Observe(ValueTask task)
    {
        if (!task.IsCompletedSuccessfully)
        {
            _ = task.AsTask().ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
        }
    }
}
