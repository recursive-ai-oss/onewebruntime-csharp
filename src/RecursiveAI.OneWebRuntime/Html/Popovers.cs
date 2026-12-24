using RecursiveAI.OneHtml.Selectors;
using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Events;
using OneFocus = RecursiveAI.OneHtml.Events.Focus;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The popover API (HTML §6.12): <c>popover</c>, <c>showPopover</c>, <c>hidePopover</c>, <c>togglePopover</c> and the top layer.</summary>
public partial class HTMLElement
{
    private bool _popoverShowing;

    /// <summary>Where the popover stands among the open dialogs and showing popovers of its document.</summary>
    internal long PopoverShowOrder { get; private set; }
    private Element? _popoverInvoker;
    private Element? _popoverPreviousFocus;
    private int _toggleGeneration;
    private string? _pendingToggleOldState;

    /// <summary>The popover state keyword (<c>auto</c>, <c>hint</c>, <c>manual</c>), or null when the element has no popover attribute.</summary>
    internal string? PopoverStateKeyword => Popover;

    /// <summary>HTML §6.12.1 "popover attribute state": null without the attribute, <c>auto</c> for the empty string and "auto", <c>hint</c> for "hint", else <c>manual</c>.</summary>
    internal static string? PopoverStateOf(string? value) =>
        value is null ? null
        : value.Length == 0 || Reflect.AsciiEqualsIgnoreCase(value, "auto") ? "auto"
        : Reflect.AsciiEqualsIgnoreCase(value, "hint") ? "hint"
        : "manual";

    /// <summary>Whether the popover visibility state is <c>showing</c>.</summary>
    internal bool IsPopoverShowing => _popoverShowing;

    // HTML §6.12.3 "check popover validity".
    private bool CheckPopoverValidity(bool expectedToBeShowing, bool throwExceptions)
    {
        if (PopoverStateKeyword is null)
        {
            return throwExceptions ? throw new DomException("The element does not have a popover attribute.", "NotSupportedError") : false;
        }
        if (_popoverShowing != expectedToBeShowing)
        {
            return false;
        }
        if (!IsConnected)
        {
            return throwExceptions ? throw new DomException("The element is not connected to a document.", "InvalidStateError") : false;
        }
        if (this is HTMLDialogElement { IsModal: true })
        {
            return throwExceptions ? throw new DomException("The element is a modal dialog.", "InvalidStateError") : false;
        }
        if (!expectedToBeShowing && NodeDocument.FullscreenElements.Contains(this))
        {
            return throwExceptions ? throw new DomException("The element is shown full screen.", "InvalidStateError") : false;
        }
        return true;
    }

    /// <summary>Implements <c>showPopover(options)</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> without a popover attribute; <c>InvalidStateError</c> when disconnected or a modal dialog.</exception>
    public virtual partial void ShowPopover(ShowPopoverOptions? options)
    {
        if (!CheckPopoverValidity(expectedToBeShowing: false, throwExceptions: true))
        {
            return;
        }
        ShowPopoverCore(options?.Source);
    }

    // HTML §6.12.3 "show popover".
    internal void ShowPopoverCore(Element? source)
    {
        // Steps 1-3: the beforetoggle event is cancelable and fires before anything changes.
        if (!FireToggle("beforetoggle", cancelable: true, "closed", "open", source))
        {
            return;
        }
        if (!CheckPopoverValidity(expectedToBeShowing: false, throwExceptions: false))
        {
            return;
        }
        var doc = NodeDocument;
        string state = PopoverStateKeyword!;
        Element? previousFocus = null;
        if (state is "auto" or "hint")
        {
            // Step 9: close the auto popovers that are not ancestors of this one (the ones opened above its nearest showing ancestor).
            var ancestor = TopmostPopoverAncestor(source);
            HideAllPopoversUntil(doc, ancestor, state == "hint", focusPrevious: false, fireEvents: true);
            if (!CheckPopoverValidity(expectedToBeShowing: false, throwExceptions: false))
            {
                return;
            }
            if (ancestor is null)
            {
                previousFocus = (Element?)Ctx.Wrap(OneFocus.FocusedElement(Ctx.Document));
            }
        }
        _popoverInvoker = source;
        doc.TopLayer.Add(this);
        _popoverShowing = true;
        PopoverShowOrder = doc.NextShowOrder();
        Doc.SetFormState(MNode, FormStateKind.PopoverOpen, true);
        Ctx.TopLayerChanged();
        if (state is "auto" or "hint")
        {
            doc.ShowingAutoPopovers.Add(this);
        }
        _popoverPreviousFocus = previousFocus;
        PopoverFocusingSteps();
        QueuePopoverToggle("closed", "open", source);
    }

    // HTML §6.12.3 "popover focusing steps": a dialog runs its own focusing steps; any other popover focuses itself when it has autofocus, else
    // its autofocus delegate or focus delegate; nothing otherwise.
    private void PopoverFocusingSteps()
    {
        if (this is HTMLDialogElement dialog)
        {
            dialog.DialogFocusingSteps();
            return;
        }
        var control = HasAttribute("autofocus") ? MNode : default;
        if (control.IsNull && MNode.ShadowRoot is { IsNull: false } r && r.DelegatesFocus)
        {
            control = OneFocus.FocusDelegate(MNode, FocusTrigger.Other, Ctx.EventHooks);
        }
        if (control.IsNull)
        {
            control = FirstAutofocusDescendant(MNode);
        }
        if (!control.IsNull && Ctx.Wrap(control) is HTMLElement el)
        {
            el.FocusingSteps(preventScroll: false, focusVisible: null, autofocus: false);
        }
        NodeDocument.MarkAutofocusProcessed();
    }

    /// <summary>HTML "autofocus delegate": the first focusable descendant with an <c>autofocus</c> attribute, looking into the shadow trees of hosts that delegate focus.</summary>
    internal MutableNode FirstAutofocusDescendant(MutableNode root) => FindDelegate(root, autofocusOnly: true);

    /// <summary>HTML "focus delegate": the first focusable descendant, looking into the shadow trees of hosts that delegate focus.</summary>
    internal MutableNode FirstFocusableDescendant(MutableNode root) => FindDelegate(root, autofocusOnly: false);

    private MutableNode FindDelegate(MutableNode target, bool autofocusOnly) =>
        SearchFlatTree(target.ShadowRoot is { IsNull: false } sr && sr.DelegatesFocus ? sr : target, autofocusOnly, 0);

    // HTML §6.6.4 "focus delegate": the first focusable area under the subject in tree order, as rendered: a slot stands for the nodes assigned to it
    // (its own children when it has none), a shadow host for its shadow tree. Content a shadow tree does not slot is not looked at.
    private MutableNode SearchFlatTree(MutableNode parent, bool autofocusOnly, int depth)
    {
        if (depth > 256)
        {
            return default;
        }
        for (var n = parent.FirstChild; !n.IsNull; n = n.NextSibling)
        {
            if (n.Kind != NodeKind.Element)
            {
                continue;
            }
            var found = SearchElement(n, autofocusOnly, depth + 1);
            if (!found.IsNull)
            {
                return found;
            }
        }
        return default;
    }

    private MutableNode SearchElement(MutableNode n, bool autofocusOnly, int depth)
    {
        if (Ctx.EventHooks.IsFocusable(n) && !Ctx.EventHooks.IsInert(n) && (!autofocusOnly || n.HasAttribute("autofocus")))
        {
            return n;
        }
        if (n.ShadowRoot is { IsNull: false } shadow)
        {
            // A host that delegates focus is searched from its shadow root; any other host is searched through its shadow tree, whose slots reach its children.
            return shadow.DelegatesFocus ? FindDelegate(n, autofocusOnly) : SearchFlatTree(shadow, autofocusOnly, depth + 1);
        }
        if (n.TagName.Equals("slot", StringComparison.OrdinalIgnoreCase))
        {
            var assigned = n.GetAssignedNodes(false);
            if (assigned.Count == 0)
            {
                return SearchFlatTree(n, autofocusOnly, depth + 1);
            }
            foreach (var a in assigned)
            {
                if (a.Kind == NodeKind.Element && SearchElement(a, autofocusOnly, depth + 1) is { IsNull: false } hit)
                {
                    return hit;
                }
            }
            return default;
        }
        return SearchFlatTree(n, autofocusOnly, depth + 1);
    }

    // HTML §6.12.2 "topmost popover ancestor": the nearest showing auto popover among the ancestors of this element and of its invoker.
    internal HTMLElement? TopmostPopoverAncestor(Element? source)
    {
        var doc = NodeDocument;
        HTMLElement? best = null;
        int bestIndex = -1;
        void Consider(Element? start)
        {
            for (Element? e = start; e is not null; e = (e.ParentNode as ShadowRoot)?.Host ?? e.ParentElement)
            {
                int i = e is HTMLElement h ? doc.ShowingAutoPopovers.IndexOf(h) : -1;
                if (i > bestIndex && !ReferenceEquals(e, this))
                {
                    best = (HTMLElement)e;
                    bestIndex = i;
                }
            }
        }
        Consider(ParentElement);
        Consider(source);
        return best;
    }

    /// <summary>Implements <c>hidePopover()</c>.</summary>
    public virtual partial void HidePopover()
    {
        if (!CheckPopoverValidity(expectedToBeShowing: true, throwExceptions: true))
        {
            return;
        }
        HidePopoverCore(focusPrevious: true, fireEvents: true);
    }

    /// <summary>Implements <c>togglePopover(options)</c>: <c>force</c> as a boolean or in the options; returns whether the popover is showing afterwards.</summary>
    public virtual partial bool TogglePopover(Union<TogglePopoverOptions, bool>? options)
    {
        bool? force = options is { } o ? (o.Is2 ? o.As2() : o.As1().Force) : null;
        Element? source = options is { } o2 && o2.Is1 ? o2.As1().Source : null;
        if (_popoverShowing && force != true)
        {
            HidePopover();
        }
        else if (!_popoverShowing && force != false)
        {
            if (CheckPopoverValidity(expectedToBeShowing: false, throwExceptions: true))
            {
                ShowPopoverCore(source);
            }
        }
        else
        {
            CheckPopoverValidity(!_popoverShowing, throwExceptions: true);
        }
        return _popoverShowing;
    }

    // HTML §6.12.3 "hide popover algorithm".
    internal void HidePopoverCore(bool focusPrevious, bool fireEvents)
    {
        var doc = NodeDocument;
        if (!_popoverShowing)
        {
            return;
        }
        bool autoLike = PopoverStateKeyword is "auto" or "hint";
        if (autoLike)
        {
            // Step 4: popovers opened after this one (its descendants in the stack) close first.
            HideAllPopoversUntil(doc, this, onlyHints: false, focusPrevious: false, fireEvents: fireEvents, endpointInclusive: false);
            if (!_popoverShowing)
            {
                return;
            }
        }
        if (fireEvents)
        {
            FireToggle("beforetoggle", cancelable: false, "open", "closed", null);
            if (!_popoverShowing)
            {
                return;
            }
        }
        doc.TopLayer.Remove(this);
        doc.ShowingAutoPopovers.Remove(this);
        _popoverShowing = false;
        Doc.SetFormState(MNode, FormStateKind.PopoverOpen, null);
        if (fireEvents)
        {
            Ctx.TopLayerChanged();
        }
        var invoker = _popoverInvoker;
        _popoverInvoker = null;
        var previous = _popoverPreviousFocus;
        _popoverPreviousFocus = null;
        if (focusPrevious && previous is HTMLElement p && p.IsConnected)
        {
            p.FocusingSteps(preventScroll: false, focusVisible: null, autofocus: false);
        }
        if (fireEvents)
        {
            QueuePopoverToggle("open", "closed", invoker);
        }
    }

    // HTML §6.12.3 "hide all popovers until": closes showing auto (or hint) popovers from the top of the stack down to the endpoint.
    internal static void HideAllPopoversUntil(Document doc, HTMLElement? endpoint, bool onlyHints, bool focusPrevious, bool fireEvents, bool endpointInclusive = false)
    {
        var list = doc.ShowingAutoPopovers;
        int guard = 0;
        while (list.Count > 0 && guard++ < 10_000)
        {
            var top = list[^1];
            if (onlyHints && top.PopoverStateKeyword != "hint")
            {
                break;
            }
            if (endpoint is not null && ReferenceEquals(top, endpoint) && !endpointInclusive)
            {
                break;
            }
            if (endpoint is not null && !list.Contains(endpoint))
            {
                endpoint = null;
            }
            top.HidePopoverCore(focusPrevious, fireEvents);
            if (list.Count > 0 && ReferenceEquals(list[^1], top))
            {
                list.RemoveAt(list.Count - 1);
            }
            if (endpoint is not null && ReferenceEquals(top, endpoint))
            {
                break;
            }
        }
    }

    private bool FireToggle(string type, bool cancelable, string oldState, string newState, Element? source)
    {
        var e = new ToggleEvent(type, new ToggleEventInit { Cancelable = cancelable, OldState = oldState, NewState = newState, Source = source });
        return Fire.Dispatch(this, e);
    }

    // HTML §6.12.3 "queue a popover toggle event task": a pending task is replaced and its old state kept.
    private void QueuePopoverToggle(string oldState, string newState, Element? source)
    {
        if (_pendingToggleOldState is not null)
        {
            oldState = _pendingToggleOldState;
        }
        _pendingToggleOldState = oldState;
        int generation = ++_toggleGeneration;
        NodeDocument.QueueElementTask(() =>
        {
            if (generation != _toggleGeneration)
            {
                return;
            }
            _pendingToggleOldState = null;
            FireToggle("toggle", cancelable: false, oldState, newState, source);
        });
    }
}
