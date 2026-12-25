using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// Scripts parsed ahead and kept: what runs, when, and what is refused must be as without.
public sealed class PreparedScriptTests
{
    private const string Root = "https://app.test/";
    private const string Other = "https://other.test/";

    private sealed class Page
    {
        public Page(PreparedScriptCache cache)
        {
            Doc = MutableDocument.Parse("<!doctype html><html><head></head><body></body></html>");
            Env = new Env(Doc, scripts: cache);
        }

        public MutableDocument Doc { get; }

        public Env Env { get; }

        public List<string> Log => Env.Log;

        public Page File(string url, string body, string type = "text/javascript")
        {
            Env.Resolver.Add(url, body, type);
            return this;
        }

        public void Append(string name, string tag, params (string Name, string Value)[] attributes)
        {
            MutableNode element = Doc.CreateElement(tag);
            if (tag == "script")
            {
                // Scripts the DOM makes run in the order inserted only with async off.
                Env.Page.Scripts!.SetForceAsync(element, false);
            }
            foreach ((string attribute, string value) in attributes)
            {
                element.SetAttribute(attribute, value);
            }
            element.AddEventListener("load", _ => Log.Add(name + ":load"));
            element.AddEventListener("error", _ => Log.Add(name + ":error"));
            Doc.DocumentElement.LastChild.AppendChild(element);
        }

        public void Wait(int lines) => Env.RunUntil(() => Log.Count >= lines);
    }

    // Long enough to still be parsing when what follows it has arrived.
    private static string Long(string last) =>
        string.Concat(Enumerable.Range(0, 3000).Select(i => "function f" + i + "(a, b) { return a + b * " + i + "; }\n")) + last;

    [Fact]
    public void Scripts_run_in_the_order_inserted_whatever_is_parsed_first()
    {
        var cache = new PreparedScriptCache();
        cache.Prepare(Root + "c.js", "log('c')");
        Page p = new Page(cache).File(Root + "a.js", Long("log('a')")).File(Root + "b.js", "log('b')").File(Root + "c.js", "log('c')");
        p.Append("a", "script", ("src", "a.js"));
        p.Append("b", "script", ("src", "b.js"));
        p.Append("c", "script", ("src", "c.js"));
        p.Wait(6);
        Assert.Equal(["a", "a:load", "b", "b:load", "c", "c:load"], p.Log);
        Assert.Equal(3, cache.Count);
    }

    [Fact]
    public void A_second_document_runs_the_parse_the_first_one_made()
    {
        var cache = new PreparedScriptCache();
        const string Text = "window.n = (window.n || 0) + 1; log(n, document.currentScript.src)";
        var first = new List<object?>();
        for (int document = 0; document < 2; document++)
        {
            Page p = new Page(cache).File(Root + "s.js", Text);
            p.Append("s", "script", ("src", "s.js"));
            p.Wait(2);
            Assert.Equal(["1 " + Root + "s.js", "s:load"], p.Log);
            first.Add(cache.Load(Root + "s.js", Text, isModule: false).Value);
        }
        Assert.NotNull(first[0]);
        Assert.Same(first[0], first[1]);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void The_same_text_under_two_addresses_keeps_each_name()
    {
        var cache = new PreparedScriptCache();
        const string Text = "log(new Error().stack.split('\\n')[1].trim())";
        Page p = new Page(cache).File(Root + "a.js", Text).File(Root + "b.js", Text);
        p.Append("a", "script", ("src", "a.js"));
        p.Append("b", "script", ("src", "b.js"));
        p.Wait(4);
        Assert.Contains(Root + "a.js:1:", p.Log[0], StringComparison.Ordinal);
        Assert.Contains(Root + "b.js:1:", p.Log[2], StringComparison.Ordinal);
        Assert.Equal(2, cache.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_syntax_error_is_reported_as_without_the_cache(bool module)
    {
        var cache = new PreparedScriptCache();
        string Run(PreparedScriptCache with)
        {
            Page p = new Page(with).File(Root + "s.js", "log('ran');\nlet = ;");
            p.Env.Script("addEventListener('error', e => log(e.message, e.filename, e.lineno, e.colno))");
            p.Append("s", "script", ("src", "s.js"), ("type", module ? "module" : "text/javascript"));
            p.Wait(module ? 1 : 2);
            p.Env.Run();
            return string.Join('|', p.Log);
        }
        string plain = Run(new PreparedScriptCache(0));
        Assert.Contains("SyntaxError", plain, StringComparison.Ordinal);
        Assert.Equal(plain, Run(cache));
        Assert.Equal(plain, Run(cache));
    }

    public static TheoryData<string, bool> Refusals()
    {
        var data = new TheoryData<string, bool>();
        foreach (string check in new[] { "integrity", "cors", "nosniff", "type", "csp" })
        {
            data.Add(check, false);
            data.Add(check, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_refused_script_does_not_run_though_its_parse_is_there(string check, bool module)
    {
        const string Text = "log('ran')";
        var cache = new PreparedScriptCache();
        string url = (check == "cors" ? Other : Root) + "s.js";
        cache.Prepare(url, Text, module);
        Assert.NotNull(cache.Load(url, Text, module).Value);

        Page p = new Page(cache).File(url, Text, check == "type" ? "image/png" : check == "nosniff" ? "text/plain" : "text/javascript");
        if (check == "nosniff")
        {
            p.Env.Resolver.NoSniff.Add(url);
        }
        if (check == "csp")
        {
            MutableNode meta = p.Doc.CreateElement("meta");
            meta.SetAttribute("http-equiv", "Content-Security-Policy");
            meta.SetAttribute("content", "script-src 'none'");
            p.Doc.DocumentElement.FirstChild.AppendChild(meta);
        }
        var attributes = new List<(string, string)> { ("src", url), ("type", module ? "module" : "text/javascript") };
        if (check == "integrity")
        {
            attributes.Add(("integrity", "sha256-" + Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("something else")))));
        }
        if (check == "cors")
        {
            attributes.Add(("crossorigin", "anonymous"));
        }
        p.Append("s", "script", [.. attributes]);
        p.Wait(1);
        p.Env.Run();
        Assert.Equal(["s:error"], p.Log);
    }

    [Fact]
    public void A_module_and_its_imports_are_parsed_once_for_two_documents()
    {
        var cache = new PreparedScriptCache();
        for (int document = 0; document < 2; document++)
        {
            Page p = new Page(cache)
                .File(Root + "main.js", "import { b } from './b.js'; log('main', b, import.meta.url)")
                .File(Root + "b.js", "log('b'); export const b = 2");
            p.Append("m", "script", ("src", "main.js"), ("type", "module"));
            p.Wait(3);
            Assert.Equal(["b", "main 2 " + Root + "main.js", "m:load"], p.Log);
            Assert.Equal(2, cache.Count);
        }
    }

    [Theory]
    [InlineData("preload", false)]
    [InlineData("modulepreload", true)]
    public void A_preloaded_script_is_parsed_before_an_element_runs_it(string rel, bool module)
    {
        var cache = new PreparedScriptCache();
        Page p = new Page(cache).File(Root + "s.js", "log('ran')");
        p.Append("l", "link", ("rel", rel), ("as", "script"), ("href", "s.js"));
        p.Wait(1);
        Assert.Equal(["l:load"], p.Log);
        Assert.Equal(1, cache.Count);
        p.Append("s", "script", ("src", "s.js"), ("type", module ? "module" : "text/javascript"));
        p.Wait(3);
        Assert.Equal(["l:load", "ran", "s:load"], p.Log);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void The_least_recently_used_parses_are_dropped_beyond_the_limit()
    {
        string text = "var x = 1;" + new string(' ', 990);
        var cache = new PreparedScriptCache(20_000);
        cache.Prepare("a", text);
        cache.Prepare("b", text);
        var a = cache.Load("a", text, isModule: false);
        cache.Prepare("c", text);
        Assert.Equal(2, cache.Count);
        Assert.True(cache.Bytes <= cache.MaxBytes);
        Assert.Same(a, cache.Load("a", text, isModule: false));

        // One too large for the cache is parsed all the same, and displaces nothing.
        Assert.NotNull(cache.Load("d", text + text + text, isModule: false).Value);
        Assert.Equal(2, cache.Count);

        cache.Trim();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
        Assert.NotNull(a.Value);
    }

    [Fact]
    public void A_script_with_a_blob_URL_is_parsed_and_not_kept()
    {
        var cache = new PreparedScriptCache();
        Assert.NotNull(cache.Load("blob:https://app.test/1", "1", isModule: false).Value);
        Assert.NotNull(cache.Load("blob:https://app.test/2", "1", isModule: true).Value);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
    }
}
