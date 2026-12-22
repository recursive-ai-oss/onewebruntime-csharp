using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>A headless page navigates by itself: links, <c>location</c> and history across documents load the next document into the same page.</summary>
public sealed class NavigationHeadlessTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    private const string First = "<!doctype html><body style='margin:0'>" +
        "<a id=l href='/b.html' style='position:absolute;left:10px;top:10px;width:80px;height:30px'>go</a>" +
        "<script>console.log('a'); addEventListener('pagehide', () => console.log('a pagehide'));</script>";

    private const string Second = "<!doctype html><body style='margin:0'><div id=b style='width:50px;height:20px'>b</div>" +
        "<script>console.log('b'); addEventListener('pageshow', () => console.log('b pageshow'));</script>";

    [Fact]
    public void A_click_on_a_link_loads_the_next_document_into_the_page_with_its_layout()
    {
        var files = new MapResolver().Add("/b.html", Second);
        using HeadlessPage page = Pages.Open(files, First);
        Assert.Equal("a", Log(page));
        page.Interact(i => i.ClickAt(20, 20));
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
        Assert.Equal("a,a pagehide,b,b pageshow", Log(page));
        Assert.Equal("50", Eval(page, "String(document.getElementById('b').getBoundingClientRect().width)"));
        Assert.True(page.View.ViewportWidth > 0);
        Assert.Equal(2, page.Navigable.HistoryLength);
        Assert.Same(page.Script, page.Navigable.ActiveContext);
    }

    [Fact]
    public void History_back_returns_to_the_first_document_and_forward_to_the_second()
    {
        var files = new MapResolver().Add("/b.html", Second);
        using HeadlessPage page = Pages.Open(files, First);
        Eval(page, "location.href = '/b.html'");
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
        Eval(page, "history.back()");
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/index.html", page.Url.AbsoluteUri);
        Assert.Equal("a,a pagehide,b,b pageshow,a", Log(page));
        Eval(page, "history.forward()");
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
    }

    [Fact]
    public void A_policy_that_takes_a_link_over_keeps_the_page_where_it_is()
    {
        var files = new MapResolver().Add("/b.html", Second);
        var policy = new Taker();
        files.Add("/index.html", First);
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, NavigationPolicy = policy });
        page.Interact(i => i.ClickAt(20, 20));
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/index.html", page.Url.AbsoluteUri);
        Assert.Equal(["https://headless.test/b.html"], policy.Taken);
    }

    [Fact]
    public void A_redirect_by_script_while_the_first_document_loads_shows_the_target_with_the_init_scripts()
    {
        var files = new MapResolver().Add("/b.html", "<script>console.log('b ' + window.injected)</script>");
        files.Add("/index.html", "<script>location.href = '/b.html'</script>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, InitScripts = ["window.injected = location.pathname"] });
        page.RunUntilIdle();
        Assert.Equal("https://headless.test/b.html", page.Url.AbsoluteUri);
        Assert.Equal("b /b.html", Log(page));
        Assert.Equal(1, page.Navigable.HistoryLength);
    }

    [Fact]
    public void Steps_queued_behind_a_navigation_run_in_the_document_it_loads()
    {
        var files = new MapResolver().Add("/b.html", Second);
        using HeadlessPage page = Pages.Open(files, First);
        _ = page.Navigable.NavigateAsync(new System.Uri(Pages.Root, "b.html"));
        Assert.Equal("https://headless.test/b.html", Eval(page, "location.href"));
    }

    private sealed class Taker : RecursiveAI.OneWebRuntime.Host.INavigationPolicy
    {
        public System.Collections.Generic.List<string> Taken { get; } = [];

        public RecursiveAI.OneWebRuntime.Host.NavigationDecision Decide(RecursiveAI.OneWebRuntime.Host.NavigationRequest request)
        {
            Taken.Add(request.Url.AbsoluteUri);
            return RecursiveAI.OneWebRuntime.Host.NavigationDecision.Handled;
        }
    }
}
