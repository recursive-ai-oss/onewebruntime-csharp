using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// State that is in no attribute (the top layer, checkedness, selectedness) reaches the rendered page, and leaves it.
public sealed class PageStateTests
{
    [Fact]
    public void Modal_popover_checked_and_selected_states_follow_script_in_computed_styles()
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), """
            <!doctype html><style>#m:has(:modal) p { color: lime } #o:has(:popover-open) p { color: lime } #c:checked + p { color: lime }
            select:has(option[value=b]:checked) + p { color: lime } p { color: black }</style>
            <div id=m><p id=a>a</p><dialog id=d>d</dialog></div><div id=o><p id=b>b</p><div id=q popover>q</div></div>
            <input id=c type=checkbox><p id=e>e</p><select id=s><option value=a>a</option><option value=b>b</option></select><p id=f>f</p><script>
            const out = [], see = e => { out.push(getComputedStyle(e).color.includes('255') ? 1 : 0); };
            see(a); d.showModal(); see(a); d.close(); see(a); d.showModal(); see(a); d.remove(); see(a);
            see(b); q.showPopover(); see(b); q.hidePopover(); see(b);
            see(e); c.checked = true; see(e); c.checked = false; see(e);
            see(f); s.selectedIndex = 1; see(f); s.options[0].selected = true; see(f); s.value = 'b'; see(f);
            console.log(out.join(''));
            </script>
            """);
        page.RunUntilIdle();
        Assert.Equal("01010010" + "010" + "0101", string.Concat(page.Console.Select(m => m.Text)));
    }
}
