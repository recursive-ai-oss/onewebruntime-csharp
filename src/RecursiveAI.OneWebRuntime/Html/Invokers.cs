using System;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Activation behaviour of invoker buttons: the popover target attribute activation behaviour (HTML §6.12.? "popover target attribute
/// activation behavior") and the command steps for <c>commandfor</c>/<c>command</c>. It runs after OneHtml's own button behaviour
/// (form submission and reset) and only when no listener canceled the click.
/// </summary>
/// <remarks>
/// A button, input, label or summary that is inside a link and has nothing of its own to do with a click leaves the link to be followed, as
/// browsers do. DOM §2.9 gives such an element the click's one activation behaviour all the same, so this behaviour follows the link for it: a
/// button that submits or resets no form (after its popover or command action, if it has one), an input other than a checkbox, radio button,
/// colour or file control, a label with no control, and a summary that does not toggle anything.
/// </remarks>
internal sealed class InvokerActivation(DomHost owner) : ActivationBehavior
{
    /// <summary>Whether an element can be an invoker: a <c>button</c>, or an <c>input</c> of the button, submit, reset or image type.</summary>
    public static bool CanInvoke(MutableNode n) => n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html &&
        (n.LocalName == "button" ||
         (n.LocalName == "input" && (n.GetAttribute("type") ?? string.Empty).ToLowerInvariant() is "button" or "submit" or "reset" or "image"));

    // The link around the element when the click set out: a listener may move or remove the element before the behaviour runs.
    private readonly ConditionalWeakTable<DomEvent, StrongBox<MutableNode>> _linkAround = new();

    /// <summary>Registers the behaviour on <paramref name="n"/> when it can be an invoker or can hand a click on to a link.</summary>
    public void Register(MutableNode n)
    {
        if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName is "button" or "input" or "label" or "summary" && !KeepsItsClicks(n))
        {
            n.SetActivationBehavior(this);
        }
    }

    // Inputs that never hand a click on and never invoke are left without this behaviour.
    private static bool KeepsItsClicks(MutableNode n) =>
        n.LocalName == "input" && (n.GetAttribute("type") ?? string.Empty).ToLowerInvariant() is "checkbox" or "radio" or "color" or "file";

    public override object? LegacyPreActivation(MutableNode element, DomEvent e)
    {
        // Only a bubbling click reaches a link above the element.
        if (e.Bubbles && HyperlinkActivation.LinkAround(element) is { IsNull: false } link)
        {
            _linkAround.AddOrUpdate(e, new StrongBox<MutableNode>(link));
        }
        else
        {
            _linkAround.Remove(e);
        }
        return null;
    }

    public override void Activate(MutableNode element, DomEvent e)
    {
        if (owner.Wrap(element) is not HTMLElement control)
        {
            return;
        }
        // Read before the popover or command action, whose listeners may dispatch this event again.
        MutableNode link = _linkAround.TryGetValue(e, out var found) ? found.Value : default;
        bool trusted = e.IsTrusted;
        int pressed = (e as MouseEvent)?.Button ?? 0;
        EventModifiers modifiers = (e as MouseEvent)?.Modifiers ?? EventModifiers.None;
        if (!ActOnItsOwn(control, e) && !link.IsNull)
        {
            owner.Hyperlinks.FollowFrom(link, trusted, bubbles: true, pressed, modifiers);
        }
    }

    // Runs what the element does with the click beyond OneHtml's part, and answers whether a link around it is left alone.
    private static bool ActOnItsOwn(HTMLElement control, DomEvent e)
    {
        switch (control)
        {
            case HTMLLabelElement label:
                // A label with a control passes the click there, unless the click was on the control itself.
                return Forms.LabeledControl(label) is { } labeled && !(e.Target.IsNode && IsInclusiveDescendant(e.Target.Node, labeled.MNode));
            case HTMLInputElement { Type: "checkbox" or "radio" or "color" or "file" }:
                return true;
            case HTMLButtonElement or HTMLInputElement:
                return Invoke(control);
            default:
                return control.TogglesDetails;
        }
    }

    private static bool IsInclusiveDescendant(MutableNode node, MutableNode ancestor)
    {
        while (!node.IsNull && node != ancestor)
        {
            node = node.Parent;
        }
        return !node.IsNull;
    }

    // True when the button submitted or reset its form. A popover or command action leaves a link around the button to be followed as well.
    private static bool Invoke(HTMLElement invoker)
    {
        // The input type can change after registration, so it is looked at now. A disabled control does not invoke.
        if (!CanInvoke(invoker.MNode) || invoker.IsDisabledFormControl)
        {
            return false;
        }
        // HTML §4.10.6 button activation behavior: a submit or reset button with a form owner submits or resets it, and does nothing else.
        bool formButton = invoker switch
        {
            HTMLButtonElement b => b.Type is "submit" or "reset",
            HTMLInputElement i => i.Type is "submit" or "reset" or "image",
            _ => false,
        };
        if (formButton && Forms.FormOwner(invoker) is not null)
        {
            return true;
        }
        // HTML button activation behavior: in a form, a button with command or commandfor and no type does nothing at all.
        if (invoker is HTMLButtonElement { IsAutoCommandButton: true } && Forms.FormOwner(invoker) is not null)
        {
            return false;
        }
        if (invoker is HTMLButtonElement button && button.CommandForElement is { } commandTarget)
        {
            RunCommand(button, commandTarget);
            return false;
        }
        Element? target = invoker switch
        {
            HTMLButtonElement b => b.PopoverTargetElement,
            HTMLInputElement i => i.PopoverTargetElement,
            _ => null,
        };
        if (target is HTMLElement popover)
        {
            PopoverTargetActivation(invoker, popover);
        }
        return false;
    }

    // HTML "popover target attribute activation behavior".
    private static void PopoverTargetActivation(HTMLElement node, HTMLElement target)
    {
        if (target.PopoverStateKeyword is null)
        {
            return;
        }
        string action = node switch
        {
            HTMLButtonElement b => b.PopoverTargetAction,
            HTMLInputElement i => i.PopoverTargetAction,
            _ => "toggle",
        };
        bool showing = target.IsPopoverShowing;
        if ((action == "hide" && !showing) || (action == "show" && showing))
        {
            return;
        }
        if (showing)
        {
            target.HidePopover();
        }
        else
        {
            target.ShowPopover(new ShowPopoverOptions { Source = node });
        }
    }

    // HTML invoker commands: fire "command" at the target, then the built-in action when the command is one and the event was not canceled.
    private static void RunCommand(HTMLButtonElement button, Element target)
    {
        string raw = button.GetAttribute("command") ?? string.Empty;
        string lower = raw.ToLowerInvariant();
        bool custom = raw.StartsWith("--", StringComparison.Ordinal);
        bool builtIn = lower is "toggle-popover" or "show-popover" or "hide-popover" or "show-modal" or "close" or "request-close";
        // A built-in command fires only on the elements it is for: popover commands on HTML elements, dialog commands on dialogs.
        bool applies = custom || (builtIn && (lower.EndsWith("-popover", StringComparison.Ordinal) ? target is HTMLElement : target is HTMLDialogElement));
        if (!applies)
        {
            return;
        }
        var ev = new CommandEvent("command", new CommandEventInit { Source = button, Command = raw, Cancelable = true, Composed = true });
        if (!Fire.Dispatch(target, ev) || custom)
        {
            return;
        }
        if (target is not HTMLElement t)
        {
            return;
        }
        switch (lower)
        {
            case "toggle-popover" or "show-popover" or "hide-popover":
                if (t.PopoverStateKeyword is null)
                {
                    return;
                }
                bool showing = t.IsPopoverShowing;
                if (lower == "show-popover" && !showing)
                {
                    t.ShowPopover(new ShowPopoverOptions { Source = button });
                }
                else if (lower == "hide-popover" && showing)
                {
                    t.HidePopover();
                }
                else if (lower == "toggle-popover")
                {
                    if (showing)
                    {
                        t.HidePopover();
                    }
                    else
                    {
                        t.ShowPopover(new ShowPopoverOptions { Source = button });
                    }
                }
                break;
            case "show-modal" when t is HTMLDialogElement d && !d.HasAttribute("open"):
                d.ShowModal();
                break;
            case "close" when t is HTMLDialogElement d && d.HasAttribute("open"):
                d.Close(null);
                break;
            case "request-close" when t is HTMLDialogElement d && d.HasAttribute("open"):
                d.RequestClose(null);
                break;
        }
    }
}
