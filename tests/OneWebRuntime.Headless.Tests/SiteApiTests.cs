using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Members ordinary pages call while they start: each must answer as a browser does instead of throwing.
public sealed class SiteApiTests
{
    private static string Run(string body, MapResolver? files = null)
    {
        using HeadlessPage page = Pages.Open(files ?? new MapResolver(), "<!doctype html><body>" + body);
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void A_media_element_is_paused_plays_nothing_and_rejects_play()
    {
        string log = Run("""
            <video id=v src=/a.mp4></video><script>
            console.log(v.paused, v.readyState, v.canPlayType('video/mp4') === '', v.videoWidth);
            v.pause(); v.load();
            v.play().catch(e => console.log(e.name));
            </script>
            """);
        Assert.Equal("true 0 true 0|NotSupportedError", log);
    }

    [Fact]
    public void Analytics_and_feature_probes_get_answers()
    {
        string log = Run("""
            <script>
            console.log(performance.timing.navigationStart > 0, performance.getEntriesByType('navigation')[0].type);
            console.log(navigator.plugins.length, navigator.sendBeacon('/b', 'x'), typeof document.all, window.locationbar.visible);
            const s = document.createElement('script'); s.text = 'a'; console.log(s.text, document.createElement('link').relList.supports('modulepreload'));
            navigator.permissions.query({ name: 'notifications' }).then(p => console.log(p.state));
            </script>
            """);
        Assert.Equal("true navigate|0 true undefined true|a true|prompt", log);
    }

    [Fact]
    public void Navigator_webdriver_is_false_by_default_and_not_undefined()
    {
        string log = Run("""
            <script>console.log(navigator.webdriver, 'webdriver' in navigator, typeof Object.getOwnPropertyDescriptor(Navigator.prototype, 'webdriver').get);</script>
            """);
        Assert.Equal("false true function", log);
    }

    [Fact]
    public void A_preloaded_style_sheet_can_apply_itself_on_load()
    {
        var files = new MapResolver().Add("/a.css", "#d{color:red}", "text/css");
        string log = Run("""
            <div id=d></div>
            <link rel=preload as=style href=/a.css onload="this.onload=null;this.rel='stylesheet';this.addEventListener('load',()=>console.log(getComputedStyle(d).color))">
            """, files);
        Assert.Equal("rgb(255, 0, 0)", log);
    }

    [Fact]
    public void Animation_and_transition_events_carry_their_names()
    {
        string log = Run("""
            <style>@keyframes k{from{opacity:0}to{opacity:1}} #a{animation:k 10ms} #d{width:10px;transition:width 10ms}</style>
            <div id=a></div><div id=d></div><script>
            a.onanimationend = e => console.log(e instanceof AnimationEvent, e.animationName);
            d.ontransitionend = e => console.log(e instanceof TransitionEvent, e.propertyName);
            requestAnimationFrame(() => requestAnimationFrame(() => d.style.width = '20px'));
            </script>
            """);
        Assert.Contains("true k", log);
        Assert.Contains("true width", log);
    }

    [Fact]
    public void Xpath_selects_nodes()
    {
        string log = Run("""
            <ul><li>a</li><li class=x>b</li></ul><script>
            console.log(document.evaluate('string(//LI[@class="x"])', document, null, 2, null).stringValue);
            const all = new XPathEvaluator().createExpression('.//li[position()>0]').evaluate(document.body, 7);
            console.log(all.snapshotLength, all.snapshotItem(1).textContent, document.evaluate('count(//li/ancestor::*)', document, null, 1, null).numberValue);
            try { document.evaluate('//[', document, null, 0, null); } catch (e) { console.log(e.name); }
            </script>
            """);
        Assert.Equal("b|2 b 3|SyntaxError", log);
    }

    [Fact]
    public void Bodies_and_enumerations_follow_web_idl()
    {
        string log = Run("""
            <script>
            const x = new XMLHttpRequest(); x.responseType = 'moz-blob'; console.log(x.responseType === '');
            (async () => {
              const stream = new ReadableStream({ start(c) { c.enqueue(new Uint8Array([104, 105])); c.close(); } });
              console.log(await new Response(stream).text(), await new Response({}).text());
            })();
            </script>
            """);
        Assert.Equal("true|hi [object Object]", log);
    }

    [Fact]
    public void An_unhandled_rejection_reports_its_reason()
    {
        string log = Run("""
            <script>
            addEventListener('unhandledrejection', e => { e.preventDefault(); console.log(e instanceof PromiseRejectionEvent, e.reason.message, e.promise instanceof Promise); });
            Promise.reject(new Error('boom'));
            </script>
            """);
        Assert.Equal("true boom true", log);
    }

    [Fact]
    public void Compression_streams_round_trip()
    {
        string log = Run("""
            <script>
            (async () => {
              const packed = new Blob(['hello hello hello']).stream().pipeThrough(new CompressionStream('gzip'));
              console.log(await new Response(packed.pipeThrough(new DecompressionStream('gzip'))).text());
            })();
            </script>
            """);
        Assert.Equal("hello hello hello", log);
    }

    [Fact]
    public void What_nothing_implements_is_absent_so_feature_tests_take_their_fallback()
    {
        string log = Run("""
            <iframe id=f></iframe><select id=s><option>a</option></select><script>
            console.log('navigation' in window, typeof window.navigation, typeof Navigation, 'setHTML' in document.body, f.contentWindow);
            // Inherited slots that a derived class fills stay: collections, attribute nodes, ranges.
            document.body.classList.add('x'); s.options.add(new Option('b'));
            const r = new Range(), a = document.createAttribute('k');
            console.log(document.body.className, s.options.length, r.startOffset, r.collapsed, a.value === '');
            </script>
            """);
        Assert.Equal("false undefined undefined false undefined|x 2 0 true true", log);
    }

    [Fact]
    public void A_frozen_array_attribute_is_frozen_and_the_same_object_while_unchanged()
    {
        string log = Run("""
            <script>
            console.log(Object.isFrozen(navigator.languages), navigator.languages === navigator.languages);
            </script>
            """);
        Assert.Equal("true true", log);
    }

    [Fact]
    public void An_empty_script_the_parser_made_runs_once_it_is_given_a_source_or_text()
    {
        var files = new MapResolver().Add("/a.js", "console.log('loaded')", "text/javascript");
        string log = Run("""
            <script id=a></script><script id=b></script><script>
            b.appendChild(document.createTextNode("console.log('text')")); a.src = '/a.js';
            </script>
            """, files);
        Assert.Equal("text|loaded", log);
    }

    [Fact]
    public void Script_types_with_parameters_and_other_event_handler_scripts_do_not_run()
    {
        string log = Run("""
            <script type="text/javascript;charset=utf-8">console.log('no')</script>
            <script for=document event=onclick>console.log('no')</script>
            <script for=window event=onload type=" Text/JavaScript ">console.log('yes')</script>
            """);
        Assert.Equal("yes", log);
    }

    [Fact]
    public void Scripts_and_modules_load_from_blob_urls()
    {
        string log = Run("""
            <script>
            const url = t => URL.createObjectURL(new Blob([t], { type: 'text/javascript' }));
            const s = document.createElement('script'); s.src = url("console.log('classic')");
            s.onload = e => import(url('export default "module"')).then(m => console.log(e.isTrusted, m.default));
            document.body.append(s);
            </script>
            """);
        Assert.Equal("classic|true module", log);
    }

    [Fact]
    public void A_style_sheet_applies_what_it_imports()
    {
        var files = new MapResolver().Add("/c/a.css", "@import url(\"b.css\")", "text/css").Add("/c/b.css", "#d{position:fixed}", "text/css");
        string log = Run("""
            <link rel=stylesheet href=/c/a.css><div id=d></div><script>console.log(getComputedStyle(d).position)</script>
            """, files);
        Assert.Equal("fixed", log);
    }

    [Fact]
    public void A_byte_stream_gives_script_views_not_bare_buffers()
    {
        var files = new MapResolver().Add("/data.json", "{}", "application/json");
        string log = Run("""
            <script>(async () => {
              const v = (await (await fetch('/data.json')).body.getReader().read()).value;
              console.log(v.constructor.name, v.length);
              const r = new Blob(['abcd']).stream().getReader({ mode: 'byob' });
              const b = (await r.read(new Uint16Array(new ArrayBuffer(8), 2, 2))).value;
              console.log(b.constructor.name, b.byteOffset, b.length, b.buffer.byteLength, b[0]);
            })();</script>
            """, files);
        Assert.Equal("Uint8Array 2|Uint16Array 2 2 8 25185", log);
    }

    [Fact]
    public void A_quirks_document_scrolls_its_body_and_an_xpath_prefix_may_name_no_namespace()
    {
        // A document parsed without a doctype is in quirks mode.
        string log = Run("""
            <script>
            const quirks = new DOMParser().parseFromString('<p>x</p>', 'text/html');
            console.log(quirks.scrollingElement === quirks.body, document.scrollingElement === document.documentElement);
            console.log(document.evaluate('count(//x:p)', quirks, () => '', XPathResult.NUMBER_TYPE).numberValue);
            </script>
            """);
        Assert.Equal("true true|0", log);
    }
}
