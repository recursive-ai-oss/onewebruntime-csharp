using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The realm's global object is the Window platform object seen through its WindowProxy (HTML 7.2.2, 7.3).</summary>
public sealed class WindowGlobalTests
{
    [Fact]
    public void The_global_is_one_window_under_every_name()
    {
        var w = new ScriptWorld("<p id=p></p>");
        Assert.Equal("true|true|true|true|true|true|true|[object Window]", w.Eval("""
            [window === self, self === globalThis, window === window.window, this === window, parent === window, top === window, frames === window,
             Object.prototype.toString.call(window)].join('|')
            """));
        Assert.Equal("function|true|true", w.Eval("[typeof Window, window instanceof Window, window instanceof EventTarget].join('|')"));
        Assert.Equal("true", w.Eval("String(Object.getPrototypeOf(Object.getPrototypeOf(window)) !== null)"));
    }

    [Fact]
    public void The_window_is_an_event_target_and_receives_events_that_bubble_from_the_document()
    {
        var w = new ScriptWorld("<p id=p></p>");
        Assert.Equal("p|p", w.Eval("""
            const out = [];
            addEventListener('ping', e => out.push(e.target.id));
            window.addEventListener('ping', e => out.push(e.target.id));
            document.getElementById('p').dispatchEvent(new Event('ping', { bubbles: true }));
            out.join('|')
            """));
    }

    [Fact]
    public void Document_and_timers_are_the_generated_members()
    {
        var w = new ScriptWorld("<p id=p></p>");
        Assert.Equal("true|true|number", w.Eval("[document === window.document, setTimeout === window.setTimeout, typeof setTimeout(() => {}, 0)].join('|')"));
        Assert.Equal("HTMLParagraphElement", w.Eval("p.constructor.name"));
    }

    [Fact]
    public void Onerror_gets_five_arguments_and_a_true_result_cancels_the_report()
    {
        var w = new ScriptWorld("");
        w.Eval("var seen; window.onerror = function (m, f, l, c, e) { seen = [typeof m, typeof f, typeof l, typeof c, e instanceof Error].join(); return true; }; reportError(new Error('boom'));");
        Assert.Equal("string,string,number,number,true", w.Eval("seen"));
        Assert.Equal("function", w.Eval("typeof window.onerror"));
        Assert.Equal("null", w.Eval("String(window.onbeforeunload)"));
    }

    [Fact]
    public void A_timer_callback_runs()
    {
        var env = new Env();
        env.Script("setTimeout(() => log('t'), 0); setTimeout('log(\"s\")', 0); setTimeout((a, b) => log('args', a, b), 0, 1, 2);");
        env.Tick(1);
        Assert.Equal(["t", "s", "args 1 2"], env.Log);
        Assert.Empty(env.Console.Messages);
    }

    [Fact]
    public void Location_named_access_and_event_view_resolve_through_the_global()
    {
        var w = new ScriptWorld("<p id=named></p>");
        Assert.Equal("true|true|HTMLParagraphElement|undefined", w.Eval("""
            [typeof location === 'object' && location === window.location, location.href.startsWith('https://example.test/'), named.constructor.name, typeof nothingByThisName].join('|')
            """));
        Assert.Equal("true", w.Eval("String(new UIEvent('x', { view: window }).view === window)"));
    }
}
