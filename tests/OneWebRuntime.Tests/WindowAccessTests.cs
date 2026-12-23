using System;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// What one window can read of another, and what it is told about it.
public sealed class WindowAccessTests
{
    private static TargetNavigationTests.Rig Framed()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Page("/blank", "<p>");
        rig.Page("https://other.test/next?token=secret", "<script>history.replaceState('private', '')</script>");
        return rig.Start("<iframe id=f src=/blank></iframe>");
    }

    [Fact]
    public void A_location_or_history_held_across_a_navigation_to_another_origin_says_nothing()
    {
        var rig = Framed();
        rig.Script("var f = document.getElementById('f'), heldLocation = f.contentWindow.location, heldHistory = f.contentWindow.history;");
        rig.Script("f.src = 'https://other.test/next?token=secret';");

        foreach (string read in new[] { "heldLocation.href", "heldLocation.search", "heldHistory.state", "heldHistory.length" })
        {
            rig.Script($"var answer; try {{ answer = String({read}); }} catch (e) {{ answer = e.name; }}");
            Assert.Equal("SecurityError", rig.Eval("answer"));
        }
    }

    [Fact]
    public void A_cross_origin_window_gives_accessor_descriptors_and_refuses_the_rest()
    {
        var rig = Framed();
        rig.Script("var f = document.getElementById('f'); f.src = 'https://other.test/next?token=secret';");

        rig.Script("""
            var answer = (() => {
              const w = f.contentWindow, d = k => Object.getOwnPropertyDescriptor(w, k);
              const href = Object.getOwnPropertyDescriptor(w.location, 'href');
              const name = run => { try { run(); return 'none'; } catch (e) { return e.name; } };
              return [typeof d('parent').get, d('parent').enumerable, typeof d('postMessage').value, typeof href.get, typeof href.set,
                name(() => w.location.href), name(() => { Object.create(w).location = '/x'; })].join();
            })()
            """);

        Assert.Equal("function,false,function,undefined,function,SecurityError,TypeError", rig.Eval("answer"));
    }

    [Fact]
    public void Before_unload_is_asked_of_frames_too()
    {
        var rig = new TargetNavigationTests.Rig { Leave = false };
        rig.Page("/child", "<script>onbeforeunload = e => { parent.localStorage.setItem('asked', 'yes'); e.preventDefault(); }</script>");
        rig.Page("/away", "<p>away");
        rig.Start("<iframe src=/child></iframe>");
        rig.Script("location.href = '/away';");

        Assert.Equal("yes", rig.Eval("localStorage.getItem('asked')"));
    }

    [Fact]
    public void A_popup_has_no_bars_and_a_document_that_listens_hears_storage()
    {
        var rig = new TargetNavigationTests.Rig { AllowsPopups = true };
        rig.Page("/child", "<script>localStorage.setItem('k', String(locationbar.visible))</script>");
        rig.Start("<script>var heard; onstorage = e => heard = e.newValue; open('/child', '_blank', 'popup')</script>");

        Assert.Equal("false,true", rig.Eval("heard + ',' + locationbar.visible"));
    }

    [Fact]
    public void Elements_are_named_properties_of_the_window()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Start("<img name=one><form name=two></form><embed name=two><div name=three></div>");

        Assert.Equal("IMG,2,undefined", rig.Eval("[one.tagName, two.length, typeof window.three].join()"));
    }

    [Fact]
    public void With_scripting_off_noscript_in_a_new_window_holds_elements()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var host = new WebHost
        {
            Clock = clock,
            Scheduler = clock,
            SynchronizationContext = new ManualSynchronizationContext(),
            Resolver = new TestResolver(),
            Settings = new PageSettings { ScriptingEnabled = false },
        };
        var document = Navigable.Create(host).ActiveContext.DocumentObject!;
        var noscript = (HTMLElement)document.CreateElement("noscript");
        noscript.InnerHTML = "<div></div>";

        Assert.Equal(1u, noscript.ChildElementCount);
    }

    [Fact]
    public void A_host_can_cancel_a_file_selection_of_an_input_outside_the_document()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Start("<p>");
        rig.Script("var input = document.createElement('input'), got; input.type = 'file'; input.oncancel = e => got = e.isTrusted + ',' + e.bubbles; window.input = input;");
        var input = (HTMLInputElement)((RecursiveAI.OneEcma.JsHostObject)rig.Main.ActiveContext.Realm.Js.Evaluate("input").AsObject!).Target!;
        input.CancelFileSelection();

        Assert.Equal("true,true", rig.Eval("got"));
    }
}
