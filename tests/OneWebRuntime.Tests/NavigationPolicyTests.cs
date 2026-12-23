using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;
using Rig = RecursiveAI.OneWebRuntime.Tests.TargetNavigationTests.Rig;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The Content Security Policy directives that govern navigations and documents.</summary>
[Collection("Workers")] // starts a worker, which the worker tests would count
public sealed class NavigationPolicyTests
{
    private const string App = "https://app.test/";

    private static KeyValuePair<string, string> Csp(string policy) => new("Content-Security-Policy", policy);

    private static Rig Load(string html, string? policy = null, Action<Rig>? routes = null)
    {
        var r = new Rig().Page("/", html);
        if (policy is not null)
        {
            r.Resolver.Headers(App, Csp(policy));
        }

        routes?.Invoke(r);
        Task<NavigationResult> done = r.Main.NavigateAsync(new Uri(App));
        r.Settle();
        Assert.Equal(NavigationOutcome.Completed, done.Result.Outcome);
        return r;
    }

    private static void Redirect(Rig r, string from, string to)
    {
        r.Resolver.Add(from, string.Empty, "text/html", 302);
        r.Resolver.Headers(from, new("Location", to));
    }

    private static string Url(Navigable n) => n.ActiveContext.DocumentUrl.AbsoluteUri;

    [Theory]
    [InlineData("frame-src https://ok.test")]
    [InlineData("child-src https://ok.test")]
    [InlineData("default-src https://ok.test")]
    public void Frame_addresses_are_checked_on_every_hop(string policy)
    {
        Rig r = Load(
            "<iframe src=https://ok.test/a></iframe><iframe src=https://evil.test/b></iframe><iframe src=https://ok.test/hop></iframe>"
            + "<iframe src='data:text/html,x'></iframe><iframe></iframe>",
            policy,
            r =>
            {
                r.Page("https://ok.test/a", "a").Page("https://evil.test/b", "b").Page("https://evil.test/c", "c");
                Redirect(r, "https://ok.test/hop", "https://evil.test/c");
            });
        Assert.Equal(["https://ok.test/a", "https://evil.test/b", "https://ok.test/hop", "data:text/html,x", "about:blank"], r.Main.Children.Select(Url));
        Assert.DoesNotContain(r.Resolver.Requests, u => u.StartsWith("https://evil.test/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("frame-ancestors 'none'", null, false)]
    [InlineData("frame-ancestors 'self'", null, false)]
    [InlineData("frame-ancestors https://app.test", null, true)]
    [InlineData("frame-ancestors *", "DENY", true)]
    [InlineData("default-src 'none'", "DENY", false)]
    [InlineData("default-src 'none'", null, true)]
    public void Frame_ancestors_decides_and_overrides_x_frame_options(string policy, string? options, bool shown)
    {
        const string framed = "https://other.test/x";
        Rig r = Load("<iframe src=" + framed + "></iframe>", routes: r =>
        {
            r.Page(framed, "<p>x</p>");
            r.Resolver.Headers(framed, Csp(policy));
            if (options is not null)
            {
                r.Resolver.ExtraHeaders[framed] = new("X-Frame-Options", options);
            }
        });
        Assert.Equal(shown ? "x" : string.Empty, r.Eval("document.body.textContent", r.Main.Children[0]));
    }

    [Theory]
    [InlineData(null, "/to", "https://app.test/to?q=1")]
    [InlineData("default-src 'none'", "https://evil.test/to", "https://evil.test/to?q=1")]
    [InlineData("form-action 'self'", "/to", "https://app.test/to?q=1")]
    [InlineData("form-action 'self'", "https://evil.test/to", App)]
    [InlineData("form-action 'none'", "/to", App)]
    [InlineData("form-action 'self'", "/hop", App)]
    public void Form_action_governs_submissions_and_their_redirects(string? policy, string action, string expected)
    {
        Rig r = Load("<form id=f action=" + action + "><input name=q value=1></form>", policy, r =>
        {
            r.Page("/to?q=1", "to").Page("https://evil.test/to?q=1", "evil");
            Redirect(r, App + "hop?q=1", "https://evil.test/to?q=1");
        });
        r.Script("document.getElementById('f').submit()");
        Assert.Equal(expected, Url(r.Main));
        if (expected == App)
        {
            Assert.DoesNotContain(r.Resolver.Requests, u => u.StartsWith("https://evil.test/", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Base_uri_keeps_a_base_element_from_moving_relative_addresses()
    {
        const string html = "<base href=https://evil.test/><a id=a href=x>x</a>";
        Assert.Equal("https://evil.test/x", Load(html).Eval("document.getElementById('a').href"));
        Assert.Equal("https://app.test/x", Load(html, "base-uri 'self'").Eval("document.getElementById('a').href"));
    }

    [Fact]
    public void Sandbox_directive_applies_to_a_top_level_document()
    {
        const string html = "<script>window.ran = 1</script><p>x</p>";
        Rig all = Load(html, "sandbox");
        Assert.Equal("undefined|null", all.Eval("typeof window.ran + '|' + self.origin"));
        Rig scripts = Load(html, "sandbox allow-scripts");
        Assert.Equal("number|null|SecurityError", scripts.Eval("typeof window.ran + '|' + self.origin + '|' + (() => { try { localStorage.x; return 'open' } catch (e) { return e.name } })()"));
        Rig origin = Load(html, "sandbox allow-scripts allow-same-origin");
        Assert.Equal("number|https://app.test", origin.Eval("typeof window.ran + '|' + self.origin"));
        Rig meta = Load("<meta http-equiv=content-security-policy content=sandbox>" + html);
        Assert.Equal("number|https://app.test", meta.Eval("typeof window.ran + '|' + self.origin"));
    }

    [Theory]
    [InlineData(null, "http")]
    [InlineData("upgrade-insecure-requests", "https")]
    public void Upgrade_insecure_requests_rewrites_loads_frames_forms_and_own_host_links(string? policy, string scheme)
    {
        // Over http, so that mixed content rules play no part.
        const string page = "http://app.test/";
        var r = new Rig();
        r.Resolver.Add(page, "<script src=http://cdn.test/s.js></script><iframe src=http://frame.test/f></iframe>"
            + "<form id=f action=http://form.test/to></form><a id=a href=http://app.test/next>n</a><a id=b href=http://else.test/>e</a>", "text/html");
        if (policy is not null)
        {
            r.Resolver.Headers(page, Csp(policy));
        }

        foreach (string s in new[] { "http", "https" })
        {
            r.Resolver.Add(s + "://cdn.test/s.js", string.Empty).Add(s + "://frame.test/f", "f", "text/html").Add(s + "://form.test/to?", "to", "text/html")
                .Add(s + "://app.test/next", "n", "text/html").Add(s + "://else.test/", "e", "text/html");
        }

        void Go()
        {
            _ = r.Main.NavigateAsync(new Uri(page));
            r.Settle();
        }

        Go();
        Assert.Contains(scheme + "://cdn.test/s.js", r.Resolver.Requests);
        Assert.Contains(scheme + "://frame.test/f", r.Resolver.Requests);
        r.Script("document.getElementById('f').submit()");
        Assert.Equal(scheme + "://form.test/to?", Url(r.Main));
        Go();
        r.Script("document.getElementById('a').click()");
        Assert.Equal(scheme + "://app.test/next", Url(r.Main));
        Go();
        r.Script("document.getElementById('b').click()");
        Assert.Equal("http://else.test/", Url(r.Main));
    }

    [Theory]
    [InlineData("Content-Security-Policy", "frame-ancestors 'none'")]
    [InlineData("X-Frame-Options", "DENY")]
    [InlineData(null, null)]
    public void A_refused_frame_gets_an_opaque_error_document_and_still_loads(string? header, string? value)
    {
        const string framed = "https://app.test/x";
        Rig r = Load("<iframe src=/ok onload=\"window.loads = (window.loads || 0) + 1\"></iframe>", routes: r =>
        {
            r.Page("/ok", "ok").Page("/x", "x");
            if (header is not null)
            {
                r.Resolver.Headers(framed, new(header, value!));
            }
        });
        r.Script("document.querySelector('iframe').src = '/x'");
        Navigable frame = r.Main.Children[0];
        Assert.Equal("2", r.Eval("String(window.loads)"));
        Assert.Equal(framed, Url(frame));
        Assert.Equal(header is null ? "x" : "", r.Eval("document.body.textContent", frame));
        Assert.Equal(header is null ? "https://app.test" : "null", r.Eval("self.origin", frame));
        Assert.Equal(header is null ? "true" : "false", r.Eval("String(document.querySelector('iframe').contentDocument !== null)"));
    }

    [Fact]
    public void Frame_violations_are_reported()
    {
        const string framed = "https://other.test/x";
        const string seen = "<script>document.addEventListener('securitypolicyviolation', e => window.seen = e.effectiveDirective + ' ' + e.blockedURI)</script>";
        Rig r = Load(seen + "<iframe src=" + framed + "></iframe>", "frame-src 'self'");
        Assert.Equal("frame-src " + framed, r.Eval("window.seen"));
        Rig a = Load("<iframe src=" + framed + "></iframe>", routes: r =>
        {
            r.Page(framed, "x");
            r.Resolver.Headers(framed, Csp("frame-ancestors 'none'; report-uri /r"));
            r.Resolver.Add("https://other.test/r", string.Empty);
        });
        Assert.Contains(a.Resolver.Sent, s => s.Method == "POST" && s.Url.AbsoluteUri == "https://other.test/r"
            && System.Text.Encoding.UTF8.GetString(s.Body.Span).Contains("\"effective-directive\":\"frame-ancestors\"", StringComparison.Ordinal));
    }

    [Fact]
    public void A_worker_upgrades_what_its_page_would()
    {
        var r = new Rig();
        r.Resolver.Add("http://app.test/", "<script>new Worker('data:text/javascript,fetch(\"http://api.test/x\")')</script>", "text/html");
        r.Resolver.Headers("http://app.test/", Csp("upgrade-insecure-requests"));
        _ = r.Main.NavigateAsync(new Uri("http://app.test/"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!r.Resolver.Requests.Any(u => u.EndsWith("api.test/x", StringComparison.Ordinal)) && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            r.Settle();
        }

        Assert.Contains("https://api.test/x", r.Resolver.Requests);
    }
}
