using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Serialization and error behaviour of the CSSOM, with the results observed in Chrome for Testing 156 as expectations.</summary>
public sealed class CssomChromeTests
{
    private static string Sel(string selector)
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync(selector + "{}");
        return sheet.CssRules.Length == 0 ? "DROPPED" : ((CSSStyleRule)sheet.CssRules[0]!).SelectorText;
    }

    [Theory]
    [InlineData("a.B>c,  d + e", "a.B > c, d + e")]
    [InlineData("a:not(.b)", "a:not(.b)")]
    [InlineData("a::BEFORE", "a::before")]
    [InlineData("a:nth-child( 2N+1 )", "a:nth-child(2n+1)")]
    [InlineData("a:HOVER", "a:hover")]
    [InlineData("a >b~c", "a > b ~ c")]
    [InlineData(":is(a,b)  c", ":is(a, b) c")]
    [InlineData("#X.Y", "#X.Y")]
    [InlineData("a[b|=c i]", "a[b|=\"c\" i]")]
    [InlineData(":ROOT", ":root")]
    [InlineData("a:bogus", "DROPPED")]
    public void Selector_text_serializes_as_Chrome_shows_it(string written, string expected) => Assert.Equal(expected, Sel(written));

    [Fact]
    public void Importance_orders_a_parsed_block_and_junk_is_dropped()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("a { margin:0 !important; color: RED; --Foo:Bar ; background:url(a.png) }");
        Assert.Equal("color: red; --Foo: Bar; background: url(\"a.png\"); margin: 0px !important;", ((CSSStyleRule)sheet.CssRules[0]!).Style.CssText);
        sheet.ReplaceSync("a { color:red;;;top:1px;bogus:1;color:x }");
        Assert.Equal("color: red; top: 1px;", ((CSSStyleRule)sheet.CssRules[0]!).Style.CssText);
        sheet.ReplaceSync("a { color:red; color:blue }");
        Assert.Equal("color: blue;", ((CSSStyleRule)sheet.CssRules[0]!).Style.CssText);
    }

    [Fact]
    public void Set_and_remove_split_and_rejoin_shorthands_like_Chrome()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("a { margin:0 !important }");
        CSSStyleProperties s = ((CSSStyleRule)sheet.CssRules[0]!).Style;
        s.RemoveProperty("margin-top");
        Assert.Equal("margin-right: 0px !important; margin-bottom: 0px !important; margin-left: 0px !important;", s.CssText);
        s.CssText = "";
        s.SetProperty("COLOR", "Blue");
        s.SetProperty("--A", "x");
        s.SetProperty("--a", "y");
        Assert.Equal("color: Blue; --A: x; --a: y;".Replace("Blue", "blue"), s.CssText);
        s.CssText = "";
        s.SetProperty("top", "1px", "IMPORTANT");
        Assert.Equal("top: 1px !important;", s.CssText);
        s.SetProperty("top", " 2px ");
        Assert.Equal("top: 2px;", s.CssText);
        s.CssText = "";
        s.SetProperty("margin", "1px 2px 3px");
        Assert.Equal("margin: 1px 2px 3px;", s.CssText);
        s.SetProperty("margin-top", "9px", "important");
        Assert.Equal("margin-top: 9px !important; margin-right: 2px; margin-bottom: 3px; margin-left: 2px;", s.CssText);
        s.CssText = "border-top: 1px solid red; border-left:2px dotted blue";
        Assert.Equal("border-top: 1px solid red; border-left: 2px dotted blue;", s.CssText);
    }

    [Fact]
    public void Rules_serialize_and_fail_like_Chrome()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("a{}");
        Assert.Equal("a { }", sheet.CssRules[0]!.CssText);
        sheet.ReplaceSync("@media print{}");
        Assert.Equal("@media print {\n}", sheet.CssRules[0]!.CssText);
        sheet.ReplaceSync("a { color:red } @charset \"utf-8\"; b{top:1px}");
        Assert.Equal(["a { color: red; }", "b { top: 1px; }"], sheet.CssRules.Items().Select(r => r.CssText));

        var u = new CSSStyleSheet();
        u.InsertRule("a{}");
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => u.InsertRule("@namespace x url(a);", 1)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => u.InsertRule("a{color:red}b{}")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => u.InsertRule("!!!")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => u.InsertRule("@foo{}")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => u.InsertRule("a:bogus{}")).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => new CSSStyleSheet().DeleteRule(0)).Name);
        Assert.Equal(1u, new CSSStyleSheet().Also(x => x.InsertRule("a{color:red} ")).CssRules.Length);
        var legacy = new CSSStyleSheet();
        Assert.Equal(-1, legacy.AddRule("a", "color:red"));
        Assert.Equal("a { color: red; }", legacy.CssRules[0]!.CssText);
    }

    [Fact]
    public void An_owned_sheet_serializes_import_namespace_and_media_like_Chrome()
    {
        var env = new Env(MutableDocument.Parse("<!doctype html><html><head><style id=s>@import url(\"x.css\") screen; @namespace svg url(http://www.w3.org/2000/svg); a.B>c, d:HOVER ,e::BEFORE{color:RED!important} @media screen and (MIN-WIDTH:100PX){p{top:0}}</style></head><body></body></html>"));
        var host = env.Page.Dom!;
        var doc = (Document)host.Wrap(host.Document.Root)!;
        CSSStyleSheet sheet = ((HTMLStyleElement)doc.GetElementById("s")!).Sheet!;
        Assert.Equal(
            [
                "@import url(\"x.css\") screen;",
                "@namespace svg url(\"http://www.w3.org/2000/svg\");",
                "a.B > c, d:hover, e::before { color: red !important; }",
                "@media screen and (min-width: 100px) {\n  p { top: 0px; }\n}",
            ],
            sheet.CssRules.Items().Select(r => r.CssText));
        Assert.Equal((ushort)3, sheet.CssRules[0]!.Type);
        Assert.Equal((ushort)10, sheet.CssRules[1]!.Type);
        Assert.Equal((ushort)4, sheet.CssRules[3]!.Type);
        Assert.Equal("s", ((Element)sheet.OwnerNode!.Value.As1()).Id);
    }

    [Theory]
    [InlineData("NOT ALL", "not all")]
    [InlineData("", "")]
    [InlineData("  ", "")]
    [InlineData("only screen", "only screen")]
    [InlineData("(min-resolution: 2dppx)", "(min-resolution: 2dppx)")]
    [InlineData("(100px < width < 200px)", "(100px < width < 200px)")]
    [InlineData("screen,print", "screen, print")]
    public void Media_query_text_serializes_like_Chrome(string query, string expected)
    {
        var sheet = new CSSStyleSheet();
        sheet.Media.MediaText = query;
        Assert.Equal(expected, sheet.Media.MediaText);
    }

    [Fact]
    public void CSS_supports_agrees_with_Chrome_on_edge_cases()
    {
        Assert.True(CSS.Supports("color", "#fff"));
        Assert.True(CSS.Supports("width", "calc(1px + 2px)"));
        Assert.False(CSS.Supports("--x", ""));
        Assert.True(CSS.Supports("selector(:is(a))"));
        Assert.True(CSS.Supports("(display:grid) and (not (color:nope))"));
        Assert.True(CSS.Supports("(color:red) or (color:nope)"));
        Assert.False(CSS.Supports(""));
        Assert.Equal("\uFFFD", CSS.Escape("\0"));
        Assert.Equal("a\\1 ", CSS.Escape("a\u0001"));
    }

    [Fact]
    public void Computed_values_of_an_unstyled_paragraph_match_Chrome()
    {
        var env = new Env(MutableDocument.Parse("<!doctype html><html><head></head><body><p id=p>y</p></body></html>"));
        var host = env.Page.Dom!;
        host.MakeCurrent();
        var doc = (Document)host.Wrap(host.Document.Root)!;
        CSSStyleProperties cs = env.Page.WindowObject.GetComputedStyle(doc.GetElementById("p")!);
        Assert.Equal("block", cs.GetPropertyValue("display"));
        Assert.Equal("16px", cs.GetPropertyValue("font-size"));
        Assert.Equal("normal", cs.GetPropertyValue("line-height"));
        Assert.Equal("400", cs.GetPropertyValue("font-weight"));
        Assert.Equal("rgba(0, 0, 0, 0)", cs.GetPropertyValue("background-color"));
        Assert.Equal("16px", cs.GetPropertyValue("margin-top"));
        Assert.Equal("static", cs.GetPropertyValue("position"));
        Assert.Equal("0px", cs.GetPropertyValue("border-top-width"));
        Assert.Equal("0px none rgb(0, 0, 0)", cs.GetPropertyValue("border"));
        Assert.Equal("0px", cs.GetPropertyValue("padding"));
        Assert.Equal("visible", cs.GetPropertyValue("overflow"));
        Assert.Equal("auto", cs.GetPropertyValue("z-index"));
        Assert.Equal("1", cs.GetPropertyValue("opacity"));
        Assert.Equal("none", cs.GetPropertyValue("transform"));
        Assert.Equal("", cs.CssText);
        Assert.Equal("accent-color", cs.Item(0));
        Assert.Equal("align-content", cs.Item(1));
    }
}

internal static class CssomTestExtensions
{
    public static IEnumerable<CSSRule> Items(this CSSRuleList list)
    {
        for (uint i = 0; i < list.Length; i++)
        {
            yield return list[i]!;
        }
    }

    public static T Also<T>(this T value, System.Action<T> action)
    {
        action(value);
        return value;
    }
}
