using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class ScriptElementTests
{
    private const string Root = "https://app.test/";

    private sealed class Page
    {
        public Page()
        {
            Doc = MutableDocument.Parse("<!doctype html><html><head></head><body></body></html>");
            Env = new Env(Doc);
            Body = Doc.DocumentElement.LastChild;
            Scripts = Env.Page.Scripts!;
        }

        public MutableDocument Doc { get; }

        public Env Env { get; }

        public MutableNode Body { get; }

        public ScriptElements Scripts { get; }

        public List<string> Log => Env.Log;

        public MutableNode Make(string? type = null, string? src = null, string? text = null, params string[] attributes)
        {
            MutableNode s = Doc.CreateElement("script");
            if (type is not null)
            {
                s.SetAttribute("type", type);
            }
            if (src is not null)
            {
                s.SetAttribute("src", src);
            }
            foreach (string a in attributes)
            {
                s.SetAttribute(a, "");
            }
            if (text is not null)
            {
                s.AppendChild(Doc.CreateTextNode(text));
            }
            return s;
        }

        public void Watch(MutableNode s, string name)
        {
            s.AddEventListener("load", _ => Log.Add(name + ":load"));
            s.AddEventListener("error", _ => Log.Add(name + ":error"));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("async")]
    [InlineData("defer")]
    public void A_write_from_a_script_file_that_runs_without_the_parser_leaves_the_document(string? attribute)
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "w.js", "document.write('<p>gone</p>'); log('ran')", "text/javascript");

        p.Body.AppendChild(p.Make(src: "w.js", attributes: attribute is null ? [] : [attribute]));
        p.Env.RunUntil(() => p.Log.Count == 1);

        Assert.Equal(["ran"], p.Log);
        Assert.Equal(p.Body, p.Doc.DocumentElement.LastChild);
    }

    // Fetch "should response to request be blocked due to its MIME type?" and "... due to nosniff?".
    [Theory]
    [InlineData("image/gif", false, "s:error")]
    [InlineData("audio/mpeg", false, "s:error")]
    [InlineData("video/mp4", false, "s:error")]
    [InlineData("text/csv", false, "s:error")]
    [InlineData("text/plain", true, "s:error")]
    [InlineData("text/plain", false, "ran,s:load")]
    [InlineData("text/javascript", true, "ran,s:load")]
    public void A_script_served_as_something_else_is_not_run(string type, bool noSniff, string expected)
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "s.js", "log('ran')", type);
        if (noSniff)
        {
            p.Env.Resolver.NoSniff.Add(Root + "s.js");
        }

        MutableNode s = p.Make(src: "s.js");
        p.Watch(s, "s");
        p.Body.AppendChild(s);
        p.Env.RunUntil(() => p.Log.Count == expected.Split(',').Length);
        Assert.Equal(expected.Split(','), p.Log);
    }

    [Theory]
    [InlineData("text/css", "s:load")]
    [InlineData("text/plain", "s:error")]
    public void A_style_sheet_served_with_nosniff_loads_only_as_text_css(string type, string expected)
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "s.css", "body{color:red}", type);
        p.Env.Resolver.NoSniff.Add(Root + "s.css");

        MutableNode link = p.Doc.CreateElement("link");
        link.SetAttribute("rel", "stylesheet");
        link.SetAttribute("href", "s.css");
        p.Watch(link, "s");
        p.Body.AppendChild(link);
        p.Env.RunUntil(() => p.Log.Count == 1);
        Assert.Equal([expected], p.Log);
    }

    // A renderer reads a link that has no sheet of its own, so one that failed must carry a disabled one.
    [Theory]
    [InlineData("", false)]
    [InlineData("sha256-47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=", true)]
    public void A_refused_style_sheet_is_off_for_the_renderer_too(string integrity, bool refused)
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "s.css", "body{color:red}", "text/css");

        MutableNode link = p.Doc.CreateElement("link");
        link.SetAttribute("rel", "stylesheet");
        link.SetAttribute("href", "s.css");
        link.SetAttribute("integrity", integrity);
        p.Watch(link, "s");
        p.Body.AppendChild(link);
        p.Env.RunUntil(() => p.Log.Count == 1);
        p.Env.Run();
        Assert.Equal(refused, link.OwnSheet is { Disabled: true, Resource: null });
    }

    [Fact]
    public void Scripts_parsed_from_a_fragment_do_not_run_but_those_of_createContextualFragment_do()
    {
        var p = new Page();
        p.Env.Script("""
            window.ran = [];
            try {
            const d = document.createElement('div');
            document.body.append(d);
            d.innerHTML = '<script>ran.push("innerHTML")</script>';
            d.insertAdjacentHTML('beforeend', '<script>ran.push("adjacent")</script>');
            d.firstChild.outerHTML = '<script>ran.push("outerHTML")</script>';
            d.appendChild(document.createRange().createContextualFragment('<script>ran.push("contextual")</script>'));
            const s = document.createElement('script'); s.textContent = 'ran.push("created")'; d.append(s);
            log(ran.join());
            } catch (e) { log('ERR ' + e); }
            """);
        p.Env.Run();
        Assert.Equal(["contextual,created"], p.Log);
    }

    [Fact]
    public void An_inline_classic_script_runs_when_it_becomes_connected_before_the_insertion_returns()
    {
        var p = new Page();
        MutableNode s = p.Make(text: "log('inline', document_currentScript_is_set())");
        p.Env.Page.Realm.Js.DefineData(p.Env.Page.Realm.Js.Global, "document_currentScript_is_set", RecursiveAI.OneEcma.JsValue.FromObject(
            p.Env.Page.Realm.Js.NewFunction("f", 0, (_, _) => RecursiveAI.OneEcma.JsValue.FromBoolean(p.Scripts.CurrentScript == s))));
        // Not connected yet: nothing runs.
        p.Env.Run();
        Assert.Empty(p.Log);
        p.Env.Page.Loop.QueueTask(Hosting.TaskSource.DomManipulation, () =>
        {
            p.Body.AppendChild(s);
            p.Log.Add("after-append");
            Assert.True(p.Scripts.CurrentScript.IsNull);
        });
        p.Env.Run();
        Assert.Equal(["inline true", "after-append"], p.Log);

        // Already started: moving it does not run it again.
        p.Env.Page.Loop.QueueTask(Hosting.TaskSource.DomManipulation, () => p.Doc.DocumentElement.AppendChild(s));
        p.Env.Run();
        Assert.Equal(2, p.Log.Count);
    }

    [Fact]
    public void Unknown_types_nomodule_and_empty_scripts_do_nothing()
    {
        var p = new Page();
        foreach (MutableNode s in new[]
        {
            p.Make("application/json", text: "log('data')"),
            p.Make(text: "log('nomodule')", attributes: "nomodule"),
            p.Make(text: ""),
            p.Make("text/x-unknown", src: "/x.js"),
        })
        {
            p.Body.AppendChild(s);
        }
        p.Env.Run();
        Assert.Empty(p.Log);
        Assert.Empty(p.Env.Resolver.Requests);
        // Type matching ignores case and a language attribute stands in for a missing type.
        p.Body.AppendChild(p.Make("TEXT/JavaScript", text: "log('mime')"));
        p.Body.AppendChild(p.Make(" module ", text: "log('module-ok')"));
        p.Env.Run();
        Assert.Equal(["mime", "module-ok"], p.Log);
    }

    [Fact]
    public void Dom_created_src_scripts_run_in_fetch_order_until_force_async_is_cleared_then_in_insertion_order()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "a.js", "log('a')").Add(Root + "b.js", "log('b')");
        var holdA = p.Env.Resolver.Hold(Root + "a.js");
        MutableNode a = p.Make(src: "/a.js");
        MutableNode b = p.Make(src: "/b.js");
        p.Watch(a, "a");
        p.Watch(b, "b");
        p.Body.AppendChild(a);
        p.Body.AppendChild(b);
        p.Env.Run();
        Assert.Equal(["b", "b:load"], p.Log);
        holdA.SetResult();
        p.Env.WaitAndRun();
        Assert.Equal(["b", "b:load", "a", "a:load"], p.Log);

        // With force async cleared (script.async = false), insertion order wins even when the later one arrives first.
        p.Log.Clear();
        p.Env.Resolver.Add(Root + "c.js", "log('c')").Add(Root + "d.js", "log('d')");
        var holdC = p.Env.Resolver.Hold(Root + "c.js");
        MutableNode c = p.Make(src: "/c.js");
        MutableNode d = p.Make(src: "/d.js");
        ((HTMLScriptElement)p.Env.Page.Dom!.Wrap(c)!).Async = false;
        ((HTMLScriptElement)p.Env.Page.Dom!.Wrap(d)!).Async = false;
        p.Body.AppendChild(c);
        p.Body.AppendChild(d);
        p.Env.Run();
        Assert.Empty(p.Log);
        holdC.SetResult();
        p.Env.WaitAndRun();
        Assert.Equal(["c", "d"], p.Log);
    }

    [Fact]
    public void Load_and_error_fire_before_the_next_script_of_a_list_runs()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "a.js", "log('a')").Add(Root + "b.js", "log('b')").Add(Root + "bad.js", "", "text/javascript", 500);
        var hold = p.Env.Resolver.Hold(Root + "bad.js");
        foreach (string name in new[] { "bad", "a", "b" })
        {
            MutableNode script = p.Make(src: "/" + name + ".js");
            p.Scripts.SetForceAsync(script, false);
            p.Watch(script, name);
            p.Body.AppendChild(script);
        }

        p.Env.Run();
        hold.SetResult();
        p.Env.WaitAndRun();
        Assert.Equal(["bad:error", "a", "a:load", "b", "b:load"], p.Log);
    }

    [Fact]
    public void An_async_attribute_runs_a_script_as_soon_as_it_is_fetched_and_a_failed_fetch_fires_error()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "x.js", "log('x')").Add(Root + "y.js", "log('y')").Add(Root + "bad.js", "log('bad')", "text/javascript", 500);
        var holdX = p.Env.Resolver.Hold(Root + "x.js");
        MutableNode x = p.Make(src: "/x.js", attributes: "async");
        MutableNode y = p.Make(src: "/y.js", attributes: "async");
        MutableNode bad = p.Make(src: "/bad.js");
        MutableNode missing = p.Make(src: "/missing.js");
        MutableNode empty = p.Make(src: "");
        foreach ((MutableNode n, string name) in new[] { (x, "x"), (y, "y"), (bad, "bad"), (missing, "missing"), (empty, "empty") })
        {
            p.Watch(n, name);
            p.Body.AppendChild(n);
        }
        p.Env.Run();
        // Each element reports in the order its task was queued; only the async one that is still held has not run.
        Assert.Contains("empty:error", p.Log);
        Assert.Equal(["y", "y:load"], p.Log.FindAll(l => l.StartsWith('y')));
        Assert.Contains("bad:error", p.Log);
        Assert.Contains("missing:error", p.Log);
        Assert.Equal(5, p.Log.Count);
        holdX.SetResult();
        p.Env.WaitAndRun();
        Assert.Equal(["x", "x:load"], p.Log.GetRange(5, 2));
    }

    [Fact]
    public void A_script_that_throws_is_reported_and_still_loads()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "t.js", "throw new Error('from-src')");
        MutableNode s = p.Make(src: "/t.js");
        p.Watch(s, "t");
        p.Body.AppendChild(s);
        p.Env.Run();
        Assert.Equal(["t:load"], p.Log);
        Assert.Contains(p.Env.Console.Messages, m => m.Text.Contains("from-src", StringComparison.Ordinal));
    }

    [Fact]
    public void Text_appended_or_src_set_after_insertion_prepares_the_script_once()
    {
        var p = new Page();
        MutableNode s = p.Make();
        p.Body.AppendChild(s);
        p.Env.Run();
        Assert.Empty(p.Log);
        s.AppendChild(p.Doc.CreateTextNode("log('late-text')"));
        p.Env.Run();
        Assert.Equal(["late-text"], p.Log);
        s.AppendChild(p.Doc.CreateTextNode("log('again')"));
        p.Env.Run();
        Assert.Single(p.Log);

        p.Env.Resolver.Add(Root + "s.js", "log('late-src')");
        MutableNode t = p.Make();
        p.Body.AppendChild(t);
        t.SetAttribute("src", "/s.js");
        p.Env.Run();
        Assert.Equal(["late-text", "late-src"], p.Log);
    }

    [Fact]
    public void Integrity_metadata_is_checked_against_the_fetched_bytes()
    {
        var p = new Page();
        string code = "log('sri')";
        string good = "sha384-" + Convert.ToBase64String(SHA384.HashData(System.Text.Encoding.UTF8.GetBytes(code)));
        p.Env.Resolver.Add(Root + "sri.js", code);
        MutableNode ok = p.Make(src: "/sri.js");
        ok.SetAttribute("integrity", good + " sha256-nonsense");
        MutableNode bad = p.Make(src: "/sri.js");
        bad.SetAttribute("integrity", "sha256-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");
        p.Watch(ok, "ok");
        p.Watch(bad, "bad");
        p.Body.AppendChild(ok);
        p.Body.AppendChild(bad);
        p.Env.Run();
        Assert.Equal(["sri", "ok:load", "bad:error"], p.Log);
    }

    [Fact]
    public void Parser_inserted_scripts_follow_the_parser_blocking_and_deferred_rules()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "block.js", "log('blocking')").Add(Root + "defer1.js", "log('defer1')").Add(Root + "defer2.js", "log('defer2')")
            .Add(Root + "m.js", "log('module')");
        var holdDefer1 = p.Env.Resolver.Hold(Root + "defer1.js");
        var ready = new List<MutableNode>();
        p.Scripts.ParsingBlockingScriptReady += ready.Add;

        MutableNode inline = p.Make(text: "log('inline')");
        MutableNode block = p.Make(src: "/block.js");
        MutableNode d1 = p.Make(src: "/defer1.js", attributes: "defer");
        MutableNode d2 = p.Make(src: "/defer2.js", attributes: "defer");
        MutableNode mod = p.Make("module", src: "/m.js");
        MutableNode modInline = p.Make("module", text: "log('inline-module')");
        foreach (MutableNode s in new[] { inline, block, d1, d2, mod, modInline })
        {
            p.Scripts.MarkParserInserted(s);
            p.Body.AppendChild(s);
        }
        p.Env.Run();
        Assert.Empty(p.Log); // inserting does not prepare a parser-inserted script: the parser does, at its end tag.

        // The parser reaches each end tag in turn.
        p.Scripts.Prepare(inline);
        Assert.Equal(["inline"], p.Log);
        p.Scripts.Prepare(block);
        Assert.Equal(block, p.Scripts.PendingParsingBlockingScript);
        p.Env.Run();
        Assert.Equal([block], ready);
        p.Scripts.ExecutePendingParsingBlockingScript();
        Assert.Equal(["inline", "blocking"], p.Log);
        p.Scripts.Prepare(d1);
        p.Scripts.Prepare(d2);
        p.Scripts.Prepare(mod);
        p.Scripts.Prepare(modInline);
        p.Env.Run();
        Assert.Equal(2, p.Log.Count); // defer2 arrived but waits for the parser, and for defer1 before it.

        holdDefer1.SetResult();
        p.Env.WaitAndRun();
        Assert.Equal(2, p.Log.Count); // still waiting for the end of parsing
        p.Scripts.DocumentFinishedParsing();
        // The scripts' bodies arrive from the resolver on other threads; wait for them instead of assuming they have by now.
        p.Env.RunUntil(() => p.Log.Count >= 6);
        p.Env.Run();
        Assert.Equal(["inline", "blocking", "defer1", "defer2", "module", "inline-module"], p.Log);
    }

    [Fact]
    public void Module_scripts_import_through_an_import_map_script_and_report_errors()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "lib/dep.js", "export const v = 'dep';").Add(Root + "main.js", "import { v } from 'dep'; log('main', v);")
            .Add(Root + "broken.js", "import 'dep'; throw new Error('mod-throws');").Add(Root + "missing-dep.js", "import './nowhere.js';");
        p.Body.AppendChild(p.Make("importmap", text: """{ "imports": { "dep": "/lib/dep.js" } }"""));
        MutableNode main = p.Make("module", src: "/main.js");
        MutableNode broken = p.Make("module", src: "/broken.js");
        MutableNode missing = p.Make("module", src: "/missing-dep.js");
        MutableNode srcImportMap = p.Make("importmap", src: "/nope.json");
        p.Watch(main, "main");
        p.Watch(broken, "broken");
        p.Watch(missing, "missing");
        p.Watch(srcImportMap, "map");
        foreach (MutableNode n in new[] { main, broken, missing, srcImportMap })
        {
            p.Body.AppendChild(n);
        }
        p.Env.Run();
        p.Env.Run();
        Assert.Contains("main dep", p.Log);
        Assert.Contains("main:load", p.Log);
        Assert.Contains("missing:error", p.Log);
        Assert.Contains("map:error", p.Log);
        Assert.DoesNotContain("broken:load", p.Log);
        Assert.DoesNotContain("broken:error", p.Log);
        Assert.Contains(p.Env.Console.Messages, m => m.Text.Contains("mod-throws", StringComparison.Ordinal));
    }

    [Fact]
    public void Non_async_module_scripts_added_by_the_dom_run_in_insertion_order_even_when_a_later_one_is_ready_first()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "m1.js", "log('m1')").Add(Root + "m2.js", "log('m2')");
        var hold1 = p.Env.Resolver.Hold(Root + "m1.js");
        MutableNode m1 = p.Make("module", src: "/m1.js");
        MutableNode m2 = p.Make("module", src: "/m2.js");
        p.Scripts.SetForceAsync(m1, false);
        p.Scripts.SetForceAsync(m2, false);
        p.Body.AppendChild(m1);
        p.Body.AppendChild(m2);
        p.Env.Run();
        Assert.Empty(p.Log);
        hold1.SetResult();
        p.Env.WaitAndRun();
        p.Env.Run();
        Assert.Equal(["m1", "m2"], p.Log);
    }

    [Fact]
    public void Modules_with_top_level_await_do_not_block_the_next_script_in_the_list()
    {
        var p = new Page();
        p.Env.Resolver.Add(Root + "tla.js", "log('tla-start'); await new Promise(r => setTimeout(r, 50)); log('tla-end');").Add(Root + "next.js", "log('next')");
        MutableNode a = p.Make("module", src: "/tla.js");
        MutableNode b = p.Make("module", src: "/next.js");
        p.Scripts.SetForceAsync(a, false);
        p.Scripts.SetForceAsync(b, false);
        p.Body.AppendChild(a);
        p.Body.AppendChild(b);
        p.Env.Run();
        p.Env.Run();
        Assert.Equal(["tla-start", "next"], p.Log);
        p.Env.Tick(50);
        Assert.Equal(["tla-start", "next", "tla-end"], p.Log);
    }
}
