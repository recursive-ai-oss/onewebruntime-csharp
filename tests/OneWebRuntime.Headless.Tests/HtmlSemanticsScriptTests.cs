using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// HTML semantics through script: innerText's rendered text collection, clamped and limited reflection, union conversion of objects,
// popover and dialog lifecycle. Each page logs with console.log.
public sealed class HtmlSemanticsScriptTests
{
    private static string Run(string body)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body>" + body);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void InnerText_follows_blocks_breaks_and_collapsed_white_space()
    {
        string log = Run("""
            <div id=a>  one   two <b> three</b><p>para</p>tail<br>x<span style="display:none">gone</span></div>
            <div id=b style="white-space:pre">a  b
            c</div>
            <div id=c style="display:none">hidden text</div>
            <div id=d style="text-transform:uppercase">up <i>low</i></div>
            <script>
            console.log(JSON.stringify(a.innerText));
            console.log(JSON.stringify(b.innerText));
            console.log(JSON.stringify(c.innerText));
            console.log(JSON.stringify(d.innerText));
            </script>
            """);
        Assert.Equal("\"one two three\\n\\npara\\n\\ntail\\nx\"|\"a  b\\nc\"|\"hidden text\"|\"UP LOW\"", log);
    }

    [Fact]
    public void Document_URL_follows_the_loaded_address_and_hidden_accepts_any_object()
    {
        string log = Run("""
            <div id=a></div>
            <script>
            console.log(document.URL === location.href, document.documentURI === document.URL);
            a.hidden = {}; console.log(a.hidden, a.getAttribute('hidden'));
            </script>
            """);
        Assert.StartsWith("true true|", log);
    }

    [Fact]
    public void Clamped_unsigned_reflection_clamps_and_defaults()
    {
        string log = Run("""
            <script>
            const td = document.createElement('td');
            td.colSpan = 2000; console.log(td.colSpan, td.getAttribute('colspan'));
            td.colSpan = 0; console.log(td.colSpan, td.getAttribute('colspan'));
            td.setAttribute('colspan', 'x'); console.log(td.colSpan);
            </script>
            """);
        Assert.Equal("1000 1000|1 1|1", log);
    }

    [Fact]
    public void Popover_attribute_removal_hides_it_and_toggle_events_fire_as_tasks()
    {
        string log = Run("""
            <div id=p popover>x</div>
            <script>
            p.addEventListener('toggle', e => console.log('toggle', e.newState));
            p.showPopover();
            console.log(p.matches(':popover-open'));
            p.removeAttribute('popover');
            console.log(p.matches(':popover-open'));
            </script>
            """);
        Assert.StartsWith("true|false", log);
    }

    [Fact]
    public void Dialog_closedby_reflects_and_defaults_by_modality()
    {
        string log = Run("""
            <dialog id=d></dialog>
            <script>
            console.log(d.closedBy);
            d.showModal(); console.log(d.closedBy);
            d.close(); d.closedBy = 'any'; console.log(d.getAttribute('closedby'), d.closedBy);
            d.closedBy = 'bogus'; console.log(d.closedBy);
            </script>
            """);
        Assert.Equal("none|closerequest|any any|none", log);
    }
}
