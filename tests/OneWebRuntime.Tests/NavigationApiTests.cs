using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public class NavigationApiTests
{
    // Every navigation event, in the order it comes, with what a router reads.
    private const string Log =
        "window.log = [];" +
        "navigation.addEventListener('navigate', e => log.push('navigate ' + e.navigationType + ' ' + new URL(e.destination.url).pathname + new URL(e.destination.url).hash" +
        "  + (e.hashChange ? ' hash' : '') + (e.canIntercept ? '' : ' fixed') + (e.info === undefined ? '' : ' ' + e.info)));" +
        "navigation.addEventListener('currententrychange', e => log.push('change ' + e.navigationType + ' from ' + e.from.index + ' to ' + navigation.currentEntry.index));" +
        "navigation.addEventListener('navigatesuccess', () => log.push('success'));" +
        "navigation.addEventListener('navigateerror', e => log.push('error ' + e.error.name));" +
        "addEventListener('popstate', () => log.push('popstate'));" +
        "function watch(r) { r.committed.then(e => log.push('committed ' + e.index), e => log.push('committed! ' + e.name));" +
        "  r.finished.then(e => log.push('finished ' + e.index), e => log.push('finished! ' + e.name)); }";

    private static TargetNavigationTests.Rig Start(string html = "<p id=x>")
    {
        var r = new TargetNavigationTests.Rig().Start(html);
        r.Script(Log);
        return r;
    }

    private static string Take(TargetNavigationTests.Rig r) => r.Eval("log.splice(0).join('; ')");

    [Fact]
    public void Entries_follow_the_history()
    {
        var r = Start();
        Assert.Equal("1 0 false false", r.Eval("[navigation.entries().length, navigation.currentEntry.index, navigation.canGoBack, navigation.canGoForward].join(' ')"));
        Assert.Equal("replace null true", r.Eval("[navigation.activation.navigationType, String(navigation.activation.from), navigation.activation.entry === navigation.currentEntry].join(' ')"));
        r.Script("window.first = navigation.currentEntry; history.pushState({n: 1}, '', '/a')");
        Assert.Equal("navigate push /a; change push from 0 to 1; success", Take(r));
        r.Script("window.a = navigation.currentEntry; a.ondispose = () => log.push('dispose'); history.replaceState(null, '', '/b')");
        Assert.Equal("navigate replace /b; change replace from -1 to 1; dispose; success", Take(r));
        Assert.Equal("true true false 1", r.Eval(
            "[navigation.currentEntry.key === a.key, navigation.currentEntry.id !== a.id, navigation.currentEntry === a, navigation.entries().length - 1].join(' ')"));
        Assert.Equal("true /b", r.Eval("[navigation.entries()[0] === first, new URL(navigation.currentEntry.url).pathname].join(' ')"));
    }

    [Fact]
    public void State_is_kept_apart_from_history_state()
    {
        var r = Start();
        r.Script("navigation.updateCurrentEntry({state: {n: 2}}); history.scrollRestoration = 'manual'");
        Assert.Equal("change null from 0 to 0", Take(r));
        Assert.Equal("2 null", r.Eval("navigation.currentEntry.getState().n + ' ' + history.state"));
        r.Script("watch(navigation.navigate('#s', {state: 'S', info: 'I'}))");
        Assert.Equal("navigate push /#s hash I; change push from 0 to 1; popstate; success; committed 1; finished 1", Take(r));
        r.Script("location.hash = 't'");
        Assert.Equal("S", r.Eval("navigation.currentEntry.getState()"));
        Assert.Throws<RecursiveAI.OneEcma.JsException>(() => r.Eval("navigation.updateCurrentEntry({state: () => 1})"));
    }

    [Fact]
    public void Traversals_tell_and_settle()
    {
        var r = Start();
        r.Script("history.pushState(null, '', '/a'); history.pushState(null, '', '/b')");
        r.Script("log.length = 0");
        r.Script("watch(navigation.back({info: 'i'}))");
        Assert.Equal("navigate traverse /a i; change traverse from 2 to 1; committed 1; success; finished 1; popstate", Take(r));
        r.Script("watch(navigation.traverseTo(navigation.entries()[2].key))");
        Assert.Contains("change traverse from 1 to 2", Take(r));
        r.Script("watch(navigation.forward())");
        Assert.Equal("committed! InvalidStateError; finished! InvalidStateError", Take(r));
        r.Script("watch(navigation.traverseTo('nothing'))");
        Assert.Equal("committed! InvalidStateError; finished! InvalidStateError", Take(r));
        r.Script("history.back()");
        Assert.StartsWith("navigate traverse /a", Take(r));
    }

    [Fact]
    public void A_traversal_can_be_refused()
    {
        var r = Start();
        r.Script("history.pushState(null, '', '/a')");
        r.Script("log.length = 0; navigation.addEventListener('navigate', e => e.preventDefault(), {once: true}); watch(navigation.back())");
        Assert.Equal("navigate traverse /; error AbortError; committed! AbortError; finished! AbortError", Take(r));
        Assert.Equal("/a 1", r.Eval("location.pathname + ' ' + navigation.currentEntry.index"));
    }

    [Theory]
    [InlineData("navigation.navigate('/to')")]
    [InlineData("location.assign('/to')")]
    [InlineData("location.href = '/to'")]
    [InlineData("const a = document.createElement('a'); a.href = '/to'; document.body.append(a); a.click()")]
    [InlineData("const f = document.createElement('form'); f.action = '/to'; f.method = 'post'; document.body.append(f); f.submit()")]
    public void An_intercepted_navigation_stays_in_the_document(string go)
    {
        var r = Start();
        r.Script("window.marker = 1; navigation.addEventListener('navigate', e => { if (e.canIntercept) e.intercept({handler: async () => log.push('handler ' + location.pathname)}); });" + go);
        Assert.Equal("navigate push /to; change push from 0 to 1; handler /to; success", Take(r).Replace("/to? ", "/to ", StringComparison.Ordinal).Replace("/to?", "/to", StringComparison.Ordinal));
        Assert.Equal("1", r.Eval("String(marker)"));
        Assert.Single(r.Resolver.Sent);
    }

    [Fact]
    public void A_form_post_carries_its_data_and_source()
    {
        var r = Start("<form method=post action=/to><input name=n value=v><button id=b>b</button></form>");
        r.Script("navigation.onnavigate = e => { window.seen = [e.formData.get('n'), e.sourceElement.id, e.userInitiated].join(); e.preventDefault(); }; b.click()");
        Assert.Equal("v,b,false", r.Eval("seen"));
        Assert.Single(r.Resolver.Sent);
    }

    [Fact]
    public void A_canceled_navigation_loads_nothing()
    {
        var r = Start();
        r.Script("navigation.addEventListener('navigate', e => e.preventDefault()); watch(navigation.navigate('/to'))");
        Assert.Equal("navigate push /to; error AbortError; committed! AbortError; finished! AbortError", Take(r));
        r.Script("location.href = '/to'; location.hash = 'h'; history.pushState(null, '', '/p'); location.reload()");
        Assert.DoesNotContain("change", Take(r));
        Assert.Single(r.Resolver.Sent);
        Assert.Equal("https://app.test/", r.Eval("location.href"));
    }

    [Fact]
    public void Window_open_of_a_fragment_stays_in_the_document()
    {
        var r = Start();
        r.Script("window.marker = 1; window.open('#f', '_self')");
        Assert.Equal("navigate push /#f hash; change push from 0 to 1; popstate; success", Take(r));
        Assert.Equal("1", r.Eval("String(marker)"));
        Assert.Single(r.Resolver.Sent);
    }

    [Fact]
    public void An_intercepted_traversal_commits_later_and_then_fires_popstate()
    {
        var r = Start();
        r.Script("history.pushState(null, '', '/a')");
        r.Script("log.length = 0; navigation.addEventListener('navigate', e => e.intercept()); watch(navigation.back()); log.push('asked ' + location.pathname)");
        Assert.Equal("asked /a; navigate traverse /; change traverse from 1 to 0; committed 0; success; finished 0; popstate", Take(r));
    }

    [Fact]
    public void A_failing_handler_is_a_navigate_error()
    {
        var r = Start();
        r.Script("navigation.addEventListener('navigate', e => e.intercept({handler: () => Promise.reject(new TypeError('no'))}), {once: true});" +
            "watch(navigation.navigate('/to')); navigation.transition.finished.catch(e => log.push('transition ' + e.name))");
        string log = Take(r);
        Assert.Contains("error TypeError", log);
        Assert.Contains("finished! TypeError", log);
        Assert.Contains("transition TypeError", log);
        Assert.Equal("null", r.Eval("String(navigation.transition)"));
    }

    [Fact]
    public void A_newer_navigation_aborts_the_one_under_way()
    {
        var r = Start();
        r.Script("navigation.addEventListener('navigate', e => { window.signal ??= e.signal; e.intercept({handler: () => new Promise(done => window.done ??= done)}); });" +
            "watch(navigation.navigate('/1'))");
        Assert.Equal("navigate push /1; change push from 0 to 1; committed 1", Take(r));
        Assert.Equal("push 0", r.Eval("navigation.transition.navigationType + ' ' + navigation.transition.from.index"));
        r.Script("history.pushState(null, '', '/2')");
        Assert.Equal("error AbortError; navigate push /2; change push from 1 to 2; finished! AbortError", Take(r));
        Assert.Equal("true", r.Eval("String(signal.aborted)"));
        r.Script("window.stop()");
        Assert.Equal("error AbortError", Take(r));
    }

    [Fact]
    public void A_precommit_handler_runs_before_the_url_changes_and_can_redirect()
    {
        var r = Start();
        r.Script("navigation.addEventListener('navigate', e => e.intercept({precommitHandler: async c => { log.push('precommit ' + location.pathname); c.redirect('/else', {state: 5}); " +
            "c.addHandler(async () => log.push('added')); }, handler: async () => log.push('handler')}), {once: true}); watch(navigation.navigate('/to'))");
        string log = Take(r);
        Assert.StartsWith("navigate push /to; precommit /; change push from 0 to 1", log);
        Assert.Contains("handler; added", log);
        Assert.Contains("success", log);
        Assert.Equal("/else 5", r.Eval("location.pathname + ' ' + navigation.currentEntry.getState()"));
    }

    [Fact]
    public void Intercept_is_refused_where_it_cannot_work()
    {
        var r = Start();
        r.Script("window.errors = []; const attempt = e => { try { e.intercept(); errors.push('ok'); } catch (x) { errors.push(x.name); } };" +
            "navigation.addEventListener('navigate', e => { attempt(e); window.event1 = e; e.preventDefault(); attempt(e); }); location.href = 'https://other.example/'");
        r.Script("attempt(event1); attempt(new NavigateEvent('navigate', {destination: event1.destination, signal: event1.signal, canIntercept: true}))");
        Assert.Equal("SecurityError InvalidStateError InvalidStateError SecurityError", r.Eval("errors.join(' ')"));
    }

    [Fact]
    public void Another_document_reads_the_entries_the_state_and_how_it_was_reached()
    {
        var r = Start();
        r.Page("/next", "<p>next");
        r.Script("navigation.updateCurrentEntry({state: 'one'}); navigation.navigate('/next', {state: 'two'})");
        Assert.Equal("2 1 two push 0 one false", r.Eval(
            "[navigation.entries().length, navigation.currentEntry.index, navigation.currentEntry.getState(), navigation.activation.navigationType," +
            " navigation.activation.from.index, navigation.entries()[0].getState(), navigation.entries()[0].sameDocument].join(' ')"));
        r.Script("window.key = navigation.currentEntry.key; location.reload()");
        Assert.Equal("2 two reload", r.Eval("[navigation.entries().length, navigation.currentEntry.getState(), navigation.activation.navigationType].join(' ')"));
        r.Script("navigation.back()");
        Assert.Equal("0 one traverse 2", r.Eval("[navigation.currentEntry.index, navigation.currentEntry.getState(), navigation.activation.navigationType, navigation.entries().length].join(' ')"));
    }

    [Fact]
    public void Another_origin_is_not_among_the_entries()
    {
        var r = Start();
        r.Page("https://other.example/", "<p>other");
        r.Script("location.href = 'https://other.example/'");
        Assert.Equal("1 0 null false", r.Eval("[navigation.entries().length, navigation.currentEntry.index, String(navigation.activation.from), navigation.canGoBack].join(' ')"));
    }

    [Fact]
    public void A_listener_that_navigates_again_does_not_recurse_forever()
    {
        var r = Start();
        r.Script("let n = 0; navigation.addEventListener('navigate', () => history.pushState(null, '', '/' + ++n)); history.pushState(null, '', '/go')");
        // The sixteenth event in a row is not fired, so the navigation before it is the one that happens.
        Assert.Equal("/15", r.Eval("location.pathname"));
    }

    [Fact]
    public void An_opaque_document_has_no_entries()
    {
        var r = new TargetNavigationTests.Rig()
            .Page("/f", "<script>history.pushState(null, '', '#x'); parent.postMessage([navigation.entries().length, navigation.currentEntry].join(), '*')</script>")
            .Start("<script>onmessage = e => window.got = e.data;</script><iframe sandbox=allow-scripts src=/f></iframe>");
        Assert.Equal("0,", r.Eval("got"));
    }
}
