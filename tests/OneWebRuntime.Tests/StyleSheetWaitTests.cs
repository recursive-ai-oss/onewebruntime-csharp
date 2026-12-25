using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// HTML §4.2.7 "interactions of styling and scripting" and "the end": what scripts and the load event wait for while a sheet is on its way.
public sealed class StyleSheetWaitTests
{
    private const string Sheet = "https://app.test/a.css";

    // L writes down whether the sheet applies when script looks.
    private const string Head = "<!doctype html><script>function L(t) { console.log(t + ':' + (getComputedStyle(document.documentElement).getPropertyValue('--a') || '-')) }"
        + "document.addEventListener('DOMContentLoaded', () => L('dcl')); addEventListener('load', () => L('load'))</script>";

    private const string Link = "<link rel=stylesheet href=a.css>";

    private const string Inline = "<script>L('inline')</script>";

    private const string Defer = "<script defer src=defer.js></script>";

    private sealed class Run
    {
        private readonly NavigationTests.Rig _rig = new NavigationTests.Rig().Start();
        private TaskCompletionSource? _sheet;
        private Task<NavigationResult>? _navigation;

        public NavigationTests.Rig Rig => _rig;

        public static Run Page(string mode, string body)
        {
            var run = new Run();
            string page = Head + body;
            string outer = mode switch
            {
                "top" => page,
                "frame" => "<!doctype html><body><iframe src=child.html></iframe>",
                "inserted" => "<!doctype html><body><script>const f = document.createElement('iframe'); document.body.append(f); f.src = 'child.html'</script>",
                "srcdoc" => "<!doctype html><body><iframe srcdoc=\"" + WebUtility.HtmlEncode(page) + "\"></iframe>",
                _ => "<!doctype html><body><iframe></iframe><script>const d = document.querySelector('iframe').contentDocument; d.open(); d.write("
                    + System.Text.Json.JsonEncodedText.Encode(page).Value.Insert(0, "\"") + "\"); d.close()</script>",
            };
            run._rig.Page("/index.html", outer).Page("/child.html", page);
            run._rig.Resolver
                .Add(Sheet, "html { --a: a }", "text/css")
                .Add("https://app.test/outer.css", "@import 'a.css';", "text/css")
                .Add("https://app.test/defer.js", "L('defer')")
                .Add("https://app.test/module.js", "L('module')")
                .Add("https://app.test/ext.js", "L('ext')")
                .Add("https://app.test/async.js", "L('async')");
            return run;
        }

        // Starts the page with the sheet held back, and goes as far as it gets without it.
        public Run Start()
        {
            _sheet = _rig.Resolver.Hold(Sheet);
            _navigation = _rig.Navigable.NavigateAsync(new Uri("https://app.test/index.html"));
            Pump(() => false, 200);
            return this;
        }

        public string[] Log => _rig.Log;

        public string[] Arrive()
        {
            _sheet!.SetResult();
            Pump(() => _navigation!.IsCompleted && Log.Any(l => l.StartsWith("load:", StringComparison.Ordinal)), 10_000);
            Pump(() => false, 50);
            return Log;
        }

        // Takes what has arrived as far as it goes.
        public string[] Settle()
        {
            Pump(() => false, 200);
            return Log;
        }

        private void Pump(Func<bool> until, int milliseconds)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            // At least so many turns: on a busy machine the first alone can outlast the wait, with the clock 1 ms on.
            int turns = 0;
            do
            {
                _rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
                _rig.Sync.RunUntilEmpty();
                Thread.Sleep(1);
            }
            while (!until() && (++turns < 100 || watch.ElapsedMilliseconds < milliseconds));
        }
    }

    [Theory]
    [InlineData("top")]
    [InlineData("frame")]
    [InlineData("inserted")]
    [InlineData("srcdoc")]
    [InlineData("written")]
    public void Scripts_and_load_wait_for_a_parsed_sheet(string mode)
    {
        Run run = Run.Page(mode, Defer + "<script type=module src=module.js></script>" + Link + Inline).Start();
        Assert.Empty(run.Log);
        Assert.Equal(["inline:a", "defer:a", "module:a", "dcl:a", "load:a"], run.Arrive());
    }

    [Theory]
    [InlineData("top")]
    [InlineData("frame")]
    public void A_deferred_script_before_the_link_waits_alone(string mode)
    {
        Run run = Run.Page(mode, Defer + Link).Start();
        Assert.Empty(run.Log);
        Assert.Equal(["defer:a", "dcl:a", "load:a"], run.Arrive());
    }

    [Theory]
    [InlineData("top")]
    [InlineData("frame")]
    public void Without_a_script_to_hold_only_load_waits(string mode)
    {
        Run run = Run.Page(mode, "<script async src=async.js></script>" + Link).Start();
        Assert.Equal(["async:-", "dcl:-"], run.Log.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("load:a", run.Arrive()[^1]);
    }

    [Theory]
    [InlineData("<link rel=stylesheet media=print href=a.css>", "load:-")]
    [InlineData("<link rel=stylesheet media='(min-width: 100000px)' href=a.css>", "load:-")]
    [InlineData("<script>const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = 'a.css'; document.head.append(l)</script>", "load:a")]
    [InlineData("<script>const s = document.createElement('style'); s.textContent = '@import \"a.css\";'; document.head.append(s)</script>", "load:a")]
    public void A_sheet_that_does_not_block_scripts_delays_load(string link, string load)
    {
        Run run = Run.Page("frame", link + Defer + Inline).Start();
        Assert.Equal(["inline:-", "defer:-", "dcl:-"], run.Log);
        Assert.Equal(load, run.Arrive()[^1]);
    }

    [Theory]
    [InlineData("<style>@import 'a.css';</style>")]
    [InlineData("<link rel=stylesheet href=outer.css>")]
    [InlineData("<svg><style>@import 'a.css';</style></svg>")]
    public void Imports_block_as_their_sheet_does(string sheet)
    {
        Run run = Run.Page("frame", sheet + Defer + Inline).Start();
        Assert.Empty(run.Log);
        Assert.Equal(["inline:a", "defer:a", "dcl:a", "load:a"], run.Arrive());
    }

    [Fact]
    public void A_disabled_link_is_fetched_when_it_is_enabled()
    {
        Run run = Run.Page("top", "<link rel=stylesheet disabled href=a.css>" + Inline).Start();
        Assert.Equal(["inline:-", "dcl:-", "load:-"], run.Log);
        Assert.DoesNotContain(Sheet, run.Rig.Resolver.Requests);
        run.Arrive();
        run.Rig.Script("document.querySelector('link').disabled = false");
        run.Rig.Settle();
        run.Rig.Script("L('enabled')");
        Assert.Equal("enabled:a", run.Log[^1]);
    }

    [Fact]
    public void A_sheet_that_fails_lets_scripts_and_load_go_on()
    {
        Run run = Run.Page("frame", "<link rel=stylesheet href=a.css onerror=\"L('error')\">" + Defer + Inline);
        run.Rig.Resolver.Add(Sheet, "no", "text/css", 404);
        run.Start();
        Assert.Empty(run.Log);
        Assert.Equal(["error:-", "inline:-", "defer:-", "dcl:-", "load:-"], run.Arrive());
    }

    [Theory]
    [InlineData("<link rel=stylesheet media=print href=a.css><script>document.querySelector('link').media = 'all'</script>")]
    [InlineData("<link rel=stylesheet href=b.css><script>document.querySelector('link').href = 'a.css'</script>")]
    public void A_link_that_script_changed_does_not_hold_scripts(string link)
    {
        Run run = Run.Page("frame", link + Inline);
        run.Rig.Resolver.Add("https://app.test/b.css", "", "text/css");
        run.Start();
        Assert.Equal(["inline:-", "dcl:-"], run.Log);
        Assert.Equal("load:a", run.Arrive()[^1]);
    }

    [Fact]
    public void A_script_written_by_a_script_does_not_wait()
    {
        const string Written = "<script>document.write('<link rel=stylesheet href=a.css><script>L(\"written\")<\\/script>'); L('after')</script>";
        Run run = Run.Page("frame", Written + Inline).Start();
        Assert.Equal(["written:-", "after:-"], run.Log);
        Assert.Equal(["written:-", "after:-", "inline:a", "dcl:a", "load:a"], run.Arrive());
    }

    [Theory]
    [InlineData("<style>@import 'a.css';</style>")]
    [InlineData("<link rel=stylesheet href=outer.css>")]
    public void Imports_apply_in_a_srcdoc_frame(string sheet)
    {
        Run run = Run.Page("srcdoc", sheet + Inline).Start();
        Assert.Equal(["inline:a", "dcl:a", "load:a"], run.Arrive());
    }

    [Fact]
    public void A_link_that_script_removes_blocks_no_longer()
    {
        Run run = Run.Page("frame", "<script>setTimeout(() => document.querySelector('link').remove())</script><link rel=stylesheet href=a.css>" + Inline).Start();
        Assert.Equal(["inline:-", "dcl:-", "load:-"], run.Log);
    }

    [Theory]
    [InlineData("top")]
    [InlineData("frame")]
    public void A_page_can_be_left_while_a_sheet_never_arrives(string mode)
    {
        Run run = Run.Page(mode, Defer + Link + Inline).Start();
        run.Rig.Page("/next.html", "<script>console.log('next')</script>");
        run.Rig.Go("/next.html");
        run.Rig.Settle();
        Assert.Equal(["next"], run.Log);
    }

    [Fact]
    public void A_sheet_that_script_adds_does_not_hold_deferred_scripts_through_a_parsed_link()
    {
        const string Added = "<script>const s = document.createElement('style'); s.textContent = '@import \"never.css\";'; document.head.append(s)</script>";
        Run run = Run.Page("frame", Added + Link + Defer);
        run.Rig.Resolver.Add("https://app.test/never.css", "", "text/css").Hold("https://app.test/never.css");
        run.Start();
        Assert.Empty(run.Log);
        // load still waits for the import that never comes.
        Assert.Equal(["defer:a", "dcl:a"], run.Arrive());
    }

    [Theory]
    [InlineData("l.disabled = true")]
    [InlineData("l.href = ''")]
    [InlineData("l.rel = 'x'")]
    [InlineData("l.type = 'text/plain'")]
    public void A_link_given_up_while_its_sheet_never_arrives_holds_nothing(string change)
    {
        string script = "<script>setTimeout(() => { const l = document.querySelector('link'); " + change + " })</script>";
        Run run = Run.Page("frame", script + Link + Defer + Inline).Start();
        Assert.Equal(["inline:-", "defer:-", "dcl:-", "load:-"], run.Log);
    }

    [Fact]
    public void A_link_given_other_media_holds_no_script_and_still_delays_load()
    {
        const string Script = "<script>setTimeout(() => document.querySelector('link').media = 'print')</script>";
        Run run = Run.Page("frame", Script + Link + Defer + Inline).Start();
        Assert.Equal(["inline:-", "defer:-", "dcl:-"], run.Log);
    }

    [Theory]
    [InlineData("l.disabled = true")]
    [InlineData("l.rel = 'x'")]
    public void The_answer_of_a_request_given_up_fires_nothing(string change)
    {
        string script = "<script>setTimeout(() => { const l = document.querySelector('link'); " + change + " })</script>";
        Run run = Run.Page("frame", script + "<link rel=stylesheet href=a.css onload=\"L('sheet')\">").Start();
        run.Arrive();
        Assert.Equal(["dcl:-", "load:-"], run.Log);
    }

    [Fact]
    public void A_link_disabled_and_enabled_again_loads_once()
    {
        const string Script = "<script>setTimeout(() => { const l = document.querySelector('link'); l.disabled = true; setTimeout(() => l.disabled = false) })</script>";
        Run run = Run.Page("frame", Script + "<link rel=stylesheet href=a.css onload=\"L('sheet')\">").Start();
        // With the link disabled nothing holds load; enabling asks again, and both requests are answered together.
        Assert.Equal(["dcl:-", "load:-"], run.Log);
        Assert.Equal(["dcl:-", "load:-", "sheet:a"], run.Arrive());
    }

    // The end of the first parser is still waiting, for the host, when document.open starts another, which waits for a sheet.
    [Fact]
    public void A_document_opened_again_while_it_completes_still_gets_load()
    {
        Run run = Run.Page("top", Defer);
        TaskCompletionSource script = run.Rig.Resolver.Hold("https://app.test/defer.js");
        run.Start();
        IDisposable delay = run.Rig.Active.DelayLoadEvent();
        script.SetResult();
        run.Settle();
        run.Rig.Active.RunClassicScript(
            "document.open(); document.write('<script>addEventListener(\"load\", () => console.log(\"again\"))<\\/script><link rel=stylesheet href=a.css>'); document.close()", "open.js");
        run.Settle();
        delay.Dispose();
        run.Settle();
        Assert.Equal("again", run.Arrive()[^1]);
    }

    [Fact]
    public void A_link_moved_while_loading_then_disabled_and_enabled_loads_once()
    {
        const string Script = "<script>setTimeout(() => document.documentElement.append(document.querySelector('link')))</script>";
        // The script is before the link: one after it would wait for the sheet.
        Run run = Run.Page("frame", Script + "<link rel=stylesheet href=a.css onload=\"L('sheet')\">").Start();
        run.Arrive();
        ScriptingContext frame = run.Rig.Active;
        frame.RunClassicScript("const l = frames[0].document.querySelector('link'); l.disabled = true; setTimeout(() => l.disabled = false)", "toggle.js");
        run.Settle();
        Assert.Single(run.Log, line => line.StartsWith("sheet:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_viewport_that_stops_matching_a_pending_sheet_releases_scripts()
    {
        Run run = Run.Page("top", "<link rel=stylesheet media='(min-width: 500px)' href=a.css>" + Defer + Inline).Start();
        Assert.Empty(run.Log);
        var media = run.Rig.Active.Realm.Host.Media;
        media.Features = media.Features with { Width = 100 };
        Assert.Equal(["inline:-", "defer:-", "dcl:-"], run.Settle());
    }
}
