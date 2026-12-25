using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>A platform object refers to its script object itself: what that must cost and who must not get it.</summary>
public sealed class WrapperTests
{
    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    private static HeadlessPage Open(string html = "<p id=p class=a></p>")
    {
        HeadlessPage page = Pages.Open(new MapResolver(), html);
        page.RunUntilIdle();
        return page;
    }

    // Each link goes from a wrapper to the next object's, and on to it through a reference one .NET object holds to another. With the wrappers
    // only in weak tables a collection takes quadratic time: four times as long for twice the links.
    [Theory]
    [InlineData("document.createElement('div')", "c.classList.n")]
    [InlineData("document.createElement('div')", "c.style.n")]
    [InlineData("document.createElement('div')", "c.childNodes.n")]
    [InlineData("new URL('https://a.test/?q=1')", "c.searchParams.n")]
    [InlineData("new AbortController()", "c.signal.n")]
    public void A_chain_of_linked_objects_is_collected_in_linear_time(string make, string link)
    {
        double shorter = Collect(make, link, 2000);
        double longer = Collect(make, link, 4000);
        Assert.True(longer < 500 + 2 * shorter, $"2000 links: {shorter:F0} ms, 4000 links: {longer:F0} ms");
    }

    private static double Collect(string make, string link, int count)
    {
        using HeadlessPage page = Open();
        Eval(page, $"var h = {make}; (() => {{ let c = h; for (let i = 0; i < {count}; i++) {{ const x = {make}; {link} = x; c = x; }} }})()");
        double best = double.MaxValue;
        for (int i = 0; i < 2; i++)
        {
            var watch = Stopwatch.StartNew();
            GC.Collect();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }

        Assert.Equal(count.ToString(), Eval(page, $"(() => {{ let c = h, i = 0; while ((c = {link}) !== undefined) i++; return i }})()"));
        return best;
    }

    [Fact]
    public void An_isolated_world_and_the_page_never_get_each_others_script_object()
    {
        using HeadlessPage page = Open();
        page.RunOnLoop(() =>
        {
            var world = page.Script.GetOrCreateIsolatedWorld("host");
            var body = page.Script.DocumentObject!.Body!;
            var list = ((Dom.Element)body.FirstChild!).ClassList;
            foreach (PlatformObject value in new PlatformObject[] { list, new Dom.DocumentFragment() })
            {
                // The world asks first, so it must not take the place the page reads.
                JsObject mine = world.Wrap(value).AsObject!;
                JsObject pages = page.Script.MainWorld.Wrap(value).AsObject!;
                Assert.NotSame(mine, pages);
                Assert.Same(mine, world.Wrap(value).AsObject);
                Assert.Same(pages, page.Script.MainWorld.Wrap(value).AsObject);
            }

            return true;
        });
    }

    [Fact]
    public void A_page_of_another_origin_never_gets_the_script_object_of_the_first()
    {
        using HeadlessPage first = Open();
        var files = new MapResolver().Add("/index.html", "<p></p>");
        using HeadlessPage second = HeadlessPage.Load(new Uri("https://other.test/index.html"), new HeadlessOptions { Resolver = files });
        second.RunUntilIdle();

        var (list, body, ofList, ofBody) = first.RunOnLoop(() =>
        {
            var body = first.Script.DocumentObject!.Body!;
            var list = ((Dom.Element)body.FirstChild!).ClassList;
            return (list, body, first.Script.MainWorld.Wrap(list).AsObject!, first.Script.MainWorld.Wrap(body).AsObject!);
        });
        second.RunOnLoop(() =>
        {
            Assert.NotSame(ofList, second.Script.MainWorld.Wrap(list).AsObject);
            Assert.NotSame(ofBody, second.Script.MainWorld.Wrap(body).AsObject);
            return true;
        });
        first.RunOnLoop(() =>
        {
            Assert.Same(ofList, first.Script.MainWorld.Wrap(list).AsObject);
            Assert.Same(ofBody, first.Script.MainWorld.Wrap(body).AsObject);
            return true;
        });
    }

    [Fact]
    public void A_removed_frame_whose_nodes_were_dropped_is_collected()
    {
        using HeadlessPage page = Open("<body></body>");
        WeakReference frame = AddAndRemoveFrame(page);
        // A later frame's release empties what the engine still cached of the first one.
        AddAndRemoveFrame(page);
        for (int i = 0; i < 4 && frame.IsAlive; i++)
        {
            page.RunUntilIdle();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(frame.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddAndRemoveFrame(HeadlessPage page)
    {
        Eval(page, "var f = document.createElement('iframe'); document.body.appendChild(f); (() => { const e = f.contentDocument.createElement('i'); e.classList.add('x'); document.body.appendChild(e).remove(); })()");
        page.RunUntilIdle();
        WeakReference context = page.RunOnLoop(() => new WeakReference(page.Navigable.Children.Single().ActiveContext));
        Eval(page, "f.remove(); f = null");
        page.RunUntilIdle();
        return context;
    }

    // The object keeps the first script object made for it, and through it that script object's realm, so one kept for the life of the process
    // would keep the first page and hand its script objects to later ones.
    [Fact]
    public void No_platform_object_is_kept_in_a_static_field()
    {
        var fields = typeof(PlatformObject).Assembly.GetTypes()
            .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(field => typeof(PlatformObject).IsAssignableFrom(field.FieldType))
            .Select(field => field.DeclaringType!.Name + "." + field.Name);
        Assert.Empty(fields);
    }
}
