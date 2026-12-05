using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.HtmlBehaviour;

public sealed class DialogPopoverFocusTests
{
    [Fact]
    public void ShowModal_close_and_cancel_events()
    {
        var (d, _, _) = HtmlFixture.Make("<dialog id=dlg><button id=ok>ok</button></dialog><button id=outside>x</button>");
        var dlg = d.Get<HTMLDialogElement>("dlg");
        var log = dlg.Log("beforetoggle", "toggle", "cancel", "close");
        Assert.False(dlg.Open);
        dlg.ShowModal();
        Assert.True(dlg.Open);
        dlg.ShowModal();
        Assert.Throws<WebDomException>(() => dlg.Show());
        Assert.Contains("beforetoggle@dlg", log);
        dlg.Close_("done");
        Assert.False(dlg.Open);
        Assert.Equal("done", dlg.ReturnValue);
        Assert.Contains("close@dlg", log);
    }

    [Fact]
    public void RequestClose_fires_a_cancelable_cancel_event()
    {
        var (d, _, _) = HtmlFixture.Make("<dialog id=dlg open>x</dialog>");
        var dlg = d.Get<HTMLDialogElement>("dlg");
        bool prevent = true;
        dlg.AddEventListener("cancel", DomFixture.L(e =>
        {
            if (prevent)
            {
                e.PreventDefault();
            }
        }));
        dlg.RequestClose(null);
        Assert.True(dlg.Open);
        prevent = false;
        dlg.RequestClose("r");
        Assert.False(dlg.Open);
        Assert.Equal("r", dlg.ReturnValue);
    }

    [Fact]
    public void Dialog_show_on_a_disconnected_dialog_throws()
    {
        var (d, _, _) = HtmlFixture.Make("");
        var dlg = (HTMLDialogElement)d.CreateElement("dialog");
        Assert.Throws<WebDomException>(() => dlg.ShowModal());
    }

    [Fact]
    public void Popover_show_hide_toggle_and_validation()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=p popover>hi</div><div id=plain></div>");
        var p = d.Get<HTMLElement>("p");
        var log = p.Log("beforetoggle", "toggle");
        p.ShowPopover();
        Assert.True(p.IsPopoverShowing);
        p.ShowPopover(); // already showing: nothing happens, no events
        Assert.False(p.TogglePopover(default(Union<TogglePopoverOptions, bool>?)));
        Assert.False(p.IsPopoverShowing);
        p.HidePopover();
        Assert.Throws<WebDomException>(() => d.Get<HTMLElement>("plain").ShowPopover());
        Assert.Equal(["beforetoggle@p", "toggle@p", "beforetoggle@p", "toggle@p"], log);
    }

    [Fact]
    public void Auto_popovers_close_siblings_and_light_dismiss()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=a popover></div><div id=b popover></div><div id=m popover=manual></div>");
        var a = d.Get<HTMLElement>("a");
        var b = d.Get<HTMLElement>("b");
        var m = d.Get<HTMLElement>("m");
        a.ShowPopover();
        m.ShowPopover();
        b.ShowPopover();
        Assert.False(a.IsPopoverShowing);
        Assert.True(m.IsPopoverShowing);
        d.LightDismissPopovers(null);
        Assert.False(b.IsPopoverShowing);
        Assert.True(m.IsPopoverShowing);
    }

    [Fact]
    public void Popovertarget_invoker_toggles_shows_and_hides()
    {
        var (d, _, _) = HtmlFixture.Make("<button id=t popovertarget=p>t</button><button id=s popovertarget=p popovertargetaction=show>s</button><button id=h popovertarget=p popovertargetaction=hide>h</button><input type=button id=i popovertarget=p><div id=p popover></div><button id=off popovertarget=p disabled></button>");
        var p = d.Get<HTMLElement>("p");
        var source = new List<Element?>();
        p.AddEventListener("toggle", DomFixture.L(e => source.Add(((ToggleEvent)e).Source)));
        d.Get<HTMLElement>("t").Click_();
        Assert.True(p.IsPopoverShowing);
        d.Get<HTMLElement>("s").Click_();
        Assert.True(p.IsPopoverShowing);
        d.Get<HTMLElement>("h").Click_();
        Assert.False(p.IsPopoverShowing);
        d.Get<HTMLElement>("h").Click_();
        d.Get<HTMLElement>("off").Click_();
        Assert.False(p.IsPopoverShowing);
        d.Get<HTMLElement>("i").Click_();
        Assert.True(p.IsPopoverShowing);
        Assert.Equal(d.GetElementById("t"), source[0]);
    }

    [Fact]
    public void Popovertarget_invoker_works_on_buttons_inserted_later()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=p popover></div><div id=host></div>");
        d.Get<HTMLElement>("host").InnerHTML = "<button id=late popovertarget=p></button>";
        d.Get<HTMLElement>("late").Click_();
        Assert.True(d.Get<HTMLElement>("p").IsPopoverShowing);
    }

    [Fact]
    public void Commandfor_fires_command_event_then_runs_the_built_in_action()
    {
        var (d, _, _) = HtmlFixture.Make("<button id=b commandfor=dlg command=show-modal></button><button id=c commandfor=dlg command=close></button><button id=x commandfor=dlg command=--mine></button><button id=bad commandfor=dlg command=nonsense></button><dialog id=dlg></dialog>");
        var dlg = d.Get<HTMLDialogElement>("dlg");
        var seen = new List<string>();
        dlg.AddEventListener("command", DomFixture.L(e => seen.Add(((CommandEvent)e).Command + ":" + ((CommandEvent)e).Source!.Id)));
        d.Get<HTMLElement>("b").Click_();
        Assert.True(dlg.Open);
        d.Get<HTMLElement>("c").Click_();
        Assert.False(dlg.Open);
        d.Get<HTMLElement>("x").Click_();
        d.Get<HTMLElement>("bad").Click_();
        Assert.Equal(["show-modal:b", "close:c", "--mine:x"], seen);
    }

    [Fact]
    public void Canceling_the_command_event_skips_the_action()
    {
        var (d, _, _) = HtmlFixture.Make("<button id=b commandfor=p command=show-popover></button><div id=p popover></div>");
        var p = d.Get<HTMLElement>("p");
        p.AddEventListener("command", DomFixture.L(e => e.PreventDefault()));
        d.Get<HTMLElement>("b").Click_();
        Assert.False(p.IsPopoverShowing);
    }

    [Fact]
    public void Focus_moves_with_events_in_spec_order()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=a><input id=b>");
        var a = d.Get<HTMLElement>("a");
        var b = d.Get<HTMLElement>("b");
        var log = new List<string>();
        foreach (var el in new[] { a, b })
        {
            var x = el;
            foreach (var t in new[] { "focus", "focusin", "blur", "focusout" })
            {
                string type = t;
                x.AddEventListener(type, DomFixture.L(e => log.Add(type + "@" + x.Id)));
            }
        }
        a.Focus_();
        Assert.Same(a, d.ActiveElement);
        b.Focus_();
        Assert.Same(b, d.ActiveElement);
        Assert.Equal(["focus@a", "focusin@a", "blur@a", "focusout@a", "focus@b", "focusin@b"], log);
        b.Blur_();
        Assert.Same(d.Body, d.ActiveElement);
    }

    [Fact]
    public void Tabindex_makes_elements_focusable_and_negative_removes_them_from_the_order()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=a tabindex=0></div><div id=b tabindex=-1></div><div id=c></div>");
        d.Get<HTMLElement>("c").Focus_();
        Assert.Same(d.Body, d.ActiveElement);
        d.Get<HTMLElement>("b").Focus_();
        Assert.Equal("b", d.ActiveElement!.Id);
        d.Get<HTMLElement>("a").Focus_();
        Assert.Equal("a", d.ActiveElement!.Id);
    }

    [Fact]
    public void ActiveElement_is_retargeted_across_shadow_roots()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=host></div>");
        var host = d.Get<HTMLElement>("host");
        var root = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        root.InnerHTML = "<input id=inner>";
        ((HTMLElement)root.GetElementById("inner")!).Focus_();
        Assert.Same(host, d.ActiveElement);
        Assert.Equal("inner", root.ActiveElement!.Id);
    }

    [Fact]
    public void DelegatesFocus_sends_host_focus_to_the_first_focusable_descendant()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=host></div>");
        var host = d.Get<HTMLElement>("host");
        var root = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open, DelegatesFocus = true });
        root.InnerHTML = "<span>x</span><input id=first><input id=second>";
        host.Focus_();
        Assert.Same(host, d.ActiveElement);
        Assert.Equal("first", root.ActiveElement!.Id);
    }

    [Fact]
    public void Autofocus_is_applied_when_the_flush_runs()
    {
        var (d, _, _) = HtmlFixture.Make("<input id=a><input id=b autofocus>");
        d.FlushAutofocusCandidates();
        Assert.Equal("b", d.ActiveElement!.Id);
    }
}
