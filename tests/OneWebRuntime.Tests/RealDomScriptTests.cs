using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The generated bindings over the real DOM behaviour: no stubs, a real document and event loop.</summary>
public sealed class RealDomScriptTests
{
    [Fact]
    public void Script_builds_a_tree_and_the_same_objects_come_back_in_C_sharp()
    {
        var w = new ScriptWorld("<div id=r></div>");
        Assert.Equal("true|true|3|<b>x</b>text", w.Eval("""
            const r = document.getElementById('r');
            const b = document.createElement('b');
            b.append('x');
            r.append(b, 'text');
            r.marker = 7;
            [r === document.getElementById('r'), b.parentNode === r, r.childNodes.length + 1, r.innerHTML].join('|')
            """));
        Assert.Equal("7", w.Eval("document.getElementById('r').marker"));
        Assert.True(WebRealm.TryUnwrap<Element>(w.Engine.Evaluate("r"), out var element));
        Assert.Same(element, w.Context.Dom!.Wrap(w.Dom.Find("r")));
        Assert.Equal("<b>x</b>text", element.InnerHTML);
    }

    [Fact]
    public void A_DOMException_from_a_real_DOM_call_is_a_DOMException_in_script_and_a_DomException_in_C_sharp()
    {
        var w = new ScriptWorld("<div id=r></div>");
        Assert.Equal("true|HierarchyRequestError|3", w.Eval("""
            let caught;
            try { document.getElementById('r').appendChild(document); } catch (e) { caught = e; }
            [caught instanceof DOMException, caught.name, caught.code].join('|')
            """));
        var root = (Element)w.Context.Dom!.Wrap(w.Dom.Find("r"))!;
        var error = Assert.Throws<DomException>(() => root.AppendChild(w.Context.Dom!.Wrap(w.Dom.Document.Root)!));
        Assert.Equal("HierarchyRequestError", error.Name);
    }

    [Fact]
    public void Events_dispatch_through_the_bindings_in_capture_target_bubble_order()
    {
        var w = new ScriptWorld("<div id=outer><p id=inner></p></div>");
        Assert.Equal("capture outer|target inner|bubble outer|true", w.Eval("""
            const out = [];
            const outer = document.getElementById('outer'), inner = document.getElementById('inner');
            outer.addEventListener('go', e => out.push('capture ' + e.currentTarget.id), true);
            inner.addEventListener('go', e => out.push('target ' + e.target.id));
            outer.addEventListener('go', e => out.push('bubble ' + e.currentTarget.id));
            const ev = new Event('go', { bubbles: true });
            inner.dispatchEvent(ev);
            out.concat([ev.defaultPrevented === false]).join('|')
            """));
    }

    [Fact]
    public void A_value_passes_where_a_union_is_expected_without_naming_the_union()
    {
        var w = new ScriptWorld("<div id=r></div>");
        var root = (Element)w.Context.Dom!.Wrap(w.Dom.Find("r"))!;
        var child = (Element)w.Context.Dom!.Wrap(w.Context.Dom!.Document.CreateElement("i"))!;
        root.Append(child, "text");
        Assert.Equal("<i></i>text", root.InnerHTML);
    }

    [Fact]
    public void Dataset_keys_enumerate_in_script()
    {
        var w = new ScriptWorld("<div id=r data-a-b=1 data-c=2></div>");
        Assert.Equal("aB,c|1|2", w.Eval("""
            const d = document.getElementById('r').dataset;
            const keys = []; for (const k in d) keys.push(k);
            [keys.join(','), d.aB, d.c].join('|')
            """));
    }

    [Fact]
    public void A_bad_argument_names_the_C_sharp_member_and_the_argument()
    {
        var w = new ScriptWorld("<div id=r></div>");
        string text = w.Eval("""
            const out = [];
            for (const f of [() => document.createElement(), () => document.getElementById('r').appendChild({}), () => document.getElementById.call({}, 'r'), () => new Event()]) {
              try { f(); out.push('no error'); } catch (e) { out.push(e.name + ': ' + e.message); }
            }
            out.join('\n')
            """);
        w.Log.Add(text);
        Assert.Contains("TypeError: Document.CreateElement", text, StringComparison.Ordinal);
        Assert.Contains("Node.AppendChild", text, StringComparison.Ordinal);
        Assert.Contains("argument 'node'", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Buffer_sources_round_trip_between_script_and_C_sharp()
    {
        var w = new ScriptWorld("<p></p>");
        var value = w.Engine.Evaluate("new Uint8Array([1, 2, 255, 0]).subarray(1, 3)");
        var bytes = Bindings.Buffers.ToBytes(new Bindings.Arg(w.Realm, "Test.Member", "Member(x)", "x"), value);
        Assert.Equal(new byte[] { 2, 255 }, bytes.ToArray());
        var back = Bindings.Buffers.FromBytes(w.Realm, new byte[] { 9, 8 }, view: false);
        w.Realm.Js.DefineData(w.Realm.Js.Global, "back", back);
        Assert.Equal("true|2|9", w.Eval("[back instanceof ArrayBuffer, back.byteLength, new Uint8Array(back)[0]].join('|')"));
    }
}
