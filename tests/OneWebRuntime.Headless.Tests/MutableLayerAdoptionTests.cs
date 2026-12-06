using System;
using System.Linq;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Behaviour that comes from the mutable layer's own models (event listener erasure, XML, form control state, element style sheets,
// registered properties) seen through script on the real event loop. Each page logs with console.log.
public sealed class MutableLayerAdoptionTests
{
    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    private static string Run(string script, string body = "")
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body>" + body + "<script>" + script + "</script>");
        page.RunUntilIdle();
        return Log(page);
    }

    private static HeadlessPage OpenXhtml(string xhtml)
    {
        var files = new MapResolver().Add("/index.html", xhtml, "application/xhtml+xml; charset=utf-8");
        return HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
    }

    [Fact]
    public void Document_open_erases_the_listeners_of_the_document_and_the_window()
    {
        // HTML 8.4.2 document open, steps 9 and 10: "erase all event listeners and handlers" for the document's tree and the window.
        // A script the parser is running cannot open the document (step 7), so this runs from a timer.
        string log = Run("""
            setTimeout(() => {
                let n = 0;
                const de = document.documentElement;
                document.addEventListener('x', () => n++);
                de.addEventListener('x', () => n += 10);
                window.addEventListener('y', () => n += 100);
                const fire = () => { document.dispatchEvent(new Event('x')); de.dispatchEvent(new Event('x')); window.dispatchEvent(new Event('y')); };
                fire();
                const before = n;
                document.open();
                fire();
                console.log(before, n, document.documentElement === null);
                document.close();
            }, 0);
            """);
        Assert.Equal("111 111 true", log);
    }

    [Fact]
    public void DOMParser_parses_XML_and_returns_a_parsererror_document_for_text_that_is_not_well_formed()
    {
        string log = Run("""
            const d = new DOMParser().parseFromString('<a xmlns="urn:x"><b id="1">t&amp;</b><!--c--></a>', 'application/xml');
            console.log(d.documentElement.localName, d.documentElement.namespaceURI, d.contentType, d instanceof XMLDocument, d instanceof Document);
            console.log(new XMLSerializer().serializeToString(d));
            const e = new DOMParser().parseFromString('<a>', 'text/xml');
            console.log(e.getElementsByTagName('parsererror').length, e.contentType);
            console.log(new DOMParser().parseFromString('<svg xmlns="http://www.w3.org/2000/svg"/>', 'image/svg+xml').contentType);
            """);
        Assert.Equal(
            "a urn:x application/xml false true|<a xmlns=\"urn:x\"><b id=\"1\">t&amp;</b><!--c--></a>|1 text/xml|image/svg+xml",
            log);
    }

    [Fact]
    public void Fragments_in_an_XML_document_use_the_XML_parser_with_the_namespaces_in_scope()
    {
        string log = Run("""
            const d = new DOMParser().parseFromString('<a xmlns="urn:x" xmlns:p="urn:p"><b/></a>', 'application/xml');
            const a = d.documentElement;
            a.insertAdjacentHTML('beforeend', '<c><p:d/></c>');
            console.log(a.lastChild.localName, a.lastChild.namespaceURI, a.lastChild.firstChild.namespaceURI);
            const r = d.createRange();
            r.selectNodeContents(a);
            const f = r.createContextualFragment('<html xmlns="http://www.w3.org/1999/xhtml"><body><i/></body></html>');
            console.log(f.firstChild.localName, f.firstChild.firstChild.localName);
            try { a.insertAdjacentHTML('beforeend', '<c>'); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal("c urn:x urn:p|html body|SyntaxError", log);
    }

    [Fact]
    public void XMLSerializer_writes_HTML_elements_with_their_namespace_and_self_closes_void_elements()
    {
        string log = Run("""
            const s = new XMLSerializer();
            const p = document.createElement('p');
            p.append('a<b', document.createElement('br'));
            p.setAttribute('title', 'say "hi"');
            console.log(s.serializeToString(p));
            """);
        Assert.Equal("<p xmlns=\"http://www.w3.org/1999/xhtml\" title=\"say &quot;hi&quot;\">a&lt;b<br /></p>", log);
    }

    [Fact]
    public void An_XHTML_document_is_parsed_as_XML_runs_its_scripts_and_uses_the_XML_fragment_algorithms()
    {
        using HeadlessPage page = OpenXhtml("""
            <html xmlns="http://www.w3.org/1999/xhtml"><body><div id="d"/><script><![CDATA[
            const d = document.getElementById('d');
            d.innerHTML = '<p>a<br/></p>';
            console.log(document.contentType, d.innerHTML);
            try { d.innerHTML = '<p>'; } catch (e) { console.log(e.name); }
            d.insertAdjacentHTML('beforeend', '<i/>');
            console.log(d.innerHTML);
            console.log(d.getHTML());
            d.firstElementChild.outerHTML = '<q>z</q>';
            console.log(d.innerHTML);
            ]]></script></body></html>
            """);
        page.RunUntilIdle();
        const string ns = " xmlns=\"http://www.w3.org/1999/xhtml\"";
        Assert.Equal(
            "application/xhtml+xml <p" + ns + ">a<br /></p>"
            + "|SyntaxError"
            + "|<p" + ns + ">a<br /></p><i" + ns + "></i>"
            + "|<p" + ns + ">a<br /></p><i" + ns + "></i>"
            + "|<q" + ns + ">z</q><i" + ns + "></i>",
            Log(page));
    }

    [Fact]
    public void An_XHTML_document_runs_an_external_script_before_the_scripts_after_it()
    {
        var files = new MapResolver()
            .Add("/a.js", "console.log('external');", "text/javascript")
            .Add("/index.html", "<html xmlns='http://www.w3.org/1999/xhtml'><head><script src='/a.js'></script></head><body><script>console.log('inline')</script></body></html>", "application/xhtml+xml");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal("external|inline", Log(page));
    }

    [Fact]
    public void A_registered_property_computes_typed_inherits_only_when_told_and_starts_from_its_initial_value()
    {
        string log = Run("""
            CSS.registerProperty({ name: '--w', syntax: '<length>', inherits: false, initialValue: '4px' });
            CSS.registerProperty({ name: '--n', syntax: '<number>', inherits: true, initialValue: '1' });
            const a = document.getElementById('a'), b = document.getElementById('b');
            const ca = getComputedStyle(a), cb = getComputedStyle(b);
            console.log(ca.getPropertyValue('--w'), cb.getPropertyValue('--w'), ca.getPropertyValue('--n'), cb.getPropertyValue('--n'));
            """, "<div id=a style='--w:2em;--n:3;font-size:10px'><span id=b></span></div>");
        Assert.Equal("20px 4px 3 3", log);
    }

    [Fact]
    public void A_disabled_sheet_leaves_the_cascade_without_writing_an_attribute_and_edits_keep_the_element_text()
    {
        string log = Run("""
            const t = document.getElementById('t');
            const s = document.createElement('style');
            s.textContent = '#t { color: rgb(1, 2, 3) }';
            document.head.append(s);
            const c = () => getComputedStyle(t).color;
            console.log(c());
            s.sheet.disabled = true;
            console.log(c(), s.hasAttribute('disabled'), s.sheet.disabled);
            s.sheet.disabled = false;
            console.log(c());
            s.sheet.insertRule('#t { color: rgb(4, 5, 6) }', 1);
            console.log(c(), s.textContent, s.sheet.cssRules.length);
            s.textContent = '#t { color: rgb(7, 8, 9) }';
            console.log(c(), s.sheet.cssRules.length);
            """, "<p id=t>x</p>");
        Assert.Equal(
            "rgb(1, 2, 3)|rgb(0, 0, 0) false true|rgb(1, 2, 3)|rgb(4, 5, 6) #t { color: rgb(1, 2, 3) } 2|rgb(7, 8, 9) 1",
            log);
    }

    [Fact]
    public void Interactive_validation_runs_before_the_submit_event()
    {
        // HTML 4.10.21.3 submit, step 6.3: an invalid form fires invalid events and no submit event.
        string log = Run("""
            const f = document.getElementById('f'), i = document.getElementById('i'), b = document.getElementById('b');
            const seen = [];
            f.addEventListener('submit', e => { seen.push('submit'); e.preventDefault(); });
            i.addEventListener('invalid', () => seen.push('invalid'));
            b.click();
            seen.push('|');
            i.value = 'x';
            b.click();
            console.log(seen.join(','));
            """, "<form id=f><input id=i required name=a><button id=b>go</button></form>");
        Assert.Equal("invalid,|,submit", log);
    }

    [Fact]
    public void Input_value_keeps_the_dirty_flag_apart_from_the_attribute_and_reset_restores_it()
    {
        string log = Run("""
            const i = document.getElementById('i');
            console.log(i.value, i.defaultValue);
            i.setAttribute('value', 'b');
            console.log(i.value);
            i.value = 'c';
            i.setAttribute('value', 'd');
            console.log(i.value, i.defaultValue, i.selectionStart, i.selectionEnd);
            i.setSelectionRange(0, 1);
            i.setRangeText('XY');
            console.log(i.value, i.selectionStart, i.selectionEnd);
            document.getElementById('f').reset();
            console.log(i.value);
            const c = document.getElementById('c');
            c.click();
            c.setAttribute('checked', '');
            console.log(c.checked, c.defaultChecked);
            """, "<form id=f><input id=i value=a><input id=c type=checkbox></form>");
        Assert.Equal("a a|b|c d 1 1|XY 0 2|d|true true", log);
    }

    [Fact]
    public void A_click_from_the_user_gives_trusted_input_and_change_events_and_click_from_script_does_not()
    {
        // HTML 4.10.5.1.15: the events fired by an activation are trusted when the click was.
        using HeadlessPage page = Pages.Open("""
            <!doctype html><body style="margin:0"><input id="c" type="checkbox" style="position:absolute;left:0;top:0;width:20px;height:20px;margin:0">
            <script>
            const c = document.getElementById('c');
            for (const t of ['click', 'input', 'change']) c.addEventListener(t, e => console.log(t, e.isTrusted));
            c.click();
            </script>
            """);
        page.RunUntilIdle();
        page.Interact(i => i.ClickAt(5, 5));
        page.RunUntilIdle();
        Assert.Equal("click false|input false|change false|click true|input true|change true", Log(page));
    }
}
