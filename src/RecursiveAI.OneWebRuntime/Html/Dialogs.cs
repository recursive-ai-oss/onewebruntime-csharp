using RecursiveAI.OneHtml.Selectors;
using System;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using RecursiveAI.OneHtml.Events;
using OneFocus = RecursiveAI.OneHtml.Events.Focus;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The <c>dialog</c> element (HTML §4.11.4): <c>show</c>, <c>showModal</c>, <c>close</c>, <c>requestClose</c>, the top layer and focus.</summary>
public partial class HTMLDialogElement
{
    private string _returnValue = string.Empty;
    private bool _isModal;
    private Element? _previouslyFocused;
    private int _toggleGeneration;
    private string? _pendingToggleOld;

    /// <summary>Where the dialog stands among the document's open dialogs and showing popovers: later is nearer the top.</summary>
    internal long ShowOrder { get; set; }

    /// <summary>
    /// HTML §4.11.4 <c>closedBy</c>: the attribute's keyword <c>any</c>, <c>closerequest</c> or <c>none</c> (ASCII case-insensitive); anything else is the
    /// auto state, which acts as <c>closerequest</c> for a modal dialog and <c>none</c> otherwise.
    /// </summary>
    protected virtual partial string ClosedByCore
    {
        get => Reflect.GetEnumerated(this, "closedby", ["any", "closerequest", "none"], null, null, null) ?? (IsModal ? "closerequest" : "none");
        set => SetAttribute("closedby", value);
    }

    /// <summary>Called when the <c>open</c> attribute is added or removed: keeps the document's list of open dialogs.</summary>
    internal void OpenChanged(bool open)
    {
        var list = NodeDocument.OpenDialogs;
        if (open)
        {
            if (!list.Contains(this))
            {
                ShowOrder = NodeDocument.NextShowOrder();
                list.Add(this);
            }
        }
        else
        {
            list.Remove(this);
            if (!_closingViaAlgorithm)
            {
                // HTML §4.11.4 dialog attribute change steps: the attribute removed by script runs the closing cleanup (top layer, modal
                // flag) and the close event, without cancel or return value changes.
                if (_isModal)
                {
                    NodeDocument.TopLayer.Remove(this);
                    _isModal = false;
                    Doc.SetFormState(MNode, FormStateKind.Modal, null);
            Ctx.TopLayerChanged();
                }
                _previouslyFocused = null;
                NodeDocument.QueueElementTask(() => Fire.Simple(this, "close"));
            }
        }
    }

    private bool _closingViaAlgorithm;

    // HTML §4.11.4, the dialog removing steps: it leaves the top layer at once and is no longer modal. It stays open.
    internal void LeaveTopLayerOnRemoval()
    {
        if (_isModal)
        {
            NodeDocument.TopLayer.Remove(this);
            _isModal = false;
            Doc.SetFormState(MNode, FormStateKind.Modal, null);
        }
    }

    /// <summary>Whether the dialog answers close requests and light dismiss clicks, by its effective <c>closedBy</c>.</summary>
    internal bool ClosesBy(bool lightDismiss) => ClosedBy switch
    {
        "any" => true,
        "closerequest" => !lightDismiss,
        _ => false,
    };

    /// <summary>Whether the dialog is open and was opened with <c>showModal()</c> (the "is modal" flag).</summary>
    internal bool IsModal => _isModal && HasAttribute("open");

    /// <summary>Implements <c>returnValue</c>.</summary>
    public virtual partial string ReturnValue
    {
        get => _returnValue;
        set => _returnValue = value ?? string.Empty;
    }

    /// <summary>Implements <c>show()</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the dialog is already open as a modal.</exception>
    protected virtual partial void ShowCore()
    {
        if (HasAttribute("open"))
        {
            if (_isModal)
            {
                throw new DomException("The dialog is already open as a modal dialog, and therefore cannot be opened as a non-modal dialog.", "InvalidStateError");
            }
            return;
        }
        if (!FireDialogToggle("beforetoggle", cancelable: true, "closed", "open") || HasAttribute("open"))
        {
            return;
        }
        SetAttribute("open", string.Empty);
        _previouslyFocused = (Element?)Ctx.Wrap(OneFocus.FocusedElement(Ctx.Document));
        DialogFocusingSteps();
        QueueDialogToggle("closed", "open");
    }

    /// <summary>Implements <c>showModal()</c>: opens the dialog in the top layer; everything outside it becomes inert.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when open non-modally, not connected, or a showing popover.</exception>
    protected virtual partial void ShowModalCore()
    {
        if (HasAttribute("open"))
        {
            if (_isModal)
            {
                return;
            }
            throw new DomException("The dialog is already open as a non-modal dialog, and therefore cannot be opened as a modal dialog.", "InvalidStateError");
        }
        CheckCanShowModal();
        if (!FireDialogToggle("beforetoggle", cancelable: true, "closed", "open"))
        {
            return;
        }
        // HTML §4.11.4 show a modal dialog, step 6: what beforetoggle's listeners did to the dialog is checked again, and a dialog that
        // opened, left the document or became a showing popover is left alone without an error.
        if (HasAttribute("open") || !IsConnected || IsPopoverShowing)
        {
            return;
        }
        // HTML §4.11.4 show a modal dialog: a modal dialog takes the top layer's attention, so the showing auto popovers that are not its ancestors close first.
        HideAllPopoversUntil(NodeDocument, TopmostPopoverAncestor(null), onlyHints: false, focusPrevious: false, fireEvents: true);
        SetAttribute("open", string.Empty);
        _isModal = true;
        Doc.SetFormState(MNode, FormStateKind.Modal, true);
        NodeDocument.TopLayer.Add(this);
        Ctx.TopLayerChanged();
        _previouslyFocused = (Element?)Ctx.Wrap(OneFocus.FocusedElement(Ctx.Document));
        DialogFocusingSteps();
        QueueDialogToggle("closed", "open");
    }

    private void CheckCanShowModal()
    {
        if (!IsConnected)
        {
            throw new DomException("The element is not in a Document.", "InvalidStateError");
        }
        if (IsPopoverShowing)
        {
            throw new DomException("The dialog is a showing popover.", "InvalidStateError");
        }
    }

    /// <summary>Implements <c>close(returnValue)</c>.</summary>
    protected virtual partial void CloseCore(string? returnValue) => CloseDialog(returnValue);

    /// <summary>Implements <c>requestClose(returnValue)</c>: fires a cancelable <c>cancel</c> event and closes unless it is canceled.</summary>
    protected virtual partial void RequestCloseCore(string? returnValue)
    {
        if (!HasAttribute("open"))
        {
            return;
        }
        if (!Fire.Simple(this, "cancel", cancelable: true))
        {
            return;
        }
        CloseDialog(returnValue);
    }

    // HTML §4.11.4 "close the dialog".
    private void CloseDialog(string? result)
    {
        if (!HasAttribute("open"))
        {
            return;
        }
        FireDialogToggle("beforetoggle", cancelable: false, "open", "closed");
        if (!HasAttribute("open"))
        {
            return;
        }
        _closingViaAlgorithm = true;
        try
        {
            RemoveAttribute("open");
        }
        finally
        {
            _closingViaAlgorithm = false;
        }
        if (_isModal)
        {
            NodeDocument.TopLayer.Remove(this);
            _isModal = false;
            Doc.SetFormState(MNode, FormStateKind.Modal, null);
        }
        if (result is not null)
        {
            _returnValue = result;
        }
        var previous = _previouslyFocused;
        _previouslyFocused = null;
        QueueDialogToggle("open", "closed");
        if (previous is HTMLElement p && p.IsConnected)
        {
            p.FocusingSteps(preventScroll: false, focusVisible: null, autofocus: false);
        }
        NodeDocument.QueueElementTask(() => Fire.Simple(this, "close"));
    }

    // HTML §4.11.4 "dialog focusing steps": an autofocus descendant, else the first focusable descendant, else the dialog itself.
    internal void DialogFocusingSteps()
    {
        var control = HasAttribute("autofocus") ? MNode : FirstAutofocusDescendant(MNode);
        if (control.IsNull)
        {
            control = FirstFocusableDescendant(MNode);
        }
        if (control.IsNull)
        {
            control = MNode;
        }
        if (Ctx.Wrap(control) is HTMLElement el)
        {
            // A dialog with nothing to focus inside takes focus itself, though it is not a focusable area otherwise.
            Ctx.SelfFocusTarget = control == MNode ? MNode : default;
            try
            {
                if (!el.FocusingSteps(preventScroll: false, focusVisible: null, autofocus: false) && control == MNode && _isModal)
                {
                    // The page that edits text gives a dialog no focus of its own. What had focus is behind the modal dialog now and inert, so it
                    // loses it (HTML "focus fixup").
                    Ctx.InputLayout?.Blur();
                }
            }
            finally
            {
                Ctx.SelfFocusTarget = default;
            }
        }
        NodeDocument.MarkAutofocusProcessed();
    }

    private bool FireDialogToggle(string type, bool cancelable, string oldState, string newState) =>
        Fire.Dispatch(this, new ToggleEvent(type, new ToggleEventInit { Cancelable = cancelable, OldState = oldState, NewState = newState }));

    private void QueueDialogToggle(string oldState, string newState)
    {
        if (_pendingToggleOld is not null)
        {
            oldState = _pendingToggleOld;
        }
        _pendingToggleOld = oldState;
        int generation = ++_toggleGeneration;
        NodeDocument.QueueElementTask(() =>
        {
            if (generation != _toggleGeneration)
            {
                return;
            }
            _pendingToggleOld = null;
            FireDialogToggle("toggle", cancelable: false, oldState, newState);
        });
    }
}

/// <summary>The <c>details</c> element's toggle notification (HTML §4.11.1 "details notification task steps").</summary>
public partial class HTMLDetailsElement
{
    private bool? _lastNotifiedOpen;
    private int _toggleGeneration;

    /// <summary>Called when the <c>open</c> attribute changed: queues one <c>toggle</c> task, coalescing changes made before it runs.</summary>
    internal void OpenAttributeChanged(bool wasOpen)
    {
        _lastNotifiedOpen ??= wasOpen;
        int generation = ++_toggleGeneration;
        NodeDocument.QueueElementTask(() =>
        {
            if (generation != _toggleGeneration)
            {
                return;
            }
            bool old = _lastNotifiedOpen ?? false;
            bool now = HasAttribute("open");
            _lastNotifiedOpen = null;
            if (old == now)
            {
                return;
            }
            Fire.Dispatch(this, new ToggleEvent("toggle", new ToggleEventInit { OldState = old ? "open" : "closed", NewState = now ? "open" : "closed" }));
        });
    }
}

/// <summary>Mutation steps for HTML elements that react to attribute changes and removal.</summary>
internal sealed class HtmlHooks(DomHost owner) : MutationHooks
{
    /// <summary>Greater than zero while a DOM operation made by script or C# code is writing the tree; other writes come from the mutable layer's own behaviour (activation, parsing).</summary>
    [ThreadStatic]
    internal static int ScriptWriteDepth;

    // Nodes of a parsed fragment and clones arrive with their attributes in place, without attribute changes (DOM "insert", "clone").
    public override void CloningSteps(MutableNode copy, MutableNode source, bool subtree) => owner.ActivateHandlerAttributes(copy);

    public override void NodeAdopted(MutableNode oldNode, MutableNode newNode)
    {
        if (newNode.Kind == NodeKind.Element && oldNode.Document is { } old && DomHost.For(old) is { } from && !ReferenceEquals(from, owner))
        {
            owner.CarryDormantHandlers(from, oldNode, newNode);
        }
    }

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        if (ns == AttributeNamespace.None && localName.Length > 2 && localName[0] == 'o' && localName[1] == 'n'
            && element.Namespace is ElementNamespace.Html or ElementNamespace.Svg
            && EventHandlerNames.IsContentAttribute(localName, element.LocalName))
        {
            // HTML §8.1.8.1: an event handler content attribute is an event handler of its element (or, on body, of the Window).
            if (owner.MakesHandlers && owner.Wrap(element) is Element target)
            {
                EventHandlerAdapter.ContentAttributeChanged(target, localName[2..], value);
            }
            return;
        }
        if (ns != AttributeNamespace.None || element.Namespace != ElementNamespace.Html)
        {
            return;
        }
        switch (localName)
        {
            case "width" or "height" when element.LocalName == "canvas" && owner.Wrap(element) is HTMLCanvasElement canvas:
                canvas.SizeAttributeChanged();
                break;
            case "open" when element.LocalName == "dialog" && (oldValue is null) != (value is null) && owner.Wrap(element) is HTMLDialogElement dlg:
                dlg.OpenChanged(value is not null);
                break;
            case "open" when element.LocalName == "details" && (oldValue is null) != (value is null):
                if (owner.Wrap(element) is HTMLDetailsElement d)
                {
                    d.OpenAttributeChanged(wasOpen: oldValue is not null);
                    if (value is not null)
                    {
                        CloseNamedSiblings(d);
                    }
                }
                break;
            case "selected" when element.LocalName == "option" && owner.TryGetObject(element, out var oo) && oo is HTMLOptionElement option:
                option.OwnerSelect?.SelectednessChanged();
                break;
            case "multiple" or "size" when element.LocalName == "select" && owner.TryGetObject(element, out var so) && so is HTMLSelectElement select:
                select.SelectednessChanged();
                break;
            case "type" when element.LocalName == "input":
                owner.Invokers.Register(element);
                break;
            case "popover" when owner.TryGetObject(element, out var o) && o is HTMLElement { IsPopoverShowing: true } p:
                // HTML §6.12.1 popover attribute change steps: a change of the popover state hides the showing popover, with its events.
                if (HTMLElement.PopoverStateOf(oldValue) != HTMLElement.PopoverStateOf(value))
                {
                    p.HidePopoverCore(focusPrevious: true, fireEvents: true);
                }
                break;
        }
    }

    // HTML §4.11.1: opening a details element closes the others of its name group in the same tree.
    private static void CloseNamedSiblings(HTMLDetailsElement opened)
    {
        string name = opened.GetAttribute("name") ?? string.Empty;
        if (name.Length == 0)
        {
            return;
        }
        var root = opened.MNode.GetRootNode();
        for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (n.Kind == NodeKind.Element && n.LocalName == "details" && n != opened.MNode && n.GetAttribute("name") == name && n.HasAttribute("open"))
            {
                n.RemoveAttribute("open");
            }
        }
    }

    public override void InsertionSteps(MutableNode inserted)
    {
        owner.Invokers.Register(inserted);
        owner.Hyperlinks.Register(inserted);
        owner.ActivateHandlerAttributes(inserted);
        // A range value a script set while the control was detached (a template's content, before its shadow root is attached) could not reach
        // the renderer then: it goes when the control joins the document.
        if (inserted.Kind == NodeKind.Element && inserted.LocalName == "input" && inserted.IsConnected && owner.TryGetObject(inserted, out var input)
            && input is HTMLInputElement { Type: "range", DirtyTextValue: { } rangeValue } range)
        {
            TextControlSync.PushValue(range, rangeValue);
        }
        // An option that comes into a select asks it to run its selectedness setting algorithm. One that only moves along with its select,
        // appended or moved as a whole, does not: a select that script set to have nothing selected stays so.
        if (inserted.Kind == NodeKind.Element && inserted.Namespace == ElementNamespace.Html && inserted.LocalName == "option"
            && owner.Wrap(inserted) is HTMLOptionElement { OwnerSelect: { } select } added)
        {
            if (!ReferenceEquals(added.ListedIn, select))
            {
                added.ListedIn = select;
                select.SelectednessChanged();
            }
            if (inserted.IsConnected)
            {
                select.PushInsertedSelectedness(added);
            }
        }
    }

    private static bool IsShadowIncludingInclusiveDescendant(MutableNode node, MutableNode ancestor)
    {
        for (var n = node; !n.IsNull; n = n.Kind == NodeKind.ShadowRoot ? n.Host : n.Parent)
        {
            if (n == ancestor)
            {
                return true;
            }
        }
        return false;
    }

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
    {
        if (!oldParent.IsNull && removed.Kind == NodeKind.Element && removed.LocalName is "option" or "optgroup" && owner.TryGetObject(oldParent, out var parent))
        {
            (parent as HTMLSelectElement ?? (parent as HTMLOptGroupElement)?.ParentNode as HTMLSelectElement)?.SelectednessChanged();
        }
        if (!oldParent.IsNull && removed.Kind == NodeKind.Element && removed.LocalName is "option" or "optgroup")
        {
            // Out of its select: coming back asks for a reset again.
            for (var n = removed; !n.IsNull; n = DomHost.NextInTree(n, removed))
            {
                if (n.Kind == NodeKind.Element && n.LocalName == "option" && owner.TryGetObject(n, out var left) && left is HTMLOptionElement gone)
                {
                    gone.ListedIn = null;
                }
            }
        }
        // HTML §6.12.? and §4.11.4 removing steps: a showing popover hides without events; a modal dialog leaves the top layer.
        // The steps run for every descendant too, so a showing popover inside the removed subtree hides.
        if (removed.Kind == NodeKind.Element && owner.DocumentObject.TopLayer.Count > 0)
        {
            foreach (var e in owner.DocumentObject.TopLayer.ToArray())
            {
                if (e is HTMLElement { IsPopoverShowing: true } p && IsShadowIncludingInclusiveDescendant(p.MNode, removed))
                {
                    p.HidePopoverCore(focusPrevious: false, fireEvents: false);
                }
                if (e is HTMLDialogElement d && IsShadowIncludingInclusiveDescendant(d.MNode, removed))
                {
                    d.LeaveTopLayerOnRemoval();
                }
            }
        }

        if (removed.Kind == NodeKind.Element && owner.DocumentObject.FullscreenElements.Count > 0)
        {
            Fullscreen.Removed(owner.DocumentObject, removed);
        }
    }
}
