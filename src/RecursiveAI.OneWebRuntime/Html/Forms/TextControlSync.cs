using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Keeps the DOM's value and selection of <c>input</c> and <c>textarea</c> in step with the layout provider that edits them (when it
/// implements <see cref="IInputLayout"/>). Typing happens in the renderer; script reads <c>value</c> from the element. A change made by
/// script is pushed to the renderer, and the edit the renderer reports through a trusted <c>input</c> event is pulled into the element
/// before any listener sees the event (HTML §4.10.5.5 "user interaction": the dirty value flag is set and the value changes first).
/// </summary>
internal static class TextControlSync
{
    [ThreadStatic]
    private static bool s_applying;

    /// <summary>Pushes a value set by script (or by form reset) to the renderer's editing state. Does nothing when no renderer edits the document yet.</summary>
    public static void PushValue(HTMLElement control, string value)
    {
        if (!s_applying && control.Ctx.CreatedInputLayout is { } layout)
        {
            // A range has no editing state: the renderer holds its value, which a script's assignment moves (HTML §4.10.5.1.13).
            if (control is HTMLInputElement { Type: "range" })
            {
                if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number))
                {
                    layout.SetRangeValue(control.MNode, number);
                }
                return;
            }
            layout.SetTextValue(control.MNode, value);
        }
    }

    /// <summary>Pushes a selection set by script to the renderer's editing state.</summary>
    public static void PushSelection(HTMLElement control, int start, int end)
    {
        if (!s_applying && control.Ctx.CreatedInputLayout is { } layout)
        {
            layout.SetTextSelection(control.MNode, start, end);
        }
    }

    /// <summary>Takes the renderer's value and selection of <paramref name="control"/> into the element, without pushing them back.</summary>
    public static void Pull(HTMLElement control)
    {
        if (control is HTMLInputElement { Type: "range" } range)
        {
            // A range has no editing state: the renderer steps and drags it, and the value it holds is the user's.
            if (control.Ctx.CreatedInputLayout?.GetRangeValue(control.MNode) is { } v)
            {
                s_applying = true;
                try
                {
                    range.SetValueFromUser(v);
                }
                finally
                {
                    s_applying = false;
                }
            }
            return;
        }
        if (control.Ctx.CreatedInputLayout is not { } layout || layout.IsComposing || layout.GetTextValue(control.MNode) is not { } value)
        {
            return;
        }
        s_applying = true;
        try
        {
            bool hasSelection = layout.TryGetTextSelection(control.MNode, out int start, out int end);
            switch (control)
            {
                case HTMLInputElement input:
                    input.SetValueFromUser(value);
                    if (hasSelection && input.SelectionStart is not null)
                    {
                        input.SetSelectionRange((uint)start, (uint)end, input.SelectionDirection);
                    }
                    break;
                case HTMLTextAreaElement area:
                    area.SetValueFromUser(value);
                    if (hasSelection)
                    {
                        area.SetSelectionRange((uint)start, (uint)end, area.SelectionDirection);
                    }
                    break;
            }
        }
        finally
        {
            s_applying = false;
        }
    }

    /// <summary>Pushes the dirty values of every text control that has an object to a layout that was just made, so that what script set before it existed shows.</summary>
    public static void PushAll(DomHost host, IInputLayout layout)
    {
        for (var n = host.Document.Root; !n.IsNull; n = DomHost.NextInTree(n, host.Document.Root))
        {
            if (!host.TryGetObject(n, out Node? obj))
            {
                continue;
            }
            switch (obj)
            {
                case HTMLInputElement { Type: "range", DirtyTextValue: { } r }:
                    if (double.TryParse(r, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number))
                    {
                        layout.SetRangeValue(n, number);
                    }
                    break;
                case HTMLInputElement { DirtyTextValue: { } v }:
                    layout.SetTextValue(n, v);
                    break;
                case HTMLTextAreaElement { DirtyTextValue: { } t }:
                    layout.SetTextValue(n, t);
                    break;
            }
        }
    }
}
