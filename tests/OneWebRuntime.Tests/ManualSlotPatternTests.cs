using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The DOM operations a vanilla tabbed container from npm performs while it sets itself up (manual slot assignment, <c>closest</c> by tag name, element-list iteration).</summary>
public sealed class ManualSlotPatternTests
{
    private static ScriptWorld Make() =>
        new("<tab-container id=t><button role=tab id=a>A</button><button role=tab id=b>B</button><div role=tabpanel id=pa>PA</div><div role=tabpanel id=pb hidden>PB</div></tab-container>");

    [Fact]
    public void Closest_by_the_upper_case_tag_name_matches_a_custom_element()
    {
        var w = Make();
        Assert.Equal("TAB-CONTAINER", w.Eval("document.getElementById('t').tagName"));
        Assert.Equal("t", w.Eval("document.getElementById('pa').closest(document.getElementById('t').tagName).id"));
        Assert.Equal("2", w.Eval("String(Array.from(document.getElementById('t').querySelectorAll('[role=\"tabpanel\"]')).filter(p => p.closest('TAB-CONTAINER') === document.getElementById('t')).length)"));
    }

    [Fact]
    public void Manual_slot_assignment_assigns_and_the_children_iterate()
    {
        var w = Make();
        const string setup = """
            const host = document.getElementById('t');
            const root = host.attachShadow({ mode: 'open', slotAssignment: 'manual' });
            const tabs = document.createElement('slot'); tabs.setAttribute('name', 'tablist');
            const panel = document.createElement('slot'); panel.setAttribute('name', 'panel');
            root.replaceChildren(tabs, panel);
            tabs.assign(...[...host.children].filter(e => e.matches('[role=tab]')));
            panel.assign(host.querySelector('#pa'));
            [tabs.assignedNodes().length, panel.assignedNodes().length, panel.assignedNodes()[0].id, host.shadowRoot.querySelector('slot[name=panel]') === panel].join('|')
            """;
        Assert.Equal("2|1|pa|true", w.Eval(setup));
    }

    [Fact]
    public void Diagnose_clear_kept_after_throw()
    {
        var w = Make();
        var report = new System.Text.StringBuilder();
        var fn = w.Engine.Evaluate("(function(){ throw new RangeError('x'); })");
        foreach (var how in new[] { "engine.Call", "realm.Js.Call" })
        {
            try
            {
                if (how == "engine.Call") w.Engine.Call(fn, RecursiveAI.OneEcma.JsValue.Undefined);
                else w.Context.Realm.Js.Call(fn, RecursiveAI.OneEcma.JsValue.Undefined);
            }
            catch (System.Exception e) { report.Append(how + " threw " + e.GetType().Name + "; "); }
            try { w.Engine.ClearKeptObjects(); report.Append("clear ok; "); }
            catch (System.Exception e) { report.Append("clear threw " + e.GetType().Name + "; "); }
        }
        System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "diag-clear-kept.txt"), report.ToString());
    }
}
