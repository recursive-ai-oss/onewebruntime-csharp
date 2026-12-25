using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// HTML §13.2 (parsing with scripts) and §8.4 (document.write, open and close) on the real event loop.
public sealed class ParserScriptTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    [Fact]
    public void A_script_sees_only_what_the_parser_has_read_and_its_own_element()
    {
        const string html = "<!doctype html><p id=a>1</p><script id=s>" +
            "console.log(document.readyState, document.getElementById('a') !== null, document.getElementById('b') === null, document.currentScript.id, document.body.lastElementChild.id)" +
            "</script><p id=b>2</p><script>console.log(document.currentScript.id === '', document.getElementById('b') !== null)</script>";
        using HeadlessPage page = Pages.Open(html);
        Assert.Equal("loading true true s s,true true", Log(page));
    }

    [Fact]
    public void Write_inside_a_blocking_script_goes_in_before_the_rest_of_the_input()
    {
        const string html = "<body><div id=out></div><script>document.write('<i id=w>w</i>');</script><b id=after></b>" +
            "<script>console.log(Array.from(document.body.children).map(e => e.id || e.localName).join('|'))</script>";
        using HeadlessPage page = Pages.Open(html);
        Assert.Equal("out|script|w|after|script", Log(page));
    }

    [Fact]
    public void A_written_script_runs_inside_the_write_and_can_write_in_turn()
    {
        const string html = "<script>console.log('1'); document.write('<script>console.log(\"2\"); document.write(\"<b id=deep></b>\")<\\/script>x'); console.log('3', !!document.getElementById('deep'));</script><script>console.log('4')</script>";
        using HeadlessPage page = Pages.Open(html);
        Assert.Equal("1,2,3 true,4", Log(page));
    }

    [Fact]
    public async Task A_written_external_script_blocks_until_it_arrives_then_the_rest_follows()
    {
        var files = new MapResolver().Add("/w.js", "console.log('w')", "text/javascript");
        TaskCompletionSource gate = files.Hold("/w.js");
        files.Add("/index.html", "<script>document.write('<script src=w.js><\\/script>'); console.log('after write')</script><script>console.log('next')</script>");
        var loading = Task.Run(() => HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files }));
        await Task.Delay(50);
        Assert.False(loading.IsCompleted);
        gate.SetResult();
        using HeadlessPage page = await loading;
        Assert.Equal("after write,w,next", Log(page));
    }

    // HTML "the end": DOMContentLoaded waits for the scripts that run after parsing, however late they arrive.
    [Theory]
    [InlineData("<script type=module src=late.js></script>")]
    [InlineData("<script defer src=late.js></script>")]
    [InlineData("<script type=module>import './late.js';</script>")]
    public async Task DOMContentLoaded_waits_for_a_late_deferred_or_module_script(string script)
    {
        var files = new MapResolver().Add("/late.js", "window.utils = 'set'; console.log('late')", "text/javascript");
        TaskCompletionSource gate = files.Hold("/late.js");
        files.Add("/index.html", script + "<script>document.addEventListener('DOMContentLoaded', () => console.log('ready ' + window.utils)); " +
            "addEventListener('load', () => console.log('load'));</script>");
        var loading = Task.Run(() => HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files }));
        await Task.Delay(100);
        Assert.False(loading.IsCompleted);
        gate.SetResult();
        using HeadlessPage page = await loading;
        Assert.Equal("late,ready set,load", Log(page));
    }

    [Fact]
    public void Write_inside_an_external_blocking_script_is_tokenized_before_write_returns()
    {
        var files = new MapResolver().Add("/b.js", "document.write('<i></i>'); console.log('i=' + document.getElementsByTagName('i').length)", "text/javascript");
        files.Add("/index.html", "<script src=b.js></script><p>after</p>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        Assert.Equal("i=1", Log(page));
    }

    [Fact]
    public async Task A_script_waits_for_a_style_sheet_that_blocks_scripts()
    {
        // HTML 4.2.4: the inline script after the link runs only once the sheet arrived, so the link already has its sheet.
        var files = new MapResolver().Add("/a.css", "p { color: red }", "text/css");
        TaskCompletionSource gate = files.Hold("/a.css");
        files.Add("/index.html", "<link rel=stylesheet href=a.css><script>console.log(document.querySelector('link').sheet !== null ? 'sheet' : 'no sheet')</script><script>console.log('next')</script>");
        var loading = Task.Run(() => HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files }));
        await Task.Delay(50);
        Assert.False(loading.IsCompleted);
        gate.SetResult();
        using HeadlessPage page = await loading;
        Assert.Equal("sheet,next", Log(page));
    }

    [Fact]
    public void Write_after_load_opens_the_document_and_replaces_it()
    {
        using HeadlessPage page = Pages.Open("<p id=old>old</p>");
        page.RunOnLoop(() =>
        {
            page.DomDocument.Write("<h1 id=new>new</h1><script>console.log('in written', document.readyState)</script>");
        });
        Assert.Equal("in written loading", Log(page));
        page.RunOnLoop(() => page.DomDocument.Close());
        page.RunUntilIdle();
        Assert.Null(page.DomDocument.GetElementById("old"));
        Assert.NotNull(page.DomDocument.GetElementById("new"));
        Assert.Equal(RecursiveAI.OneWebRuntime.Html.DocumentReadyState.Complete, page.DomDocument.ReadyState);
    }

    [Fact]
    public void Open_close_events_and_throw_on_xml_documents()
    {
        using HeadlessPage page = Pages.Open("<p>x</p>");
        var xml = page.RunOnLoop(() => page.DomDocument.Implementation.CreateDocument(null, "r", null));
        // A document with no browsing context has no parser here, and an XML document refuses write in any case (HTML §8.4.3 step 1).
        var e = Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => xml.Write("x"));
        Assert.Equal("InvalidStateError", e.Name);
    }

    // HTML §4.12.1 "already started": a script a parser made in markup nobody runs stays inert when the page takes it over, and so do its
    // copies. One the parser never prepared (template contents, no text, a data block) or a script merely created still runs.
    [Theory]
    [InlineData("put(q(dp(S)))", false)]
    [InlineData("put(document.importNode(q(dp(S)), true))", false)]
    [InlineData("put(dp('<div>' + S + '</div>').querySelector('div'))", false)]
    [InlineData("put(q(dp(S)).cloneNode(true))", false)]
    [InlineData("put(q(Document.parseHTMLUnsafe(S)))", false)]
    [InlineData("const d = hd(); d.body.innerHTML = S; put(q(d))", false)]
    [InlineData("const t = document.createElement('template'); t.innerHTML = S; put(document.importNode(t.content, true))", false)]
    [InlineData("put(hd().body.appendChild(mk(document)))", false)]
    [InlineData("const s = put(mk(document)); ran = 0; put(s.cloneNode(true))", false)]
    [InlineData("const s = put(mk(document)); ran = 0; hd().body.appendChild(s); put(s)", false)]
    [InlineData("const d = hd(); d.body.innerHTML = '<template></template>'; d.querySelector('template').innerHTML = S; put(document.importNode(d.cloneNode(true).querySelector('template').content, true))", false)]
    [InlineData("const d = hd(); d.body.appendChild(mk(d)).textContent = ''; const s = d.cloneNode(true).querySelector('script'); s.textContent = 'ran++'; put(s)", false)]
    [InlineData("const d = Document.parseHTMLUnsafe('<div><template shadowrootmode=open>' + S + '</template></div>'); put(document.adoptNode(d.querySelector('div')))", false)]
    [InlineData("const d = dp('<div><template shadowrootmode=open shadowrootclonable>x</template></div>'), h = d.querySelector('div'), r = h.attachShadow({ mode: 'open' }); r.innerHTML = S; put(document.importNode(h, true))", false)]
    [InlineData("const d = dp(S), r = d.createRange(); r.selectNodeContents(d.head); put(r.cloneContents())", false)]
    [InlineData("const d = dp(S), r = d.createRange(); r.selectNodeContents(d.head); put(r.extractContents())", false)]
    [InlineData("put(document.importNode(dp('<template>' + S + '</template>').querySelector('template').content, true))", true)]
    [InlineData("const s = put(q(dp('<script><\\/script>'))); s.textContent = 'ran++'", true)]
    [InlineData("const s = q(dp('<script type=text/plain>ran++<\\/script>')); s.removeAttribute('type'); put(s)", true)]
    [InlineData("put(mk(hd()))", true)]
    [InlineData("put(mk(document).cloneNode(true))", true)]
    [InlineData("put(document.createRange().createContextualFragment(S))", true)]
    public void A_script_from_markup_outside_the_page_runs_only_where_browsers_run_it(string steps, bool runs)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body><script>var ran = 0; const S = '<script>ran++<\\/script>';" +
            "const dp = m => new DOMParser().parseFromString(m, 'text/html'), hd = () => document.implementation.createHTMLDocument('');" +
            "const q = d => d.querySelector('script'), put = n => document.body.appendChild(n);" +
            "const mk = d => { const s = d.createElement('script'); s.textContent = 'ran++'; return s; };" +
            "</script><script>" + steps + "; console.log(ran);</script>");
        page.RunUntilIdle();
        Assert.Equal(runs ? "1" : "0", Log(page));
    }

    [Fact]
    public void A_script_of_an_XMLHttpRequest_response_document_does_not_run()
    {
        var files = new MapResolver().Add("/s.html", "<script>ran++</script><script>ran++</script><script>ran++</script>");
        files.Add("/index.html", "<body><script>var ran = 0; const x = new XMLHttpRequest(); x.responseType = 'document'; x.onload = () => {"
            + "const d = x.response, [a, b, c] = d.querySelectorAll('script'); document.body.append(document.importNode(a, true), document.adoptNode(b), c);"
            + "console.log(ran, d.URL.endsWith('/s.html')) }; x.open('GET', 's.html'); x.send()</script>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal("0 true", Log(page));
    }

    [Fact]
    public void A_fetched_async_script_runs_after_the_work_already_waiting_and_still_before_load()
    {
        // The answer is here at once, but a browser asks for such a script with a low priority: what the page had started is done first.
        var files = new MapResolver().Add("/a.js", "console.log('async')", "text/javascript");
        files.Add("/index.html", "<script>addEventListener('load', () => console.log('load'))</script><script async src=a.js></script>" +
            "<script>const c = new MessageChannel(); c.port1.onmessage = e => { console.log(e.data); if (e.data < 3) c.port2.postMessage(e.data + 1); }; c.port2.postMessage(1);</script>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal("1,2,3,async,load", Log(page));
    }

    [Fact]
    public void Defer_async_and_load_events_follow_the_spec_order()
    {
        var files = new MapResolver()
            .Add("/block.js", "console.log('block-src')", "text/javascript")
            .Add("/defer.js", "console.log('defer-src', document.readyState)", "text/javascript")
            .Add("/async.js", "console.log('async-src')", "text/javascript");
        const string html = "<script async src=async.js></script><script defer src=defer.js></script><script src=block.js></script>" +
            "<script>console.log('inline', document.readyState)</script><script>document.addEventListener('DOMContentLoaded', () => console.log('dcl', document.readyState)); window.addEventListener('load', () => console.log('load')); document.addEventListener('readystatechange', () => console.log('rsc', document.readyState));</script>";
        using HeadlessPage page = Pages.Open(files, html);
        string log = Log(page);
        // An async script runs whenever its bytes arrive (here, before the parser's own script), so it is left out of the comparison.
        Assert.Contains("async-src", log);
        Assert.Equal("block-src,inline loading,rsc interactive,defer-src interactive,dcl interactive,rsc complete,load", log.Replace("async-src,", ""));
    }

    private const string FontCss = "/* roboto-latin-400-normal */\n@font-face {\n  font-family: 'R';\n  font-style: normal;\n  font-display: swap;\n  font-weight: 400;\n  src: url(./files/r4.woff2) format('woff2'), url(./files/r4.woff) format('woff');\n}\n@font-face{font-family:'R';font-style:normal;font-display:swap;font-weight:500;src:url(./files/r5.woff2) format('woff2'), url(./files/r5.woff) format('woff')}";

    [Theory]
    [InlineData("static link", "<link rel=stylesheet href=f.css><script>console.log(document.fonts.size)</script>")]
    [InlineData("link added by script", "<script>const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = 'f.css'; document.head.append(l); l.onload = () => console.log(document.fonts.size);</script>")]
    [InlineData("link added after the first frame", "<p style='font-family:R'>text</p><script>setTimeout(() => { const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = 'f.css'; document.head.append(l); l.onload = () => setTimeout(() => console.log(document.fonts.size), 50); }, 100);</script>")]
    [InlineData("link in a subdirectory", "<link rel=stylesheet href=/_npm/pkg/f.css><script>setTimeout(() => console.log(document.fonts.size), 50)</script>")]
    public void Font_faces_of_style_sheets_the_document_uses_are_in_document_fonts(string what, string body)
    {
        // CSS Font Loading 3 section 4.1: the set holds the CSS-connected faces of the document's @font-face rules, whatever sheet they came from.
        var files = new MapResolver().Add("/f.css", FontCss, "text/css");
        files.Add("/_npm/pkg/f.css", FontCss, "text/css");
        files.Add("/index.html", "<!doctype html><head></head><body>" + body);
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.True(Log(page).Split(',').Contains("2"), what);
    }

    [Fact(Skip = "The renderer lists @font-face rules only from the document's style and link sheets, not from adoptedStyleSheets, so document.fonts misses them.")]
    public void Font_faces_of_an_adopted_style_sheet_are_in_document_fonts()
    {
        using HeadlessPage page = Pages.Open("<script>const s = new CSSStyleSheet(); s.replaceSync(\"@font-face{font-family:R;font-weight:500;src:url(r.ttf)}\"); document.adoptedStyleSheets = [s]; setTimeout(() => console.log(document.fonts.size), 0);</script>");
        page.RunUntilIdle();
        Assert.Equal("1", string.Join(",", page.Console.Select(m => m.Text)));
    }

    // HTML §4.12.1 "force async": on for a script the DOM made, off for one a parser made.
    [Fact]
    public void A_script_the_parser_made_is_not_async_unless_it_says_so()
    {
        const string html = "<body><script id=a>var log = []; var p = (n, e) => log.push(n + '=' + e.async);</script>"
            + "<script id=b>p('parser', document.currentScript); p('earlier', document.getElementById('a'))</script>"
            + "<script async id=c>p('attribute', document.currentScript)</script><div id=d></div><script>"
            + "p('created', document.createElement('script')); p('clone', b.cloneNode()); d.innerHTML = '<script><\\/script>'; p('innerHTML', d.firstChild);"
            + "p('contextual', document.createRange().createContextualFragment('<script><\\/script>').firstChild);"
            + "console.log(log.join(' '))</script>";
        using HeadlessPage page = Pages.Open(html);
        page.RunUntilIdle();
        Assert.Equal("parser=false earlier=false attribute=true created=true clone=true innerHTML=false contextual=true", Assert.Single(page.Console).Text);
    }

    // A renderer that waits for a script's code retries from a message it posts to itself, so its queue never empties.
    [Fact]
    public void A_page_that_keeps_posting_itself_messages_does_not_hold_an_async_script_back_for_long()
    {
        var files = new MapResolver().Add("/a.js", "done = true", "text/javascript");
        files.Add("/index.html", "<script>var done = false, turns = 0; const c = new MessageChannel();"
            + "c.port1.onmessage = () => { if (done || ++turns > 500) console.log(done + ' ' + (turns < 100)); else c.port2.postMessage(0); }; c.port2.postMessage(0);"
            + "const s = document.createElement('script'); s.src = 'a.js'; document.head.append(s)</script>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal("true true", Log(page));
    }

    [Fact]
    public void A_script_of_a_template_parsed_with_the_page_runs_in_every_clone()
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body><template id=t><script>ran++</script></template><script>var ran = 0;"
            + "const put = n => document.body.appendChild(n); put(t.content.cloneNode(true)); put(t.content.cloneNode(true));"
            + "put(document.importNode(t.content, true)); console.log(ran)</script>");
        page.RunUntilIdle();
        Assert.Equal("3", Log(page));
    }

    [Theory]
    [InlineData("importNode")]
    [InlineData("adoptNode")]
    public void A_script_of_a_frame_sandboxed_without_scripts_does_not_run_in_the_parent(string take)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body><iframe sandbox=allow-same-origin srcdoc='<script>parent.ran++</script>'></iframe><script>var ran = 0;"
            + "onload = () => { const s = document.querySelector('iframe').contentDocument.querySelector('script');"
            + "document.body.append(document." + take + "(s, true)); console.log(!!s, ran) }</script>");
        page.RunUntilIdle();
        Assert.Equal("true 0", Log(page));
    }
}
