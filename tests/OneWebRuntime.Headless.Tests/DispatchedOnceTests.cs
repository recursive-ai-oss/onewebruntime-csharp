using System.Linq;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// The renderer fires events of its own for input and for state it is told about, and the platform fires events for the same specification
// steps. Each step's event has to reach the page once.
public sealed class DispatchedOnceTests
{
    private const string Recorder = """
        <style>body{margin:0} input,textarea,button,summary{display:block;width:100px;height:20px;margin:0;padding:0;border:0} dialog,[popover]{width:100px}</style>
        <script>
        window.log = [];
        for (const t of ['select','selectionchange','beforetoggle','toggle','cancel','close','submit','formdata','reset','invalid','input','change','beforeinput','click']) {
          document.addEventListener(t, e => log.push(t + ':' + (e.target.id || e.target.nodeName.replace('#document', 'doc'))), true);
        }
        </script>
        """;

    private static HeadlessPage Open(string body) => Pages.Open(Recorder + body);

    // Runs script, lets the queued tasks and a frame run, and returns what was logged since the last call.
    private static string Take(HeadlessPage page, string script = "")
    {
        if (script.Length > 0)
        {
            page.RunOnLoop(() => { _ = page.Script.Engine.Evaluate(script); });
        }
        page.AdvanceTime(100);
        return page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate("log.splice(0).join(' ')")));
    }

    private static string Act(HeadlessPage page, System.Action<PageInput> steps)
    {
        page.Interact(steps);
        return Take(page);
    }

    [Fact]
    public void Script_selection_of_a_text_control_fires_one_event_from_a_task()
    {
        using HeadlessPage page = Open("<input id=i value=hello>");
        Take(page);
        Assert.Equal(1, Count(Take(page, "i.setSelectionRange(1, 3)"), "select:i"));
        Assert.Equal(0, Count(Take(page, "i.setSelectionRange(1, 3)"), "select:i"));
        Assert.Equal(1, Count(Take(page, "i.select()"), "select:i"));
        // Not fired inside the call (HTML "set the selection range" queues it).
        Assert.Equal("", page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate("i.selectionStart = 2; log.join(' ')"))));
        Assert.Equal(1, Count(Take(page), "select:i"));
    }

    [Fact]
    public void Script_selection_of_document_text_fires_one_selectionchange()
    {
        using HeadlessPage page = Open("<p id=p>some text</p>");
        Take(page);
        Assert.Equal("selectionchange:doc", Take(page, "getSelection().setBaseAndExtent(p.firstChild, 0, p.firstChild, 4)"));
        Assert.Equal("selectionchange:doc", Take(page, "getSelection().removeAllRanges()"));
    }

    [Fact]
    public void Typing_and_selecting_by_key_fires_each_event_once()
    {
        using HeadlessPage page = Open("<input id=i>");
        Act(page, i => i.ClickAt(5, 5));
        string typed = Act(page, i => i.PressKey("a"));
                Assert.Equal(1, Count(typed, "beforeinput:i"));
        Assert.Equal(1, Count(typed, "input:i"));
        Assert.True(Count(typed, "selectionchange:i") <= 1, typed);
        string selected = Act(page, i => i.PressKey("a", InputModifiers.Control));
        Assert.Equal(1, Count(selected, "select:i"));
    }

    [Fact]
    public void Moving_the_caret_in_an_editing_host_fires_one_selectionchange()
    {
        using HeadlessPage page = Open("<div id=e contenteditable style='font:16px/20px monospace'>some words here</div>");
        Take(page);
        Act(page, i => i.ClickAt(30, 10));
        Assert.Equal(1, Count(Act(page, i => i.PressKey("ArrowRight", InputModifiers.Shift)), "selectionchange:doc"));
        Assert.Equal(1, Count(Act(page, i => i.PressKey("x")), "selectionchange:doc"));
    }

    [Fact]
    public void A_submit_button_fires_submit_and_formdata_once()
    {
        using HeadlessPage page = Open("<form id=f onsubmit='' action=/x><input name=a value=1><button id=b>go</button></form>");
        Take(page);
        Assert.Equal("click:b submit:f formdata:f", Act(page, i => i.ClickAt(5, 25)));
    }

    [Fact]
    public void Constraint_validation_and_reset_fire_once()
    {
        using HeadlessPage page = Open("<form id=f><input id=i required><button id=b>go</button><button id=r type=reset>reset</button></form>");
        Take(page);
        // Reporting the invalid field focuses it, which places the caret in it (its selectionchange) and moves the document selection to the field (the
        // document's own).
        Assert.Equal("click:b invalid:i selectionchange:i selectionchange:doc", Act(page, i => i.ClickAt(5, 25)));
        Assert.Equal("click:r reset:f", Act(page, i => i.ClickAt(5, 45)));
    }

    [Fact]
    public void A_modal_dialog_closed_by_Escape_fires_cancel_and_close_once()
    {
        using HeadlessPage page = Open("<dialog id=d><button id=b>ok</button></dialog>");
        Take(page);
        Assert.Equal("beforetoggle:d toggle:d", Take(page, "d.showModal()"));
        Assert.Equal("cancel:d beforetoggle:d toggle:d close:d", Act(page, i => i.PressKey("Escape")));
    }

    [Fact]
    public void An_auto_popover_toggles_once_by_button_Escape_and_outside_press()
    {
        using HeadlessPage page = Open("<button id=b popovertarget=q>open</button><div id=q popover style='inset:100px auto auto 100px;margin:0'>pop</div>");
        Take(page);
        Assert.Equal("click:b beforetoggle:q toggle:q", Act(page, i => i.ClickAt(5, 5)));
        Assert.Equal("beforetoggle:q toggle:q", Act(page, i => i.PressKey("Escape")));
        Act(page, i => i.ClickAt(5, 5));
        // Light dismissal comes with the release of the pointer, before the click (HTML "light dismiss open popovers").
        Assert.Equal("beforetoggle:q click:BODY toggle:q", Act(page, i => i.ClickAt(300, 300)).Replace("click:HTML", "click:BODY"));
    }

    [Fact]
    public void A_details_summary_toggles_once()
    {
        using HeadlessPage page = Open("<details id=d><summary id=s>more</summary>text</details>");
        Take(page);
        Assert.Equal("click:s toggle:d", Act(page, i => i.ClickAt(5, 5)));
    }

    private static int Count(string log, string entry) => log.Split(' ').Count(e => e == entry);
}
