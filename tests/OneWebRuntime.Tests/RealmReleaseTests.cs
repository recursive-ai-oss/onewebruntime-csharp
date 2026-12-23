using System;
using System.Globalization;
using System.Linq;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;
using Rig = RecursiveAI.OneWebRuntime.Tests.TargetNavigationTests.Rig;

namespace RecursiveAI.OneWebRuntime.Tests;

// Reads the memory of the whole process, so nothing runs beside it.
[CollectionDefinition(nameof(RealmReleaseTests), DisableParallelization = true)]
#pragma warning disable CA1711 // xunit names these so.
public sealed class RealmReleaseCollection;
#pragma warning restore CA1711

/// <summary>Removed frames, documents navigated away from and closed windows give their memory back.</summary>
[Collection(nameof(RealmReleaseTests))]
public sealed class RealmReleaseTests(ITestOutputHelper output)
{
    // Uses what commonly registers something outside the document, and reads what belongs to the page around it.
    private const string Child = "<p id=p>child</p><script>window.kept = () => 'kept ' + location.pathname; parent.postMessage(1, '*');"
        + "addEventListener('message', () => {}); setInterval(() => {}, 1000); requestAnimationFrame(() => {}); Promise.resolve().then(() => {});"
        + "new MutationObserver(() => {}).observe(p, { attributes: true }); new BroadcastChannel('c').onmessage = () => {};"
        + "matchMedia('(width > 1px)').onchange = () => {}; new ResizeObserver(() => {}).observe(p); addEventListener('storage', () => {});"
        + "localStorage.length; navigator.userAgent; history.length; new AbortController(); crypto.randomUUID(); navigator.serviceWorker?.ready.then(() => {}); navigator.credentials; fetch('/nothing').catch(() => {});"
        + "try { parent.location.href; parent.navigator.userAgent; parent.document.body.classList.length; parent.localStorage.length; parent.history.length } catch {}</script>";

    // Megabytes of managed memory each repetition leaves behind, after a warm-up.
    private double Growth(string what, Rig r, Action once)
    {
        const int Warm = 20, Measured = 100;
        for (int i = 0; i < Warm; i++)
        {
            once();
        }

        long before = Collect(r);
        for (int i = 0; i < Measured; i++)
        {
            once();
        }

        double each = (Collect(r) - before) / (double)Measured / (1024 * 1024);
        output.WriteLine(what + ": " + each.ToString("F3", CultureInfo.InvariantCulture) + " MB each");
        return each;
    }

    private static long Collect(Rig r)
    {
        r.Opened.Clear();
        r.Closed.Clear();
        r.Resolver.Sent.Clear();
        r.Resolver.Requests.Clear();
        r.Settle();
        for (int i = 0; i < 2; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static Rig Load(string origin)
    {
        var r = new Rig { AllowsPopups = true }.Page(origin + "/a", Child).Page(origin + "/b", Child);
        return r.Start("<body></body>");
    }

    [Fact]
    public void A_document_of_a_stopped_engine_closes()
    {
        Rig r = Load("https://app.test");
        r.Script("window.w = window.open('/a')");
        r.Settle();
        Navigation.Navigable popup = r.Opened[^1].Window;
        popup.ActiveContext.GetOrCreateIsolatedWorld("tool");
        Assert.Same(r.Main.ActiveContext.Engine, popup.ActiveContext.Engine);
        r.Main.ActiveContext.Engine.Terminate();
        popup.Close();
        r.Main.Close();
    }

    [Fact]
    public void What_is_still_held_of_a_removed_frame_works_as_before()
    {
        Rig r = new Rig().Page("/a", "<p id=p onclick='parent.clicked = true'>text</p><script>let n = 0; window.fn = () => ++n; window.ev = s => eval(s);"
            + "window.make = () => new Event('made').type; window.later = () => Promise.resolve().then(() => { parent.ran = true });"
            + "window.fail = () => { throw new TypeError('from the frame') }; window.obj = { at: location.pathname }</script>")
            .Start("<iframe src=/a></iframe>");
        ScriptingContext child = r.Main.Children[0].ActiveContext;
        Hosting.ScriptWorld world = child.GetOrCreateIsolatedWorld("tool");
        r.Script("const w = frames[0]; window.held = { fn: w.fn, ev: w.ev, make: w.make, later: w.later, fail: w.fail, obj: w.obj, p: w.document.getElementById('p'), doc: w.document }");
        Assert.Equal("1", r.Eval("String(held.fn())"));
        r.Script("document.querySelector('iframe').remove()");
        Assert.True(child.JsRealm.IsReleased);
        Assert.True(world.Realm.Js.IsReleased);
        Assert.False(child.RunClassicScript("parent.ran = true", "after.js"));
        Assert.Throws<InvalidOperationException>(() => world.Evaluate("1"));
        Assert.Throws<InvalidOperationException>(() => child.GetOrCreateIsolatedWorld("other"));
        Assert.Equal("2|3|made|/a|text|true", r.Eval("[held.fn(), held.ev('1 + 2'), held.make(), held.obj.at, held.p.textContent, held.doc.body.contains(held.p)].join('|')"));
        Assert.Equal("TypeError from the frame", r.Eval("try { held.fail() } catch (e) { e.name + ' ' + e.message }"));
        // Its jobs never run, and a handler in its markup is not compiled.
        r.Script("held.later(); held.p.click()");
        Assert.Equal("undefined undefined", r.Eval("window.ran + ' ' + window.clicked"));
    }

    [Theory]
    [InlineData("https://app.test")]
    [InlineData("https://other.test")]
    public void A_frame_can_remove_itself_and_go_on(string origin)
    {
        Rig r = Load(origin);
        r.Page(origin + "/self", "<script>const up = parent; frameElement; onmessage = null; up.postMessage('before', '*');"
            + "addEventListener('load', () => { up.postMessage('remove', '*') })</script>");
        r.Script("window.seen = []; addEventListener('message', e => { seen.push(e.data); if (e.data === 'remove') document.querySelector('iframe').remove() })");
        r.Script("const f = document.createElement('iframe'); f.src = '" + origin + "/self'; document.body.append(f)");
        Assert.Equal("before,remove 0", r.Eval("seen + ' ' + frames.length"));
        if (origin == "https://app.test")
        {
            // Removed by a script of its own that is still running.
            r.Page(origin + "/now", "<script>const up = parent, me = frameElement; me.remove(); up.after = [1, 2].map(x => x * 2).join() + ' ' + (window.parent === null) + new Event('e').type</script>");
            r.Script("const g = document.createElement('iframe'); g.src = '/now'; document.body.append(g)");
            Assert.Equal("2,4 truee 0", r.Eval("after + ' ' + frames.length"));
        }
    }

    [Fact]
    public void Closing_a_window_of_another_origin_closes_that_window()
    {
        Rig r = Load("https://other.test");
        r.Activate();
        r.Script("window.w = window.open('https://other.test/a')");
        r.Script("w.close()");
        Assert.Equal(r.Opened.Select(o => o.Window), r.Closed);
        Assert.False(r.Main.IsClosed);
    }

    [Theory]
    [InlineData("https://app.test")]
    [InlineData("https://other.test")]
    public void Removed_frames_do_not_add_up(string origin)
    {
        Rig r = Load(origin);
        double each = Growth("frame " + origin, r, () =>
        {
            r.Script("window.f = document.createElement('iframe'); f.src = '" + origin + "/a'; document.body.append(f)");
            Assert.Single(r.Main.Children).ActiveContext.GetOrCreateIsolatedWorld("tool").Evaluate("window.seen = document.body.textContent");
            r.Script("f.contentWindow.parent; f.remove(); window.f = null");
        });
        Assert.True(each < 0.1, each.ToString("F3", CultureInfo.InvariantCulture) + " MB each");
    }

    [Theory]
    [InlineData("https://app.test")]
    [InlineData("https://other.test")]
    public void Navigating_a_frame_does_not_add_up(string origin)
    {
        Rig r = Load(origin);
        r.Script("window.f = document.createElement('iframe'); document.body.append(f)");
        int n = 0;
        double each = Growth("navigation " + origin, r, () => r.Script("f.src = '" + origin + (++n % 2 == 0 ? "/a'" : "/b'")));
        Assert.True(each < 0.1, each.ToString("F3", CultureInfo.InvariantCulture) + " MB each");
    }

    [Theory]
    [InlineData("https://app.test")]
    [InlineData("https://other.test")]
    public void Closed_windows_do_not_add_up(string origin)
    {
        Rig r = Load(origin);
        double each = Growth("window " + origin, r, () =>
        {
            r.Activate();
            r.Script("window.w = window.open('" + origin + "/a')");
            Assert.Single(r.Opened);
            r.Script("w.close(); window.w = null");
            r.Opened.Clear();
        });
        Assert.True(each < 0.1, each.ToString("F3", CultureInfo.InvariantCulture) + " MB each");
    }
}
