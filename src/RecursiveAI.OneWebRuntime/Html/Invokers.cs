using System;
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
internal sealed class InvokerActivation(DomHost owner) : ActivationBehavior
{
    /// <summary>Whether an element can be an invoker: a <c>button</c>, or an <c>input</c> of the button, submit, reset or image type.</summary>
    public static bool CanInvoke(MutableNode n) => n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html &&
        (n.LocalName == "button" ||
         (n.LocalName == "input" && (n.GetAttribute("type") ?? string.Empty).ToLowerInvariant() is "button" or "submit" or "reset" or "image"));

    /// <summary>Registers the behaviour on <paramref name="n"/> when it can be an invoker.</summary>
    public void Register(MutableNode n)
    {
        if (CanInvoke(n))
        {
            n.SetActivationBehavior(this);
        }
    }

    public override void Activate(MutableNode element, DomEvent e)
    {
        if (!CanInvoke(element) || owner.Wrap(element) is not HTMLElement invoker)
        {
            return;
        }
        // The input type can change after registration; CanInvoke is re-checked above. A disabled control does not invoke.
        if (invoker.IsDisabledFormControl)
        {
            return;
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
            return;
        }
        // Workaround: OneRender runs popover and command buttons itself after an uncanceled click, which would undo what happens here; it has no
        // switch for that, so the click is marked handled once every listener has run.
        if (e.IsTrusted && (invoker.HasAttribute("popovertarget") || invoker.HasAttribute("commandfor")))
        {
            e.PreventDefault();
        }
        if (invoker is HTMLButtonElement button && button.CommandForElement is { } commandTarget)
        {
            RunCommand(button, commandTarget);
            return;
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
        if (!custom && !builtIn)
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
