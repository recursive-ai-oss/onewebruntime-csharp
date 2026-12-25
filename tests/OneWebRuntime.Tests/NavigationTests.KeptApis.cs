using System;
using RecursiveAI.OneWebRuntime.Cookies;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The Navigation API and <c>cookieStore</c> of a document kept for going back to (the orders are Chrome's).</summary>
public sealed partial class NavigationTests
{
    private const string ApiLog =
        "<script>function at(w) { const n = navigation, a = n.activation; console.log(w + ' ' + n.entries().map(e => new URL(e.url).pathname + new URL(e.url).search).join() +" +
        " ' at ' + n.currentEntry.index + ' ' + a.navigationType + ' ' + (a.from ? new URL(a.from.url).pathname : null) + (n.transition ? ' transition' : '')); }" +
        "navigation.addEventListener('navigateerror', e => console.log('navigateerror ' + e.error.name));" +
        "navigation.addEventListener('navigatesuccess', () => console.log('navigatesuccess'));" +
        "navigation.addEventListener('currententrychange', e => console.log('change ' + e.navigationType));" +
        "cookieStore.addEventListener('change', e => console.log('cookie ' + e.changed.map(c => c.value)));" +
        "addEventListener('pagehide', () => at('pagehide')); addEventListener('pageshow', e => at('pageshow ' + e.persisted));</script>";

    private static Rig WithApis()
    {
        var r = new Rig { KeepsDocuments = true }.Page("/a.html", ApiLog).Page("/b.html", "<p>b</p>").Start();
        r.Go("/a.html");
        return r;
    }

    private static void Back(Rig r, int delta = -1)
    {
        r.ResetLog();
        Assert.Equal(NavigationOutcome.Completed, r.Run(r.Navigable.TraverseAsync(delta)).Outcome);
    }

    [Fact]
    public void A_restored_document_has_its_entries_as_they_are_now_and_tells_of_those_that_went()
    {
        Rig r = WithApis();
        r.Script("history.pushState(null, '', '?1'); history.back()");
        r.Script("window.entry = navigation.currentEntry; window.key = entry.key; window.activation = navigation.activation;" +
            "navigation.entries()[1].ondispose = () => console.log('dispose'); location.href = '/b.html'");
        Back(r);
        Assert.Equal(["pageshow true /a.html,/b.html at 0 traverse /b.html", "dispose"], r.Log);
        r.ResetLog();
        r.Script("console.log(entry === navigation.currentEntry && key === entry.key && activation === navigation.activation)");
        Assert.Equal(["true"], r.Log);
        // The navigation that left the document is over: the next one aborts nothing.
        r.ResetLog();
        r.Script("location.hash = 'h'");
        Assert.Equal(["change push", "navigatesuccess"], r.Log);
    }

    [Fact]
    public void A_document_restored_at_another_of_its_entries_changes_to_it_without_finishing_what_left_it()
    {
        Rig r = WithApis();
        r.Script("history.pushState(null, '', '?1'); location.href = '/b.html'");
        Back(r, -2);
        Assert.Equal(["change traverse", "pageshow true /a.html,/a.html?1,/b.html at 0 traverse /b.html"], r.Log);
    }

    [Fact]
    public void An_intercepted_navigation_is_aborted_by_leaving_and_stays_so()
    {
        Rig r = WithApis();
        r.Script("navigation.onnavigate = e => { if (e.destination.url.endsWith('?i')) e.intercept({ handler: () => new Promise(done => window.done = done) }); };" +
            "navigation.navigate('?i').finished.catch(e => console.log('finished ' + e.name))");
        r.ResetLog();
        r.Script("location.href = '/b.html'");
        Assert.Equal(["navigateerror AbortError", "finished AbortError", "pagehide /a.html,/a.html?i at 1 replace null"], r.Log);
        Back(r);
        r.ResetLog();
        r.Script("done(); at('later')");
        Assert.Equal(["later /a.html,/a.html?i,/b.html at 1 traverse /b.html"], r.Log);
    }

    [Fact]
    public void Cookie_changes_of_the_meantime_are_heard_after_pageshow()
    {
        Rig r = WithApis();
        r.Script("location.href = '/b.html'");
        r.ResetLog();
        r.Script("document.cookie = 'k=1'; document.cookie = 'k=2'");
        Assert.Equal([], r.Log);
        Back(r);
        Assert.Equal(["pageshow true /a.html,/b.html at 0 traverse /b.html", "cookie 1", "cookie 2"], r.Log);
    }

    [Fact]
    public void Changes_to_other_cookies_do_not_crowd_out_those_a_kept_page_is_to_hear_of()
    {
        Rig r = WithApis();
        r.Script("location.href = '/b.html'");
        r.ResetLog();
        r.Script("document.cookie = 'k=1'");
        var elsewhere = new Uri("https://elsewhere.test/");
        for (int i = 0; i < 300; i++)
        {
            r.Navigable.ActiveContext.Host.Cookies.SetFromHeader("o=" + i + "; Path=/", elsewhere, new CookieContext { TopLevelUrl = elsewhere }, r.Clock.UtcNow);
        }

        Back(r);
        Assert.Equal(["pageshow true /a.html,/b.html at 0 traverse /b.html", "cookie 1"], r.Log);
    }
}
