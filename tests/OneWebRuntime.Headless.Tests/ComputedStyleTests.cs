using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// CSSOM §9: what getComputedStyle returns for a rendered element.
public sealed class ComputedStyleTests
{
    private static string Run(string body)
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), "<!doctype html><body>" + body);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void Shorthands_read_as_their_longhands_make_them()
    {
        string log = Run("""
            <style>#d{text-align:center;white-space:pre;float:left;border-radius:4px 8px;transition:opacity .3s,width 1s ease-in 2s;
            outline:2px dashed red;font:italic bold 20px/30px serif}</style><div id=d>x</div><script>
            const s = getComputedStyle(d);
            console.log(s.textAlign, s.whiteSpace, s.cssFloat, s.float, s.borderRadius, s.transition);
            console.log(s.outline, s.font, s.listStyle, s.verticalAlign);
            </script>
            """);
        Assert.Equal(
            "center pre left left 4px 8px opacity 0.3s, width 1s ease-in 2s|"
            + "rgb(255, 0, 0) dashed 2px italic 700 20px / 30px serif outside none disc baseline",
            log);
    }

    [Fact]
    public void A_tables_border_attribute_of_zero_gives_no_border()
    {
        string log = Run("""
            <table id=a border=0 width=300><tr><td id=b>x</td></tr></table><table id=c border=2><tr><td id=d>x</td></tr></table>
            <img id=i border=3 width=10 height=10><script>
            for (const e of [a, b, c, d, i]) {
              const s = getComputedStyle(e);
              console.log(s.borderTopWidth, s.borderTopStyle);
            }
            </script>
            """);
        Assert.Equal("0px none|0px none|2px outset|1px inset|3px solid", log);
    }

    [Fact]
    public void A_hidden_table_row_given_a_display_is_visible()
    {
        string log = Run("""
            <style>#b{display:block}</style><table><tr id=a hidden><td>x</td></tr><tr id=b hidden=until-found><td>y</td></tr></table><script>
            for (const e of [a, b]) {
              const s = getComputedStyle(e);
              console.log(s.display, s.visibility);
            }
            </script>
            """);
        Assert.Equal("none visible|block visible", log);
    }

    [Fact]
    public void Apple_system_font_names_are_not_installed_families()
    {
        string log = Run("""
            <span style="font-family:-apple-system,BlinkMacSystemFont">The quick brown fox</span>
            <span style="font-family:serif">The quick brown fox</span>
            <span style="font-family:sans-serif">The quick brown fox</span>
            <script>
            const [a, b, c] = [...document.querySelectorAll('span')].map(e => e.getBoundingClientRect().width);
            console.log(a === b, a !== c);
            </script>
            """);
        Assert.Equal("true true", log);
    }

    [Fact]
    public void Longhands_are_resolved_and_serialized()
    {
        string log = Run("""
            <style>#g{display:grid;width:600px;grid-template-columns:200px minmax(0,1fr)}
            #t{transform:translateZ(0);font-family:Segoe UI,sans-serif;color:#336699;border-block-start:1em solid}</style>
            <div id=g><p>a</p><p>b</p></div><div id=t></div><script>
            const g = getComputedStyle(document.getElementById('g')), t = getComputedStyle(document.getElementById('t'));
            console.log(g.gridTemplateColumns, g.minHeight, t.transform);
            console.log(t.fontFamily, t.borderBlockStartColor, t.borderBlockStartWidth, t.borderStartStartRadius, t.minInlineSize);
            </script>
            """);
        Assert.Equal("200px 400px 0px matrix(1, 0, 0, 1, 0, 0)|\"Segoe UI\", sans-serif rgb(51, 102, 153) 16px 0px 0px", log);
    }
}

public sealed class BrowserStyleNameTests
{
    private static string Run(string body)
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), "<!doctype html><body>" + body);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void Prefixed_names_and_initial_values_read_as_in_browsers()
    {
        string log = Run("""
            <div id=d style="margin-left:3px"></div><script>
            const s = getComputedStyle(d);
            console.log(s.webkitMarginStart, s.webkitFontSmoothing, s.animation, s.transition, s.flexFlow, s.boxShadow, s.backgroundPosition);
            </script>
            """);
        Assert.Equal("3px auto none all row nowrap none 0% 0%", log);
    }

    [Fact]
    public void A_grid_template_with_areas_is_written_row_by_row()
    {
        string log = Run("""
            <div id=g style="display:grid;width:300px;grid-template:'a b' 40px 'c d' 20px / 100px 200px"></div><script>
            console.log(getComputedStyle(g).gridTemplate);
            </script>
            """);
        Assert.Equal("\"a b\" 40px \"c d\" 20px / 100px 200px", log);
    }

    [Fact]
    public void Longhands_of_an_inline_shorthand_are_read_and_removed_separately()
    {
        string log = Run("""
            <div id=d></div><script>
            const s = d.style;
            s.textEmphasis = 'dot red';
            console.log(s.length, s.textEmphasisColor);
            s.removeProperty('text-emphasis-color');
            console.log(s.cssText);
            </script>
            """);
        Assert.Equal("2 red|text-emphasis-style: dot;", log);
    }
}
