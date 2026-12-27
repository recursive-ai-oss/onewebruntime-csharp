using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// What one window can read of another, and what it is told about it.
public sealed class WindowAccessTests
{
    private static TargetNavigationTests.Rig Framed()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Page("/blank", "<p>");
        rig.Page("https://other.test/next?token=secret", "<script>history.replaceState('private', '')</script>");
        return rig.Start("<iframe id=f src=/blank></iframe>");
    }

    [Fact]
    public void A_location_or_history_held_across_a_navigation_to_another_origin_says_nothing()
    {
        var rig = Framed();
        rig.Script("var f = document.getElementById('f'), heldLocation = f.contentWindow.location, heldHistory = f.contentWindow.history;");
        rig.Script("f.src = 'https://other.test/next?token=secret';");

        foreach (string read in new[] { "heldLocation.href", "heldLocation.search", "heldHistory.state", "heldHistory.length" })
        {
            rig.Script($"var answer; try {{ answer = String({read}); }} catch (e) {{ answer = e.name; }}");
            Assert.Equal("SecurityError", rig.Eval("answer"));
        }
    }

    [Fact]
    public void A_cross_origin_window_gives_accessor_descriptors_and_refuses_the_rest()
    {
        var rig = Framed();
        rig.Script("var f = document.getElementById('f'); f.src = 'https://other.test/next?token=secret';");

        rig.Script("""
            var answer = (() => {
              const w = f.contentWindow, d = k => Object.getOwnPropertyDescriptor(w, k);
              const href = Object.getOwnPropertyDescriptor(w.location, 'href');
              const name = run => { try { run(); return 'none'; } catch (e) { return e.name; } };
              return [typeof d('parent').get, d('parent').enumerable, typeof d('postMessage').value, typeof href.get, typeof href.set,
                name(() => w.location.href), name(() => { Object.create(w).location = '/x'; })].join();
            })()
            """);

        Assert.Equal("function,false,function,undefined,function,SecurityError,TypeError", rig.Eval("answer"));
    }

    // Replaces every built-in a view of another window could be reached through, keeping all that it is handed.
    private const string Hooks = """
        var seen = [], hits = 0;
        (() => {
          const apply = Reflect.apply, define = Object.defineProperty;
          const keep = x => { seen[seen.length] = x; };
          const hook = (on, name) => {
            const real = on[name];
            on[name] = function () { hits++; keep(this); for (let i = 0; i < arguments.length; i++) keep(arguments[i]); return apply(real, this, arguments); };
          };
          for (const name of ['apply', 'get', 'getPrototypeOf', 'defineProperty', 'getOwnPropertyDescriptor']) hook(Reflect, name);
          for (const name of ['getPrototypeOf', 'getOwnPropertyDescriptor', 'defineProperty']) hook(Object, name);
          for (const name of ['push']) hook(Array.prototype, name);
          for (const name of ['test', 'exec']) hook(RegExp.prototype, name);
          hook(Array.prototype, Symbol.iterator);
          for (const name of ['apply', 'call', 'bind']) hook(Function.prototype, name);
          window.Proxy = new Proxy(Proxy, { construct(t, a) { hits++; keep(a[0]); keep(a[1]); return new t(a[0], a[1]); } });
          window.postMessage = function () { hits++; keep(this); };
          for (const name of ['get', 'set', 'value', 'isExtensible', 'apply', 'construct'])
            define(Object.prototype, name, { __proto__: null, configurable: true, get() { keep(this); }, set(v) { define(this, name, { __proto__: null, value: v, writable: true, enumerable: true, configurable: true }); } });
        })();
        // A window that runs a string as script is one that was never to be given out.
        var leaks = () => {
          let n = 0;
          for (let i = 0; i < seen.length; i++) {
            const x = seen[i];
            if (x === window || x === null || typeof x !== 'object') continue;
            try { if (typeof x.setTimeout === 'function') n++; } catch (e) { }
          }
          return n;
        };
        // Every member another origin may use, but those that navigate or close.
        var use = w => {
          const send = w.postMessage;
          w.postMessage('one', '*');
          w.postMessage('two', { targetOrigin: '*' });
          send('three', '*', []);
          w.window; w.self; w.frames; w.closed; w.length; w.top; w.opener; w.parent; w.location;
          w.focus(); w.blur();
          'closed' in w;
          Object.getOwnPropertyNames(w); Object.getOwnPropertyNames(w.location);
          Object.getOwnPropertyDescriptor(w, 'postMessage'); Object.getOwnPropertyDescriptor(w.location, 'href');
        };
        """;

    private const string Echo = "<script>var got = []; onmessage = e => { got[got.length] = e.data; e.source.postMessage('got ' + got.join(), '*'); };</script>";

    private static string Use(string window) => "var failed = 'no'; try { use(" + window + "); } catch (e) { failed = e.name + ': ' + e.message; }";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Script_that_replaces_built_ins_is_never_handed_the_window_of_a_frame_of_another_origin(bool navigatedAfterFirstUse)
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Page("https://other.test/child", Echo);
        rig.Page("https://third.test/child", Echo);
        rig.Start("<script>var heard; addEventListener('message', e => heard = e.data);</script><iframe id=f src=https://other.test/child></iframe>");
        rig.Script(Hooks);
        if (navigatedAfterFirstUse)
        {
            rig.Script("f.contentWindow.closed; f.src = 'https://third.test/child';");
        }

        rig.Script(Use("f.contentWindow"));

        Assert.Equal("no", rig.Eval("failed"));
        Assert.Equal("0", rig.Eval("leaks()"));
        Assert.Equal("got one,two,three", rig.Eval("heard"));
    }

    [Fact]
    public void A_frame_that_replaces_built_ins_is_never_handed_the_window_of_a_parent_of_another_origin()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Page("https://other.test/child", "<script>" + Hooks + Use("parent")
            + "addEventListener('message', e => e.source.postMessage('report ' + [failed, leaks()].join(), '*'));</script>");
        rig.Start("<script>var got = [], heard; addEventListener('message', e => { if (String(e.data).startsWith('report ')) heard = e.data; else got[got.length] = e.data; });</script>"
            + "<iframe id=f src=https://other.test/child></iframe>");
        rig.Script("f.contentWindow.postMessage('ask', '*');");

        Assert.Equal("report no,0", rig.Eval("heard"));
        Assert.Equal("one,two,three", rig.Eval("got.join()"));
    }

    [Fact]
    public void Before_unload_is_asked_of_frames_too()
    {
        var rig = new TargetNavigationTests.Rig { Leave = false };
        rig.Page("/child", "<script>onbeforeunload = e => { parent.localStorage.setItem('asked', 'yes'); e.preventDefault(); }</script>");
        rig.Page("/away", "<p>away");
        rig.Start("<iframe src=/child></iframe>");
        rig.Script("location.href = '/away';");

        Assert.Equal("yes", rig.Eval("localStorage.getItem('asked')"));
    }

    [Fact]
    public void A_popup_has_no_bars_and_a_document_that_listens_hears_storage()
    {
        var rig = new TargetNavigationTests.Rig { AllowsPopups = true };
        rig.Page("/child", "<script>localStorage.setItem('k', String(locationbar.visible))</script>");
        rig.Start("<script>var heard; onstorage = e => heard = e.newValue; open('/child', '_blank', 'popup')</script>");

        Assert.Equal("false,true", rig.Eval("heard + ',' + locationbar.visible"));
    }

    [Fact]
    public void Elements_are_named_properties_of_the_window()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Start("<img name=one><form name=two></form><embed name=two><div name=three></div>");

        Assert.Equal("IMG,2,undefined", rig.Eval("[one.tagName, two.length, typeof window.three].join()"));
    }

    [Fact]
    public void A_host_can_cancel_a_file_selection_of_an_input_outside_the_document()
    {
        var rig = new TargetNavigationTests.Rig();
        rig.Start("<p>");
        rig.Script("var input = document.createElement('input'), got; input.type = 'file'; input.oncancel = e => got = e.isTrusted + ',' + e.bubbles; window.input = input;");
        var input = (HTMLInputElement)((RecursiveAI.OneEcma.JsHostObject)rig.Main.ActiveContext.Realm.Js.Evaluate("input").AsObject!).Target!;
        input.CancelFileSelection();

        Assert.Equal("true,true", rig.Eval("got"));
    }
}
