using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Paint, largest contentful paint, layout shift and long task entries.</summary>
public sealed class TimingEntryTests
{
    private static HeadlessPage Load(string html)
    {
        var files = new MapResolver().Add("/index.html", html);
        HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        return page;
    }

    private static string Eval(HeadlessPage page, string script)
    {
        string result = "";
        page.RunOnLoop(() => result = page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
        return result;
    }

    private const string Observe =
        "globalThis.seen = []; const watch = t => new PerformanceObserver(l => seen.push(...l.getEntries())).observe({ type: t, buffered: true });";

    [Fact]
    public void A_loaded_page_has_its_paint_entries_for_late_and_early_readers()
    {
        using HeadlessPage page = Load($"<!DOCTYPE html><script>{Observe} watch('paint');</script><p>Hello");
        Assert.Equal("first-paint,first-contentful-paint", Eval(page, "seen.map(e => e.name).join()"));
        Assert.Equal("2|0", Eval(page, "performance.getEntriesByType('paint').length + '|' + performance.getEntriesByType('largest-contentful-paint').length"));
        Assert.Equal("largest-contentful-paint,layout-shift,longtask,mark,measure,navigation,paint,resource", Eval(page, "PerformanceObserver.supportedEntryTypes.join()"));
    }

    [Fact]
    public void A_page_with_nothing_to_show_has_no_contentful_paint()
    {
        using HeadlessPage page = Load("<!DOCTYPE html><div></div>");
        Assert.Equal("0", Eval(page, "performance.getEntriesByType('paint').length"));
    }

    [Fact]
    public void The_largest_text_or_image_is_reported_to_a_buffered_observer()
    {
        using HeadlessPage page = Load("<!DOCTYPE html><p>small</p><h1 id=big style='font-size:60px'>A much larger heading</h1>");
        Eval(page, Observe + " watch('largest-contentful-paint');");
        page.RunUntilIdle();
        Assert.Equal("big|H1||true", Eval(page, "(e => [e.id, e.element.tagName, e.url, e.size > 1000 && e.renderTime > -1].join('|'))(seen.at(-1))"));
    }

    [Fact]
    public void Content_that_pushes_other_content_down_is_a_layout_shift_and_a_transform_is_not()
    {
        using HeadlessPage page = Load($"<!DOCTYPE html><body style='margin:0'><div id=a style='height:100px;background:red'>moved</div><div id=b style='height:100px'>still</div><script>{Observe} watch('layout-shift');</script>");
        Eval(page, "document.getElementById('a').style.transform = 'translateY(50px)'");
        page.RunUntilIdle();
        Assert.Equal("0", Eval(page, "seen.length"));
        Eval(page, "const d = document.createElement('div'); d.style.height = '60px'; document.body.prepend(d);");
        page.RunUntilIdle();
        Assert.Equal("1|true|false|true", Eval(page, "[seen.length, seen[0].value > 0, seen[0].hadRecentInput, seen[0].sources.some(s => s.node.id === 'a' && s.currentRect.y > s.previousRect.y)].join('|')"));
    }

    // Each look for a shift visits every node: a large page that animates must not be walked in every frame.
    [Fact]
    public void A_large_page_that_changes_in_every_frame_is_looked_at_only_now_and_then()
    {
        const int Frames = 60;
        using HeadlessPage page = Load("<!DOCTYPE html><body style='margin:0'><div id=m style='height:10px;width:10px;background:red'></div>"
            + string.Concat(Enumerable.Repeat("<div></div>", 3000))
            + $"<script>{Observe} watch('layout-shift');</script>");
        Eval(page, "let frame = 0; requestAnimationFrame(function step() { m.style.marginLeft = ++frame * 10 + 'px'; if (frame < " + Frames + ") requestAnimationFrame(step); })");
        page.RunUntilIdle();
        // One entry for each look that found the box somewhere else: about one in nine frames at this size.
        Assert.InRange(int.Parse(Eval(page, "seen.length"), CultureInfo.InvariantCulture), 3, Frames / 4);
        // The last move is seen although nothing is rendered after it.
        Assert.Equal("600", Eval(page, "seen.at(-1).sources[0].currentRect.x"));
    }

    // An element that rises from opacity 0 by an animation alone is painted for the first time then, with no change to the layout.
    [Theory]
    [InlineData("opacity:0;animation:appear 1s 1s forwards")]
    [InlineData("animation:late 2s infinite")]
    public void What_an_animation_fades_in_is_a_paint(string style)
    {
        using HeadlessPage page = Load("<!DOCTYPE html><style>@keyframes appear { to { opacity: 1 } } @keyframes late { 0%, 50% { opacity: 0 } to { opacity: 1 } }</style>"
            + $"<p>small</p><h1 id=big style='font-size:60px;{style}'>A much larger heading</h1>");
        Eval(page, Observe + " watch('largest-contentful-paint');");
        page.AdvanceTime(3000);
        Assert.Equal("big", Eval(page, "seen.at(-1).id"));
    }

    // A transform moves no box in the layout, so the document is not looked at for its frames; Chrome reports nothing for them either.
    [Fact]
    public void A_transform_animation_is_no_reason_to_look_again_and_a_change_beside_it_is()
    {
        using HeadlessPage page = Load("<!DOCTYPE html><style>@keyframes enter { from { transform: translateX(-2000px) } to { transform: none } }</style>"
            + "<p>small</p><h1 id=moved style='font-size:60px;transform:translateX(-2000px);animation:enter 1s 30s forwards'>A much larger heading</h1>"
            + "<div style='width:9px;height:9px;background:red;animation:enter 1s infinite'></div>");
        Eval(page, Observe + " watch('largest-contentful-paint');");
        Assert.Equal("matrix(1, 0, 0, 1, -2000, 0)", Eval(page, "getComputedStyle(moved).transform"));
        page.AdvanceTime(32_000);
        Assert.Equal("none", Eval(page, "String(getComputedStyle(moved).transform).replace('matrix(1, 0, 0, 1, 0, 0)', 'none')"));
        Assert.Equal("P", Eval(page, "seen.at(-1).element.tagName"));

        Eval(page, "document.body.insertAdjacentHTML('beforeend', \"<h2 id=added style='font-size:80px'>Added while the animation runs</h2>\")");
        page.AdvanceTime(500);
        Assert.Equal("added", Eval(page, "seen.at(-1).id"));
    }

    [Fact]
    public void A_task_that_runs_long_is_reported()
    {
        using HeadlessPage page = Load("<!DOCTYPE html><p>x");
        Eval(page, Observe + " watch('longtask');");
        page.RunOnLoop(() => page.Script.Loop.QueueTask(Hosting.TaskSource.Miscellaneous, () => page.Clock.Advance(TimeSpan.FromMilliseconds(80))));
        page.RunUntilIdle();
        Assert.Equal("self|80|window", Eval(page, "(e => [e.name, e.duration, e.attribution[0].containerType].join('|'))(seen.find(e => e.duration >= 50))"));
    }

    [Theory]
    [InlineData(0, "P")]
    [InlineData(2000, "IMG")]
    public void A_picture_with_hardly_any_bytes_is_not_the_largest_paint(int padding, string largest)
    {
        string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='300' height='200'><!--" + new string('x', padding) + "--></svg>";
        var files = new MapResolver().Add("/index.html", "<!DOCTYPE html><img src=i.svg><p>words").Add("/i.svg", svg, "image/svg+xml");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Eval(page, Observe + " watch('largest-contentful-paint');");
        page.RunUntilIdle();
        Assert.Equal(largest, Eval(page, "seen.at(-1).element.tagName"));
    }
}
