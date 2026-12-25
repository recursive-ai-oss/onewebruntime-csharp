using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Parsing;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// A long script whose parse is under way is not ready: the loop goes on, and the script runs in its turn once the parse is done.
public sealed class ParseWaitTests
{
    private const string Root = "https://app.test/";

    // Long enough that the loop waits for the parse rather than making it.
    private static string Long(string script) => "/*" + new string('x', 40_000) + "*/\n" + script;

    // Parses of addresses with "big" in them stand until the gate opens (or so long that only a hang is left).
    private sealed class Held : IDisposable
    {
        private readonly ManualResetEventSlim _gate = new();
        private int _started;

        public Held(bool prepare = true)
        {
            var cache = new PreparedScriptCache
            {
                BeforeParse = name =>
                {
                    if (name.Contains("big", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref _started);
                        _gate.Wait(TimeSpan.FromSeconds(10));
                    }
                },
            };
            Env = Parsed(cache, prepare);
        }

        public Env Env { get; }

        public List<string> Log => Env.Log;

        public int Started => Volatile.Read(ref _started);

        public Held File(string name, string body)
        {
            Env.Resolver.Add(Root + name, body);
            return this;
        }

        public void Load(string body)
        {
            Env.Page.Parser!.Feed("<!doctype html><script>"
                + "document.addEventListener('DOMContentLoaded', () => log('DOMContentLoaded'));"
                + "addEventListener('load', () => log('load'))</script>" + body);
            Env.Page.Parser!.End();
        }

        public void Open() => _gate.Set();

        public void Settle() => Until(Env, () => Env.Page.Loop.ExternalOperations == 0 && Env.Page.Loop.PendingTasks == 0);

        public void Dispose() => _gate.Set();
    }

    private static Env Parsed(PreparedScriptCache cache, bool prepare = true)
    {
        var parser = new IncrementalParser(new IncrementalParserOptions { ScriptingEnabled = true });
        var env = new Env(parser.Document, scripts: cache, prepareScripts: prepare);
        env.Page.Parser!.Attach(parser);
        return env;
    }

    // As Env.RunUntil, with the clock going on so that timers come due.
    private static void Until(Env env, Func<bool> condition) => env.RunUntil(() =>
    {
        env.Clock.Advance(TimeSpan.FromMilliseconds(1));
        return condition();
    });

    private const string Timer = "<script>setTimeout(() => log('timer'), 1)</script>";

    private const string Inserted = "<script>for (const src of ['big.js', 'small.js']) {"
        + " const s = document.createElement('script'); s.src = src; s.async = false; document.head.appendChild(s); }</script>";

    [Theory]
    [InlineData("<script src=big.js></script>", "timer|big|after|DOMContentLoaded|load")]
    // An async script that arrives while the parser or the deferred scripts stand for a parse runs after what they wait for.
    [InlineData("<script async src=small.js></script><script src=big.js></script>", "timer|big|after|DOMContentLoaded|small|load")]
    [InlineData("<script async src=small.js></script><script defer src=big.js></script>", "after|timer|big|DOMContentLoaded|small|load")]
    [InlineData("<script defer src=big.js></script><script defer src=small.js></script>", "after|timer|big|small|DOMContentLoaded|load")]
    [InlineData("<script type=module src=big.js></script><script defer src=small.js></script>", "after|timer|big|small|DOMContentLoaded|load")]
    [InlineData("<script async src=big.js></script>", "after|DOMContentLoaded|timer|big|load")]
    [InlineData("<script async type=module src=big.js></script>", "after|DOMContentLoaded|timer|big|load")]
    [InlineData(Inserted, "after|DOMContentLoaded|timer|big|small|load")]
    public void A_timer_runs_while_a_script_is_parsed_and_the_order_stays(string scripts, string expected)
    {
        using Held p = new Held().File("big.js", Long("log('big')")).File("small.js", "log('small')");
        p.Load(Timer + scripts + "<script>log('after')</script>");
        Until(p.Env, () => p.Log.Contains("timer"));
        Assert.DoesNotContain("big", p.Log);
        Assert.DoesNotContain("small", p.Log);
        Assert.DoesNotContain("load", p.Log);
        // The parse counts as work in flight, and as a long one for a host on virtual time.
        Assert.True(p.Env.Page.Loop.ExternalOperations > 0);
        Assert.True(p.Env.Page.Loop.WorkerOperations > 0);
        p.Open();
        Until(p.Env, () => p.Log.Contains("load"));
        Assert.Equal(expected.Split('|'), p.Log);
        p.Settle();
        Assert.Equal(0, p.Env.Page.Loop.WorkerOperations);
    }

    [Fact]
    public void A_parse_that_throws_leaves_the_script_to_run_from_its_text()
    {
        var cache = new PreparedScriptCache { BeforeParse = _ => throw new InvalidOperationException("no") };
        Env env = Parsed(cache);
        env.Resolver.Add(Root + "big.js", Long("log('big')"));
        env.Page.Parser!.Feed("<!doctype html><script src=big.js></script><script>log('after')</script>");
        env.Page.Parser!.End();
        Until(env, () => env.Log.Count == 2);
        Assert.Equal(["big", "after"], env.Log);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Without_prepared_scripts_nothing_waits()
    {
        using Held p = new Held(prepare: false).File("big.js", Long("log('big')"));
        p.Load("<script src=big.js></script>");
        Until(p.Env, () => p.Log.Contains("load"));
        Assert.Equal(["big", "DOMContentLoaded", "load"], p.Log);
        Assert.Equal(0, p.Started);
    }

    [Fact]
    public void With_every_parsing_thread_busy_short_scripts_run_and_long_ones_follow()
    {
        using Held p = new Held().File("small.js", "log('small')");
        string[] names = [.. Enumerable.Range(0, 9).Select(i => "big" + i)];
        foreach (string name in names)
        {
            p.File(name + ".js", Long("log('" + name + "')"));
        }

        p.Load(string.Concat(names.Select(n => "<script async src=" + n + ".js></script>")) + "<script src=small.js></script>");
        Until(p.Env, () => p.Log.Contains("small"));
        p.Open();
        Until(p.Env, () => p.Log.Contains("load"));
        Assert.Equal(new[] { "DOMContentLoaded", "load", "small" }.Concat(names).Order(StringComparer.Ordinal), p.Log.Order(StringComparer.Ordinal));
        Assert.Equal("load", p.Log[^1]);
    }

    [Theory]
    [InlineData("<script async src=big.js></script>")]
    [InlineData("<script src=big.js></script>")]
    [InlineData("<script type=module src=big.js></script>")]
    public void A_document_that_goes_away_during_the_parse_never_runs_the_script(string script)
    {
        using Held p = new Held().File("big.js", Long("log('big')"));
        p.Load(script);
        Until(p.Env, () => p.Started == 1);
        p.Env.Page.Loop.Discard();
        p.Open();
        p.Settle();
        Assert.DoesNotContain("big", p.Log);
    }

    [Theory]
    [InlineData("<script async src=big.js></script>")]
    [InlineData("<script src=big.js></script>")]
    [InlineData("<script type=module src=big.js></script>")]
    public void A_kept_document_runs_the_script_only_once_it_is_shown_again(string script)
    {
        using Held p = new Held().File("big.js", Long("log('big')"));
        p.Load(script);
        Until(p.Env, () => p.Started == 1);
        p.Env.Page.Loop.Hold();
        p.Open();
        Until(p.Env, () => p.Env.Page.Loop.ExternalOperations == 0);
        Assert.DoesNotContain("big", p.Log);
        p.Env.Page.Loop.Release();
        Until(p.Env, () => p.Log.Contains("load"));
        Assert.Contains("big", p.Log);
    }

    // Keeps every parsing thread on a held parse, so that only a parse that goes ahead of the others can be made.
    private static Held Busy()
    {
        var p = new Held();
        string[] names = [.. Enumerable.Range(0, 9).Select(i => "big" + i + ".js")];
        foreach (string name in names)
        {
            p.File(name, Long("log('held')"));
        }

        p.Env.Page.Parser!.Feed("<!doctype html>" + string.Concat(names.Select(n => "<script async src=" + n + "></script>")));
        Until(p.Env, () => p.Started > 0);
        return p;
    }

    private static object? Export(Env env, string module) => new ScriptProxyHost(env.Page).GetExport(Root + module, "answer");

    // Without a module the call gives up once no task and no parse is left; a wait that never ends would hang here.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_synchronous_call_waits_for_the_parse_of_a_module_the_page_has_not(bool dependency, bool busy)
    {
        using Held p = busy ? Busy() : new Held();
        if (dependency)
        {
            p.File("lib.js", "export { answer } from './dep.js';").File("dep.js", Long("export const answer = 42;"));
        }
        else
        {
            p.File("lib.js", Long("export const answer = 42;"));
        }

        Assert.Equal("42", Export(p.Env, "lib.js")?.ToString());
        Assert.DoesNotContain("held", p.Log);
    }

    [Fact]
    public void A_synchronous_call_reports_a_long_module_that_does_not_parse()
    {
        using var p = new Held();
        p.File("lib.js", Long("export const = ;"));
        var error = Assert.Throws<InvalidOperationException>(() => Export(p.Env, "lib.js"));
        Assert.Contains("failed to load", error.Message, StringComparison.Ordinal);
        Assert.Contains("SyntaxError", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_synchronous_call_gives_up_on_a_dependency_that_never_arrives()
    {
        using var p = new Held();
        p.File("lib.js", Long("import './never.js'; export const answer = 42;"));
        _ = p.Env.Resolver.Hold(Root + "never.js");
        var error = Assert.Throws<InvalidOperationException>(() => Export(p.Env, "lib.js"));
        Assert.Contains("is not loaded yet", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_closed_during_the_parse_ends_a_synchronous_call()
    {
        using var p = new Held();
        p.File("big.js", Long("export const answer = 42;"));
        Task close = Task.Factory.StartNew(
            () =>
            {
                SpinWait.SpinUntil(() => p.Started == 1, TimeSpan.FromSeconds(10));
                p.Env.Page.TerminateScript();
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        var error = Assert.Throws<InvalidOperationException>(() => Export(p.Env, "big.js"));
        Assert.Contains("is not loaded yet", error.Message, StringComparison.Ordinal);
        await close;
    }

    [Fact]
    public void A_script_that_blocks_the_parser_does_not_wait_for_other_parses()
    {
        using Held p = Busy();
        p.File("mine.js", Long("log('mine')"));
        p.Env.Page.Parser!.Feed("<script src=mine.js></script><script>log('after')</script>");
        Until(p.Env, () => p.Log.Contains("after"));
        Assert.Equal(["mine", "after"], p.Log);
    }
}
