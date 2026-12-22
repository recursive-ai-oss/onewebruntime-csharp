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
