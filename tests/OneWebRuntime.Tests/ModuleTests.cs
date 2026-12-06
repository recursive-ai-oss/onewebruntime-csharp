using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class ImportMapTests
{
    private static readonly Uri Base = new("https://app.test/dir/page.html");

    private static ImportMap Parse(string json, out List<string> warnings)
    {
        warnings = [];
        return ImportMap.Parse(json, Base, warnings);
    }

    [Fact]
    public void Imports_resolve_exact_and_prefix_keys_longest_first_and_relative_addresses_use_the_base()
    {
        ImportMap map = Parse("""
            { "imports": { "a": "./a.js", "lib/": "/lib/", "lib/special/": "/special/", "abs": "https://cdn.test/x.js", "./local.js": "./other.js" } }
            """, out var warnings);
        Assert.Empty(warnings);
        Assert.Equal("https://app.test/dir/a.js", map.Resolve("a", Base).AbsoluteUri);
        Assert.Equal("https://app.test/lib/x/y.js", map.Resolve("lib/x/y.js", Base).AbsoluteUri);
        Assert.Equal("https://app.test/special/z.js", map.Resolve("lib/special/z.js", Base).AbsoluteUri);
        Assert.Equal("https://cdn.test/x.js", map.Resolve("abs", Base).AbsoluteUri);
        // URL-like keys are normalised against the base: "./local.js" is the page's sibling.
        Assert.Equal("https://app.test/dir/other.js", map.Resolve("./local.js", Base).AbsoluteUri);
        // Unmapped URLs pass through; unmapped bare specifiers throw.
        Assert.Equal("https://app.test/dir/plain.js", map.Resolve("./plain.js", Base).AbsoluteUri);
        Assert.Throws<ModuleResolutionException>(() => map.Resolve("nope", Base));
    }

    [Fact]
    public void A_prefix_cannot_backtrack_out_of_its_address_and_a_null_address_blocks_the_specifier()
    {
        ImportMap map = Parse("""{ "imports": { "lib/": "/lib/", "blocked": 3, "bad/": "/bad" } }""", out var warnings);
        Assert.Equal(2, warnings.Count);
        Assert.Throws<ModuleResolutionException>(() => map.Resolve("lib/../secret.js", Base));
        Assert.Throws<ModuleResolutionException>(() => map.Resolve("blocked", Base));
        Assert.Throws<ModuleResolutionException>(() => map.Resolve("bad/x", Base));
    }

    [Fact]
    public void Scopes_apply_by_referrer_prefix_and_fall_back_to_the_top_level()
    {
        ImportMap map = Parse("""
            { "imports": { "dep": "/v1/dep.js", "only-top": "/top.js" },
              "scopes": { "/node/": { "dep": "/v2/dep.js" }, "/node/inner/": { "dep": "/v3/dep.js" } } }
            """, out _);
        Assert.Equal("https://app.test/v1/dep.js", map.Resolve("dep", new Uri("https://app.test/app.js")).AbsoluteUri);
        Assert.Equal("https://app.test/v2/dep.js", map.Resolve("dep", new Uri("https://app.test/node/a.js")).AbsoluteUri);
        Assert.Equal("https://app.test/v3/dep.js", map.Resolve("dep", new Uri("https://app.test/node/inner/b.js")).AbsoluteUri);
        Assert.Equal("https://app.test/top.js", map.Resolve("only-top", new Uri("https://app.test/node/a.js")).AbsoluteUri);
    }

    [Fact]
    public void Bad_maps_warn_and_hostile_text_is_bounded()
    {
        Assert.True(Parse("not json", out var warnA).IsEmpty);
        Assert.Single(warnA);
        Assert.True(Parse("[1]", out var warnB).IsEmpty);
        Assert.Single(warnB);
        Assert.True(Parse("""{"imports": []}""", out _).IsEmpty);
        Parse("""{"imports": {"": "/x"}, "weird": 1}""", out var warnC);
        Assert.Equal(2, warnC.Count);
        string deep = new string('[', 100_000) + new string(']', 100_000);
        Assert.True(Parse(deep, out var warnD).IsEmpty);
        Assert.Single(warnD);
        var huge = new List<string>();
        Assert.True(ImportMap.Parse(new string(' ', ImportMap.MaxLength + 1), Base, huge).IsEmpty);
        Assert.Single(huge);
    }

    [Fact]
    public void A_later_map_adds_rules_but_cannot_change_an_existing_rule_or_one_already_used()
    {
        var env = new Env();
        WebModuleLoader loader = env.Page.Modules;
        Assert.Empty(loader.RegisterImportMap("""{"imports": {"a": "/a1.js", "b": "/b1.js"}}""", Base));
        Assert.Equal("https://app.test/a1.js", loader.ResolveModuleSpecifier("a", Base).AbsoluteUri);
        IReadOnlyList<string> warnings = loader.RegisterImportMap("""{"imports": {"a": "/a2.js", "b": "/b2.js", "c": "/c.js"}}""", Base);
        Assert.Equal(2, warnings.Count);
        Assert.Equal("https://app.test/a1.js", loader.ResolveModuleSpecifier("a", Base).AbsoluteUri);
        Assert.Equal("https://app.test/b1.js", loader.ResolveModuleSpecifier("b", Base).AbsoluteUri);
        Assert.Equal("https://app.test/c.js", loader.ResolveModuleSpecifier("c", Base).AbsoluteUri);
        // "c" is now used; a third map may not redefine the resolved specifier, but may add a scope for others.
        Assert.Single(loader.RegisterImportMap("""{"imports": {"c": "/c9.js", "d": "/d.js"}}""", Base));
        Assert.Equal("https://app.test/c.js", loader.ResolveModuleSpecifier("c", Base).AbsoluteUri);
        Assert.Equal("https://app.test/d.js", loader.ResolveModuleSpecifier("d", Base).AbsoluteUri);
    }
}

public sealed class ModuleTests
{
    private const string Root = "https://app.test/";

    private static Task<JsValue> Import(Env env, string path)
    {
        Task<JsValue> t = env.Page.ImportModuleAsync(new Uri(Root + path));
        env.Run();
        return t;
    }

    [Fact]
    public void An_import_map_resolved_graph_runs_with_a_dynamic_import_top_level_await_and_a_json_module()
    {
        var env = new Env();
        env.Resolver
            .Add(Root + "app.js", """
                import { a } from "util";
                import data from "./data.json" with { type: "json" };
                export const r = a + data.n;
                await Promise.resolve();
                log("tla", r);
                const m = await import("util/extra.js");
                log(m.b, import.meta.url, import.meta.resolve("util"));
                """)
            .Add(Root + "lib/util.js", "export const a = 40;")
            .Add(Root + "lib/extra.js", "export const b = 'extra';")
            .Add(Root + "data.json", """{ "n": 2 }""", "application/json");
        env.Page.Modules.RegisterImportMap("""{ "imports": { "util": "/lib/util.js", "util/": "/lib/" } }""", new Uri(Env.PageUrl));
        Task<JsValue> t = Import(env, "app.js");
        Assert.True(t.IsCompletedSuccessfully, t.Exception?.ToString());
        Assert.Equal(["tla 42", "extra https://app.test/app.js https://app.test/lib/util.js"], env.Log);
        Assert.Single(env.Resolver.Requests.FindAll(r => r.EndsWith("lib/util.js", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_missing_module_rejects_with_a_TypeError_naming_the_url_and_the_graph_stops()
    {
        var env = new Env();
        env.Resolver.Add(Root + "main.js", "import './gone.js'; log('never');");
        Task<JsValue> t = Import(env, "main.js");
        Assert.True(t.IsFaulted);
        Assert.Contains("gone.js", t.Exception!.InnerException!.Message, StringComparison.Ordinal);
        Assert.Empty(env.Log);
    }

    [Fact]
    public void A_wrong_mime_type_status_or_unmapped_bare_specifier_fails_the_import()
    {
        var env = new Env();
        env.Resolver
            .Add(Root + "html.js", "log('no')", "text/html")
            .Add(Root + "404.js", "log('no')", "text/javascript", 404)
            .Add(Root + "bare.js", "import 'lit'; log('no')")
            .Add(Root + "json-as-js.js", "import d from './d.json'; log('no')")
            .Add(Root + "d.json", "{}", "application/json");
        Assert.Contains("MIME", Import(env, "html.js").Exception!.InnerException!.Message, StringComparison.Ordinal);
        Assert.True(Import(env, "404.js").IsFaulted);
        Assert.Contains("lit", Import(env, "bare.js").Exception!.InnerException!.Message, StringComparison.Ordinal);
        Assert.True(Import(env, "json-as-js.js").IsFaulted);
        Assert.Empty(env.Log);
    }

    [Fact]
    public void A_url_imported_as_javascript_and_as_json_is_two_modules()
    {
        // HTML "fetch a single module script": the module map is keyed by URL and type, so the JSON import of a JavaScript file is its own
        // (failing) module and must not be answered with the JavaScript module that is already loading.
        var env = new Env();
        env.Resolver.Add(Root + "self.js", "import './self.js' with { type: 'json' }; log('no');");
        Assert.True(Import(env, "self.js").IsFaulted);
        Assert.Empty(env.Log);

        var both = new Env();
        both.Resolver
            .Add(Root + "both.js", "import j from './x.json' with { type: 'json' }; import './x.json' with { type: 'json' }; log(typeof j);")
            .Add(Root + "x.json", "{}", "application/json");
        Assert.True(Import(both, "both.js").IsCompletedSuccessfully);
        Assert.Equal(["object"], both.Log);
    }

    [Fact]
    public void Self_referencing_and_cyclic_modules_load_once()
    {
        var env = new Env();
        env.Resolver
            .Add(Root + "a.js", "import { b } from './b.js'; export const a = 'A'; log('a', b);")
            .Add(Root + "b.js", "import './a.js'; export const b = 'B'; import './b.js'; log('b');");
        Assert.True(Import(env, "a.js").IsCompletedSuccessfully);
        Assert.Equal(["b", "a B"], env.Log);
        Assert.Equal(2, env.Resolver.Requests.Count);
    }

    [Fact]
    public void A_syntax_error_in_a_dependency_rejects_and_a_throwing_module_reports_through_the_task()
    {
        var env = new Env();
        env.Resolver
            .Add(Root + "bad.js", "export const = ;")
            .Add(Root + "uses-bad.js", "import './bad.js'")
            .Add(Root + "throws.js", "throw new Error('module boom')");
        Task<JsValue> t1 = Import(env, "uses-bad.js");
        Assert.True(t1.IsFaulted);
        Assert.IsType<JsException>(t1.Exception!.InnerException);
        Task<JsValue> t2 = Import(env, "throws.js");
        Assert.Contains("module boom", t2.Exception!.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dynamic_import_from_a_classic_script_resolves_against_the_script_url_and_a_css_module_has_a_placeholder_value()
    {
        var env = new Env();
        env.Resolver
            .Add(Root + "js/mod.js", "export default 'dyn';")
            .Add(Root + "js/style.css", "p { color: red }", "text/css");
        env.Script("""
            import('./mod.js').then(m => log('classic', m.default));
            import('./style.css', { with: { type: 'css' } }).then(m => log('css', typeof m.default, m.default.cssText));
            import('./nope.js').catch(e => log('rejected', e instanceof TypeError));
            """, Root + "js/main.js");
        env.Run();
        Assert.Equal(3, env.Log.Count);
        Assert.Contains("classic dyn", env.Log);
        Assert.Contains("css object p { color: red }", env.Log);
        Assert.Contains("rejected true", env.Log);
    }

    [Fact]
    public void Unknown_import_attribute_types_fail_the_import()
    {
        var env = new Env();
        env.Resolver.Add(Root + "x.js", "export default 1");
        env.Script("import('./x.js', { with: { type: 'wasm' } }).catch(e => log(e.name))");
        env.Run();
        Assert.Equal(["TypeError"], env.Log);
    }

    [Fact]
    public void A_held_fetch_keeps_the_graph_pending_until_it_arrives()
    {
        var env = new Env();
        env.Resolver.Add(Root + "slow.js", "export const v = 5; log('ran');");
        var gate = env.Resolver.Hold(Root + "slow.js");
        Task<JsValue> t = Import(env, "slow.js");
        Assert.False(t.IsCompleted);
        gate.SetResult();
        env.WaitAndRun();
        Assert.True(t.IsCompletedSuccessfully);
        Assert.Equal(["ran"], env.Log);
    }
}
