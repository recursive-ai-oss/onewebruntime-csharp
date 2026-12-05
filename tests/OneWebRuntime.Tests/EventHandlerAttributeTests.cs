using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Event handler content attributes (HTML §8.1.8.1): compiled lazily, scoped, reflected by the IDL attribute, reported when they do not compile.</summary>
public sealed class EventHandlerAttributeTests
{
    [Fact]
    public void An_attribute_compiles_to_a_handler_that_runs_with_the_element_as_this()
    {
        var w = new ScriptWorld("<div id=d onclick=\"window.ran = [this.id, typeof event, event.type].join()\">x</div>");
        Assert.Equal("function", w.Eval("typeof d.onclick"));
        w.Eval("d.click()");
        Assert.Equal("d,object,click", w.Eval("ran"));
    }

    [Fact]
    public void The_scope_chain_is_the_element_its_form_owner_and_the_document()
    {
        var w = new ScriptWorld("<form id=f><input id=i name=nm onclick=\"window.seen = [typeof elements, typeof getElementById, id, typeof nm].join()\"></form>");
        w.Eval("i.click()");
        // `elements` comes from the form owner, `getElementById` from the document, `id` from the element itself, `nm` is a control of the form.
        Assert.Equal("object,function,i,object", w.Eval("seen"));
    }

    [Fact]
    public void Body_onload_is_the_window_handler_and_runs_at_load()
    {
        var w = new ScriptWorld("<body onload=\"window.bodyLoaded = this === window\">");
        Assert.Equal("function", w.Eval("typeof window.onload"));
        Assert.Equal("true", w.Eval("String(document.body.onload === window.onload)"));
        w.Eval("window.dispatchEvent(new Event('load'))");
        Assert.Equal("true", w.Eval("String(bodyLoaded)"));
    }

    [Fact]
    public void Removing_the_attribute_or_setting_null_removes_the_handler()
    {
        var w = new ScriptWorld("<div id=d onclick=\"window.n = (window.n || 0) + 1\"></div>");
        w.Eval("d.click(); d.removeAttribute('onclick')");
        Assert.Equal("null", w.Eval("String(d.onclick)"));
        w.Eval("d.click()");
        Assert.Equal("1", w.Eval("String(n)"));
        w.Eval("d.setAttribute('onclick', 'window.n += 10'); d.click()");
        Assert.Equal("11", w.Eval("String(n)"));
        w.Eval("d.onclick = null; d.click()");
        Assert.Equal("11", w.Eval("String(n)"));
        // The IDL attribute set after the content attribute replaces it; removing the content attribute then clears the handler.
        w.Eval("d.setAttribute('onclick', 'window.n += 100'); d.onclick = () => { window.n += 1000; }; d.click()");
        Assert.Equal("1011", w.Eval("String(n)"));
        w.Eval("d.removeAttribute('onclick'); d.click()");
        Assert.Equal("1011", w.Eval("String(n)"));
    }

    [Fact]
    public void A_handler_keeps_its_place_in_the_listener_list_until_it_is_deactivated()
    {
        var w = new ScriptWorld("<div id=d onclick=\"log('attr')\"></div>");
        w.Eval("d.addEventListener('click', () => log('listener')); d.click()");
        Assert.Equal(["attr", "listener"], w.Log);
        w.Log.Clear();
        // Setting the attribute again keeps the place; removing and setting it moves the handler to the end (activate/deactivate).
        w.Eval("d.setAttribute('onclick', \"log('attr2')\"); d.click(); d.removeAttribute('onclick'); d.setAttribute('onclick', \"log('attr3')\"); d.click()");
        Assert.Equal(["attr2", "listener", "listener", "attr3"], w.Log);
    }

    [Fact]
    public void A_false_result_cancels_the_event()
    {
        var w = new ScriptWorld("<a id=a onclick=\"return false\" href=\"#x\">a</a>");
        Assert.Equal("false", w.Eval("String(a.dispatchEvent(new Event('click', { cancelable: true })))"));
    }

    [Fact]
    public void A_compile_error_is_reported_and_leaves_the_handler_null()
    {
        var w = new ScriptWorld("<div id=d onclick=\"}{\"></div>");
        w.Eval("window.errors = []; window.onerror = (m) => { errors.push(typeof m); return true; }");
        Assert.Equal("null", w.Eval("String(d.onclick)"));
        Assert.Equal("1", w.Eval("String(errors.length)"));
        // The failed source is not compiled again.
        w.Eval("d.click()");
        Assert.Equal("1", w.Eval("String(errors.length)"));
    }

    [Fact]
    public void Text_that_breaks_out_of_the_function_body_is_a_syntax_error_and_runs_nothing()
    {
        var w = new ScriptWorld("<div id=d onclick='}); window.zz = 1; (function(){'></div>");
        w.Eval("window.errors = []; window.onerror = (m, s, l, c, e) => { errors.push(e && e.name); return true; }");
        // At compile time (reading the IDL attribute) and on click: one report, no code from the attribute runs.
        Assert.Equal("null", w.Eval("String(d.onclick)"));
        w.Eval("d.click()");
        Assert.Equal("SyntaxError", w.Eval("errors.join()"));
        Assert.Equal("undefined", w.Eval("typeof window.zz"));
        // The same through a click that is the first thing to touch the attribute.
        var fresh = new ScriptWorld("<div id=d onclick='}); window.zz = 1; (function(){'></div>");
        fresh.Eval("window.errors = []; window.onerror = (m, s, l, c, e) => { errors.push(e && e.name); return true; }; d.click()");
        Assert.Equal("SyntaxError", fresh.Eval("errors.join()"));
        Assert.Equal("undefined", fresh.Eval("typeof window.zz"));
    }

    [Fact]
    public void Onerror_on_the_body_is_the_window_handler_with_five_parameters()
    {
        var w = new ScriptWorld("<body onerror=\"window.argc = arguments.length; return true\">");
        w.Eval("reportError(new Error('boom'))");
        Assert.Equal("5", w.Eval("String(argc)"));
    }

    [Fact]
    public void Attributes_set_by_script_clone_and_markup_are_handlers_and_unknown_names_are_not()
    {
        var w = new ScriptWorld("<div id=d></div>");
        w.Eval("d.innerHTML = '<span id=s onclick=\"log(1)\" onfoo=\"log(2)\"></span>'; s.click()");
        Assert.Equal(["1"], w.Log);
        Assert.Equal("undefined", w.Eval("typeof s.onfoo"));
        w.Log.Clear();
        w.Eval("const c = s.cloneNode(true); c.click()");
        Assert.Equal(["1"], w.Log);
    }
}

/// <summary>The <c>CSS</c> namespace and the platform members that were stubs: <c>Selection</c>, <c>DOMParser</c>, <c>DOMMatrix</c>, box quads.</summary>
public sealed class PlatformMemberTests
{
    [Fact]
    public void The_CSS_namespace_has_escape_supports_and_registerProperty()
    {
        var w = new ScriptWorld("");
        Assert.Equal("function|function|function|undefined", w.Eval("[typeof CSS.escape, typeof CSS.supports, typeof CSS.registerProperty, typeof CSS.px].join('|')"));
        Assert.Equal("\\31 23\\ a", w.Eval("CSS.escape('123 a')"));
        Assert.Equal("true|false|true|true|false", w.Eval("[CSS.supports('display', 'flex'), CSS.supports('display', 'nonsense'), CSS.supports('(display: flex)'), CSS.supports('display: flex'), CSS.supports('(foo: bar)')].join('|')"));
        Assert.Equal("ok|InvalidModificationError|SyntaxError", w.Eval("""
            const out = [];
            CSS.registerProperty({ name: '--x', syntax: '<length>', inherits: false, initialValue: '0px' }); out.push('ok');
            try { CSS.registerProperty({ name: '--x', syntax: '<length>', inherits: false, initialValue: '0px' }); } catch (e) { out.push(e.name); }
            try { CSS.registerProperty({ name: 'x', syntax: '*', inherits: false }); } catch (e) { out.push(e.name); }
            out.join('|')
            """));
    }

    [Fact]
    public void The_selection_follows_the_Selection_API()
    {
        var w = new ScriptWorld("<p id=p>hello <b id=b>world</b></p>");
        Assert.Equal("true|None|0|true", w.Eval("const s = getSelection(); [s === document.getSelection(), s.type, s.rangeCount, s.isCollapsed].join('|')"));
        Assert.Equal("Caret|p|1|forward-or-none", w.Eval("""
            s.collapse(p, 1);
            [s.type, s.anchorNode.id, s.anchorOffset, s.direction === 'none' ? 'forward-or-none' : s.direction].join('|')
            """));
        Assert.Equal("Range|backward|hello world", w.Eval("""
            s.setBaseAndExtent(b.firstChild, 5, p.firstChild, 0);
            [s.type, s.direction, s.toString()].join('|')
            """));
        Assert.Equal("1|true", w.Eval("const r = s.getRangeAt(0); [s.rangeCount, r === s.getRangeAt(0)].join('|')"));
        Assert.Equal("IndexSizeError", w.Eval("try { s.getRangeAt(1); 'no' } catch (e) { e.name }"));
        Assert.Equal("NotFoundError", w.Eval("try { s.removeRange(document.createRange()); 'no' } catch (e) { e.name }"));
        Assert.Equal("0|None", w.Eval("s.removeAllRanges(); [s.rangeCount, s.type].join('|')"));
        Assert.Equal("true", w.Eval("""
            s.selectAllChildren(p);
            String(s.containsNode(b) && s.containsNode(b, true) && s.direction === 'forward')
            """));
    }

    [Fact]
    public void A_selection_change_fires_one_selectionchange_event_at_the_document()
    {
        var env = new Env(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<p></p>"));
        env.Script("let n = 0; document.addEventListener('selectionchange', () => { n++; log('change', n); }); const s = getSelection(); s.collapse(document.body, 0); s.collapse(document.body, 0); s.removeAllRanges();");
        env.Tick(1);
        // Three changes before the task ran: one event.
        Assert.Equal(["change 1"], env.Log);
    }

    [Fact]
    public void DOMParser_parses_html_into_a_new_document_without_scripts()
    {
        var w = new ScriptWorld("");
        Assert.Equal("HTML|x|true|false|1", w.Eval("""
            const d = new DOMParser().parseFromString('<p id=x onclick="window.bad = 1">hi<script>window.bad = 2</script>', 'text/html');
            [d.documentElement.tagName, d.getElementById('x').id, d instanceof Document, d === document, d.querySelectorAll('script').length].join('|')
            """));
        Assert.Equal("undefined", w.Eval("typeof bad"));
        Assert.Equal("TypeError", w.Eval("try { new DOMParser().parseFromString('', 'text/plain'); 'no' } catch (e) { e.name }"));
    }

    [Fact]
    public void DOMMatrix_follows_Geometry_Interfaces()
    {
        var w = new ScriptWorld("");
        Assert.Equal("true|true|matrix(1, 0, 0, 1, 0, 0)", w.Eval("const m = new DOMMatrix(); [m.is2D, m.isIdentity, String(m)].join('|')"));
        Assert.Equal("matrix(1, 0, 0, 1, 10, 20)|true", w.Eval("const t = new DOMMatrix().translate(10, 20); [String(t), t.is2D].join('|')"));
        Assert.Equal("false|matrix3d(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 5, 1)", w.Eval("const z = new DOMMatrix().translate(0, 0, 5); [z.is2D, String(z)].join('|')"));
        Assert.Equal("matrix(2, 0, 0, 2, 0, 0)", w.Eval("String(new DOMMatrix().scale(2))"));
        Assert.Equal("30|-30", w.Eval("const p = new DOMMatrix([1, 0, 0, 1, 10, 20]).multiply(new DOMMatrix([1, 0, 0, 1, 20, -50])); [p.e, p.f].join('|')"));
        Assert.Equal("0|1|-1|0", w.Eval("const r = new DOMMatrix().rotate(90); [r.a, r.b, r.c, r.d].map(v => Math.round(v)).join('|')"));
        Assert.Equal("matrix(1, 0, 0, 1, -10, -20)", w.Eval("String(new DOMMatrix([1, 0, 0, 1, 10, 20]).inverse())"));
        Assert.Equal("NaN|false", w.Eval("const i = new DOMMatrix([0, 0, 0, 0, 0, 0]).inverse(); [i.a, i.is2D].join('|')"));
        Assert.Equal("matrix(1, 0, 0, 1, 5, 6)|SyntaxError", w.Eval("""
            let bad; try { new DOMMatrix('translate(1em, 2px)'); bad = 'no'; } catch (e) { bad = e.name; }
            [String(new DOMMatrix('translate(5px, 6px)')), bad].join('|')
            """));
        Assert.Equal("15|26", w.Eval("const q = new DOMPoint(1, 2).matrixTransform(new DOMMatrix().translate(14, 24)); [q.x, q.y].join('|')"));
        Assert.Equal("TypeError", w.Eval("try { DOMMatrix.fromMatrix({ a: 1, m11: 2 }); 'no' } catch (e) { e.name }"));
        Assert.Equal("true|true", w.Eval("[DOMMatrix.fromMatrix({ a: 3 }) instanceof DOMMatrix, DOMPoint.fromPoint({ x: 1 }) instanceof DOMPoint].join('|')"));
    }

    [Fact]
    public void DOMQuad_holds_four_points_and_bounds_them()
    {
        var w = new ScriptWorld("");
        Assert.Equal("4,6,14,14|true", w.Eval("""
            const q = DOMQuad.fromRect({ x: 4, y: 6, width: 10, height: 8 });
            const b = q.getBounds();
            [[q.p1.x, q.p1.y, q.p3.x, q.p3.y].join(), b.width === 10 && b.height === 8].join('|')
            """));
    }
}
