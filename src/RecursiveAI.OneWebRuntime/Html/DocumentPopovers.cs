using System;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    /// <summary>The popover that a pointerdown landed in (or on the invoker of), until the pointerup that follows it; null when none.</summary>
    private HTMLElement? _popoverPointerdownTarget;

    // Whether a pointerdown was seen while popovers were showing, and the element it landed on: a release only dismisses for a press the
    // popovers saw (a popover shown during the press, by a contextmenu listener, is not dismissed by its release), and not when the press
    // target was removed meanwhile (the release then lands on something else).
    private bool _popoverPointerdownSeen;
    private Element? _popoverPointerdownNode;

    // HTML §6.12.? "topmost clicked popover": the topmost showing auto or hint popover that is a shadow-including inclusive ancestor of the
    // target, or whose invoker (a popovertarget or commandfor button) is one.
    private HTMLElement? TopmostClickedPopover(Element? target)
    {
        HTMLElement? clicked = null;
        int bestIndex = -1;
        for (Element? e = target; e is not null; e = (e.ParentNode as ShadowRoot)?.Host ?? e.ParentElement)
        {
            HTMLElement? candidate = e as HTMLElement;
            Element? invoked = e switch
            {
                HTMLButtonElement b => b.CommandForElement ?? b.PopoverTargetElement,
                HTMLInputElement i => i.PopoverTargetElement,
                _ => null,
            };
            foreach (var c in (ReadOnlySpan<HTMLElement?>)[candidate, invoked as HTMLElement])
            {
                int i = c is null ? -1 : ShowingAutoPopovers.IndexOf(c);
                if (i > bestIndex)
                {
                    clicked = c;
                    bestIndex = i;
                }
            }
        }
        return clicked;
    }

    /// <summary>
    /// HTML §6.12.? "light dismiss open popovers" for a trusted pointer press (<paramref name="down"/>) or release at <paramref name="target"/>
    /// (null: the viewport). A press remembers the popover it landed in; the release closes the showing auto and hint popovers above the one it
    /// landed in when both are the same one, topmost first. The platform's input layer calls it as the event reaches the window.
    /// </summary>
    /// <param name="down">True for <c>pointerdown</c>, false for <c>pointerup</c>.</param>
    /// <param name="target">The element under the pointer.</param>
    /// <param name="x">The pointer's viewport X, or NaN when unknown.</param>
    /// <param name="y">The pointer's viewport Y, or NaN when unknown.</param>
    public void LightDismissOnPointerEvent(bool down, Element? target, double x = double.NaN, double y = double.NaN)
    {
        if (ShowingAutoPopovers.Count == 0 && OpenDialogs.Count == 0)
        {
            _popoverPointerdownTarget = null;
            _popoverPointerdownSeen = false;
            _popoverPointerdownNode = null;
            _pointerdownOutsideDialog = false;
            return;
        }
        var ancestor = TopmostClickedPopover(target);
        bool outsideDialog = OutsideTopDialog(target, x, y);
        if (down)
        {
            _popoverPointerdownTarget = ancestor;
            _popoverPointerdownSeen = true;
            _popoverPointerdownNode = target;
            _pointerdownOutsideDialog = outsideDialog;
            return;
        }
        bool seen = _popoverPointerdownSeen && (_popoverPointerdownNode?.IsConnected ?? true);
        bool sameTarget = seen && ReferenceEquals(ancestor, _popoverPointerdownTarget);
        bool dialogOutside = seen && _pointerdownOutsideDialog && outsideDialog;
        _popoverPointerdownTarget = null;
        _popoverPointerdownSeen = false;
        _popoverPointerdownNode = null;
        _pointerdownOutsideDialog = false;
        if (sameTarget && ShowingAutoPopovers.Count > 0)
        {
            HTMLElement.HideAllPopoversUntil(this, ancestor, onlyHints: false, focusPrevious: false, fireEvents: true);
        }
        if (dialogOutside)
        {
            LightDismissDialogs(target, x, y);
        }
    }

    private bool _pointerdownOutsideDialog;

    private bool OutsideTopDialog(Element? target, double x, double y)
    {
        HTMLDialogElement? top = null;
        foreach (var d in OpenDialogs)
        {
            if (d.IsConnected && (top is null || d.ShowOrder > top.ShowOrder))
            {
                top = d;
            }
        }
        return top is not null && !IsInside(top, target, x, y);
    }

    /// <summary>
    /// Light dismisses as for a press and release at <paramref name="target"/>: showing auto popovers outside the target's popover ancestry
    /// close, topmost first. Hosts that raise pointer input through the renderer do not need it; it is for input that does not.
    /// </summary>
    /// <param name="target">The element under the pointer.</param>
    public void LightDismissPopovers(Element? target)
    {
        LightDismissOnPointerEvent(down: true, target);
        LightDismissOnPointerEvent(down: false, target);
    }

    /// <summary>
    /// A close request (the Escape key, a back gesture), HTML §6.12.? and §4.11.4: goes to the item that opened last among the open dialogs that
    /// answer close requests and the showing auto and hint popovers. A dialog gets a cancelable <c>cancel</c> event and then closes; a popover
    /// hides. Returns whether something was closed or asked to.
    /// </summary>
    public bool ProcessCloseRequest()
    {
        HTMLDialogElement? dialog = null;
        foreach (var d in OpenDialogs)
        {
            // A dialog that does not answer close requests (closedby=none) still stands in the way of the dialogs beneath it.
            if (d.IsConnected && (dialog is null || d.ShowOrder > dialog.ShowOrder))
            {
                dialog = d;
            }
        }
        HTMLElement? popover = null;
        foreach (var p in ShowingAutoPopovers)
        {
            if (popover is null || p.PopoverShowOrder > popover.PopoverShowOrder)
            {
                popover = p;
            }
        }
        // One stack: page close watchers, dialogs and popovers are ordered by when each was created or shown, and the newest is asked.
        CloseWatcher? watcher = NewestCloseWatcher;
        if (watcher is not null && (dialog is null || watcher.Order > dialog.ShowOrder) && (popover is null || watcher.Order > popover.PopoverShowOrder))
        {
            watcher.RequestClose();
            return true;
        }
        if (dialog is not null && (popover is null || dialog.ShowOrder > popover.PopoverShowOrder))
        {
            if (!dialog.ClosesBy(lightDismiss: false))
            {
                return false;
            }
            dialog.RequestClose(null);
            return true;
        }
        if (popover is not null)
        {
            popover.HidePopover();
            return true;
        }
        return false;
    }

    // HTML §4.11.4 "dialog light dismiss": a click that starts and ends outside the open dialogs asks the topmost one with closedby=any to close,
    // and goes on down while the dialog beneath is closedby=any too. A click on a modal dialog's backdrop targets the dialog itself, so a pointer
    // outside the dialog's box counts as outside.
    private void LightDismissDialogs(Element? target, double x, double y)
    {
        for (int guard = 0; guard < 64 && OpenDialogs.Count > 0; guard++)
        {
            HTMLDialogElement? top = null;
            foreach (var d in OpenDialogs)
            {
                if (d.IsConnected && (top is null || d.ShowOrder > top.ShowOrder))
                {
                    top = d;
                }
            }
            if (top is null || !top.ClosesBy(lightDismiss: true) || IsInside(top, target, x, y))
            {
                return;
            }
            int before = OpenDialogs.Count;
            top.RequestClose(null);
            if (OpenDialogs.Count >= before)
            {
                return;
            }
        }
    }

    private static bool IsInside(HTMLDialogElement dialog, Element? target, double x, double y)
    {
        for (Element? e = target; e is not null; e = (e.ParentNode as ShadowRoot)?.Host ?? e.ParentElement)
        {
            if (!ReferenceEquals(e, dialog))
            {
                continue;
            }
            if (!ReferenceEquals(target, dialog) || double.IsNaN(x))
            {
                return true;
            }
            var r = dialog.GetBoundingClientRect();
            return x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;
        }
        return false;
    }
}
