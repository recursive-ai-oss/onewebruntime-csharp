using System;
using System.Threading;
using RecursiveAI.OneHtml.Mutation;
#if SMOKE_SCRIPT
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
    private sealed class QueueContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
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

        Console.WriteLine("ok");
        return 0;
    }
#endif
}
