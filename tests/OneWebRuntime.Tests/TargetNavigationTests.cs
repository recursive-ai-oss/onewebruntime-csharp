using System;
using System.Collections.Generic;
using System.Linq;

using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Form submission the engine performs, link and form targets, and the windows they open and close.</summary>
public sealed class TargetNavigationTests
{
    private sealed class Rig : IWindowHost
    {
        private readonly ManualSynchronizationContext _sync = new();

        public TestResolver Resolver { get; } = new();

        public bool AllowsPopups { get; set; }

        public List<(WindowOpenRequest Request, Navigable Window)> Opened { get; } = [];

        public List<Navigable> Closed { get; } = [];

        public WebHost Host { get; }

        public Navigable Main { get; }

        public Rig(IFormSubmissionHandler? forms = null)
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Host = forms is null
                ? new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _sync, Resolver = Resolver, Windows = this }
                : new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _sync, Resolver = Resolver, Windows = this, FormSubmission = forms };
            Main = Navigable.Create(Host);
        }

        public Navigable? Open(WindowOpenRequest request)
        {
            var window = Navigable.Create(Host);
            window.Closed += Closed.Add;
            Opened.Add((request, window));
            return window;
        }

        public Rig Page(string url, string html)
        {
            Resolver.Add(url.Contains(':', StringComparison.Ordinal) ? url : "https://app.test" + url, html, "text/html");
            return this;
        }

        public Rig Start(string html)
        {
            Page("/", html);
            Task<NavigationResult> done = Main.NavigateAsync(new Uri("https://app.test/"));
            Settle();
            Assert.Equal(NavigationOutcome.Completed, done.Result.Outcome);
            return this;
        }

        public void Settle()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int quiet = 0;
            while (quiet < 3 && clock.Elapsed < TimeSpan.FromSeconds(10))
            {
                _sync.RunUntilEmpty();
                bool busy = new[] { Main }.Concat(Opened.Select(o => o.Window)).Any(n => n.IsNavigating);
                quiet = busy ? 0 : quiet + 1;
                System.Threading.Thread.Sleep(1);
            }
        }

        public void Script(string source, Navigable? window = null)
        {
            ScriptingContext c = (window ?? Main).ActiveContext;
            c.Loop.QueueTask(TaskSource.Miscellaneous, () => c.RunClassicScript(source, "test.js"));
            Settle();
        }

        public string Eval(string source, Navigable? window = null)
        {
            ScriptingContext c = (window ?? Main).ActiveContext;
            return c.Engine.ToDisplayString(c.Engine.Evaluate(source));
        }

        // As after a click or a key press.
        public void Activate() => Main.ActiveContext.Dom!.Activation.Activate();

        public ResourceRequest Last => Resolver.Sent[^1];

        public string Body => System.Text.Encoding.UTF8.GetString(Last.Body.Span);

        public string Header(string name) => Last.Headers.FirstOrDefault(h => h.Key == name).Value ?? "(none)";
    }

    private const string Form = "<form id=f action=/to?old=1><input name='a b' value='1&2'><textarea name=t>x\ny</textarea>" +
        "<input type=submit id=s name=go value=Go></form>";

    [Fact]
    public void A_get_form_replaces_the_query_with_its_entries()
    {
        Rig r = new Rig().Page("/to?a+b=1%262&t=x%0D%0Ay&go=Go", "<p>got</p>").Start(Form);
        r.Script("document.getElementById('s').click()");
        Assert.Equal("https://app.test/to?a+b=1%262&t=x%0D%0Ay&go=Go", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Equal("GET", r.Last.Method);
        Assert.Equal(2, r.Main.HistoryLength);
    }

    [Fact]
    public void A_post_form_sends_urlencoded_entries_with_its_origin_and_referrer()
    {
        Rig r = new Rig().Page("/to?old=1", "<p>got</p>").Start(Form.Replace("action=", "method=POST action=", StringComparison.Ordinal));
        r.Script("document.getElementById('f').requestSubmit(document.getElementById('s'))");
        Assert.Equal("POST", r.Last.Method);
        Assert.Equal("a+b=1%262&t=x%0D%0Ay&go=Go", r.Body);
        Assert.Equal("application/x-www-form-urlencoded", r.Header("Content-Type"));
        Assert.Equal("https://app.test", r.Header("Origin"));
        Assert.Equal("https://app.test/", r.Last.Referrer!.AbsoluteUri);
        Assert.Equal("https://app.test", r.Last.InitiatorOrigin);
    }

    [Fact]
    public void Multipart_carries_files_and_the_submitter_overrides_the_form()
    {
        Rig r = new Rig().Page("/other", "<p>got</p>").Start(
            "<form id=f action=/to><input name=n value=v><button id=b formaction=/other formmethod=post formenctype=multipart/form-data>b</button></form>" +
            "<script>f.addEventListener('formdata', e => e.formData.append('file', new File(['abc'], 'a\"b.txt', {type: 'text/plain'})));</script>");
        r.Script("document.getElementById('b').click()");
        Assert.Equal("https://app.test/other", r.Last.Url.AbsoluteUri);
        string type = r.Header("Content-Type");
        Assert.StartsWith("multipart/form-data; boundary=", type);
        string boundary = "--" + type[(type.IndexOf('=', StringComparison.Ordinal) + 1)..];
        Assert.Equal(
            boundary + "\r\nContent-Disposition: form-data; name=\"n\"\r\n\r\nv\r\n" +
            boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a%22b.txt\"\r\nContent-Type: text/plain\r\n\r\nabc\r\n" +
            boundary + "--\r\n",
            r.Body);
    }

    [Fact]
    public void Text_plain_and_form_submit_without_a_submit_event()
    {
        Rig r = new Rig().Page("/to", "<p>got</p>").Start(
            "<form id=f action=/to method=post enctype=text/plain onsubmit='return false'><input name=a value=1><input name=b value=2></form>");
        r.Script("f.requestSubmit()");
        Assert.Single(r.Resolver.Sent);
        r.Script("f.submit(); location.hash = 'x'");
        Assert.Equal("a=1\r\nb=2\r\n", r.Body);
        Assert.Equal("text/plain", r.Header("Content-Type"));
    }

    private sealed class Recording : IFormSubmissionHandler
    {
        public List<FormSubmission> Submissions { get; } = [];

        public void Submit(FormSubmission submission) => Submissions.Add(submission);
    }

    [Fact]
    public void A_host_that_handles_forms_still_gets_them_and_the_engine_does_nothing()
    {
        var forms = new Recording();
        Rig r = new Rig(forms).Start(Form);
        r.Script("f.submit()");
        Assert.Single(forms.Submissions);
        Assert.Single(r.Resolver.Sent);
    }

    [Fact]
    public void A_new_window_needs_a_gesture_and_each_one_uses_it_up()
    {
        Rig r = new Rig().Page("/n", "<p>n</p>").Start("<a id=a href=/n target=_blank>a</a><form id=f action=/n target=_blank></form>");
        r.Script("a.click(); f.submit()");
        Assert.Empty(r.Opened);
        r.Activate();
        r.Script("a.click(); a.click()");
        (WindowOpenRequest request, Navigable window) = Assert.Single(r.Opened);
        Assert.True(request.NoOpener);
        Assert.Equal("", request.Name);
        Assert.Null(window.Opener);
        Assert.Equal("https://app.test/n", window.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Equal("https://app.test/", r.Eval("document.referrer", window));
        Assert.Equal("https://app.test/", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);
    }

    [Fact]
    public void A_named_target_is_opened_once_and_found_again_and_rel_decides_the_opener()
    {
        Rig r = new Rig { AllowsPopups = true }.Page("/n", "<p>n</p>").Page("/m", "<p>m</p>").Page("/to?", "<p>f</p>").Start(
            "<base target=w><a id=a href=/n>a</a><a id=b href=/m>b</a><form id=f action=/to></form>" +
            "<map><area id=r href=/m target=_blank rel='opener noreferrer'></map><a id=o href=/m target=_blank rel=opener>o</a>");
        r.Script("a.click()");
        Navigable w = Assert.Single(r.Opened).Window;
        Assert.Same(r.Main, w.Opener);
        Assert.Equal("w", r.Eval("name", w));
        r.Script("b.click()");
        Assert.Equal("https://app.test/m", w.ActiveContext.DocumentUrl.AbsoluteUri);
        r.Script("f.submit()");
        Assert.Equal("https://app.test/to?", w.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Single(r.Opened);

        r.Script("r.click(); o.click()");
        Assert.Equal(3, r.Opened.Count);
        Assert.Null(r.Opened[1].Window.Opener);
        Assert.Equal("", r.Eval("document.referrer", r.Opened[1].Window));
        Assert.Same(r.Main, r.Opened[2].Window.Opener);
    }

    [Fact]
    public void A_page_cannot_open_windows_without_limit_and_closing_one_makes_room()
    {
        Rig r = new Rig { AllowsPopups = true }.Start("<a id=a href=about:blank target=_blank>a</a>");
        r.Script("for (let i = 0; i < 50; i++) a.click()");
        Assert.Equal(20, r.Opened.Count);
        r.Opened[0].Window.Close();
        r.Script("a.click(); a.click()");
        Assert.Equal(21, r.Opened.Count);
    }

    [Fact]
    public void The_initial_about_blank_has_the_openers_origin_unless_noopener()
    {
        Rig r = new Rig { AllowsPopups = true }.Start("<a id=a href=about:blank target=w>a</a><a id=b href=about:blank target=_blank>b</a>");
        r.Script("a.click(); b.click()");
        Assert.Equal("https://app.test", r.Opened[0].Window.ActiveContext.OriginString);
        Assert.Equal("null", r.Opened[1].Window.ActiveContext.OriginString);
    }

    [Fact]
    public void Another_origin_cannot_run_a_javascript_URL_in_a_window_and_no_page_reaches_a_data_URL()
    {
        Rig r = new Rig { AllowsPopups = true }
            .Page("https://other.test/", "<p>other</p>")
            .Start("<a id=a href=https://other.test/ target=w rel=opener>a</a><a id=j href='javascript:void(window.hit=1)' target=w>j</a>" +
                "<a id=d href='data:text/html,x' target=w>d</a><a id=s href='data:text/html,x'>s</a>");
        r.Script("a.click()");
        Navigable w = Assert.Single(r.Opened).Window;
        // Only the opener's chain makes a cross-origin window findable by name.
        r.Script("j.click(); d.click(); s.click(); location.href = 'data:text/html,y'");
        Assert.Single(r.Opened);
        Assert.Equal("undefined", r.Eval("String(window.hit)", w));
        Assert.Equal("https://other.test/", w.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Equal("https://app.test/", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);
        // It left this origin, so it lost its name (the initial about:blank does not count).
        Assert.Equal("w", w.Name);
    }

    [Fact]
    public void Script_closes_only_a_window_it_opened_or_one_with_no_history()
    {
        Rig r = new Rig { AllowsPopups = true }.Page("/n", "<p>n</p>").Page("/2", "<p>2</p>").Start("<a id=a href=/n target=w>a</a>");
        r.Script("location.href = '/2'");
        r.Script("close()");
        Assert.False(r.Main.IsClosed);

        r.Page("/2", "<a id=a href=/n target=w>a</a>");
        r.Script("location.reload()");
        r.Script("a.click()");
        Navigable w = Assert.Single(r.Opened).Window;
        ScriptingContext document = w.ActiveContext;
        r.Script("addEventListener('pagehide', () => window.opener); close(); console.log(closed)", w);
        Assert.True(w.IsClosed);
        Assert.True(document.IsDiscarded);
        Assert.Equal([w], r.Closed);
        Assert.Null(w.Opener);
        Task<NavigationResult> late = w.NavigateAsync(new Uri("https://app.test/n"));
        Assert.True(late.IsCompletedSuccessfully);

        r.Script("a.click()");
        Assert.Equal(2, r.Opened.Count);
    }
}
