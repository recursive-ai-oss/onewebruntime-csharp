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
    public void LightDismissOnPointerEvent(bool down, Element? target)
    {
        if (ShowingAutoPopovers.Count == 0)
        {
            _popoverPointerdownTarget = null;
            _popoverPointerdownSeen = false;
            _popoverPointerdownNode = null;
            return;
        }
        var ancestor = TopmostClickedPopover(target);
        if (down)
        {
            _popoverPointerdownTarget = ancestor;
            _popoverPointerdownSeen = true;
            _popoverPointerdownNode = target;
            return;
        }
        bool sameTarget = _popoverPointerdownSeen && ReferenceEquals(ancestor, _popoverPointerdownTarget) && (_popoverPointerdownNode?.IsConnected ?? true);
        _popoverPointerdownTarget = null;
        _popoverPointerdownSeen = false;
        _popoverPointerdownNode = null;
        if (sameTarget)
        {
            HTMLElement.HideAllPopoversUntil(this, ancestor, onlyHints: false, focusPrevious: false, fireEvents: true);
        }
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
