using System;
using System.Threading;
using RecursiveAI.OneHtml.Mutation;
#if SMOKE_SCRIPT
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
#endif
#if SMOKE_DOM_ONLY
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
#endif

namespace RecursiveAI.OneWebRuntime.AotSmoke;

/// <summary>
/// Exercises what a document with script does at run time, so a NativeAOT publish checks those paths for trim and AOT problems and a run
/// proves them. The build constant selects what the app touches: nothing of this library (the size baseline), the Dom binding group alone,
/// or a whole script environment (DOM and HTML bindings, the event loop, custom elements, promises, errors).
/// </summary>
internal static class Program
{
    private static int Main()
    {
#if SMOKE_SCRIPT
        return ScriptSmoke();
#elif SMOKE_DOM_ONLY
        return DomOnlySmoke();
#else
        var document = MutableDocument.Parse("<p>x</p>");
        Console.WriteLine("baseline " + document.Root.IsNull);
        return 0;
#endif
    }

#if SMOKE_DOM_ONLY
    private static int DomOnlySmoke()
    {
        var registry = new BindingRegistry().Add(DomBindings.Group);
        var realms = new RealmHost<object>(new WebHost(), registry);
        if (realms.EngineCreated)
        {
            Console.Error.WriteLine("an engine exists before script runs");
            return 1;
        }

        var web = realms.GetOrCreate(new object());
        string result = web.Js.Engine.ToDisplayString(web.Js.Evaluate("typeof Node + ',' + typeof Element + ',' + typeof HTMLElement + ',' + (typeof Event === 'function')"));
        if (result != "function,function,undefined,true")
        {
            Console.Error.WriteLine("script result: " + result);
            return 1;
        }

        Console.WriteLine("ok");
        return 0;
    }
#endif

#if SMOKE_SCRIPT
    /// <summary>A synchronization context that queues what is posted to it, so the smoke app can run the event loop by hand.</summary>
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback, object?)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public void Drain()
        {
            while (_queue.TryDequeue(out var item))
            {
                item.Item1(item.Item2);
            }
        }
    }

    /// <summary>Walks the CSS object model: sheets, rules, adopted sheets, computed style, media queries, the CSS namespace and descriptors.</summary>
    private static string? Css()
    {
        var context = new QueueContext();
        var page = new ScriptingContext(new WebHost { SynchronizationContext = context }, new Uri("https://app.test/index.html"),
            MutableDocument.Parse("<!doctype html><html><head><style id=s>p { color: red } @font-face { font-family: F; src: url(a.woff) }</style></head><body><p id=p>x</p></body></html>"));
        var dom = page.Dom!;
        dom.MakeCurrent();
        var document = (Document)dom.Wrap(dom.Document.Root)!;
        var sheet = ((HTMLStyleElement)document.GetElementById("s")!).Sheet!;
        var p = (HTMLElement)document.GetElementById("p")!;
        if (page.WindowObject.GetComputedStyle(p).GetPropertyValue("color") != "rgb(255, 0, 0)")
        {
            return "computed color";
        }

        sheet.InsertRule("p { margin-top: 2px }", 0);
        if (sheet.CssRules.Length != 3 || sheet.CssRules[0]!.CssText != "p { margin-top: 2px; }")
        {
            return "insertRule";
        }

        if (((CSSFontFaceRule)sheet.CssRules[2]!).Style.FontFamily != "F")
        {
            return "descriptors";
        }

        var adopted = new CSSStyleSheet();
        adopted.ReplaceSync("p { padding-top: 5px }");
        document.AdoptedStyleSheets.Add(adopted);
        context.Drain();
        if (page.WindowObject.GetComputedStyle(p).GetPropertyValue("padding-top") != "5px")
        {
            return "adopted sheet";
        }

        p.Style.TrySetPropertyAttribute("backgroundColor", "red");
        if (p.Style.CssText != "background-color: red;")
        {
            return "property attribute";
        }

        if (!CSS.Supports("display", "grid") || CSS.Supports("display", "nonsense-value-here") || CSS.Escape("a b") != "a\\ b")
        {
            return "CSS namespace";
        }

        if (!page.WindowObject.MatchMedia("(min-width: 1px)").Matches)
        {
            return "matchMedia";
        }

        return null;
    }

    private static int ScriptSmoke()
    {
        var document = MutableDocument.Parse("<div id=root></div>");
        var host = new WebHost { SynchronizationContext = new QueueContext() };
        var context = new ScriptingContext(host, new Uri("https://example.test/"), document);
        string result = context.Engine.ToDisplayString(context.Engine.Evaluate("""
            const log = [];
            class Smoke extends HTMLElement {
              static observedAttributes = ['a'];
              connectedCallback() { log.push('connected'); }
              attributeChangedCallback(n, o, v) { log.push('attr ' + n + '=' + v); }
            }
            customElements.define('x-smoke', Smoke);
            const e = document.createElement('x-smoke');
            e.setAttribute('a', '1');
            document.getElementById('root').append(e, 'text');
            let caught = '';
            try { document.createElement('1bad'); } catch (err) { caught = err.name; }
            e.addEventListener('ping', ev => log.push('ping ' + (ev.target === e)));
            e.dispatchEvent(new Event('ping'));
            [e instanceof Smoke, e === document.getElementById('root').firstChild, caught, log.join(';'), document.getElementById('root').textContent].join('|')
            """));
        const string expected = "true|true|InvalidCharacterError|attr a=1;connected;ping true|text";
        if (result != expected)
        {
            Console.Error.WriteLine("script result: " + result);
            return 1;
        }

        // Structured clone with platform objects, the style property accessors, iteration over C# collections and the factory functions.
        string more = context.Engine.ToDisplayString(context.Engine.Evaluate("""
            const c = structuredClone({ d: new Date(5), b: new Blob(['ab']), r: new DOMRect(1, 2, 3, 4), m: new Map([[1, 2]]) });
            const root = document.getElementById('root');
            root.style.color = 'red';
            [c.d.getTime(), c.b.size, c.r.width, c.m.get(1), [...new Headers([['a', '1']])].join(), root.style.color, new Option('t').text].join('|')
            """));
        if (more != "5|2|3|2|a,1|red|t")
        {
            Console.Error.WriteLine("script result (platform): " + more);
            return 1;
        }

        ScriptWorld world = context.GetOrCreateIsolatedWorld("host");
        context.Engine.Evaluate("window.pageOnly = 1; document.getElementById('root').addEventListener('pong', e => window.got = e.detail.n)");
        string isolated = world.Realm.Js.ToDisplayString(world.Evaluate("const r = document.getElementById('root'); r.dispatchEvent(new CustomEvent('pong', { detail: { n: 2 } })); [typeof pageOnly, r instanceof HTMLDivElement, customElements].map(String).join('|')"));
        if (isolated != "undefined|true|null" || context.Engine.ToDisplayString(context.Engine.Evaluate("got")) != "2")
        {
            Console.Error.WriteLine("isolated world: " + isolated);
            return 1;
        }

        if (Css() is { } problem)
        {
            Console.Error.WriteLine("cssom: " + problem);
            return 1;
        }

        if (NetSmoke.Run() is { } netProblem)
        {
            Console.Error.WriteLine("net: " + netProblem);
            return 1;
        }

        string? failure = WebApiSmoke.Run();
        if (failure is not null)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }

        // The HTML behaviour layer: forms, validation, tables, popover invokers and focus on a parsed document.
        var html = new DomHost(MutableDocument.Parse("<form id=f><input id=i name=n required><select name=s><option>a</option><option selected>b</option></select></form><table id=t><tr><td>1</td></tr></table><button id=b popovertarget=p></button><div id=p popover></div>"), new WebHost());
        html.MakeCurrent();
        var page = html.DocumentObject;
        var form = (HTMLFormElement)page.GetElementById("f")!;
        var input = (HTMLInputElement)page.GetElementById("i")!;
        var tableElement = (HTMLTableElement)page.GetElementById("t")!;
        tableElement.InsertRow(-1).InsertCell(-1);
        ((HTMLElement)page.GetElementById("b")!).Click();
        input.Focus();
        if (form.Length != 2 || form.CheckValidity() || tableElement.Rows.Length != 2 || !ReferenceEquals(page.ActiveElement, input) || ((HTMLElement)page.GetElementById("p")!).TogglePopover(default(Union<TogglePopoverOptions, bool>?)))
        {
            Console.Error.WriteLine("html behaviour check failed");
            return 1;
        }

        if (HeadlessSmoke.Run() is { } headless)
        {
            Console.Error.WriteLine("headless: " + headless);
            return 1;
        }

        if (WindowSmoke.Run() is { } window)
        {
            Console.Error.WriteLine("window: " + window);
            return 1;
        }

        if (WorkerSmoke.Run() is { } worker)
        {
            Console.Error.WriteLine("workers: " + worker);
            return 1;
        }

        Console.WriteLine("ok");
        return 0;
    }
#endif
}
