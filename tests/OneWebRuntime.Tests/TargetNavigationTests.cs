using System;
using System.Collections.Generic;
using System.Linq;

using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Form submission the engine performs, link and form targets, and the windows they open and close.</summary>
public sealed class TargetNavigationTests
{
    internal sealed class Rig : IWindowHost, IScriptDialogHandler
    {
        private readonly ManualSynchronizationContext _sync = new();

        public TestResolver Resolver { get; } = new();

        public bool AllowsPopups { get; set; }

        public List<(WindowOpenRequest Request, Navigable Window)> Opened { get; } = [];

        public List<Navigable> Closed { get; } = [];

        public WebHost Host { get; }

        public Navigable Main { get; }

        public Rig(IFormSubmissionHandler? forms = null, RecursiveAI.OneWebRuntime.Cookies.CookieJar? cookies = null)
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Host = forms is null
                ? new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _sync, Resolver = Resolver, Windows = this, Dialogs = this, Cookies = cookies ?? new RecursiveAI.OneWebRuntime.Cookies.CookieJar() }
                : new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _sync, Resolver = Resolver, Windows = this, Dialogs = this, Cookies = cookies ?? new RecursiveAI.OneWebRuntime.Cookies.CookieJar(), FormSubmission = forms };
            Main = Navigable.Create(Host);
        }

        public List<ScriptDialog> Dialogs { get; } = [];

        public bool Leave { get; set; }

        public ValueTask<ScriptDialogAnswer> ShowAsync(ScriptDialog dialog, System.Threading.CancellationToken aborted)
        {
            Dialogs.Add(dialog);
            return new(new ScriptDialogAnswer(Leave));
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

        // Runs what is ready, for a while: for a load that a held response keeps from ever settling.
        public void Pump()
        {
            for (int i = 0; i < 50; i++)
            {
                _sync.RunUntilEmpty();
                System.Threading.Thread.Sleep(2);
            }
        }

        public void Advance(TimeSpan by)
        {
            ((ManualClock)Host.Clock).Advance(by);
            Settle();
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
            return c.Engine.ToDisplayString(c.Realm.Js.Evaluate(source));
        }

        // As after a click or a key press.
        public void Activate() => Main.ActiveContext.Dom!.Activation.Activate();

        public ResourceRequest Last => Resolver.Sent[^1];

        public string Body => System.Text.Encoding.UTF8.GetString(Last.Body.Span);

        public string Header(string name) => Last.Headers.FirstOrDefault(h => h.Key == name).Value ?? "(none)";
    }

    [Theory]
    [InlineData("window.open('/other', 'x')", true)]
    [InlineData("window.open('/other', 'x').close()", true)]
    [InlineData("const f = document.body.appendChild(document.createElement('iframe')); f.contentWindow.open('/other', 'x')", true)]
    [InlineData("window.open('/other', 'x', 'noopener')", false)]
    public void Script_keeps_the_same_window_object_across_a_navigation_only_once_another_window_could_hold_it(string open, bool same)
    {
        Rig r = new Rig { AllowsPopups = true }.Page("/other", "<p>other</p>").Page("/b", "<p>b</p>").Page("/c", "<p>c</p>").Start("<p>a</p>");
        JsValue window = r.Main.ActiveContext.Engine.Evaluate("window");

        r.Script(open);
        r.Script("location.href = '/b'");
        Assert.Equal(same, ReferenceEquals(window.AsObject, r.Main.ActiveContext.Engine.Evaluate("window").AsObject));
        r.Script("location.href = '/c'");
        Assert.Equal(same, ReferenceEquals(window.AsObject, r.Main.ActiveContext.Engine.Evaluate("window").AsObject));
    }

    [Fact]
    public void A_window_opened_with_an_opener_keeps_its_window_object()
    {
        Rig r = new Rig { AllowsPopups = true }.Page("/other", "<p>other</p>").Page("/b", "<p>b</p>").Start("<p>a</p>");
        r.Script("var w = window.open('/other')");
        Navigable opened = r.Opened[0].Window;
        opened.ActiveWindow.Opener = null;
        JsValue window = opened.ActiveContext.Engine.Evaluate("window");

        r.Script("location.href = '/b'", opened);

        Assert.Same(window.AsObject, opened.ActiveContext.Engine.Evaluate("window").AsObject);
        Assert.Equal("https://app.test/b", r.Eval("w.location.href"));
    }

    [Fact]
    public void A_javascript_url_keeps_the_window_object()
    {
        Rig r = new Rig().Start("<p>a</p>");
        JsValue window = r.Main.ActiveContext.Engine.Evaluate("window");
        r.Script("location.href = \"javascript:'<p>made</p>'\"");
        Assert.Equal("made", r.Eval("document.body.textContent"));
        Assert.Same(window.AsObject, r.Main.ActiveContext.Engine.Evaluate("window").AsObject);
    }

    [Theory]
    [InlineData("window.location = '/evil'")]
    [InlineData("window.location.href = '/evil'")]
    [InlineData("location.assign('/evil')")]
    [InlineData("location.replace('/evil')")]
    [InlineData("location.reload()")]
    [InlineData("location.hash = 'evil'")]
    [InlineData("history.pushState(1, '', '/evil')")]
    [InlineData("history.back()")]
    [InlineData("window.postMessage('evil', '*')")]
    [InlineData("window.close()")]
    [InlineData("window.name = 'evil'")]
    [InlineData("window.alert('evil')")]
    [InlineData("window.open('/evil', '_self')")]
    [InlineData("window.open('/evil', '_top')")]
    [InlineData("window.top.location = '/evil'")]
    [InlineData("window.parent.location = '/evil'")]
    [InlineData("document.querySelector('a').click()")]
    [InlineData("document.querySelector('#top').click()")]
    [InlineData("document.querySelector('form').submit()")]
    public void Script_still_run_in_a_document_that_was_left_does_nothing_to_the_tab(string script)
    {
        Rig r = new Rig().Page("/evil", "<p>evil</p>")
            .Page("/b", "<script>var heard = 'nothing'; onmessage = e => heard = e.data;</script><p>b</p>")
            .Start("<a href=/evil>e</a><a id=top target=_top href=/evil>t</a><form action=/evil></form>");
        ScriptingContext old = r.Main.ActiveContext;
        r.Script("location.replace('/b')");
        ScriptingContext shown = r.Main.ActiveContext;
        int sent = r.Resolver.Sent.Count;

        try
        {
            old.Engine.Evaluate(script);
        }
        catch (JsException)
        {
            // History and a window with no top throw.
        }

        r.Settle();

        Assert.Same(shown, r.Main.ActiveContext);
        Assert.False(r.Main.IsClosed);
        Assert.Empty(r.Closed);
        Assert.Empty(r.Dialogs);
        Assert.Equal(sent, r.Resolver.Sent.Count);
        Assert.Equal("https://app.test/b 1 nothing ", r.Eval("`${location.href} ${history.length} ${heard} ${name}`"));
    }

    [Fact]
    public void The_window_object_stays_from_an_opened_windows_initial_about_blank_and_through_document_open()
    {
        Rig r = new Rig { AllowsPopups = true }.Page("/b", "<p>b</p>").Start("<p>a</p>");
        r.Script("var w = window.open(); var first = w.window; w.location.href = 'https://app.test/b'");
        r.Settle();
        Assert.Equal("https://app.test/b", r.Opened[0].Window.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Equal("true https://app.test/b", r.Eval("`${first === w.window} ${first.location.href}`"));

        JsValue window = r.Main.ActiveContext.Engine.Evaluate("window");
        r.Script("document.open(); document.write('again'); document.close()");
        Assert.Same(window.AsObject, r.Main.ActiveContext.Engine.Evaluate("window").AsObject);
    }

    [Fact]
    public void A_popup_opened_by_a_frames_own_script_keeps_the_tabs_window_object()
    {
        Rig r = new Rig { AllowsPopups = true }.Page("/other", "<p>other</p>").Page("/b", "<p>b</p>")
            .Page("/f", "<script>window.open('/other', 'x')</script>").Start("<iframe src=/f></iframe>");
        Assert.Single(r.Opened);
        JsValue window = r.Main.ActiveContext.Engine.Evaluate("window");

        r.Script("location.href = '/b'");

        Assert.Same(window.AsObject, r.Main.ActiveContext.Engine.Evaluate("window").AsObject);
    }

    [Theory]
    [InlineData("location = '/evil'")]
    [InlineData("location.assign('/evil')")]
    public void A_document_replaced_by_a_javascript_URL_is_left_with_the_window(string script)
    {
        Rig r = new Rig().Page("/evil", "<p>evil</p>").Page("/b", "<p>b</p>").Start("<p>a</p>");
        ScriptingContext first = r.Main.ActiveContext;
        r.Script("location.href = \"javascript:'<p>made</p>'\"");
        r.Script("location.href = '/b'");
        ScriptingContext shown = r.Main.ActiveContext;
        int sent = r.Resolver.Sent.Count;

        first.Engine.Evaluate(script);
        r.Settle();

        Assert.Same(shown, r.Main.ActiveContext);
        Assert.Equal(sent, r.Resolver.Sent.Count);
    }

    [Theory]
    [InlineData("/b")]
    [InlineData("https://other.test/b")]
    public void A_window_that_was_left_keeps_its_own_name(string next)
    {
        Rig r = new Rig().Page("/a", "<p>a</p>").Page("/b", "<script>window.name = 'new'</script>")
            .Page("https://other.test/b", "<script>window.name = 'new'</script>").Start("<p>start</p>");
        r.Script("window.name = 'old'");
        r.Script("location.href = '/a'");
        ScriptingContext old = r.Main.ActiveContext;

        r.Script("location.href = '" + next + "'");

        Assert.Equal("old", old.Engine.ToDisplayString(old.Engine.Evaluate("window.name")));
        Assert.Equal("mine", old.Engine.ToDisplayString(old.Engine.Evaluate("window.name = 'mine'; window.name")));
        Assert.Equal("new", r.Eval("window.name"));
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

    [Theory]
    [InlineData("form.requestSubmit()")]
    [InlineData("button.click()")]
    public void A_submit_handler_cannot_submit_again_from_a_button_activation(string again)
    {
        Rig r = new Rig().Page("/to", "<p>got</p>").Start("<form action=/to><input type=submit id=button></form>");
        r.Script("window.count = 0; const form = document.querySelector('form'), button = document.getElementById('button');"
            + "form.addEventListener('submit', e => { count++; e.preventDefault(); " + again + "; }, { once: true }); button.click()");
        Assert.Equal("1", r.Eval("String(count)"));
        Assert.Single(r.Resolver.Sent);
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

    [Fact]
    public void A_form_in_a_frame_submits_in_that_frame()
    {
        Rig r = new Rig().Page("/f", "<form id=f action=/done><input name=q value=1></form>").Page("/done?q=1", "<p>done</p>").Start("<iframe src=/f></iframe>");
        Navigable frame = Assert.Single(r.Main.Children);
        r.Script("f.submit()", frame);
        Assert.Equal("https://app.test/done?q=1", frame.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Equal("https://app.test/", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);
    }

    [Theory]
    [InlineData("a", "_parent", 1)]
    [InlineData("a", "_top", 0)]
    [InlineData("a", "outer", 1)]
    [InlineData("a", "side", 3)]
    [InlineData("f", "_parent", 1)]
    [InlineData("f", "_top", 0)]
    [InlineData("f", "outer", 1)]
    [InlineData("f", "side", 3)]
    public void Links_and_forms_in_frames_reach_the_window_their_target_names(string element, string target, int expected)
    {
        // main > outer > (inner), and side beside outer.
        Rig r = new Rig()
            .Page("/outer", "<iframe src=/inner></iframe>")
            .Page("/inner", "<a id=a href=/to target=" + target + ">a</a><form id=f action=/to target=" + target + "></form>")
            .Page("/side", "side").Page("/to", "to").Page("/to?", "to")
            .Start("<iframe name=outer src=/outer></iframe><iframe name=side src=/side></iframe>");
        Navigable outer = r.Main.Children[0], side = r.Main.Children[1], inner = outer.Children[0];
        Navigable[] all = [r.Main, outer, inner, side];
        r.Script(element == "a" ? "a.click()" : "f.submit()", inner);
        Assert.StartsWith("https://app.test/to", all[expected].ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Empty(r.Opened);
    }

    [Theory]
    [InlineData("<a id=go href=https://private.test/x>x</a>", "go.click()")]
    [InlineData("<form id=go action=https://private.test/x method=post></form>", "go.submit()")]
    [InlineData("<form id=go action=https://private.test/x method=post target=_parent></form>", "go.submit()")]
    [InlineData("<a id=go href=https://private.test/x target=_top>x</a>", "go.click()")]
    [InlineData("<a id=go href=https://private.test/x target=side>x</a>", "go.click()")]
    [InlineData("<meta http-equiv=refresh content='0;url=https://private.test/x'>", "")]
    [InlineData("", "location = 'https://private.test/x'")]
    public void A_frames_navigation_always_says_which_origin_asked(string html, string script)
    {
        Rig r = new Rig()
            .Page("https://other.test/f", html)
            .Page("/side", "side")
            .Page("https://private.test/x", "private")
            .Start("<iframe src=https://other.test/f></iframe><iframe name=side src=/side></iframe>");
        if (script.Length != 0)
        {
            Navigable frame = r.Main.Children[0];
            frame.ActiveContext.Dom!.Activation.Activate();
            r.Script(script, frame);
        }

        // The refresh is a timer of the frame's document.
        r.Advance(TimeSpan.FromSeconds(1));
        ResourceRequest sent = Assert.Single(r.Resolver.Sent, q => q.Url.Host == "private.test");
        Assert.Equal("https://other.test", sent.InitiatorOrigin);
    }

    [Fact]
    public void A_sandboxed_frame_cannot_target_the_top_or_open_a_window()
    {
        Rig r = new Rig { AllowsPopups = true }
            .Page("/f", "<a id=a href=/to target=_top>a</a><a id=b href=/to target=_blank>b</a>").Page("/to", "to")
            .Start("<iframe sandbox='allow-scripts' src=/f></iframe>");
        r.Script("a.click(); b.click()", r.Main.Children[0]);
        Assert.Equal("https://app.test/", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Empty(r.Opened);
    }

    [Theory]
    [InlineData("e.preventDefault()")]
    [InlineData("e.returnValue = false")]
    public void Beforeunload_asks_through_the_dialog_handler_and_unload_listeners_get_no_dialogs(string refusal)
    {
        Rig r = new Rig().Page("/n", "<p>n</p>").Start("<script>addEventListener('beforeunload', e => { alert('no'); " + refusal + "; });" +
            "addEventListener('pagehide', () => alert('no')); addEventListener('unload', () => alert('no'));</script>");
        r.Activate();
        r.Script("location.href = '/n'");
        Assert.Equal(ScriptDialogKind.BeforeUnload, Assert.Single(r.Dialogs).Kind);
        Assert.False(r.Main.TryClose());
        Assert.Equal("https://app.test/", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);

        r.Leave = true;
        r.Script("location.href = '/n'");
        Assert.Equal("https://app.test/n", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.All(r.Dialogs, d => Assert.Equal(ScriptDialogKind.BeforeUnload, d.Kind));
    }

    [Fact]
    public void Beforeunload_return_value_is_a_string_and_setting_it_asks_to_stay()
    {
        Rig r = new Rig().Page("/n", "<p>n</p>").Start("<script>var seen = []; addEventListener('beforeunload', e => { seen.push(typeof e.returnValue, e.returnValue);" +
            " if (window.stay) e.returnValue = 'stay'; });</script>");
        r.Activate();
        r.Script("window.stay = true; location.href = '/n'");
        Assert.Equal(ScriptDialogKind.BeforeUnload, Assert.Single(r.Dialogs).Kind);
        Assert.Equal("string,", r.Eval("String(seen)"));

        // A listener that only reads it, as analytics code does, does not hold the page.
        r.Script("window.stay = false; location.href = '/n'");
        Assert.Single(r.Dialogs);
        Assert.Equal("https://app.test/n", r.Main.ActiveContext.DocumentUrl.AbsoluteUri);
    }

    [Fact]
    public void Window_open_asks_the_host_for_a_window_with_its_features_and_needs_a_gesture()
    {
        Rig r = new Rig().Page("/n", "<p>n</p>").Start("<p>a</p>");
        r.Script("window.r = open('/n')");
        Assert.Empty(r.Opened);
        Assert.Equal("null", r.Eval("String(window.r)"));
        r.Activate();
        r.Script("open('/n', 'login', 'width=400, height = 300px,left=10,noreferrer'); open('/n', 'other')");
        (WindowOpenRequest request, Navigable window) = Assert.Single(r.Opened);
        Assert.Equal((400, 300, 10, null), (request.Width, request.Height, request.Left, request.Top));
        Assert.True(request.Popup && request.NoOpener && request.NoReferrer);
        Assert.Equal("login", window.Name);
        Assert.Equal("https://app.test/n", window.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Equal("", r.Eval("document.referrer", window));
    }

    [Fact]
    public void Window_open_runs_a_javascript_URL_in_its_blank_window_and_refuses_bad_and_data_URLs()
    {
        Rig r = new Rig { AllowsPopups = true }.Start("<p>a</p>");
        r.Script("open('javascript:void(window.hit=1)'); open('data:text/html,x'); try { open('https://[') } catch (e) { window.error = e.name }");
        Assert.Equal(2, r.Opened.Count);
        Assert.Equal("1", r.Eval("String(window.hit)", r.Opened[0].Window));
        Assert.Equal("about:blank", r.Opened[1].Window.ActiveContext.DocumentUrl.AbsoluteUri);
        Assert.Equal("SyntaxError", r.Eval("window.error"));
    }

    [Fact]
    public void A_popup_of_the_same_origin_shares_objects_with_its_opener_and_is_found_by_name()
    {
        Rig r = new Rig { AllowsPopups = true }
            .Page("/p", "<script>window.made = { list: [1] }; opener.fromPopup = [2]; window.same = opener.document.title</script>")
            .Start("<title>main</title>");
        r.Script("window.w = open('/p', 'w')");
        Navigable popup = Assert.Single(r.Opened).Window;
        Assert.Equal("true true true main", r.Eval("[w.made.list instanceof w.Array, fromPopup instanceof w.Array, w.opener === window, w.same].join(' ')"));
        r.Script("window.again = open('', 'w') === w");
        Assert.Equal("true w", r.Eval("again + ' ' + w.name"));
        Assert.Single(r.Opened);

        r.Script("w.close()");
        Assert.Equal("true", r.Eval("String(w.closed)"));
        Assert.Same(popup, Assert.Single(r.Closed));
        r.Script("window.w2 = open('/p', 'w')");
        Assert.Equal(2, r.Opened.Count);
        Assert.Equal("false", r.Eval("String(w2 === w)"));
    }

    [Fact]
    public void A_popup_of_another_origin_has_only_what_html_allows_in_both_directions()
    {
        Rig r = new Rig { AllowsPopups = true }
            .Page("https://other.test/p", "<script>window.secret = 1;" +
                "const seen = (() => { try { return opener.document.title } catch (e) { return e.name } })();" +
                "opener.postMessage(seen, '*'); addEventListener('message', e => { if (e.source === opener) close() })</script>")
            .Start("<title>main</title><script>window.got = []; addEventListener('message', e => got.push(e.data, e.origin, e.source === w))</script>");
        r.Script("window.w = open('https://other.test/p')");
        Assert.Equal("SecurityError https://other.test true", r.Eval("got.join(' ')"));
        Assert.Equal("SecurityError false", r.Eval("(() => { try { return w.secret } catch (e) { return e.name } })() + ' ' + w.closed"));
        r.Script("w.postMessage('done', '*')");
        Assert.Equal("true", r.Eval("String(w.closed)"));
        Assert.Single(r.Closed);
    }

    [Fact]
    public void Noopener_gives_no_handle_and_no_opener_and_a_page_can_disown()
    {
        Rig r = new Rig { AllowsPopups = true }.Page("/p", "p").Start("");
        r.Script("window.a = open('/p', '_blank', 'noopener'); window.b = open('/p')");
        Assert.Equal("null true", r.Eval("String(a) + ' ' + (b.opener === window)"));
        Assert.Equal("null", r.Eval("String(opener)", r.Opened[0].Window));
        r.Script("b.opener = null");
        Assert.Null(r.Opened[1].Window.Opener);
        Assert.Equal("null", r.Eval("String(b.opener)"));
    }

    [Fact]
    public void A_popup_from_a_frame_has_the_frame_as_opener_and_keeps_its_sandbox()
    {
        Rig r = new Rig { AllowsPopups = true }
            .Page("/f", "<script></script>").Page("/p", "<script>window.ran = 1</script>")
            .Start("<iframe sandbox='allow-scripts allow-same-origin allow-popups' src=/f></iframe><iframe src=/f></iframe>");
        Navigable sandboxed = r.Main.Children[0], plain = r.Main.Children[1];
        r.Script("window.w = open('/p')", plain);
        Assert.Same(plain, r.Opened[0].Window.Opener);
        Assert.Equal("true 1", r.Eval("[w.opener === window, w.ran].join(' ')", plain));
        r.Script("window.w = open('/p')", sandboxed);
        // The popup of a sandbox without allow-popups-to-escape-sandbox is sandboxed: no forms.
        Assert.True((r.Opened[1].Window.ActiveContext.Sandbox & SandboxFlags.Forms) != 0);
        Assert.False((r.Opened[0].Window.ActiveContext.Sandbox & SandboxFlags.Forms) != 0);
    }

    [Theory]
    [InlineData("DENY", "https://app.test/x", false)]
    [InlineData("SameOrigin", "https://app.test/x", true)]
    [InlineData("SAMEORIGIN", "https://other.test/x", false)]
    [InlineData("SAMEORIGIN, DENY", "https://app.test/x", false)]
    [InlineData("ALLOW-FROM https://app.test", "https://other.test/x", true)]
    public void X_Frame_Options_keeps_a_page_out_of_a_frame(string header, string url, bool shown)
    {
        Rig r = new Rig();
        r.Resolver.Add(url, "<p>x</p>", "text/html").Headers(url, new KeyValuePair<string, string>("X-Frame-Options", header));
        r.Start("<iframe src=" + url + " onload='window.loaded = true'></iframe>");
        Assert.Equal(shown ? "x" : string.Empty, r.Eval("document.body.textContent", r.Main.Children[0]));
        Assert.Equal("true", r.Eval("String(window.loaded)"));
    }

    private const string Upload = "<form id=f action=/to method=post enctype=multipart/form-data><input type=file id=i name=f multiple required></form>"
        + "<script>function pick(...names) { const d = new DataTransfer(); for (const n of names) d.items.add(new File(['in ' + n], n, {type: 'text/plain'})); i.files = d.files; }</script>";

    [Fact]
    public void A_file_input_submits_every_selected_file()
    {
        Rig r = new Rig().Page("/to", "<p>got</p>").Start(Upload);
        r.Script("pick('a.txt', 'b.txt'); f.requestSubmit()");
        string type = r.Header("Content-Type");
        string boundary = "--" + type[(type.IndexOf('=', StringComparison.Ordinal) + 1)..];
        string Part(string n) => boundary + "\r\nContent-Disposition: form-data; name=\"f\"; filename=\"" + n + "\"\r\nContent-Type: text/plain\r\n\r\nin " + n + "\r\n";
        Assert.Equal(Part("a.txt") + Part("b.txt") + boundary + "--\r\n", r.Body);
    }

    [Fact]
    public void A_file_input_has_its_files_in_form_data_value_and_validity_until_it_is_cleared()
    {
        Rig r = new Rig().Start(Upload);
        const string State = "[...new FormData(f).getAll('f')].map(x => x.name + ':' + x.type + ':' + x.size).join() + '|' + i.value + '|' + i.checkValidity() + '|' + i.files.length";
        const string Empty = ":application/octet-stream:0||false|0";
        Assert.Equal(Empty, r.Eval(State));
        r.Script("pick('a.txt', 'b.txt')");
        Assert.Equal("a.txt:text/plain:8,b.txt:text/plain:8|C:\\fakepath\\a.txt|true|2", r.Eval(State));
        foreach (string clear in new[] { "i.value = ''", "f.reset()", "i.type = 'text'; i.value = 'typed'; i.type = 'file'" })
        {
            r.Script("pick('a.txt'); " + clear);
            Assert.Equal(Empty, r.Eval(State));
        }
    }

    [Fact]
    public void An_opened_window_has_its_body_at_once_and_keeps_what_is_put_there()
    {
        Rig r = new Rig { AllowsPopups = true }.Start("<p>opener</p>");
        r.Activate();
        r.Script("window.w = window.open(); window.seen = w.document.documentElement.outerHTML; w.document.body.innerHTML = '<p>written</p>'");
        Assert.Equal("<html><head></head><body></body></html>", r.Eval("seen"));
        Assert.Equal("<html><head></head><body><p>written</p></body></html> complete", r.Eval("w.document.documentElement.outerHTML + ' ' + w.document.readyState"));
    }

    // Text: e-acute is in none of these; U+65E5 is 93 FA in Shift_JIS; "a b" shows the separators stay.
    private static string Sjis(string form) => "<meta charset=shift_jis>" + form
        + "<script>for (const i of f.querySelectorAll('[data-v]')) i.value = '\\u65e5 \\u00e9';</script>";

    [Fact]
    public void A_form_of_a_legacy_document_is_submitted_in_its_encoding()
    {
        const string Fields = "<input name=q data-v><input type=hidden name=_charset_></form>";
        const string Encoded = "q=%93%FA+%26%23233%3B&_charset_=Shift_JIS";
        Rig r = new Rig().Page($"/to?{Encoded}", "<p>got</p>").Start(Sjis("<form id=f action=/to>" + Fields));
        r.Script("f.requestSubmit()");
        Assert.Equal("https://app.test/to?" + Encoded, r.Last.Url.AbsoluteUri);

        r = new Rig().Page("/to", "<p>got</p>").Start(Sjis("<form id=f action=/to method=post>" + Fields));
        r.Script("f.requestSubmit()");
        Assert.Equal(Encoded, r.Body);

        r = new Rig().Page("/to", "<p>got</p>").Start(Sjis("<form id=f action=/to method=post enctype=text/plain>" + Fields));
        r.Script("f.requestSubmit()");
        Assert.Equal("q=\u0093\u00fa &#233;\r\n_charset_=Shift_JIS\r\n", System.Text.Encoding.Latin1.GetString(r.Last.Body.Span));

        r = new Rig().Page("/to", "<p>got</p>").Start(Sjis("<form id=f action=/to method=post enctype=multipart/form-data><input name='\"' data-v></form>")
            .Replace("name='\"'", "name='&quot;&#x65e5;'", StringComparison.Ordinal));
        r.Script("const d = new DataTransfer(); d.items.add(new File(['x'], '\u65e5.txt')); const i = document.createElement('input'); i.type = 'file'; i.name = 'u'; i.files = d.files; f.append(i); f.requestSubmit()");
        string body = System.Text.Encoding.Latin1.GetString(r.Last.Body.Span);
        Assert.Contains("name=\"%22\u0093\u00fa\"\r\n\r\n\u0093\u00fa &#233;\r\n", body);
        Assert.Contains("filename=\"\u0093\u00fa.txt\"", body);
    }

    [Theory]
    [InlineData("shift_jis", "bogus utf-8", "%E6%97%A5")]
    [InlineData("utf-8", "bogus euc-jp shift_jis", "%C6%FC")]
    [InlineData("shift_jis", "bogus", "%E6%97%A5")]
    [InlineData("utf-8", "utf-16", "%E6%97%A5")]
    public void Accept_charset_chooses_the_encoding_of_a_submission(string document, string accepted, string sent)
    {
        Rig r = new Rig().Page("/to?q=" + sent, "<p>got</p>").Start(
            $"<meta charset={document}><form id=f action=/to accept-charset='{accepted}'><input name=q></form>");
        r.Script("f.q.value = '\u65e5'; f.requestSubmit()");
        Assert.Equal("https://app.test/to?q=" + sent, r.Last.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("windows-1252", "\u00e9\u20ac\u65e5", "%E9%80%26%2326085%3B")]
    [InlineData("shift_jis", "\u65e5\uff71\u2212", "%93%FA%B1%81|")]
    [InlineData("euc-jp", "\u65e5\uff71", "%C6%FC%8E%B1")]
    [InlineData("iso-2022-jp", "\u65e5a\u00a5\u00e9", "%1B$BF|%1B(Ba%1B(J\\%26%23233%3B%1B(B")]
    [InlineData("euc-kr", "\uac00", "%B0%A1")]
    [InlineData("big5", "\u4e2d\u5341", "%A4%A4%A4Q")]
    [InlineData("gbk", "\u4e2d\u20ac\ud83d\ude00", "%D6%D0%80%26%23128512%3B")]
    [InlineData("gb18030", "\u4e2d\u20ac\ud83d\ude00", "%D6%D0%A2%E3%949%FC6")]
    public void A_url_query_takes_the_document_encoding(string charset, string text, string query)
    {
        Rig r = new Rig().Start($"<meta charset={charset}><a id=a></a>");
        r.Script($"a.setAttribute('href', '/p?{text}')");
        Assert.Equal("?" + query, r.Eval("a.search"));
    }

    [Fact]
    public void Elements_and_location_encode_queries_and_scripted_requests_stay_utf8()
    {
        Rig r = new Rig().Page("/go?%93%FA", "<p>got</p>").Start(
            "<meta charset=shift_jis><img id=i><form id=f></form><a id=a href=''></a>");
        Assert.Equal("https://app.test/x?%93%FA https://app.test/x?%93%FA https://app.test/x?%E6%97%A5 /%E6%97%A5", r.Eval(
            "i.setAttribute('src', '/x?\u65e5'); f.setAttribute('action', '/x?\u65e5'); [i.src, f.action, new URL('/x?\u65e5', location).href, new URL('https://app.test/\u65e5').pathname].join(' ')"));
        r.Script("history.pushState(null, '', '/h?\u65e5')");
        Assert.Equal("?%93%FA", r.Eval("location.search"));
        r.Script("fetch('/y?\u65e5').catch(() => {})");
        Assert.Equal("?%E6%97%A5", r.Last.Url.Query);
        r.Script("location.href = '/go?\u65e5'");
        Assert.Equal("https://app.test/go?%93%FA", r.Last.Url.AbsoluteUri);
    }

    [Fact]
    public void Policy_directives_hold_for_addresses_in_the_document_encoding()
    {
        Rig r = new Rig().Page("/to?q=%93%FA", "<p>got</p>").Start(
            "<meta charset=shift_jis><meta http-equiv=content-security-policy content=\"upgrade-insecure-requests; form-action https://app.test; base-uri https://app.test\">"
            + "<base href='https://app.test/b/?&#x65e5;'><a id=a href=''></a><form id=f action='http://app.test/to'><input name=q></form>");
        Assert.Equal("https://app.test/b/?%93%FA", r.Eval("a.href"));
        r.Script("f.q.value = '\\u65e5'; f.requestSubmit()");
        Assert.Equal("https://app.test/to?q=%93%FA", r.Last.Url.AbsoluteUri);
    }
}
