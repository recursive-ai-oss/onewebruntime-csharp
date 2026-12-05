using System;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    /// <summary>
    /// HTML §6.12.? "light dismiss open popovers": the input layer calls it for a pointer press or release at <paramref name="target"/> (null:
    /// the viewport). Showing auto popovers outside the target's popover ancestry close, topmost first.
    /// </summary>
    /// <param name="target">The element under the pointer.</param>
    public void LightDismissPopovers(Element? target)
    {
        if (ShowingAutoPopovers.Count == 0)
        {
            return;
        }
        HTMLElement? clicked = null;
        int bestIndex = -1;
        for (Element? e = target; e is not null; e = (e.ParentNode as ShadowRoot)?.Host ?? e.ParentElement)
        {
            int i = e is HTMLElement h ? ShowingAutoPopovers.IndexOf(h) : -1;
            if (i > bestIndex)
            {
                clicked = (HTMLElement)e;
                bestIndex = i;
            }
        }
        HTMLElement.HideAllPopoversUntil(this, clicked, onlyHints: false, focusPrevious: clicked is null, fireEvents: true);
    }

    /// <summary>
    /// A close request (the Escape key, a back gesture): closes the topmost item of the top layer that handles it, the way HTML §6.12.? and
    /// §4.11.4 say: a modal dialog gets a cancelable <c>cancel</c> event, then closes; a showing popover hides. Returns whether something was closed or asked to.
    /// </summary>
    public bool ProcessCloseRequest()
    {
        PruneTopLayer();
        for (int i = TopLayer.Count - 1; i >= 0; i--)
        {
            switch (TopLayer[i])
            {
                case HTMLDialogElement d when !string.Equals(d.ClosedBy, "none", StringComparison.Ordinal) || d.GetAttribute("closedby") is null:
                    d.RequestClose(null);
                    return true;
                case HTMLElement { IsPopoverShowing: true } p when p.PopoverStateKeyword != "manual":
                    p.HidePopover();
                    return true;
            }
        }
        return false;
    }
}
