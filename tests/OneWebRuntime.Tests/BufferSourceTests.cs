using System;
using System.Linq;
using RecursiveAI.OneEcma;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Buffer sources from script: ArrayBuffer, SharedArrayBuffer, typed arrays and DataView as arguments and results (Web IDL §3.2.25).</summary>
public sealed class BufferSourceTests
{
    private static ScriptWorld World() => new("<p></p>");

    [Fact]
    public void Every_kind_of_buffer_source_is_read_as_the_bytes_it_covers()
    {
        var w = World();
        w.Realm.Js.DefineData(w.Realm.Js.Global, "shared", JsValue.FromObject(w.Realm.Js.NewSharedArrayBuffer(4)));
        Assert.Equal("bc|bc|bc|bc|4|6", w.Eval("""
            const bytes = new Uint8Array([97, 98, 99, 100]);
            const d = new TextDecoder();
            new Uint8Array(shared).set([97, 98, 99, 100]);
            [d.decode(bytes.subarray(1, 3)),
             d.decode(new DataView(bytes.buffer, 1, 2)),
             d.decode(bytes.slice(1, 3).buffer),
             d.decode(new Uint8Array(shared, 1, 2)),
             new Blob([bytes.buffer]).size,
             new Blob([bytes, new DataView(bytes.buffer, 0, 2)]).size].join('|')
            """));
    }

    [Fact]
    public void Typed_arrays_of_any_element_type_convert_to_memory_and_back()
    {
        var w = World();
        var arg = new Bindings.Arg(w.Realm, "Test.Member", "Member(x)", "x");
        var floats = Bindings.Buffers.ToTyped<float>(arg, w.Engine.Evaluate("new Float32Array([1.5, 2.5, -3])"), JsTypedArrayKind.Float32Array);
        Assert.Equal(new[] { 1.5f, 2.5f, -3f }, floats.ToArray());
        floats.Span[0] = 9f;
        w.Realm.Js.DefineData(w.Realm.Js.Global, "back", Bindings.Buffers.FromTyped<float>(w.Realm, floats, JsTypedArrayKind.Float32Array));
        Assert.Equal("true|3|9", w.Eval("[back instanceof Float32Array, back.length, back[0]].join('|')"));
    }

    [Fact]
    public void DOMMatrix_reads_and_writes_Float32Array_and_Float64Array()
    {
        var w = World();
        Assert.Equal("16|true|5|7|true", w.Eval("""
            const m = DOMMatrix.fromFloat32Array(new Float32Array([1, 0, 0, 1, 5, 7]));
            const out = m.toFloat32Array();
            [out.length, out instanceof Float32Array, m.e, m.f, m.toFloat64Array() instanceof Float64Array].join('|')
            """));
    }

    [Fact]
    public void GetRandomValues_fills_the_callers_view_in_place_and_returns_it()
    {
        var w = World();
        Assert.Equal("true|true|true", w.Eval("""
            const buf = new Uint8Array(64);
            const r = crypto.getRandomValues(buf);
            const inner = new Uint32Array(new ArrayBuffer(32), 8, 4);
            crypto.getRandomValues(inner);
            [r === buf, buf.some(x => x !== 0), new Uint8Array(inner.buffer).slice(0, 8).every(x => x === 0)].join('|')
            """));
        Assert.Equal("TypeMismatchError|QuotaExceededError", w.Eval("""
            const names = [];
            try { crypto.getRandomValues(new Float32Array(2)); } catch (e) { names.push(e.name); }
            try { crypto.getRandomValues(new Uint8Array(65537)); } catch (e) { names.push(e.name); }
            names.join('|')
            """));
    }

    [Fact]
    public void EncodeInto_writes_into_the_callers_Uint8Array()
    {
        var w = World();
        Assert.Equal("3|4|104,195,169,33,0", w.Eval("""
            const dest = new Uint8Array(5);
            const r = new TextEncoder().encodeInto('hé!', dest.subarray(0, 4));
            [r.read, r.written, Array.from(dest).join(',')].join('|')
            """));
        Assert.Equal("TypeError", w.Eval("try { new TextEncoder().encodeInto('x', new Uint16Array(2)); 'ok' } catch (e) { e.name }"));
    }

    [Fact]
    public void A_detached_buffer_or_an_out_of_bounds_view_holds_no_bytes()
    {
        var w = World();
        Assert.Equal("0|0|0|0|0", w.Eval("""
            const ab = new ArrayBuffer(8);
            const view = new Uint8Array(ab);
            ab.transfer();
            const growable = new ArrayBuffer(8, { maxByteLength: 16 });
            const tail = new Uint8Array(growable, 4, 4);
            growable.resize(6);
            [new Blob([ab]).size, new Blob([view]).size, new Blob([tail]).size,
             new TextEncoder().encodeInto('abc', view).written,
             new TextDecoder().decode(tail).length].join('|')
            """));
    }

    [Fact]
    public void Wrong_arguments_name_the_member_and_the_expected_type()
    {
        var w = World();
        string text = w.Eval("""
            let message;
            try { DOMMatrix.fromFloat32Array(new Float64Array(6)); } catch (e) { message = e.name + ': ' + e.message; }
            message
            """);
        Assert.Contains("TypeError", text, StringComparison.Ordinal);
        Assert.Contains("FromFloat32Array", text, StringComparison.Ordinal);
        Assert.Contains("Float32Array", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Byte_results_become_script_buffers()
    {
        var env = new Env();
        env.Script("new Blob(['h\u00e9llo']).arrayBuffer().then(b => log(b instanceof ArrayBuffer, b.byteLength)); new Response(new Uint8Array([1, 2, 3]).subarray(1)).arrayBuffer().then(b => log('response', b.byteLength));");
        for (int i = 0; i < 20 && env.Log.Count < 2; i++)
        {
            env.WaitAndRun();
        }

        Assert.Equal(["true 6", "response 2"], env.Log.OrderBy(x => x.StartsWith("response", StringComparison.Ordinal)).ToList());
    }
}
