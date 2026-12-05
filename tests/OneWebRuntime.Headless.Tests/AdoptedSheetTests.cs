using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Declarative adopted style sheets (shadowrootadoptedstylesheets) resolved through the import map and the module map, and modulepreload of CSS modules.
public sealed class AdoptedSheetTests
{
    private static string Run(MapResolver files, string html)
    {
        using HeadlessPage page = Pages.Open(files, html);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void An_import_mapped_data_URL_is_adopted_at_once_and_styles_the_shadow_tree()
    {
        string log = Run(new MapResolver(), """
            <!doctype html><script type=importmap>{"imports":{"foo":"data:text/css,span{color:blue}"}}</script>
            <div id=h><template shadowrootmode=open shadowrootadoptedstylesheets="foo missing"><span id=s>x</span></template></div>
            <script>
            const r = document.getElementById('h').shadowRoot;
            console.log(r.adoptedStyleSheets.length, getComputedStyle(r.getElementById('s')).color);
            </script>
            """);
        Assert.Equal("1 rgb(0, 0, 255)", log);
    }

    [Fact]
    public void A_sheet_still_being_fetched_is_an_empty_stand_in_that_the_arriving_module_replaces_and_import_shares()
    {
        var files = new MapResolver().Add("/a.css", "span{color:red}", "text/css");
        string log = Run(files, """
            <!doctype html><body><script type=module>
            document.body.setHTMLUnsafe("<div id=h><template shadowrootmode=open shadowrootadoptedstylesheets='/a.css'><span id=s>x</span></template></div>");
            const r = document.getElementById('h').shadowRoot;
            const stand = r.adoptedStyleSheets[0];
            console.log('before', r.adoptedStyleSheets.length, stand.cssRules.length);
            const m = await import('/a.css', { with: { type: 'css' } });
            await new Promise(res => requestAnimationFrame(res));
            console.log('after', r.adoptedStyleSheets[0] === m.default, r.adoptedStyleSheets[0] === stand, getComputedStyle(r.getElementById('s')).color);
            </script>
            """);
        Assert.Equal("before 1 0|after true false rgb(255, 0, 0)", log);
    }

    [Fact]
    public void A_modulepreloaded_CSS_module_fires_load_and_is_adopted_synchronously_afterwards()
    {
        var files = new MapResolver().Add("/b.css", "span{color:green}", "text/css");
        string log = Run(files, """
            <!doctype html><body><script type=module>
            const link = document.createElement('link');
            link.rel = 'modulepreload'; link.as = 'style'; link.href = '/b.css';
            const ev = new Promise(res => { link.onload = () => res('load'); link.onerror = () => res('error'); });
            document.head.appendChild(link);
            console.log(await ev);
            document.body.setHTMLUnsafe("<div id=h><template shadowrootmode=open shadowrootadoptedstylesheets='/b.css'><span id=s>x</span></template></div>");
            const r = document.getElementById('h').shadowRoot;
            console.log(r.adoptedStyleSheets[0].cssRules.length, getComputedStyle(r.getElementById('s')).color);
            </script>
            """);
        Assert.Equal("load|1 rgb(0, 128, 0)", log);
    }

    [Fact]
    public void A_shorthand_with_var_survives_a_later_longhand_of_the_same_rule_in_an_adopted_sheet()
    {
        string log = Run(new MapResolver(), """
            <!doctype html><style>:root { --w: 2px; --c: rgb(1, 2, 3); }</style>
            <div id=h></div>
            <script>
            const r = document.getElementById('h').attachShadow({mode: 'open'});
            const sheet = new CSSStyleSheet();
            sheet.replaceSync('.x { border: solid var(--w) var(--c); border-top-width: calc(var(--w) * 3); }');
            r.adoptedStyleSheets = [sheet];
            r.innerHTML = '<div class=x id=x>x</div>';
            const el = r.getElementById('x');
            const s = getComputedStyle(el);
            console.log(sheet.cssRules[0].cssText);
            console.log(s.borderTopStyle, s.borderTopWidth, s.borderLeftWidth, s.borderTopColor);
            </script>
            """);
        Assert.Equal(".x { border: solid var(--w) var(--c); border-top-width: calc(var(--w) * 3); }|solid 6px 2px rgb(1, 2, 3)", log);
    }
}
