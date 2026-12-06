using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// CSSOM 6.6.1: the style attribute is rewritten from the declaration block only when a change through the block alters its serialization.
public sealed class InlineStyleAttributeTests
{
    private static string Run(string html)
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), html);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void Setting_a_declaration_to_the_value_it_has_leaves_the_attribute_text_as_it_was()
    {
        string log = Run("""
            <!doctype html><div id=a style="--w:0px;color:red"></div>
            <script>
            const a = document.getElementById('a');
            const text = () => a.getAttribute('style');
            a.style.setProperty('--w', '0px');
            a.style.setProperty('color', 'red');
            a.style.color = 'red';
            a.style.removeProperty('margin');
            console.log(text());
            a.style.setProperty('--w', '1px');
            console.log(text());
            a.style.removeProperty('--w');
            console.log(text());
            </script>
            """);
        Assert.Equal("--w:0px;color:red|--w: 1px; color: red;|color: red;", log);
    }

    [Fact]
    public void A_style_attribute_set_as_text_keeps_that_text_when_the_same_value_is_set_through_the_block()
    {
        string log = Run("""
            <!doctype html><div id=a></div>
            <script>
            const a = document.getElementById('a');
            a.setAttribute('style', '--__menu-min-width:0px;');
            a.style.setProperty('--__menu-min-width', '0px');
            console.log(a.getAttribute('style'));
            </script>
            """);
        Assert.Equal("--__menu-min-width:0px;", log);
    }
}
