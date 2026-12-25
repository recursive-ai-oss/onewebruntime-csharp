using System;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>CSS Typed OM from script and from C#: numeric arithmetic and typing, parsing and serialization, the style maps and reification.</summary>
public sealed class TypedOmTests
{
    private const string Page = "<div id=d style='margin-left: 10px; display: block; --foo: 3; transform: translate(10px, 20px) rotate(90deg)'></div>";

    [Fact]
    public void Mixed_units_add_into_a_sum_and_unrelated_types_are_refused()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("true|calc(1px + 1em)|TypeError|2px", w.Eval("""
            const sum = CSS.px(1).add(CSS.em(1));
            let err = 'none';
            try { CSS.px(1).add(CSS.deg(1)); } catch (e) { err = e.constructor.name; }
            [sum instanceof CSSMathSum, String(sum), err, String(CSS.px(1).add(CSS.px(1)))].join('|')
            """));
    }

    [Fact]
    public void Conversions_use_the_canonical_ratios()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("96|1|0.5|SyntaxError|TypeError", w.Eval("""
            const out = [CSS.in(1).to('px').value, CSS.px(96).to('in').value, CSS.ms(500).to('s').value];
            for (const f of [() => CSS.px(1).to('lemon'), () => CSS.px(1).to('s')]) {
              try { f(); out.push('none'); } catch (e) { out.push(e.name); }
            }
            out.join('|')
            """));
    }

    [Fact]
    public void Types_follow_the_specification_and_toSum_simplifies()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("1|2|1,1|calc(2em + 97px)", w.Eval("""
            const t = CSS.px(1).type().length;
            const sq = CSS.px(1).mul(CSS.px(2)).type().length;
            const rate = CSS.px(1).div(CSS.s(1)).type();
            const sum = CSS.px(1).add(CSS.in(1), CSS.em(2)).toSum();
            [t, sq, [rate.length, rate.time * -1].join(','), String(sum)].join('|')
            """));
    }

    [Fact]
    public void Parse_and_serialize_round_trip()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("calc(1px + 2em)|10px|CSSKeywordValue|SyntaxError|min(1px, 2%)|1|2", w.Eval("""
            const out = [String(CSSStyleValue.parse('width', 'calc(1px + 2em)')), String(CSSNumericValue.parse(' 10px ')),
                         CSSStyleValue.parse('width', 'auto').constructor.name];
            try { CSSNumericValue.parse('auto'); out.push('none'); } catch (e) { out.push(e.name); }
            out.push(String(new CSSMathMin(CSS.px(1), CSS.percent(2))));
            const all = CSSStyleValue.parseAll('transition-duration', '1s, 2s');
            out.push(all[0].value, all[1].value);
            out.join('|')
            """));
    }

    [Fact]
    public void The_attribute_style_map_edits_the_style_attribute_and_computed_style()
    {
        var w = new ScriptWorld("<div id=d></div>");
        Assert.Equal("40px|margin-left: 40px;|40px|CSSUnitValue", w.Eval("""
            const d = document.getElementById('d');
            d.attributeStyleMap.set('margin-left', CSS.px(40));
            [getComputedStyle(d).marginLeft, d.getAttribute('style'), String(d.attributeStyleMap.get('margin-left')),
             d.attributeStyleMap.get('margin-left').constructor.name].join('|')
            """));
    }

    [Fact]
    public void Computed_style_map_reifies_lengths_keywords_transforms_and_custom_properties()
    {
        var w = new ScriptWorld(Page);
        Assert.Equal("CSSUnitValue 10 px|CSSKeywordValue block|CSSTransformValue 2 translate(10px, 20px) rotate(90deg)|CSSUnparsedValue 3|-10|10", w.Eval("""
            const d = document.getElementById('d');
            const m = d.computedStyleMap();
            const ml = m.get('margin-left'), disp = m.get('display'), tr = m.get('transform'), foo = m.get('--foo');
            const mat = tr.toMatrix();
            [ml.constructor.name + ' ' + ml.value + ' ' + ml.unit, disp.constructor.name + ' ' + disp.value,
             tr.constructor.name + ' ' + tr.length + ' ' + String(tr), foo.constructor.name + ' ' + foo[0],
             Math.round(mat.e - mat.f), Math.round(mat.e)].join('|')
            """));
    }

    [Fact]
    public void Maps_keep_their_identity_and_list_properties_give_several_values()
    {
        var w = new ScriptWorld("<div id=d style='transition-duration: 1s, 2s'></div>");
        Assert.Equal("true|true|2|1,2|true", w.Eval("""
            const d = document.getElementById('d');
            const a = d.attributeStyleMap;
            const all = a.getAll('transition-duration');
            a.append('transition-duration', CSS.s(3));
            [a === d.attributeStyleMap, d.computedStyleMap() === d.computedStyleMap(), all.length, all.map(v => v.value).join(','),
             d.style.transitionDuration === '1s, 2s, 3s'].join('|')
            """));
    }

    [Fact]
    public void Invalid_values_are_type_errors_and_leave_the_style_alone()
    {
        var w = new ScriptWorld("<div id=d style='width: 5px'></div>");
        Assert.Equal("TypeError|TypeError|TypeError|5px", w.Eval("""
            const d = document.getElementById('d');
            const out = [];
            for (const f of [() => d.attributeStyleMap.set('width', CSS.deg(1)), () => d.attributeStyleMap.set('lemon', '1'), () => d.attributeStyleMap.set('width', CSS.px(1), CSS.px(2))]) {
              try { f(); out.push('none'); } catch (e) { out.push(e.name); }
            }
            out.push(d.style.width);
            out.join('|')
            """));
    }

    [Fact]
    public void Style_rules_have_a_declared_style_map()
    {
        var w = new ScriptWorld("<style id=s>p { width: 10px; --x: a var(--y, 2) b }</style><p></p>");
        Assert.Equal("10|a |--y|2| b", w.Eval("""
            const rule = document.getElementById('s').sheet.cssRules[0];
            const m = rule.styleMap;
            const u = m.get('--x');
            [m.get('width').value, u[0], u[1].variable, u[1].fallback[0].trim(), u[2]].join('|')
            """));
    }

    [Fact]
    public void Transform_components_build_matrices_and_refuse_relative_lengths()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("1,0,0,1,10,20|TypeError|false", w.Eval("""
            const t = new CSSTransformValue([new CSSTranslate(CSS.px(10), CSS.px(20))]);
            const m = t.toMatrix();
            let err = 'none';
            try { new CSSTranslate(CSS.em(1), CSS.px(0)).toMatrix(); } catch (e) { err = e.name; }
            [[m.a, m.b, m.c, m.d, m.e, m.f].join(','), err, new CSSTransformValue([new CSSTranslate(CSS.px(1), CSS.px(1), CSS.px(1))]).is2D].join('|')
            """));
    }

    // ---- from C# ----

    [Fact]
    public void Csharp_arithmetic_and_identity()
    {
        CSSNumericValue sum = CSS.Px(1).Add(CSS.Em(1));
        Assert.IsType<CSSMathSum>(sum);
        Assert.Equal("calc(1px + 1em)", sum.ToString());
        Assert.Throws<ArgumentException>(() => CSS.Px(1).Add(CSS.Deg(1)));
        Assert.Equal(96, CSS.In(1).To("px").Value);
        Assert.Equal(CSSMathOperator.Sum, ((CSSMathSum)sum).Operator);
        Assert.True(CSS.Px(2).Equals_(CSS.Px(2)));
    }

    [Fact]
    public void Csharp_style_maps_are_the_same_object_and_read_what_was_written()
    {
        var env = new Env(MutableDocument.Parse("<div id=d></div>"));
        RecursiveAI.OneWebRuntime.Dom.DomHost host = env.Page.Dom!;
        host.MakeCurrent();
        var document = (Document)host.Wrap(host.Document.Root)!;
        var d = (HTMLElement)document.GetElementById("d")!;
        Assert.Same(d.AttributeStyleMap, d.AttributeStyleMap);
        Assert.Same(d.ComputedStyleMap(), d.ComputedStyleMap());
        d.AttributeStyleMap.Set("margin-top", CSS.Px(7));
        Assert.Equal("7px", d.Style.GetPropertyValue("margin-top"));
        var unit = Assert.IsType<CSSUnitValue>(d.ComputedStyleMap().Get("margin-top"));
        Assert.Equal(7, unit.Value);
        Assert.Equal("px", unit.Unit);
    }

    [Fact]
    public void Var_references_are_read_out_of_blocks_and_fallbacks_at_any_depth()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("3|--a|x var(--b, [y]) f(z)|100|20000", w.Eval("""
            const u = CSSStyleValue.parse('--x', 'p (var(--a, x var(--b,[y]) f(z))) q');
            const deep = CSSStyleValue.parse('--x', '('.repeat(100) + 'var(--a)' + ')'.repeat(100));
            let f = CSSStyleValue.parse('--x', 'var(--a,'.repeat(20000) + ')'.repeat(20000)), levels = 0;
            while (f.length) { levels++; f = f[0].fallback; }
            [u.length, u[1].variable, String(u[1].fallback).trim(), deep[0].length, levels].join('|')
            """));
    }

    // Chrome writes nothing for a value that contains itself, and writes a shared one each time it is met.
    [Fact]
    public void A_value_that_contains_itself_serializes_as_nothing()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("||var(--a, x)var(--b, x)|RangeError", w.Eval("""
            const self = new CSSUnparsedValue(['a', 'b']);
            self[1] = new CSSVariableReferenceValue('--a', self);
            const inner = new CSSUnparsedValue(['x']);
            const outer = new CSSUnparsedValue(['p ', new CSSVariableReferenceValue('--a', inner)]);
            inner[0] = new CSSVariableReferenceValue('--b', outer);
            const x = new CSSUnparsedValue(['x']);
            const shared = new CSSUnparsedValue([new CSSVariableReferenceValue('--a', x), new CSSVariableReferenceValue('--b', x)]);
            let many = x;
            for (let i = 0; i < 40; i++) many = new CSSUnparsedValue([new CSSVariableReferenceValue('--a', many), new CSSVariableReferenceValue('--b', many)]);
            let name = 'none';
            try { String(many); } catch (e) { name = e.name; }
            [String(self), String(outer), String(shared), name].join('|')
            """));
    }

    [Fact]
    public void Math_values_nested_by_script_thousands_deep_are_serialized_compared_and_converted()
    {
        var w = new ScriptWorld("<div></div>");
        Assert.Equal("true|20001|20001|calc(20001px)|number|RangeError", w.Eval("""
            function sum(n) { let v = CSS.px(1); for (let i = 0; i < n; i++) v = new CSSMathSum(v, CSS.px(1)); return v; }
            let negated = CSS.px(20001);
            for (let i = 0; i < 20000; i++) negated = new CSSMathNegate(negated);
            let shared = CSS.px(1);
            for (let i = 0; i < 40; i++) shared = new CSSMathSum(shared, shared);
            let name = 'none';
            try { String(shared); } catch (e) { name = e.name; }
            [sum(20000).equals(sum(20000)), sum(20000).to('px').value, negated.to('px').value, String(sum(20000).toSum()),
             typeof negated.type().length === 'number' ? 'number' : 'other', name].join('|')
            """));
    }
}
