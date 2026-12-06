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

    // CSSOM 6.2 adoptedStyleSheets is an ObservableArray (Web IDL 3.10): one live array object whose changes reach the cascade.
    [Fact]
    public void The_array_is_the_same_object_and_push_splice_index_and_length_changes_reach_the_cascade()
    {
        string log = Run(new MapResolver(), """
            <!doctype html><p id=p>x</p>
            <script>
            const mk = css => { const s = new CSSStyleSheet(); s.replaceSync(css); return s; };
            const a = document.adoptedStyleSheets;
            const red = mk('#p { color: red }'), blue = mk('#p { color: blue }'), green = mk('#p { color: green }');
            const color = () => getComputedStyle(document.getElementById('p')).color;
            console.log(a === document.adoptedStyleSheets, Array.isArray(a), a.length);
            console.log(a.push(red), color());
            a.push(blue); console.log(a.length, color());
            a.splice(1, 1, green); console.log(a[1] === green, color());
            a[1] = blue; console.log(color());
            a[2] = green; console.log(a.length, color());
            try { a[5] = red; console.log('no error'); } catch (e) { console.log(e.constructor.name); }
            a.length = 1; console.log(a.length, color());
            console.log(a.pop() === red, a.length, color());
            a.push(green, red); console.log(JSON.stringify(Object.keys(a)), a.indexOf(red), [...a].length, color());
            a.length = 0; console.log(color());
            </script>
            """);
        Assert.Equal(
            "true true 0|1 rgb(255, 0, 0)|2 rgb(0, 0, 255)|true rgb(0, 128, 0)|rgb(0, 0, 255)|3 rgb(0, 128, 0)|no error|1 rgb(255, 0, 0)|true 0 rgb(0, 0, 0)|[\"0\",\"1\"] 1 2 rgb(255, 0, 0)|rgb(0, 0, 0)",
            log);
    }

    [Fact]
    public void A_sheet_that_is_not_constructed_or_was_constructed_for_another_document_is_refused_and_nothing_changes()
    {
        string log = Run(new MapResolver(), """
            <!doctype html><style id=st>p{}</style>
            <script>
            const a = document.adoptedStyleSheets;
            const ok = new CSSStyleSheet();
            a.push(ok);
            const name = f => { try { f(); return 'none'; } catch (e) { return e.name; } };
            console.log(name(() => a.push(document.getElementById('st').sheet)), a.length);
            console.log(name(() => { a[0] = {}; }), a.length, a[0] === ok);
            console.log(delete a[0], a.length, Object.isExtensible(a));
            </script>
            """);
        Assert.StartsWith("NotAllowedError 1|TypeError 1 true|", log);
        Assert.EndsWith("|true 0 true", log);
    }

    [Fact]
    public void Shadow_root_arrays_are_observable_too_and_the_array_follows_a_replacing_assignment()
    {
        string log = Run(new MapResolver(), """
            <!doctype html><div id=h></div>
            <script>
            const r = document.getElementById('h').attachShadow({mode: 'open'});
            r.innerHTML = '<b id=b>x</b>';
            const s1 = new CSSStyleSheet(); s1.replaceSync('b { color: red }');
            const s2 = new CSSStyleSheet(); s2.replaceSync('b { color: blue }');
            const a = r.adoptedStyleSheets;
            const color = () => getComputedStyle(r.getElementById('b')).color;
            a.push(s1); console.log(color());
            r.adoptedStyleSheets = [s2];
            console.log(a === r.adoptedStyleSheets, a.length, a[0] === s2, color());
            </script>
            """);
        Assert.Equal("rgb(255, 0, 0)|true 1 true rgb(0, 0, 255)", log);
    }

    // Web IDL 3.10: the array's handler and target are unreachable and the traps use nothing a page can replace.
    [Fact]
    public void Patching_built_ins_neither_leaks_the_internals_nor_changes_how_the_array_behaves()
    {
        string log = Run(new MapResolver(), """
            <!doctype html><p id=p>x</p>
            <script>
            const a = document.adoptedStyleSheets;
            let leaked = 0;
            for (const name of ['getPrototypeOf', 'has', 'value', 'writable', 'enumerable', 'configurable', 'defineProperty', 'ownKeys']) {
              Object.defineProperty(Object.prototype, name, { __proto__: null, get() { leaked++; return undefined; }, set(v) { leaked++; }, configurable: true });
            }
            Array.prototype.push = Array.prototype.indexOf = function () { leaked++; };
            Array.prototype[Symbol.iterator] = function () { leaked++; throw new Error('patched iterator'); };
            Function.prototype.call = Function.prototype.apply = function () { leaked++; };
            Reflect.get = Reflect.set = Reflect.defineProperty = Reflect.ownKeys = Reflect.has = () => { leaked++; };
            window.Proxy = function () { leaked++; };
            window.String = function () { leaked++; };
            Object.getPrototypeOf(a);
            const s = new CSSStyleSheet(); s.replaceSync('#p { color: red }');
            const t = new CSSStyleSheet(); t.replaceSync('#p { color: blue }');
            a.length = 0;
            a[0] = s; a[1] = t;
            Object.defineProperty(a, '2', { value: s, writable: true, enumerable: true, configurable: true });
            const d = Object.getOwnPropertyDescriptor(a, '1');
            const keys = Object.getOwnPropertyNames(a);
            delete a[2];
            console.log(leaked, a.length, a[1] === t, d.enumerable, d.configurable,keys.length, getComputedStyle(document.getElementById('p')).color);
            </script>
            """);
        Assert.Equal("0 2 true true true 4 rgb(0, 0, 255)", log);
    }
}
