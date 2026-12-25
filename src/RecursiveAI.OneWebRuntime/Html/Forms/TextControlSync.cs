using System;
using RecursiveAI.OneHtml.Mutation;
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
    public static void PushValue(HTMLElement control, string value, bool changed = false) => PushValue(control, value, changed, atOnce: false);

    // atOnce: for a renderer just made, which has to be given the value itself.
    private static void PushValue(HTMLElement control, string value, bool changed, bool atOnce)
    {
        if (!s_applying && control.Ctx.CreatedInputLayout is { } layout)
        {
            if (control is HTMLInputElement { Type: "range" })
            {
                layout.SetRangeValue(control.MNode, value);
                return;
            }
            // A value a script set is on the node, and the renderer takes it from there at its next update: nothing is brought up to date for
            // it now. Not while input is under way or composing, which go on with the renderer's text as soon as the listener returns; nor
            // after a reset, which the node does not report as a value.
            if (!atOnce && layout is ILazyTextValues lazy && control.MNode.ValueIsDirty && !layout.IsComposing
                && control.Ctx.InputBridge is not { IsEditing: true })
            {
                lazy.ValueSetByScript(control.MNode, changed);
                return;
            }
            // HTML §4.10.5.4: the caret moves to the end only when the value changes. A composition still ends, so its preedit goes.
            if (layout.IsComposing || layout.GetTextValue(control.MNode) != value)
            {
                layout.SetTextValue(control.MNode, value);
            }
        }
    }

    /// <summary>HTML "set the selection range": queues the <c>select</c> event for a selection script changed.</summary>
    public static void QueueSelect(HTMLElement control)
    {
        // A selection taken from the renderer was made by the user, and the renderer has fired the event.
        if (!s_applying)
        {
            control.NodeDocument.QueueElementTask(() => Fire.Simple(control, "select", bubbles: true));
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

    /// <summary>
    /// What <c>value</c> reads: during an IME composition in the control the committed text with the preedit in place, as in a browser (UI Events §5.7),
    /// else <paramref name="committed"/>. The element keeps the committed text (what a form submits) until the composition ends.
    /// </summary>
    public static string Shown(HTMLElement control, string committed) =>
        control.Ctx.CreatedInputLayout is { IsComposing: true } layout && layout.GetValueWithPreedit(control.MNode) is { } shown ? shown : committed;

    /// <summary>
    /// Takes the selection the user made in the renderer into the element (HTML §4.10.20: its start, end and direction). A selection equal to the
    /// element's keeps the element's direction, so one that script set with direction <c>none</c> stays so.
    /// </summary>
    public static void PullSelection(HTMLElement control)
    {
        if (s_applying || control.Ctx.CreatedInputLayout is not { IsComposing: false } layout
            || !layout.TryGetTextSelection(control.MNode, out int start, out int end))
        {
            return;
        }
        // A caret has no direction, and asking the layout for one brings the page up to date.
        string direction = start != end && layout.IsTextSelectionBackward(control.MNode) ? "backward" : "forward";
        var input = control as HTMLInputElement;
        var area = control as HTMLTextAreaElement;
        uint? oldStart = input is null ? area?.SelectionStart : input.SelectionStart;
        if (oldStart is null)
        {
            return;
        }
        uint? oldEnd = input is null ? area!.SelectionEnd : input.SelectionEnd;
        string? oldDirection = input is null ? area!.SelectionDirection : input.SelectionDirection;
        if (oldStart == (uint)start && oldEnd == (uint)end && (oldDirection == "backward") == (direction == "backward"))
        {
            return;
        }
        s_applying = true;
        try
        {
            input?.SetSelectionRange((uint)start, (uint)end, direction);
            area?.SetSelectionRange((uint)start, (uint)end, direction);
        }
        finally
        {
            s_applying = false;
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
        if (control.Ctx.CreatedInputLayout is not { } layout || layout.GetTextValue(control.MNode) is not { } value)
        {
            return;
        }
        s_applying = true;
        try
        {
            // A selection during a composition is in the displayed text, which the element does not hold yet.
            bool hasSelection = layout.TryGetTextSelection(control.MNode, out int start, out int end) && !layout.IsComposing;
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
    public static void PushAll(DomHost host, IInputLayout layout) => PushTree(host, layout, host.Document.Root, 0);

    // Shadow trees are walked too: a component's native input (Material's slider, a text field) is set by script inside one. Depth is bounded.
    private static void PushTree(DomHost host, IInputLayout layout, RecursiveAI.OneHtml.Mutation.MutableNode root, int depth)
    {
        if (depth > 64)
        {
            return;
        }
        for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (!n.ShadowRoot.IsNull)
            {
                PushTree(host, layout, n.ShadowRoot, depth + 1);
            }
            if (!host.TryGetObject(n, out Node? obj))
            {
                continue;
            }
            switch (obj)
            {
                case HTMLInputElement { DirtyTextValue: { } v }:
                    PushValue((HTMLElement)obj, v, changed: false, atOnce: true);
                    break;
                case HTMLTextAreaElement { DirtyTextValue: { } t }:
                    layout.SetTextValue(n, t);
                    break;
            }
        }
    }
}

/// <summary>A layout that takes a value a script set from the document itself when it is next brought up to date, and before any input.</summary>
internal interface ILazyTextValues
{
    /// <summary>A script set the value of <paramref name="control"/>, which the node holds; <paramref name="changed"/> when it is not what the node held.</summary>
    void ValueSetByScript(MutableNode control, bool changed);
}
