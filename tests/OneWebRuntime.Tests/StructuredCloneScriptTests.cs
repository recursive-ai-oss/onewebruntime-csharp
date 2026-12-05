using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Structured clone through the script engine (HTML §2.7): the graph, the serializable platform objects, transfer, messages and IndexedDB records.</summary>
public sealed class StructuredCloneScriptTests
{
    [Fact]
    public void A_graph_of_script_values_clones_with_shared_references_and_cycles()
    {
        var w = new ScriptWorld("");
        Assert.Equal("true|true|3|1,2|2|7|x|1|true", w.Eval("""
            const shared = { n: 1 };
            const src = { a: [shared, shared, 3], d: new Date(7), m: new Map([[1, 2]]), s: new Set(['x']), u: undefined, big: 5n };
            src.self = src;
            const c = structuredClone(src);
            [c !== src, c.self === c, c.a[2], [...c.m][0].join(), c.m.size === 1 ? 2 : 0, c.d.getTime(), [...c.s][0],
             c.a[0].n, c.a[0] === c.a[1] && c.a[0] !== shared && 'u' in c && c.u === undefined].join('|')
            """));
    }

    [Fact]
    public void Undefined_and_primitives_clone_to_themselves()
    {
        var w = new ScriptWorld("");
        Assert.Equal("undefined|null|1.5|s|true|-0", w.Eval("""
            [structuredClone(undefined), structuredClone(null), structuredClone(1.5), structuredClone('s'), structuredClone(true),
             Object.is(structuredClone(-0), -0) ? '-0' : 'other'].map(String).join('|')
            """));
    }

    [Fact]
    public void A_function_or_symbol_is_a_DataCloneError_DOMException()
    {
        var w = new ScriptWorld("");
        Assert.Equal("DOMException|DataCloneError|25|DOMException|DataCloneError", w.Eval("""
            const out = [];
            for (const bad of [() => 1, Symbol('s')]) {
              try { structuredClone(bad); } catch (e) { out.push(e.constructor.name, e.name, ...(out.length ? [] : [e.code])); }
            }
            out.join('|')
            """));
        Assert.Equal("DataCloneError", w.Eval("try { structuredClone({ f() {} }); 'none' } catch (e) { e.name }"));
    }

    [Fact]
    public void Blob_and_File_clone_with_their_bytes_type_and_name()
    {
        var w = new ScriptWorld("");
        Assert.Equal("true|3|text/plain|true|a.txt|42|5|true", w.Eval("""
            const blob = new Blob(['abc'], { type: 'text/plain' });
            const file = new File(['hello'], 'a.txt', { lastModified: 42 });
            const b = structuredClone(blob), f = structuredClone({ file }).file;
            [b instanceof Blob && b !== blob, b.size, b.type, f instanceof File && f !== file, f.name, f.lastModified, f.size, !(b instanceof File)].join('|')
            """));
    }

    [Fact]
    public void Geometry_objects_and_DOMException_clone_to_the_same_interface()
    {
        var w = new ScriptWorld("");
        Assert.Equal("true|1,2,3,4|true|5,6,7,8|true|NotFoundError|msg|8", w.Eval("""
            const r = structuredClone(new DOMRect(1, 2, 3, 4)), p = structuredClone(new DOMPoint(5, 6, 7, 8)), e = structuredClone(new DOMException('msg', 'NotFoundError'));
            [r instanceof DOMRect, [r.x, r.y, r.width, r.height], p instanceof DOMPoint, [p.x, p.y, p.z, p.w], e instanceof DOMException, e.name, e.message, e.code].join('|')
            """));
    }

    [Fact]
    public void Transferring_an_ArrayBuffer_detaches_it_and_the_copy_keeps_the_bytes()
    {
        var w = new ScriptWorld("");
        Assert.Equal("0|4|9|true", w.Eval("""
            const ab = new ArrayBuffer(4); new Uint8Array(ab)[0] = 9;
            const moved = structuredClone(ab, { transfer: [ab] });
            [ab.byteLength, moved.byteLength, new Uint8Array(moved)[0], moved !== ab].join('|')
            """));
        Assert.Equal("DataCloneError", w.Eval("const x = new ArrayBuffer(1); try { structuredClone(x, { transfer: [x, x] }); 'none' } catch (e) { e.name }"));
        Assert.Equal("1", w.Eval("const y = new ArrayBuffer(1); try { structuredClone(() => 1, { transfer: [y] }); } catch (e) {} String(y.byteLength)"));
    }

    [Fact]
    public void A_transferred_MessagePort_arrives_as_a_new_object_and_the_old_one_is_detached()
    {
        var env = new Env();
        env.Script("""
            const { port1, port2 } = new MessageChannel();
            const copy = structuredClone({ p: port1 }, { transfer: [port1] });
            log(copy.p instanceof MessagePort, copy.p !== port1);
            copy.p.onmessage = e => log('got', e.data);
            port2.postMessage('hello');
            """);
        Assert.Equal(["true true", "got hello"], env.Log);
    }

    [Fact]
    public void A_Blob_posted_through_a_channel_arrives_in_a_message_event()
    {
        var env = new Env();
        env.Script("""
            const ch = new MessageChannel();
            ch.port2.onmessage = async e => log(e.data instanceof Blob, e.data.size, e.data.type, await e.data.text());
            ch.port1.postMessage(new Blob(['xyz'], { type: 'text/x' }));
            """);
        env.Run();
        env.WaitAndRun();
        Assert.Equal(["true 3 text/x xyz"], env.Log);
    }

    [Fact]
    public void Messages_carry_undefined_a_transferred_buffer_and_a_port_list()
    {
        var env = new Env();
        env.Script("""
            const ch = new MessageChannel();
            const seen = [];
            ch.port2.onmessage = e => { log(e.data === undefined ? 'undefined' : typeof e.data, e.ports.length); };
            ch.port1.postMessage(undefined);
            const ab = new ArrayBuffer(8);
            const inner = new MessageChannel();
            ch.port2.addEventListener('message', e => { if (e.data && e.data.buf) { log('buf', e.data.buf.byteLength, e.ports.length, e.ports[0] instanceof MessagePort); } });
            ch.port1.postMessage({ buf: ab }, [ab, inner.port1]);
            log('after', ab.byteLength);
            """);
        Assert.Equal(["after 0", "undefined 0", "object 1", "buf 8 1 true"], env.Log);
    }

    [Fact]
    public void Window_postMessage_and_history_state_clone_script_values()
    {
        var env = new Env();
        env.Script("""
            addEventListener('message', e => log('msg', e.data.n, e.data.d instanceof Date, e.origin));
            postMessage({ n: 3, d: new Date(0) }, '*');
            history.pushState({ k: [1, 2] }, '');
            log('state', history.state.k.length, history.state !== history.state ? 'fresh' : 'same');
            """);
        Assert.Equal(["state 2 same", "msg 3 true https://app.test"], env.Log);
    }

    [Fact]
    public void The_C_sharp_clone_path_serializes_every_platform_type_the_engine_does()
    {
        var env = new Env();
        var hub = env.Page.Messaging;
        object?[] values =
        [
            new Blob(new BlobBytes([1, 2, 3], 0, 3), "a/b"),
            new File(new BlobBytes([4, 5], 0, 2), "n.bin", "c/d", 99),
            new DOMRect(1, 2, 3, 4),
            new DOMRectReadOnly(5, 6, 7, 8),
            new DOMPoint(1, 2, 3, 4),
            new DOMPointReadOnly(5, 6, 7, 8),
            new RecursiveAI.OneWebRuntime.Dom.DOMException("m", "SyntaxError"),
        ];
        foreach (object? value in values)
        {
            object? copy = hub.Clone(value, null);
            Assert.NotNull(copy);
            Assert.NotSame(value, copy);
            Assert.Equal(value!.GetType(), copy!.GetType());
        }

        var file = (File)hub.Clone(values[1], null)!;
        Assert.Equal(("n.bin", "c/d", 99L, 2UL), (file.Name, file.Type, file.LastModified, file.Size));
        var undefined = hub.Clone(UndefinedValue.Instance, null);
        Assert.Same(UndefinedValue.Instance, undefined);
    }

    [Fact]
    public void FileList_and_damaged_platform_state_are_handled_in_bounds()
    {
        var files = new List<File> { new(new BlobBytes([1], 0, 1), "a", "", 1), new(new BlobBytes([2], 0, 1), "b", "", 2) };
        var list = new FileList(files);
        (string tag, byte[] payload) = PlatformCloneState.Serialize(list)!.Value;
        var round = Assert.IsType<FileList>(PlatformCloneState.Deserialize(tag, payload));
        Assert.Equal(2u, round.Length);
        Assert.Equal("b", round.Item(1)!.Name);

        // Every truncation of a valid payload is a DataCloneError, never an exception of another kind or a huge allocation.
        foreach (string t in new[] { "DOMException", "DOMRect", "Blob", "File", "FileList" })
        {
            (string tag2, byte[] bytes) = t switch
            {
                "DOMException" => PlatformCloneState.Serialize(new RecursiveAI.OneWebRuntime.Dom.DOMException("m", "n"))!.Value,
                "DOMRect" => PlatformCloneState.Serialize(new DOMRect(1, 2, 3, 4))!.Value,
                "Blob" => PlatformCloneState.Serialize(new Blob(new BlobBytes([1], 0, 1), "t"))!.Value,
                "File" => PlatformCloneState.Serialize(files[0])!.Value,
                _ => (tag, payload),
            };
            for (int cut = 0; cut < bytes.Length; cut++)
            {
                var ex = Assert.ThrowsAny<Exception>(() => PlatformCloneState.Deserialize(tag2, bytes.AsSpan(0, cut)));
                Assert.Equal("DataCloneError", Assert.IsType<RecursiveAI.OneWebRuntime.Dom.DomException>(ex).Name);
            }
        }

        // A declared length far past the data.
        byte[] huge = [1, 0xFF, 0xFF, 0xFF, 0xFF];
        Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => PlatformCloneState.Deserialize("DOMException", huge));
        Assert.Null(PlatformCloneState.Deserialize("Unknown", []));
    }
}
