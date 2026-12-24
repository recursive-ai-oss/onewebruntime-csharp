using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>@import loading, descriptor blocks, registered properties, property attributes, and the cascade workarounds.</summary>
public sealed class CssomImportTests
{
    private const string Page = "<!doctype html><html><head><style id=s>@import url(a.css); p { margin: 1px }</style></head><body><p id=p>y</p></body></html>";

    private sealed class Fixture
    {
        public Fixture(string html, TestResolver? resolver = null)
        {
            Env = new Env(MutableDocument.Parse(html), resolver);
            Host = Env.Page.Dom!;
            Host.MakeCurrent();
            Document = (Document)Host.Wrap(Host.Document.Root)!;
            Window = Env.Page.WindowObject;
        }

        public Env Env { get; }

        public RecursiveAI.OneWebRuntime.Dom.DomHost Host { get; }

        public Document Document { get; }

        public Window Window { get; }

        public HTMLElement El(string id) => (HTMLElement)Document.GetElementById(id)!;

        public string Computed(string id, string property) => Window.GetComputedStyle(El(id)).GetPropertyValue(property);
    }

    [Fact]
    public void An_import_rule_gets_its_sheet_through_the_resolver_and_the_import_applies()
    {
        var resolver = new TestResolver().Add("https://app.test/a.css", "@import 'b.css'; #p { color: navy }", "text/css")
            .Add("https://app.test/b.css", "#p { top: 4px }", "text/css");
        var f = new Fixture(Page, resolver);
        CSSStyleSheet sheet = ((HTMLStyleElement)f.El("s")).Sheet!;
        var rule = Assert.IsType<CSSImportRule>(sheet.CssRules[0]!);
        Assert.Null(rule.StyleSheet);
        f.Env.Run();
        f.Env.WaitAndRun();
        f.Env.WaitAndRun();
        CSSStyleSheet? imported = rule.StyleSheet;
        Assert.NotNull(imported);
        Assert.Same(sheet, imported!.ParentStyleSheet);
        Assert.Same(rule, imported.OwnerRule);
        Assert.Null(imported.OwnerNode);
        Assert.Equal("https://app.test/a.css", imported.Href);
        var nested = Assert.IsType<CSSImportRule>(imported.CssRules[0]!);
        Assert.NotNull(nested.StyleSheet);
        Assert.Equal("rgb(0, 0, 128)", f.Computed("p", "color"));
        Assert.Equal("4px", f.Computed("p", "top"));

        imported.InsertRule("#p { left: 9px }", 2);
        Assert.Equal("9px", f.Computed("p", "left"));
    }

    [Fact]
    public void An_import_cycle_stops_and_a_failed_import_leaves_the_sheet_null()
    {
        var resolver = new TestResolver().Add("https://app.test/a.css", "@import 'a.css'; @import 'gone.css'; p { color: red }", "text/css");
        var f = new Fixture(Page, resolver);
        CSSStyleSheet sheet = ((HTMLStyleElement)f.El("s")).Sheet!;
        f.Env.Run();
        f.Env.WaitAndRun();
        CSSStyleSheet imported = ((CSSImportRule)sheet.CssRules[0]!).StyleSheet!;
        Assert.Null(((CSSImportRule)imported.CssRules[0]!).StyleSheet);
        Assert.Null(((CSSImportRule)imported.CssRules[1]!).StyleSheet);
        Assert.Equal("rgb(255, 0, 0)", f.Computed("p", "color"));
    }

    [Fact]
    public async System.Threading.Tasks.Task Replace_and_replaceSync_drop_import_rules()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("@import url(x.css); a { color: red }");
        Assert.Equal(1u, sheet.CssRules.Length);
        await sheet.Replace("@import url(y.css); @media print { b { top: 1px } }");
        Assert.Equal(1u, sheet.CssRules.Length);
        Assert.IsType<CSSMediaRule>(sheet.CssRules[0]!);
        var e = Assert.Throws<DomException>(() => sheet.InsertRule("@import url(z.css)", 0));
        Assert.Equal("SyntaxError", e.Name);
    }

    [Fact]
    public void Font_face_and_page_descriptors_read_and_write_by_name()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("@font-face { font-family: Foo; src: url(a.woff2) format('woff2'); unicode-range: U+0-7F } @page :first { margin-top: 2cm; size: A4 landscape }");
        var face = Assert.IsType<CSSFontFaceRule>(sheet.CssRules[0]!);
        Assert.Equal("Foo", face.Style.FontFamily);
        Assert.Equal("url(\"a.woff2\") format(\"woff2\")", face.Style.Src);
        Assert.Equal("U+0-7F", face.Style.UnicodeRange);
        Assert.Equal("", face.Style.FontDisplay);
        face.Style.FontDisplay = "swap";
        face.Style.AscentOverride = "90%";
        Assert.Equal("swap", face.Style.GetPropertyValue("font-display"));
        Assert.Contains("ascent-override: 90%", face.CssText);
        face.Style.FontDisplay = "";
        Assert.Equal("", face.Style.FontDisplay);
        face.Style.CssText = "src: url(b.woff); font-weight: 400";
        Assert.Equal("400", face.Style.FontWeight);

        var page = Assert.IsType<CSSPageRule>(sheet.CssRules[1]!);
        Assert.Equal("2cm", page.Style.MarginTop);
        Assert.Equal("A4 landscape", page.Style.Size);
        page.Style.PageOrientation = "rotate-left";
        Assert.Equal("rotate-left", page.Style.GetPropertyValue("page-orientation"));
        page.Style.Marks = "crop";
        Assert.Contains("marks: crop", page.CssText);
    }

    [Fact]
    public void RegisterProperty_checks_the_definition_and_a_registered_property_computes_to_its_initial_value()
    {
        var f = new Fixture(Page);
        CSS.RegisterProperty(new PropertyDefinition { Name = "--gap", Syntax = "<length>", Inherits = false, InitialValue = "4px" });
        Assert.Equal("4px", f.Computed("p", "--gap"));
        f.El("p").Style.SetProperty("--gap", "9px", "");
        Assert.Equal("9px", f.Computed("p", "--gap"));
        Assert.Equal("InvalidModificationError", Assert.Throws<DomException>(() =>
            CSS.RegisterProperty(new PropertyDefinition { Name = "--gap", Syntax = "*" })).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() =>
            CSS.RegisterProperty(new PropertyDefinition { Name = "--bad", Syntax = "<nonsense>", InitialValue = "1" })).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() =>
            CSS.RegisterProperty(new PropertyDefinition { Name = "nodashes", Syntax = "*" })).Name);
        CSS.RegisterProperty(new PropertyDefinition { Name = "--kw", Syntax = "auto | none | <number>#", InitialValue = "auto" });
    }

    [Fact]
    public void Property_attributes_map_camel_webkit_and_dashed_names_to_properties()
    {
        Assert.True(CssPropertyNames.TryGetProperty("backgroundColor", out string p));
        Assert.Equal("background-color", p);
        Assert.True(CssPropertyNames.TryGetProperty("background-color", out p));
        Assert.Equal("background-color", p);
        Assert.True(CssPropertyNames.TryGetProperty("color", out p));
        Assert.Equal("color", p);
        Assert.True(CssPropertyNames.TryGetProperty("float", out p));
        Assert.Equal("float", p);
        Assert.False(CssPropertyNames.TryGetProperty("notAProperty", out _));
        Assert.Equal("webkitMaskImage", CssPropertyNames.ToCamelCase("-webkit-mask-image"));
        Assert.True(CssPropertyNames.TryGetProperty("fontDisplay", out p));
        Assert.Equal("font-display", p);
        foreach (string attribute in new[] { "webkitLineClamp", "WebkitLineClamp", "-webkit-line-clamp" })
        {
            Assert.True(CssPropertyNames.TryGetProperty(attribute, out p));
            Assert.Equal("-webkit-line-clamp", p);
        }
        Assert.Contains(CssPropertyNames.All, a => a.Name == "borderTopLeftRadius" && a.Property == "border-top-left-radius");
        Assert.Equal(CssPropertyNames.All.Count, CssPropertyNames.All.Select(a => a.Name).Distinct().Count());

        var f = new Fixture(Page);
        CSSStyleProperties style = f.El("p").Style;
        Assert.True(style.TrySetPropertyAttribute("backgroundColor", "red"));
        Assert.True(style.TryGetPropertyAttribute("background-color", out string v));
        Assert.Equal("red", v);
        Assert.Equal("background-color: red;", style.CssText);
        Assert.False(style.TrySetPropertyAttribute("nope", "x"));
        Assert.True(style.TrySetPropertyAttribute("fontDisplay", "swap"));
        Assert.True(style.TryGetPropertyAttribute("fontDisplay", out v));
        Assert.Equal(string.Empty, v);
        Assert.Equal("background-color: red;", style.CssText);
    }

    // Workaround coverage: OneHtml has no per-element sheet override, so the CSSOM carries these through the element.

    [Fact]
    public void A_disabled_style_sheet_stops_applying_without_writing_an_attribute()
    {
        var f = new Fixture("<!doctype html><html><head><style id=s>p { color: red }</style></head><body><p id=p>y</p></body></html>");
        CSSStyleSheet sheet = ((HTMLStyleElement)f.El("s")).Sheet!;
        Assert.Equal("rgb(255, 0, 0)", f.Computed("p", "color"));
        sheet.Disabled = true;
        Assert.False(f.El("s").HasAttribute("disabled"));
        Assert.True(sheet.Disabled);
        Assert.NotEqual("rgb(255, 0, 0)", f.Computed("p", "color"));
        sheet.Disabled = false;
        Assert.False(f.El("s").HasAttribute("disabled"));
        Assert.False(sheet.Disabled);
        Assert.Equal("rgb(255, 0, 0)", f.Computed("p", "color"));
    }

    [Fact]
    public void An_edit_through_the_sheet_of_a_style_element_restyles_and_leaves_its_text()
    {
        var f = new Fixture("<!doctype html><html><head><style id=s>p { color: red }</style></head><body><p id=p>y</p></body></html>");
        CSSStyleSheet sheet = ((HTMLStyleElement)f.El("s")).Sheet!;
        ((CSSStyleRule)sheet.CssRules[0]!).Style.SetProperty("color", "blue", "");
        Assert.Equal("p { color: red }", f.El("s").TextContent);
        Assert.Equal("p { color: blue; }", sheet.CssRules[0]!.CssText);
        Assert.Equal("rgb(0, 0, 255)", f.Computed("p", "color"));
        Assert.Same(sheet, ((HTMLStyleElement)f.El("s")).Sheet);
    }

    [Fact]
    public void The_initial_color_resolves_the_system_colour_to_rgb()
    {
        var f = new Fixture(Page);
        Assert.Equal("rgb(0, 0, 0)", f.Computed("p", "color"));
    }
}
