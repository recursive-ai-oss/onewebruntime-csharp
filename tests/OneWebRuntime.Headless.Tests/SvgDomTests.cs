using System;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>The SVG DOM (SVG 2 §4 and the geometry methods) through script, in a page with layout and the OneImage text host.</summary>
public sealed class SvgDomTests
{
    private static string Run(string script, string body = "")
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body style='margin:0'>" + body + "<script>try { " + script + " } catch (e) { console.log('ERR ' + e.name + ': ' + e.message); }</script>");
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    private const string Svg = "<svg id=s width=200 height=100 viewBox='0 0 100 50'><g id=g transform='translate(10,20)'><rect id=r x=5 y=6 width=30 height=10 rx=2 /><circle id=c cx=50 cy=20 r=10 /><line id=l x1=0 y1=0 x2=3 y2=4 /><path id=p d='M0 0 H10 V10' /><text id=t x=2 y=30 font-size=10>Hello</text></g></svg>";

    // CSSOM View getClientRects: a drawn element with no geometry has one empty rectangle where its coordinates start; what only a
    // reference draws has none.
    [Fact]
    public void An_empty_svg_element_has_an_empty_rectangle_at_its_origin()
    {
        const string Html = "<!DOCTYPE html><body style='margin:0'><svg width=300 height=200 style='display:block'><g transform='translate(5,7)'>"
            + "<g id=a></g><rect id=b x=4 y=6 /><defs><g id=c></g></defs><g id=d style='display:none'></g></g></svg>"
            + "<script>console.log([...'abcd'].map(i => { const e = document.getElementById(i), r = e.getBoundingClientRect(); return e.getClientRects().length + ':' + [r.x, r.y, r.width] }).join(' '))</script>";
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = new MapResolver().Add("/index.html", Html) });
        Assert.Equal("1:5,7,0 1:9,13,0 0:0,0,0 0:0,0,0", page.Console[0].Text);
    }

    [Fact]
    public void Elements_get_the_interface_of_their_name_in_markup_and_from_createElementNS()
    {
        Assert.Equal("SVGSVGElement|SVGRectElement|SVGCircleElement|SVGGElement|SVGTextElement|SVGPathElement|SVGClipPathElement|true|true|false",
            Run("""
                const ns = 'http://www.w3.org/2000/svg';
                const names = ['svg', 'rect', 'circle', 'g', 'text', 'path', 'clipPath'].map(n => document.createElementNS(ns, n).constructor.name);
                console.log(names.join('|'));
                const r = document.getElementById('r');
                console.log(r instanceof SVGGraphicsElement); console.log(r instanceof SVGGeometryElement); console.log(r instanceof HTMLElement);
                """, Svg));
    }

    [Fact]
    public void Owner_and_viewport_elements_are_the_nearest_svg_ancestor()
    {
        Assert.Equal("s|s|true", Run("""
            const r = document.getElementById('r'), s = document.getElementById('s');
            console.log(r.ownerSVGElement.id); console.log(r.viewportElement.id); console.log(s.ownerSVGElement === null);
            """, Svg));
    }

    [Fact]
    public void Animated_lengths_reflect_the_attribute_both_ways()
    {
        Assert.Equal("5|5|1|10|true|20|5|6|7|number", Run("""
            const r = document.getElementById('r');
            console.log(r.x.baseVal.value); console.log(r.x.animVal.value); console.log(r.x.baseVal.unitType);
            r.setAttribute('x', '10'); console.log(r.x.baseVal.value);
            console.log(r.x === r.x);
            r.x.baseVal.value = 20; console.log(r.getAttribute('x'));
            r.x.baseVal.valueAsString = '5'; console.log(r.getAttribute('x'));
            console.log(r.getAttribute('y'));
            r.y.baseVal.newValueSpecifiedUnits(SVGLength.SVG_LENGTHTYPE_NUMBER, 7); console.log(r.getAttribute('y') + '');
            console.log(typeof r.x.baseVal.value);
            """, Svg));
    }

    [Fact]
    public void Length_units_convert_to_user_units()
    {
        Assert.Equal("96|96|96|16|12|2|NoModificationAllowedError|SyntaxError", Run("""
            const r = document.getElementById('r');
            const L = (v) => { r.setAttribute('width', v); return r.width.baseVal.value; };
            console.log(L('1in')); console.log(L('2.54cm')); console.log(L('72pt')); console.log(L('1pc')); console.log(L('25.4mm') / 8);
            r.setAttribute('width', '2em'); console.log(r.width.baseVal.value / 20);
            try { r.width.animVal.value = 1; } catch (e) { console.log(e.name); }
            try { r.width.baseVal.valueAsString = 'abc'; } catch (e) { console.log(e.name); }
            """, "<svg><rect id=r style='font-size:20px' /></svg>"));
    }

    [Fact]
    public void Percentages_resolve_against_the_view_box()
    {
        Assert.Equal("50|25", Run("""
            const r = document.getElementById('r');
            console.log(r.x.baseVal.value); console.log(r.y.baseVal.value);
            """, "<svg width=300 height=200 viewBox='0 0 100 50'><rect id=r x=50% y=50% /></svg>"));
    }

    [Fact]
    public void Transform_lists_parse_edit_and_write_back_and_consolidate()
    {
        Assert.Equal("2|3|3|translate(10, 20) scale(2, 2) rotate(45)|1|1|10", Run("""
            const g = document.getElementById('g'); g.setAttribute('transform', 'translate(10,20) scale(2)');
            const l = g.transform.baseVal;
            console.log(l.numberOfItems); console.log(l.getItem(1).type);
            const rot = document.getElementById('s').createSVGTransform(); rot.setRotate(45, 0, 0);
            l.appendItem(rot); console.log(l.length);
            console.log(g.getAttribute('transform'));
            const t = l.consolidate();
            console.log(l.numberOfItems); console.log(t.type); console.log(l.getItem(0).matrix.e);
            """, Svg));
    }

    [Fact]
    public void Consolidate_after_set_attribute_gives_the_matrix_d3_transition_reads()
    {
        Assert.Equal("1|3|4|50|60|0", Run("""
            const g = document.getElementById('g');
            g.setAttribute('transform', 'translate(50,60) scale(3,4)');
            const m = g.transform.baseVal.consolidate().matrix;
            console.log(1); console.log(m.a); console.log(m.d); console.log(m.e); console.log(m.f);
            g.setAttribute('transform', ''); console.log(g.transform.baseVal.consolidate() === null ? 0 : 1);
            """, Svg));
    }

    [Fact]
    public void Bounding_boxes_are_in_the_elements_own_user_space()
    {
        Assert.Equal("5,6,30,10|40,10,20,20|0,0,3,4|0,0,10,10|0,0,60,30|0,0,0,0", Run("""
            const b = (id) => { const r = document.getElementById(id).getBBox(); return [r.x, r.y, r.width, r.height].join(','); };
            console.log(b('r')); console.log(b('c')); console.log(b('l')); console.log(b('p'));
            console.log(b('g'));
            console.log(document.createElementNS('http://www.w3.org/2000/svg', 'g').getBBox().x + ',0,0,0');
            """, Svg.Replace("<text id=t x=2 y=30 font-size=10>Hello</text>", "")));
    }

    [Fact]
    public void Bounding_box_of_a_curve_is_exact_and_stroke_widens_it()
    {
        Assert.Equal("0,0,10,7.5|-1,-1,12,9.5", Run("""
            const p = document.getElementById('p');
            const b = p.getBBox(); console.log([b.x, b.y, b.width, b.height].join(','));
            const s = p.getBBox({ stroke: true }); console.log([s.x, s.y, s.width, s.height].join(','));
            """, "<svg><path id=p d='M0 0 C 0 10, 10 10, 10 0' stroke=black stroke-width=2 fill=none /></svg>"));
    }

    [Fact]
    public void Path_length_and_points_along_the_path()
    {
        Assert.Equal("5|20|10,5|10,10|63|50,100", Run("""
            const q = (id) => document.getElementById(id);
            console.log(q('l').getTotalLength()); console.log(q('p').getTotalLength());
            const a = q('p').getPointAtLength(15); console.log(a.x + ',' + a.y);
            const e = q('p').getPointAtLength(100); console.log(e.x + ',' + e.y);
            console.log(Math.round(q('c').getTotalLength()));
            const c = q('c2').getPointAtLength(0); console.log(Math.round(c.x) + ',' + Math.round(c.y));
            """, "<svg><line id=l x2=3 y2=4 /><path id=p d='M0 0 H10 V10' /><circle id=c r=10 /><circle id=c2 cx=40 cy=100 r=10 /></svg>")
            );
    }

    [Fact]
    public void Point_in_fill_and_stroke_use_fill_rule_and_stroke_width()
    {
        Assert.Equal("true|false|true|false|false", Run("""
            const r = document.getElementById('r'), l = document.getElementById('l');
            console.log(r.isPointInFill({ x: 5, y: 5 })); console.log(r.isPointInFill({ x: 15, y: 5 }));
            console.log(l.isPointInStroke({ x: 5, y: 10.4 })); console.log(l.isPointInStroke({ x: 5, y: 12 }));
            console.log(l.isPointInFill({ x: 5, y: 10 }));
            """, "<svg><rect id=r width=10 height=10 /><line id=l x1=0 y1=10 x2=10 y2=10 stroke=black stroke-width=1 /></svg>"));
    }

    [Fact]
    public void Client_rects_are_the_fill_geometry_and_a_use_element_has_the_box_of_what_it_draws()
    {
        Assert.Equal("50,50,20,20|154,154,12,12|5,6,4,4", Run("""
            const m = (id) => { const r = document.getElementById(id).getBoundingClientRect(); return [r.x, r.y, r.width, r.height].join(','); };
            console.log(m('p')); console.log(m('u')); console.log(m('v'));
            """, "<style>body{margin:0}svg{display:block}</style><svg width=200 height=200><path id=p d='M50 50H70V70H50Z' stroke=red stroke-width=8 />"
            + "<symbol id=s viewBox='0 0 10 10'><rect x=2 y=2 width=6 height=6 /></symbol><use id=u href='#s' x=150 y=150 width=20 height=20 />"
            + "<defs><rect id=q x=1 y=2 width=4 height=4 /></defs><use id=v href='#q' x=4 y=4 /></svg>"));
    }

    [Fact]
    public void Shapes_that_are_not_rendered_have_no_client_rects()
    {
        Assert.Equal("1|0|0|0|0", Run("""
            const m = (id) => document.getElementById(id).getClientRects().length;
            console.log(m('a')); console.log(m('b')); console.log(m('c')); console.log(m('d')); console.log(m('e'));
            """, "<svg><rect id=a width=4 height=4 /><defs><rect id=b width=4 height=4 /></defs><symbol><rect id=c width=4 height=4 /></symbol><g style='display:none'><rect id=d width=4 height=4 /></g></svg>"
            + "<div style='display:none'><svg><rect id=e width=4 height=4 /></svg></div>"));
    }

    [Fact]
    public void Ctm_composes_transforms_and_the_view_box_and_screen_ctm_adds_the_page_position()
    {
        // 200x100 viewport over a 100x50 view box is scale 2; the group adds translate(10,20).
        Assert.Equal("2,0,0,2,20,40|2,0,0,2,20,40|2,0,0,2,0,0|2,0,0,2,20,40", Run("""
            const m = (x) => [x.a, x.b, x.c, x.d, x.e, x.f].join(',');
            const g = document.getElementById('g'), s = document.getElementById('s');
            console.log(m(g.getCTM())); console.log(m(g.getScreenCTM()));
            console.log(m(s.getCTM()));
            console.log(m(document.getElementById('r').getScreenCTM()));
            """, Svg.Replace("<text id=t x=2 y=30 font-size=10>Hello</text>", "")));
    }

    [Fact]
    public void Screen_ctm_follows_the_page_position_of_the_svg()
    {
        Assert.Equal("1,0,0,1,30,50", Run("""
            const s = document.getElementById('s').getScreenCTM();
            console.log([s.a, s.b, s.c, s.d, s.e, s.f].join(','));
            """, "<div style='margin-left:30px;padding-top:50px'><svg id=s width=100 height=40></svg></div>"));
    }

    [Fact]
    public void Points_matrices_and_rectangles_are_created_by_the_root_element()
    {
        Assert.Equal("DOMPoint|DOMMatrix|DOMRect|14|24", Run("""
            const s = document.getElementById('s');
            console.log(s.createSVGPoint().constructor.name); console.log(s.createSVGMatrix().constructor.name); console.log(s.createSVGRect().constructor.name);
            const p = s.createSVGPoint(); p.x = 4; p.y = 4;
            const q = p.matrixTransform(s.createSVGMatrix().translate(10, 20)); console.log(q.x); console.log(q.y);
            """, Svg));
    }

    [Fact]
    public void Point_list_and_string_list_reflect_their_attributes()
    {
        Assert.Equal("3|2|4|1 2 3,4 5,6|2|en|fr", Run("""
            const pl = document.getElementById('pl');
            console.log(pl.points.numberOfItems); console.log(pl.points.getItem(1).x === 3 ? 2 : 0);
            pl.points.appendItem(pl.ownerSVGElement.createSVGPoint()); console.log(pl.points.length);
            pl.setAttribute('points', '1 2 3,4 5,6'); console.log(pl.getAttribute('points'));
            const g = document.getElementById('sl'); g.setAttribute('systemLanguage', 'en, fr');
            console.log(g.systemLanguage.numberOfItems); console.log(g.systemLanguage.getItem(0)); console.log(g.systemLanguage.getItem(1));
            """, "<svg><polyline id=pl points='1,2 3,4 5,6' /><g id=sl /></svg>"));
    }

    [Fact]
    public void Enumerations_and_preserve_aspect_ratio_reflect_keywords()
    {
        Assert.Equal("1|userSpaceOnUse|6|1|slice|2", Run("""
            const lg = document.getElementById('lg');
            console.log(lg.spreadMethod.baseVal); lg.gradientUnits.baseVal = 1; console.log(lg.getAttribute('gradientUnits'));
            const s = document.getElementById('s'); console.log(s.preserveAspectRatio.baseVal.align);
            console.log(s.preserveAspectRatio.baseVal.meetOrSlice);
            s.preserveAspectRatio.baseVal.meetOrSlice = 2; console.log(s.getAttribute('preserveAspectRatio').split(' ')[1]);
            console.log(s.preserveAspectRatio.baseVal.meetOrSlice);
            """, "<svg id=s viewBox='0 0 1 1'><linearGradient id=lg /></svg>"));
    }

    [Fact]
    public void Svg_elements_have_style_dataset_and_class_list()
    {
        Assert.Equal("red|1|a b", Run("""
            const r = document.getElementById('r');
            r.style.fill = 'red'; console.log(r.style.fill);
            r.dataset.k = '1'; console.log(r.dataset.k);
            r.classList.add('a', 'b'); console.log(r.getAttribute('class'));
            """, "<svg><rect id=r width=1 height=1 /></svg>"));
    }

    [Fact]
    public void Text_measures_through_the_host_fonts()
    {
        string[] r = Run("""
            const t = document.getElementById('t');
            console.log(t.getComputedTextLength() > 10); console.log(t.getNumberOfChars());
            const b = t.getBBox(); console.log(b.x === 2); console.log(b.width > 10 && b.height > 5 && b.y < 30 && b.y + b.height > 30);
            console.log(t.getSubStringLength(0, 1) > 0 && t.getSubStringLength(0, 5) > t.getSubStringLength(0, 1));
            const p = t.getStartPositionOfChar(1); console.log(p.x > 2 && p.y === 30);
            """, Svg).Split('|');
        Assert.Equal(["true", "5", "true", "true", "true", "true"], r);
    }

    [Fact]
    public void Text_anchor_moves_the_box_and_anchor_end_ends_at_x()
    {
        Assert.Equal("true", Run("""
            const t = document.getElementById('t'); const b = t.getBBox();
            console.log(Math.abs(b.x + b.width - 50) < 0.01);
            """, "<svg><text id=t x=50 y=20 text-anchor=end font-size=12>Total</text></svg>"));
    }

    [Fact]
    public void Display_none_has_no_box_and_an_empty_group_has_a_zero_box()
    {
        Assert.Equal("0,0,0,0|0,0,0,0", Run("""
            const b = (id) => { const r = document.getElementById(id).getBBox(); return [r.x, r.y, r.width, r.height].join(','); };
            console.log(b('r')); console.log(b('e'));
            """, "<svg><rect id=r width=5 height=5 style='display:none' /><g id=e /></svg>"));
    }

    [Fact]
    public void Intersection_and_enclosure_checks_use_boxes_in_svg_space()
    {
        Assert.Equal("true|false|true|2|1", Run("""
            const s = document.getElementById('s'), r = document.getElementById('r');
            const q = s.createSVGRect(); q.x = 0; q.y = 0; q.width = 12; q.height = 12;
            console.log(s.checkIntersection(r, q)); console.log(s.checkEnclosure(document.getElementById('b'), q));
            console.log(s.checkEnclosure(r, q));
            console.log(s.getIntersectionList(q, null).length); console.log(s.getEnclosureList(q, null).length);
            """, "<svg id=s><rect id=r width=10 height=10 /><rect id=b x=8 y=8 width=10 height=10 /></svg>"));
    }
    [Fact]
    public void Path_data_round_trips_normalizes_and_finds_segments_by_length()
    {
        Assert.Equal("M0,0|H10|V10|M,L,L|10|true|M 1 2 L 3 4|SVGMaskElement|-10%|120%", Run("""
            const p = document.getElementById('p');
            console.log(p.getPathData().map(s => s.type + s.values.join(',')).join('|'));
            console.log(p.getPathData({ normalize: true }).map(s => s.type).join(','));
            console.log(p.getPathSegmentAtLength(5).type === 'H' ? '10' : p.getPathSegmentAtLength(5).type);
            console.log(p.getPathSegmentAtLength(15).type === 'V');
            const sg = p.getPathData(); sg[0].values = [1, 2]; sg[1].type = 'L'; sg[1].values = [3, 4]; p.setPathData(sg.slice(0, 2)); console.log(p.getAttribute('d'));
            const m = document.createElementNS('http://www.w3.org/2000/svg', 'mask'); console.log(m.constructor.name);
            console.log(m.x.baseVal.valueAsString); console.log(m.width.baseVal.valueAsString);
            """, "<svg><path id=p d='M0 0 H10 V10' /></svg>"));
    }
    [Fact]
    public void A_transform_list_items_matrix_has_single_precision_numbers()
    {
        Assert.Equal("110.92308044433594|110.92308044433594|10", Run("""
            const g = document.getElementById('g');
            console.log(g.transform.baseVal.consolidate().matrix.e);
            console.log(g.transform.baseVal.getItem(0).matrix.e);
            console.log(g.transform.baseVal.numberOfItems === 1 ? 10 : 0);
            """, "<svg><g id=g transform='translate(110.92307692307693, 0)' /></svg>"));
    }
}
