using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// What the user chooses in a select is the element's selectedness (HTML §4.10.7), so script and form submission see it.
public sealed class SelectChoiceTests
{
    private const string Body = """
        <style>body{margin:0} select{display:block;width:100px;height:40px;margin:0;font:16px/20px monospace} #m,#z{height:auto}</style>
        <form id=f>
        <select id=a name=a><option>one<option>two<option>three</select>
        <select id=m name=m multiple size=3><option>one<option>two<option>three</select>
        <select id=z name=z size=3><option>one<option>two<option>three</select>
        </form>
        <script>
        window.log = [];
        f.addEventListener('input', e => log.push('input:' + [...e.target.selectedOptions].map(o => o.text)));
        f.addEventListener('change', e => log.push('change:' + e.target.value + ':' + e.target.selectedIndex));
        </script>
        """;

    private static string Read(HeadlessPage page, string script)
    {
        page.AdvanceTime(100);
        return page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
    }

    private const string Sent = "log.splice(0).join(' ') + ' | ' + new URLSearchParams(new FormData(f))";

    [Fact]
    public void A_key_on_a_drop_down_chooses_the_option_for_script_and_form()
    {
        using HeadlessPage page = Pages.Open(Body);
        Read(page, "a.focus()");
        page.Interact(i => i.PressKey("ArrowDown"));
        Assert.Equal("input:two change:two:1 | a=two", Read(page, Sent));
        // Script's choice, then the user's from there.
        Read(page, "a.options[2].selected = true");
        page.Interact(i => i.PressKey("ArrowUp"));
        Assert.Equal("input:two change:two:1 | a=two", Read(page, Sent));
    }

    [Theory]
    [InlineData("m")]
    [InlineData("z")]
    public void A_click_in_a_list_box_chooses_the_option_for_script_and_form(string id)
    {
        using HeadlessPage page = Pages.Open(Body);
        // The middle of the second row.
        string[] point = Read(page, $"(() => {{ const r = {id}.getBoundingClientRect(); return (r.x + 20) + ' ' + (r.y + r.height / 2); }})()").Split(' ');
        page.Interact(i => i.ClickAt(double.Parse(point[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(point[1], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal($"input:two change:two:1 | a=one&{id}=two", Read(page, Sent));
    }
    // Selectedness script gave an option that was not in the list yet, or before the page was first laid out, is still the option's.
    [Theory]
    [InlineData("m.add(new Option('four', 'four', false, true))", false)]
    [InlineData("m.add(new Option('four', 'four', false, true))", true)]
    [InlineData("const o = document.createElement('option'); o.text = 'four'; o.selected = true; m.append(o)", true)]
    [InlineData("const g = document.createElement('optgroup'); g.append(new Option('four', 'four', false, true)); m.append(g)", true)]
    [InlineData("m.add(new Option('four')); m.options[3].selected = true", false)]
    public void Ctrl_click_keeps_what_script_selected(string script, bool afterLoad)
    {
        using HeadlessPage page = Pages.Open(Body.Replace("size=3><option>one<option>two<option>three</select>\n<select id=z", "size=6><option>one<option>two<option>three</select>\n<select id=z", System.StringComparison.Ordinal)
            + (afterLoad ? "" : "<script>" + script + "</script>"));
        if (afterLoad)
        {
            Read(page, "(() => { " + script + " })()");
        }

        string[] point = Read(page, "(() => { const r = m.options[0].parentNode.getBoundingClientRect(); return (r.x + 20) + ' ' + (r.y + 30); })()").Split(' ');
        page.Interact(i => i.ClickAt(double.Parse(point[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(point[1], System.Globalization.CultureInfo.InvariantCulture), modifiers: InputModifiers.Control));
        Assert.Equal("two,four", Read(page, "[...m.selectedOptions].map(o => o.text).join()"));
    }
}
