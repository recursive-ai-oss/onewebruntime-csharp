using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using MediaQueryList = RecursiveAI.OneWebRuntime.Cssom.MediaQueryList;
using ShadowRootInit = RecursiveAI.OneWebRuntime.Dom.ShadowRootInit;
using ShadowRootMode = RecursiveAI.OneWebRuntime.Dom.ShadowRootMode;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class CssomTests
{
    private const string Page = "<!doctype html><html><head><style id=s>#a { color: red; } p { margin: 1px; }</style></head><body><div id=a>x</div><p id=p>y</p></body></html>";

    private sealed class Fixture
    {
        public Fixture(string html = Page, TestResolver? resolver = null)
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

        public string Computed(string id, string property, string? pseudo = null) =>
            Window.GetComputedStyle(El(id), pseudo).GetPropertyValue(property);

        public void Commit() => Env.Page.Loop.RenderingOpportunity(0);
    }

    // ---- rule lists and serialization ----

    [Fact]
    public void A_style_sheet_lists_its_rules_and_serializes_them()
    {
        var f = new Fixture();
        CSSStyleSheet sheet = ((HTMLStyleElement)f.El("s")).Sheet!;
        Assert.Equal(2u, sheet.CssRules.Length);
        var rule = Assert.IsType<CSSStyleRule>(sheet.CssRules[0]);
        Assert.Equal("#a", rule.SelectorText);
        Assert.Equal("color: red;", rule.Style.CssText);
        Assert.Equal("#a { color: red; }", rule.CssText);
        Assert.Same(sheet, rule.ParentStyleSheet);
        Assert.Null(rule.ParentRule);
        Assert.Equal((ushort)1, rule.Type);
        Assert.Same(sheet.CssRules, sheet.CssRules);
    }

    [Fact]
    public void InsertRule_and_deleteRule_round_trip_with_the_spec_serialization()
    {
        var sheet = new CSSStyleSheet();
        sheet.InsertRule("a { color: red }");
        sheet.InsertRule("@media screen and (min-width: 100px) { b { top: 0px } }", 1);
        sheet.InsertRule("@namespace svg url(http://www.w3.org/2000/svg);", 0);
        sheet.InsertRule("@font-face { font-family: x }", 1);
        Assert.Equal(4u, sheet.CssRules.Length);
        Assert.Equal("@media screen and (min-width: 100px) {\n  b { top: 0px; }\n}", sheet.CssRules[3]!.CssText);
        Assert.Equal("@font-face { font-family: x; }", sheet.CssRules[1]!.CssText);
        Assert.Equal("@namespace svg url(\"http://www.w3.org/2000/svg\");", sheet.CssRules[0]!.CssText);
        sheet.DeleteRule(1);
        Assert.Equal(3u, sheet.CssRules.Length);
        Assert.Equal("a { color: red; }", sheet.CssRules[1]!.CssText);
        var media = Assert.IsType<CSSMediaRule>(sheet.CssRules[2]);
        Assert.Equal("screen and (min-width: 100px)", media.ConditionText);
        Assert.Equal("b { top: 0px; }", media.CssRules[0]!.CssText);
    }

    [Fact]
    public void InsertRule_reports_the_spec_errors()
    {
        var sheet = new CSSStyleSheet();
        sheet.InsertRule("a { color: red }");
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => sheet.InsertRule("a {} b {}")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => sheet.InsertRule("")).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => sheet.InsertRule("b {}", 5)).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => sheet.DeleteRule(3)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => sheet.InsertRule("@import url(a.css);")).Name);

        var owned = new Fixture();
        CSSStyleSheet s = ((HTMLStyleElement)owned.El("s")).Sheet!;
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => s.InsertRule("@import url(a.css);", 1)).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => s.InsertRule("@namespace svg url(http://www.w3.org/2000/svg);", 1)).Name);
    }

    [Fact]
    public void Nested_rules_group_rules_and_keyframes_serialize()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("@layer a, b; @layer c { p { color: red } } @keyframes k { from { top: 0px } 50% { top: 5px } to { top: 10px } } @supports (display: grid) { div { display: grid } } .x { color: blue; &:hover { color: green; } }");
        Assert.Equal("@layer a, b;", sheet.CssRules[0]!.CssText);
        Assert.Equal("@layer c {\n  p { color: red; }\n}", sheet.CssRules[1]!.CssText);
        var kf = Assert.IsType<CSSKeyframesRule>(sheet.CssRules[2]);
        Assert.Equal("k", kf.Name);
        Assert.Equal(3u, kf.Length);
        Assert.Equal("50%", kf.FindRule("50%")!.KeyText);
        Assert.Equal("0%", kf[0].KeyText);
        Assert.Equal("@keyframes k { \n  0% { top: 0px; }\n  50% { top: 5px; }\n  100% { top: 10px; }\n}", kf.CssText);
        Assert.Equal("@supports (display: grid) {\n  div { display: grid; }\n}", sheet.CssRules[3]!.CssText);
        Assert.True(((CSSSupportsRule)sheet.CssRules[3]!).Matches);
        var style = Assert.IsType<CSSStyleRule>(sheet.CssRules[4]);
        Assert.Equal(1u, style.CssRules.Length);
        Assert.Equal("&:hover { color: green; }", style.CssRules[0]!.CssText);
        Assert.Equal(".x {\n  color: blue;\n  &:hover { color: green; }\n}", style.CssText);
    }

    [Fact]
    public void A_constructed_sheet_ignores_import_and_replaceSync_keeps_identity()
    {
        var sheet = new CSSStyleSheet(new CSSStyleSheetInit { Media = new Union<MediaList, string>("print") });
        RuleListIdentity(sheet);
        sheet.ReplaceSync("@import url(a.css); a { color: red }");
        Assert.Equal(1u, sheet.CssRules.Length);
        Assert.Equal("print", sheet.Media.MediaText);
        Assert.Null(sheet.OwnerNode);
        Assert.Null(sheet.Href);
        Assert.Equal("text/css", sheet.Type);
        var owned = new Fixture();
        Assert.Equal("NotAllowedError", Assert.Throws<DomException>(() => ((HTMLStyleElement)owned.El("s")).Sheet!.ReplaceSync("a{}")).Name);
    }

    private static void RuleListIdentity(CSSStyleSheet sheet) => Assert.Same(sheet.CssRules, sheet.CssRules);

    [Fact]
    public async System.Threading.Tasks.Task Replace_returns_the_sheet()
    {
        var sheet = new CSSStyleSheet();
        CSSStyleSheet same = await sheet.Replace("a { top: 1px }");
        Assert.Same(sheet, same);
        Assert.Equal(1u, sheet.CssRules.Length);
    }

    [Fact]
    public void MediaList_parses_appends_and_deletes()
    {
        var sheet = new CSSStyleSheet();
        sheet.Media.MediaText = "screen, print and (min-width: 10px)";
        Assert.Equal(2u, sheet.Media.Length);
        sheet.Media.AppendMedium("tv");
        Assert.Equal("screen, print and (min-width: 10px), tv", sheet.Media.MediaText);
        sheet.Media.DeleteMedium("screen");
        Assert.Equal("print and (min-width: 10px), tv", sheet.Media.MediaText);
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => sheet.Media.DeleteMedium("braille")).Name);
        Assert.Same(sheet.Media, sheet.Media);
    }

    // ---- declarations ----

    [Fact]
    public void A_declaration_block_sets_gets_removes_and_serializes()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("a { color: RED; margin: 1px 2px 3px 4px; --Foo:  bar  ; top: 1px !important }");
        CSSStyleProperties s = ((CSSStyleRule)sheet.CssRules[0]!).Style;
        Assert.Equal("red", s.GetPropertyValue("color"));
        Assert.Equal("1px 2px 3px 4px", s.GetPropertyValue("margin"));
        Assert.Equal("2px", s.GetPropertyValue("margin-right"));
        Assert.Equal("bar", s.GetPropertyValue("--Foo"));
        Assert.Equal("important", s.GetPropertyPriority("top"));
        Assert.Equal(7u, s.Length);

        s.SetProperty("margin-left", "9px");
        Assert.Equal("1px 2px 3px 9px", s.GetPropertyValue("margin"));
        s.SetProperty("color", "not a colour");
        Assert.Equal("red", s.GetPropertyValue("color"));
        s.SetProperty("nonsense", "1");
        Assert.Equal("", s.GetPropertyValue("nonsense"));
        s.SetProperty("top", "2px", "important");
        Assert.Equal("2px", s.GetPropertyValue("top"));
        s.SetProperty("top", "3px", "bogus");
        Assert.Equal("2px", s.GetPropertyValue("top"));
        Assert.Equal("red", s.RemoveProperty("color"));
        Assert.Equal("", s.GetPropertyValue("color"));
        s.SetProperty("margin", "");
        Assert.Equal("", s.GetPropertyValue("margin-top"));
        Assert.Equal("--Foo: bar; top: 2px !important;", s.CssText);
        s.CssText = "padding: 0; width: 5px";
        Assert.Equal("padding: 0px; width: 5px;", s.CssText);
        s.CssFloat = "left";
        Assert.Equal("left", s.GetPropertyValue("float"));
        Assert.Same(s, ((CSSStyleRule)sheet.CssRules[0]!).Style);
        Assert.Equal("a { padding: 0px; width: 5px; float: left; }", sheet.CssRules[0]!.CssText);
    }

    [Fact]
    public void Longhands_regroup_into_a_box_shorthand_and_values_normalize()
    {
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("a { margin-top: 1px; margin-right: 2px; margin-bottom: 1px; margin-left: 2px; background-color: #FFF; font-family: Foo, Bar }");
        var s = ((CSSStyleRule)sheet.CssRules[0]!).Style;
        Assert.Equal("margin: 1px 2px; background-color: rgb(255, 255, 255); font-family: Foo, Bar;", s.CssText);
        Assert.Equal("1px 2px", s.GetPropertyValue("margin"));
    }

    [Fact]
    public void The_inline_style_stays_in_step_with_the_style_attribute_both_ways()
    {
        var f = new Fixture();
        HTMLElement a = f.El("a");
        Assert.Equal("", a.Style.CssText);
        a.Style.SetProperty("color", "blue");
        Assert.Equal("color: blue;", a.GetAttribute("style"));
        a.SetAttribute("style", "top: 1px; COLOR: green");
        Assert.Equal("green", a.Style.GetPropertyValue("color"));
        Assert.Equal("1px", a.Style.GetPropertyValue("top"));
        a.Style.RemoveProperty("top");
        Assert.Equal("color: green;", a.GetAttribute("style"));
        a.Style.CssText = "";
        Assert.Equal("", a.GetAttribute("style"));
        Assert.Same(a.Style, a.Style);
    }

    [Fact]
    public void Inline_style_edits_reach_the_computed_style()
    {
        var f = new Fixture();
        Assert.Equal("rgb(255, 0, 0)", f.Computed("a", "color"));
        f.El("a").Style.SetProperty("color", "blue");
        Assert.Equal("rgb(0, 0, 255)", f.Computed("a", "color"));
        f.El("a").Style.SetProperty("color", "green", "important");
        Assert.Equal("rgb(0, 128, 0)", f.Computed("a", "color"));
    }

    // ---- live sheets and the cascade ----

    [Fact]
    public void A_style_element_edit_through_the_cssom_restyles_in_the_next_commit()
    {
        var f = new Fixture();
        Assert.Equal("rgb(255, 0, 0)", f.Computed("a", "color"));
        CSSStyleSheet sheet = ((HTMLStyleElement)f.El("s")).Sheet!;
        var rule = (CSSStyleRule)sheet.CssRules[0]!;
        rule.Style.SetProperty("color", "blue");
        Assert.Equal("rgb(0, 0, 255)", f.Computed("a", "color"));
        sheet.InsertRule("#a { top: 4px }", 2);
        Assert.Equal("4px", f.Computed("a", "top"));
        sheet.DeleteRule(2);
        Assert.Equal("auto", f.Computed("a", "top"));
        Assert.Same(sheet, ((HTMLStyleElement)f.El("s")).Sheet);
        Assert.DoesNotContain("blue", f.El("s").TextContent);
    }

    [Fact]
    public void Changing_the_style_text_gives_a_new_sheet_and_removal_drops_it()
    {
        var f = new Fixture();
        var style = (HTMLStyleElement)f.El("s");
        CSSStyleSheet first = style.Sheet!;
        Assert.Equal(1u, f.Document.StyleSheets.Length);
        style.TextContent = "#a { color: lime }";
        CSSStyleSheet second = style.Sheet!;
        Assert.NotSame(first, second);
        Assert.Equal("rgb(0, 255, 0)", f.Computed("a", "color"));
        Assert.Null(first.OwnerNode);
        Assert.Same(style, second.OwnerNode!.Value.As1());
        style.Remove();
        Assert.Equal(0u, f.Document.StyleSheets.Length);
        Assert.Null(style.Sheet);
    }

    [Fact]
    public void Adopted_style_sheets_on_the_document_change_computed_style_in_the_next_commit()
    {
        var f = new Fixture();
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("#p { color: purple }");
        Assert.Equal("rgb(0, 0, 0)", f.Computed("p", "color"));
        f.Document.AdoptedStyleSheets.Add(sheet);
        Assert.Equal("rgb(128, 0, 128)", f.Computed("p", "color"));
        sheet.ReplaceSync("#p { color: teal }");
        Assert.Equal("rgb(0, 128, 128)", f.Computed("p", "color"));
        f.Document.AdoptedStyleSheets.Clear();
        Assert.Equal("rgb(0, 0, 0)", f.Computed("p", "color"));
        Assert.Equal("NotAllowedError", Assert.Throws<DomException>(() => f.Document.AdoptedStyleSheets.Add(((HTMLStyleElement)f.El("s")).Sheet!)).Name);
    }

    [Fact]
    public void Adopted_style_sheets_on_a_shadow_root_style_its_tree_and_are_shared()
    {
        var f = new Fixture();
        var hostEl = f.El("a");
        var root = hostEl.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        root.InnerHTML = "<span id=in>t</span>";
        var sheet = new CSSStyleSheet();
        sheet.ReplaceSync("span { color: orange }");
        root.AdoptedStyleSheets = new List<CSSStyleSheet> { sheet };
        Assert.Equal("rgb(255, 165, 0)", f.Window.GetComputedStyle(root.GetElementById("in")!).GetPropertyValue("color"));
        Assert.Single(root.AdoptedStyleSheets);
        Assert.Equal(0u, root.StyleSheets.Length);
        root.AdoptedStyleSheets.Clear();
        Assert.Equal("rgb(255, 0, 0)", f.Window.GetComputedStyle(root.GetElementById("in")!).GetPropertyValue("color"));
    }

    [Fact]
    public void A_link_loads_through_the_resolver_fires_load_and_its_sheet_applies()
    {
        var resolver = new TestResolver().Add("https://app.test/a.css", "#p { color: navy }", "text/css");
        var f = new Fixture("<!doctype html><html><head></head><body><p id=p>y</p></body></html>", resolver);
        var log = new List<string>();
        var link = (HTMLLinkElement)f.Document.CreateElement("link");
        link.On("load", _ => log.Add("load"));
        link.On("error", _ => log.Add("error"));
        link.SetAttribute("rel", "stylesheet");
        link.SetAttribute("href", "a.css");
        Assert.Null(link.Sheet);
        f.Document.Head!.AppendChild(link);
        f.Env.Run();
        f.Env.WaitAndRun();
        Assert.Equal(["load"], log);
        Assert.NotNull(link.Sheet);
        Assert.Equal("https://app.test/a.css", link.Sheet!.Href);
        Assert.Equal("rgb(0, 0, 128)", f.Computed("p", "color"));
        Assert.Equal(1u, f.Document.StyleSheets.Length);

        link.Sheet.InsertRule("#p { top: 3px }", 1);
        Assert.Equal("3px", f.Computed("p", "top"));
    }

    [Fact]
    public void A_missing_link_fires_error()
    {
        var f = new Fixture("<!doctype html><html><head></head><body></body></html>");
        var log = new List<string>();
        var link = (HTMLLinkElement)f.Document.CreateElement("link");
        link.On("error", _ => log.Add("error"));
        link.SetAttribute("rel", "stylesheet");
        link.SetAttribute("href", "missing.css");
        f.Document.Head!.AppendChild(link);
        f.Env.Run();
        f.Env.WaitAndRun();
        Assert.Equal(["error"], log);
        Assert.Null(link.Sheet);
    }

    // ---- getComputedStyle ----

    [Fact]
    public void GetComputedStyle_gives_live_read_only_values()
    {
        var f = new Fixture(Page.Replace("</style>", " #a::before { content: \"hi\"; color: blue } #a { display: block; font-size: 20px; padding: 3px }</style>"));
        CSSStyleProperties cs = f.Window.GetComputedStyle(f.El("a"));
        Assert.Equal("block", cs.GetPropertyValue("display"));
        Assert.Equal("20px", cs.GetPropertyValue("font-size"));
        Assert.Equal("rgb(255, 0, 0)", cs.GetPropertyValue("color"));
        Assert.Equal("3px", cs.GetPropertyValue("padding"));
        Assert.Equal("", cs.GetPropertyPriority("color"));
        f.El("a").Style.SetProperty("font-size", "30px");
        Assert.Equal("30px", cs.GetPropertyValue("font-size"));
        Assert.Equal("NoModificationAllowedError", Assert.Throws<DomException>(() => cs.SetProperty("color", "red")).Name);
        Assert.Equal("NoModificationAllowedError", Assert.Throws<DomException>(() => cs.CssText = "color: red").Name);
        Assert.True(cs.Length > 100);

        CSSStyleProperties before = f.Window.GetComputedStyle(f.El("a"), "::before");
        Assert.Equal("rgb(0, 0, 255)", before.GetPropertyValue("color"));
        Assert.Equal("\"hi\"", before.GetPropertyValue("content"));
    }

    private sealed class FixedBox : IResolvedStyleProvider
    {
        public string? GetResolvedValue(Element element, string? pseudoElement, string property) => property == "width" ? "123.5px" : null;
    }

    [Fact]
    public void Layout_dependent_values_come_from_the_resolved_style_seam()
    {
        var env = new Env(MutableDocument.Parse(Page));
        var host = new WebHost { ResolvedStyles = new FixedBox(), SynchronizationContext = env.Host };
        var scripting = new RecursiveAI.OneWebRuntime.Hosting.ScriptingContext(host, new Uri("https://app.test/"), MutableDocument.Parse(Page));
        scripting.Dom!.MakeCurrent();
        var doc = (Document)scripting.Dom.Wrap(scripting.Dom.Document.Root)!;
        var a = doc.GetElementById("a")!;
        Assert.Equal("123.5px", scripting.WindowObject.GetComputedStyle(a).GetPropertyValue("width"));
        Assert.Equal("auto", scripting.WindowObject.GetComputedStyle(a).GetPropertyValue("top"));
    }

    // ---- matchMedia ----

    [Fact]
    public void MatchMedia_reports_changes_when_the_host_environment_changes()
    {
        var f = new Fixture();
        MediaQueryList wide = f.Window.MatchMedia("(min-width: 1000px)");
        MediaQueryList dark = f.Window.MatchMedia("(prefers-color-scheme: dark)");
        Assert.True(wide.Matches);
        Assert.False(dark.Matches);
        Assert.Equal("(min-width: 1000px)", wide.Media);
        var events = new List<string>();
        wide.On("change", e => events.Add("wide:" + ((MediaQueryListEvent)e).Matches + ":" + ((MediaQueryListEvent)e).Media));
        dark.AddListener(L(e => events.Add("dark:" + ((MediaQueryListEvent)e).Matches)));

        f.Env.Page.Loop.RenderingOpportunity(0);
        f.Env.Run();
        Assert.Empty(events);

        var media = f.Window.GetType() == typeof(Window) ? FeatureHost(f) : null;
        media!.Features = media.Features with { Width = 500, ColorScheme = PrefersColorScheme.Dark };
        Assert.False(wide.Matches);
        Assert.True(dark.Matches);
        f.Env.Page.Loop.RenderingOpportunity(16);
        f.Env.Run();
        Assert.Equal(["wide:False:(min-width: 1000px)", "dark:True"], events);

        f.Env.Page.Loop.RenderingOpportunity(32);
        f.Env.Run();
        Assert.Equal(2, events.Count);
    }

    private static MediaEnvironment FeatureHost(Fixture f) => f.Host.Seams.Media;

    private static Lambda L(Action<Event> a) => new(a);

    private sealed class Lambda(Action<Event> a) : EventListener
    {
        public void HandleEvent(Event e) => a(e);
    }

    [Fact]
    public void MatchMedia_normalizes_the_query_text_and_treats_junk_as_not_all()
    {
        var f = new Fixture();
        Assert.Equal("not all", f.Window.MatchMedia("junk junk").Media);
        Assert.False(f.Window.MatchMedia("junk junk").Matches);
        Assert.Equal("(width >= 100px)", f.Window.MatchMedia("(width>=100px)").Media);
        Assert.True(f.Window.MatchMedia("screen").Matches);
        Assert.False(f.Window.MatchMedia("print").Matches);
    }

    [Fact]
    public void Media_rules_follow_the_environment_in_computed_styles()
    {
        var f = new Fixture("<!doctype html><html><head><style>@media (max-width: 600px) { p { color: green } }</style></head><body><p id=p>y</p></body></html>");
        Assert.Equal("rgb(0, 0, 0)", f.Computed("p", "color"));
        f.Host.Seams.Media.Features = f.Host.Seams.Media.Features with { Width = 500 };
        Assert.Equal("rgb(0, 128, 0)", f.Computed("p", "color"));
        Assert.True(((CSSMediaRule)((HTMLStyleElement)f.Document.GetElementsByTagName("style")[0]!).Sheet!.CssRules[0]!).Matches);
    }

    // ---- the CSS namespace ----

    [Fact]
    public void CSS_supports_checks_properties_and_conditions()
    {
        Assert.True(CSS.Supports("display", "grid"));
        Assert.True(CSS.Supports("DISPLAY", "flex"));
        Assert.False(CSS.Supports("display", "nonsense"));
        Assert.False(CSS.Supports("bogus-prop", "1"));
        Assert.True(CSS.Supports("--x", "anything at all"));
        Assert.False(CSS.Supports("color", "red !important"));
        Assert.True(CSS.Supports("(display: grid)"));
        Assert.True(CSS.Supports("display: grid"));
        Assert.True(CSS.Supports("(display: grid) and (color: red)"));
        Assert.False(CSS.Supports("(display: grid) and (color: nope)"));
        Assert.True(CSS.Supports("not (display: nope)"));
        Assert.True(CSS.Supports("selector(a > b)"));
        Assert.False(CSS.Supports("selector(a >)"));
        Assert.False(CSS.Supports("junk"));
    }

    [Fact]
    public void CSS_escape_serializes_identifiers()
    {
        Assert.Equal("\\31 23", CSS.Escape("123"));
        Assert.Equal("a\\.b", CSS.Escape("a.b"));
        Assert.Equal("--x", CSS.Escape("--x"));
        Assert.Equal("\\-", CSS.Escape("-"));
        Assert.Equal("a\uFFFDb", CSS.Escape("a\0b"));
    }

    [Fact]
    public void CSS_registerProperty_validates_and_rejects_duplicates()
    {
        var f = new Fixture();
        CSS.RegisterProperty(new PropertyDefinition { Name = "--x", Syntax = "<length>", InitialValue = "0px", Inherits = false });
        Assert.Equal("InvalidModificationError", Assert.Throws<DomException>(() => CSS.RegisterProperty(new PropertyDefinition { Name = "--x", Syntax = "*" })).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => CSS.RegisterProperty(new PropertyDefinition { Name = "x", Syntax = "*" })).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => CSS.RegisterProperty(new PropertyDefinition { Name = "--y", Syntax = "<length>" })).Name);
    }

    // ---- CSS modules ----

    [Fact]
    public void A_css_module_import_from_script_yields_a_wrapped_constructed_sheet_once_per_module()
    {
        var resolver = new TestResolver().Add("https://app.test/a.css", "p { color: red }", "text/css");
        var f = new Fixture(resolver: resolver);
        f.Env.Script("""
            Promise.all([import('./a.css', { with: { type: 'css' } }), import('./a.css', { with: { type: 'css' } })])
              .then(([a, b]) => log('same', a.default === b.default, typeof a.default), e => log('err', String(e).slice(0, 300)));
            """, "https://app.test/main.js");
        f.Env.Run();
        Assert.Equal(["same true object"], f.Env.Log);
    }

    [Fact]
    public void A_css_module_import_gives_a_constructed_sheet()
    {
        var resolver = new TestResolver().Add("https://app.test/a.css", "p { color: red }", "text/css");
        var f = new Fixture(resolver: resolver);
        var sheet = f.Env.Page.MakeCssModuleSheet("p { color: red }", new Uri("https://app.test/a.css"));
        Assert.True(sheet.IsConstructed);
        Assert.Equal(1u, sheet.CssRules.Length);
        f.Document.AdoptedStyleSheets.Add(sheet);
        Assert.Equal("rgb(255, 0, 0)", f.Computed("p", "color"));
    }

    [Fact]
    public void Declarations_of_a_long_block_override_one_another_as_in_a_short_one()
    {
        const string Tail = "color: red; margin: 1px; margin-left: 2px; color: blue; --v0: again; padding-top: 3px; padding: 4px";
        string head = string.Concat(Enumerable.Range(0, 40).Select(i => "--v" + i + ": " + i + "; "));
        var f = new Fixture("<!doctype html><style id=s>a { " + head + Tail + " } b { --v0: again; " + Tail + " }</style>");
        var sheet = ((HTMLStyleElement)f.Document.GetElementById("s")!).Sheet!;
        string Block(int rule) => ((CSSStyleRule)sheet.CssRules[(uint)rule]!).Style.CssText;
        string kept = string.Concat(Enumerable.Range(1, 39).Select(i => "--v" + i + ": " + i + "; "));

        // --v0 declared again keeps its place in both.
        Assert.Equal(Block(1).Replace("--v0: again; ", "--v0: again; " + kept, StringComparison.Ordinal), Block(0));
    }
}
