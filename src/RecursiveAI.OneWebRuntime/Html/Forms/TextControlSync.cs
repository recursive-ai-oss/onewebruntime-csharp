using System;
using RecursiveAI.OneHtml.Events;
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

    [ThreadStatic]
    private static bool s_pushing;

    /// <summary>Whether a selection set by script is being given to the renderer, whose own <c>select</c> event is then not for the page.</summary>
    public static bool IsPushingSelection => s_pushing;

    /// <summary>Pushes a value set by script (or by form reset) to the renderer's editing state. Does nothing when no renderer edits the document yet.</summary>
    public static void PushValue(HTMLElement control, string value)
    {
        if (!s_applying && control.Ctx.CreatedInputLayout is { } layout)
        {
            if (control is HTMLInputElement { Type: "range" })
            {
                layout.SetRangeValue(control.MNode, value);
                return;
            }
            layout.SetTextValue(control.MNode, value);
        }
    }

    private static readonly EventCallback s_stop = e => e.StopImmediatePropagation();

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
            // Workaround: OneRender's SetSelection fires select inside the call and has no switch for that; HTML "set the selection range" queues
            // the event, which the element does itself. The input bridge stops the renderer's one at the window; in a shadow tree it does not get
            // that far, so it is stopped at the root.
            MutableNode? root = null;
            MutableNode top = control.MNode;
            while (!top.Parent.IsNull)
            {
                top = top.Parent;
            }
            if (!top.Host.IsNull)
            {
                root = top;
                root.Value.AddEventListener("select", s_stop, new ListenerOptions { Capture = true });
            }
            s_pushing = true;
            try
            {
                layout.SetTextSelection(control.MNode, start, end);
            }
            finally
            {
                s_pushing = false;
                root?.RemoveEventListener("select", s_stop, true);
            }
        }
    }

    /// <summary>
    /// What <c>value</c> reads: during an IME composition in the control the committed text with the preedit in place, as in a browser (UI Events §5.7),
    /// else <paramref name="committed"/>. The element keeps the committed text (what a form submits) until the composition ends.
    /// </summary>
    public static string Shown(HTMLElement control, string committed) =>
        control.Ctx.CreatedInputLayout is { IsComposing: true } layout && layout.GetValueWithPreedit(control.MNode) is { } shown ? shown : committed;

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
                    PushValue((HTMLElement)obj, v);
                    break;
                case HTMLTextAreaElement { DirtyTextValue: { } t }:
                    layout.SetTextValue(n, t);
                    break;
            }
        }
    }
}
