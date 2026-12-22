using System;
using System.Collections;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The property attributes of <c>CSSStyleProperties</c> (CSSOM §6.7.1) from script, for style declarations and computed style.</summary>
public sealed class StyleAccessorScriptTests
{
    [Fact]
    public void Camel_webkit_and_dashed_names_read_and_write_the_same_declaration()
    {
        var w = new ScriptWorld("<div id=d style='margin-top: 5px'></div>");
        Assert.Equal("5px|red|red|margin-top: 5px; color: red;|true", w.Eval("""
            const d = document.getElementById('d');
            const before = d.style.marginTop;
            d.style.color = 'red';
            const out = [before, d.style.color, d.style['color'], d.style.cssText, 'backgroundColor' in CSSStyleProperties.prototype];
            out.join('|')
            """));
        Assert.Equal("blue|blue|", w.Eval("""
            const e = document.getElementById('d');
            e.style['background-color'] = 'blue';
            [e.style.backgroundColor, e.style.getPropertyValue('background-color'), (e.style.backgroundColor = '', e.style.backgroundColor)].join('|')
            """));
    }

    [Fact]
    public void Null_clears_a_property_and_an_invalid_value_is_ignored()
    {
        var w = new ScriptWorld("<div id=d style='color: red'></div>");
        Assert.Equal("|red", w.Eval("""
            const d = document.getElementById('d');
            d.style.color = 'not a colour';
            const kept = d.style.color;
            d.style.color = null;
            [d.style.color, kept].join('|')
            """));
    }

    [Fact]
    public void Computed_style_reads_through_the_same_accessors_and_refuses_writes()
    {
        var w = new ScriptWorld("<div id=d style='margin-top: 5px; display: block'></div>");
        Assert.Equal("5px|block|NoModificationAllowedError", w.Eval("""
            const cs = getComputedStyle(document.getElementById('d'));
            let err = 'none';
            try { cs.marginTop = '1px'; } catch (e) { err = e.name; }
            [cs.marginTop, cs['display'], err].join('|')
            """));
    }

    [Fact]
    public void The_property_table_is_defined_once_per_realm_on_first_use()
    {
        var w = new ScriptWorld("<div id=d></div>");
        Assert.Equal("true|function", w.Eval("""
            const d = document.getElementById('d');
            d.style.color;
            const descriptor = Object.getOwnPropertyDescriptor(CSSStyleProperties.prototype, 'borderTopColor');
            [typeof descriptor.get === 'function' && typeof descriptor.set === 'function', typeof d.style.getPropertyValue].join('|')
            """));
    }
}

/// <summary>Iteration over collections that live in C# (Web IDL 3.7.9 to 3.7.12), seen from script.</summary>
public sealed class CollectionScriptTests
{
    [Fact]
    public void A_pair_iterable_iterates_and_sees_changes_made_while_iterating()
    {
        var w = new ScriptWorld("");
        Assert.Equal("a=1,b=2|[object Headers Iterator]|a,b|1,2|a:1;b:2|a=1,b=2,c=3", w.Eval("""
            const h = new Headers([['a', '1'], ['b', '2']]);
            const entries = [...h].map(p => p.join('=')).join(',');
            const tag = Object.prototype.toString.call(h.entries());
            const cb = []; h.forEach((v, k) => cb.push(k + ':' + v));
            const seen = [];
            for (const [k, v] of h) { seen.push(k + '=' + v); if (k === 'a') { h.append('c', '3'); } }
            [entries, tag, [...h.keys()].slice(0, 2).join(), [...h.values()].slice(0, 2).join(), cb.join(';'), seen.join(',')].join('|')
            """));
    }

    [Fact]
    public void A_setlike_has_Set_iterators_and_keys_is_values()
    {
        var w = new ScriptWorld("");
        Assert.Equal("true|true|2|a,b|a,a;b,b|[object Set Iterator]|true|a,a,true|false|true", w.Eval("""
            class X extends HTMLElement {}
            customElements.define('x-states', X);
            const states = new X().attachInternals().states;
            states.add('a'); states.add('b');
            const fe = []; states.forEach(function (v, k, s) { fe.push(v + ',' + k + ',' + (s === states)); });
            [states.keys === states.values, states[Symbol.iterator] === states.values, states.size, [...states].join(),
             [...states.entries()].join(';'), Object.prototype.toString.call(states.values()), states.has('a'), fe[0],
             (states.delete('a'), states.has('a')), states.delete('b')].join('|')
            """));
    }

    [Fact]
    public void A_cursor_walks_a_collection_once_for_a_sequential_iteration()
    {
        var source = new CountingPairs(1000);
        int count = 0;
        while (PairCursor<int, int>.At(source, count, out var pair))
        {
            Assert.Equal(count, pair.Key);
            count++;
        }

        Assert.Equal(1000, count);
        Assert.Equal(1, source.Enumerators);
        Assert.Equal(1001, source.MoveNexts);
    }

    [Fact]
    public void A_cursor_restarts_after_a_jump_or_a_change_and_answers_with_the_pair_now_at_the_index()
    {
        var source = new CountingPairs(10);
        Assert.True(PairCursor<int, int>.At(source, 0, out _));
        Assert.True(PairCursor<int, int>.At(source, 1, out _));
        Assert.True(PairCursor<int, int>.At(source, 7, out var jumped));
        Assert.Equal(7, jumped.Key);
        source.Items.RemoveAt(0);
        Assert.True(PairCursor<int, int>.At(source, 8, out var after));
        Assert.Equal(9, after.Key);
        Assert.False(PairCursor<int, int>.At(source, 50, out _));
    }

    [Fact]
    public void A_link_says_which_rel_tokens_the_engine_acts_on()
    {
        var w = new ScriptWorld("");
        Assert.Equal("true,true,false,TypeError,true,false", w.Eval("""
            const rel = document.createElement('link').relList;
            let other = 'none';
            try { document.createElement('div').classList.supports('a'); } catch (e) { other = e.name; }
            const box = document.createElement('iframe').sandbox;
            [rel.supports('modulepreload'), rel.supports('StyleSheet'), rel.supports('manifest'), other, box.supports('allow-scripts'), box.supports('allow-nothing')].join()
            """));
    }

    [Fact]
    public void The_factory_functions_make_elements_in_the_document()
    {
        var w = new ScriptWorld("<div id=d></div>");
        Assert.Equal("true|t|v|true|true|4|5|true|auto", w.Eval("""
            const o = new Option('t', 'v', true, true), i = new Image(4, 5), a = new Audio('x.mp3');
            [o instanceof HTMLOptionElement, o.text, o.value, o.defaultSelected, o.selected, i.getAttribute('width'), i.getAttribute('height'),
             i.ownerDocument === document, a.getAttribute('preload')].join('|')
            """));
    }

    [Fact]
    public void Constructors_find_the_running_document_and_createObjectURL_takes_a_Blob()
    {
        var w = new ScriptWorld("");
        Assert.Equal("true|true|blob:|true", w.Eval("""
            const t = new Text('x'), r = new Range();
            const url = URL.createObjectURL(new Blob(['a']));
            [t.ownerDocument === document, r.startContainer === document, url.slice(0, 5), (URL.revokeObjectURL(url), true)].join('|')
            """));
    }

    [Fact]
    public void A_sequence_iterator_is_not_closed_when_an_item_fails_to_convert()
    {
        // Web IDL 3.2.21.1 converts items without closing the iterator; Chrome for Testing agrees (no return() call).
        var w = new ScriptWorld("");
        Assert.Equal("threw boom|[]", w.Eval("""
            const log = [];
            let i = 0;
            const iterable = { [Symbol.iterator]() { return { next() { return i++ ? { done: true } : { done: false, value: ['a', { toString() { throw new Error('boom'); } }] }; }, return() { log.push('return'); return {}; } }; } };
            let r;
            try { new Headers(iterable); } catch (e) { r = 'threw ' + e.message; }
            r + '|' + JSON.stringify(log)
            """));
    }

    private sealed class CountingPairs(int count) : IEnumerable<KeyValuePair<int, int>>
    {
        public List<KeyValuePair<int, int>> Items { get; } = Build(count);

        public int Enumerators { get; private set; }

        public int MoveNexts { get; private set; }

        public bool Fail { get; set; }

        private static List<KeyValuePair<int, int>> Build(int count)
        {
            var list = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < count; i++)
            {
                list.Add(new KeyValuePair<int, int>(i, i * 2));
            }

            return list;
        }

        public IEnumerator<KeyValuePair<int, int>> GetEnumerator()
        {
            Enumerators++;
            bool failOnce = Fail;
            Fail = false;
            if (failOnce)
            {
                throw new InvalidOperationException("Collection was modified.");
            }

            foreach (var item in Items)
            {
                MoveNexts++;
                yield return item;
            }

            MoveNexts++;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

/// <summary>IndexedDB values from script and from C# go through the engine's structured clone (IndexedDB §7).</summary>
public sealed class IndexedDbScriptTests
{
    [Fact]
    public void A_File_put_from_script_reads_back_as_a_File_with_its_bytes()
    {
        var env = new Env();
        env.Script("""
            const open = indexedDB.open('files', 1);
            open.onupgradeneeded = () => open.result.createObjectStore('s');
            open.onsuccess = () => {
              const db = open.result;
              const tx = db.transaction('s', 'readwrite');
              tx.objectStore('s').put(new File(['hello'], 'a.txt', { type: 'text/plain', lastModified: 7 }), 'k');
              tx.oncomplete = () => {
                const get = db.transaction('s').objectStore('s').get('k');
                get.onsuccess = async () => log(get.result instanceof File, get.result.name, get.result.size, get.result.lastModified, await get.result.text());
              };
            };
            """);
        env.WaitAndRun();
        env.WaitAndRun();
        Assert.Equal(["true a.txt 5 7 hello"], env.Log);
    }

    [Fact]
    public void Script_records_keep_their_shape_and_keys_come_from_key_paths_and_arrays()
    {
        var env = new Env();
        env.Script("""
            const open = indexedDB.open('records', 1);
            open.onupgradeneeded = () => {
              const s = open.result.createObjectStore('s', { keyPath: 'id' });
              s.createIndex('byTags', 'tags', { multiEntry: true });
              s.createIndex('byPair', ['a', 'b']);
            };
            open.onsuccess = () => {
              const db = open.result;
              const tx = db.transaction('s', 'readwrite');
              const s = tx.objectStore('s');
              s.put({ id: 1, when: new Date(5), tags: ['x', 'y'], a: 1, b: 'q', nested: { n: [1, 2] }, u: undefined });
              s.put({ id: [2, 'k'], tags: ['y'], a: 2, b: 'r' });
              tx.oncomplete = () => {
                const t2 = db.transaction('s');
                const g = t2.objectStore('s').get(1);
                g.onsuccess = () => log('rec', g.result.when instanceof Date, g.result.when.getTime(), g.result.nested.n.length, 'u' in g.result);
                const miss = t2.objectStore('s').get(99);
                miss.onsuccess = () => log('missing', miss.result);
                const c = t2.objectStore('s').index('byTags').getAllKeys('y');
                c.onsuccess = () => log('tagged', JSON.stringify(c.result));
                const p = t2.objectStore('s').index('byPair').get([2, 'r']);
                p.onsuccess = () => log('pair', JSON.stringify(p.result.id));
                log('cmp', indexedDB.cmp([1, 2], [1, 3]), indexedDB.cmp(new Date(1), new Date(2)), IDBKeyRange.bound(1, 5).includes(3));
              };
            };
            """);
        env.WaitAndRun();
        env.WaitAndRun();
        Assert.Equal(["cmp -1 -1 true", "rec true 5 2 true", "missing undefined", "tagged [[2,\"k\"],1]".Replace("[[2,\"k\"],1]", "[1,[2,\"k\"]]"), "pair [2,\"k\"]"], env.Log);
    }

    [Fact]
    public void C_sharp_values_and_files_round_trip_through_the_script_model()
    {
        var env = new Env();
        var model = new ScriptIdbValueModel(env.Page);
        var file = new File(new BlobBytes([1, 2, 3], 0, 3), "f.bin", "x/y", 11);
        byte[] stored = model.Serialize(file);
        var back = Assert.IsType<File>(model.Deserialize(stored));
        Assert.Equal(("f.bin", "x/y", 11L, 3UL), (back.Name, back.Type, back.LastModified, back.Size));

        byte[] plain = model.Serialize(new Dictionary<string, object?> { ["a"] = 1.0, ["l"] = new List<object?> { "x", null } });
        Assert.Equal((byte)6, plain[0]);
        var dict = Assert.IsType<Dictionary<string, object?>>(model.Deserialize(plain));
        Assert.Equal(1.0, dict["a"]);

        Assert.Same(RecursiveAI.OneWebRuntime.Html.UndefinedValue.Instance, model.Deserialize(model.Serialize(RecursiveAI.OneWebRuntime.Html.UndefinedValue.Instance)));
        Assert.True(model.ToKey(new List<object?> { 1.0, "a" }).Key is { } key && key.Type == RecursiveAI.OneWebRuntime.IndexedDb.Engine.KeyType.Array);
        Assert.True(model.ToKey(RecursiveAI.OneWebRuntime.Html.UndefinedValue.Instance).IsInvalid);
    }
}

/// <summary>Web IDL 3.7.6: an interface with an indexed property getter and an integer <c>length</c> and no <c>iterable</c> iterates as an array does.</summary>
public sealed class IndexedCollectionIterationScriptTests
{
    [Fact]
    public void Live_collections_iterate_with_for_of_and_share_the_array_values_function()
    {
        var w = new ScriptWorld("<style>a{}</style><style>b{}</style><div id=d><i></i><b></b></div><p class='x y'></p>");
        Assert.Equal("I,B|2|x,y|true|true|true", w.Eval("""
            const kids = [], sheets = [], tokens = [];
            for (const c of document.getElementById('d').children) kids.push(c.tagName);
            let n = 0;
            for (const s of document.styleSheets) n++;
            for (const t of document.querySelector('p').classList) tokens.push(t);
            [kids.join(), n, tokens.join(),
             HTMLCollection.prototype[Symbol.iterator] === Array.prototype.values,
             StyleSheetList.prototype[Symbol.iterator] === Array.prototype.values,
             DOMTokenList.prototype[Symbol.iterator] === Array.prototype.values].join('|')
            """));
    }

    [Fact]
    public void The_iterator_is_a_writable_configurable_non_enumerable_property()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("true|true|false", w.Eval("""
            const d = Object.getOwnPropertyDescriptor(CSSRuleList.prototype, Symbol.iterator);
            [d.writable, d.configurable, d.enumerable].join('|')
            """));
    }
}
