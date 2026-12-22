using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;
using RecursiveAI.OneWebRuntime.Observers;
using Xunit;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A page on the real event loop with a manual host context and clock, laid out by OneRender. Frames run when the test says so.</summary>
internal sealed class LayoutEnv
{
    public LayoutEnv(string html, double width = 800, double height = 600, double dpr = 1, bool layout = true, double screenX = 0, double screenY = 0, double clockStartMs = 0)
    {
        Clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Clock.Advance(TimeSpan.FromMilliseconds(clockStartMs));
        Host = new ManualSynchronizationContext();
        Console = new RecordingConsole();
        var media = new MediaEnvironment();
        Factory = new OneRenderLayoutFactory { ViewportWidth = width, ViewportHeight = height, DevicePixelRatio = dpr, ScreenOffsetX = screenX, ScreenOffsetY = screenY, Fonts = OneRender.Image.FontProviders.CreateDefault(), Media = media };
        var host = new WebHost
        {
            Clock = Clock,
            Scheduler = Clock,
            Console = Console,
            SynchronizationContext = Host,
            Layout = layout ? Factory : null,
            Media = media,
        };
        MutableDocument = MutableDocument.Parse(html);
        Page = new ScriptingContext(host, new Uri("https://app.test/index.html"), MutableDocument);
        Document = (Document)Page.Dom!.Wrap(MutableDocument.Root)!;
        Page.Dom.MakeCurrent();
        if (layout)
        {
            // The provider is made on first use; a test that drives it through the factory needs it to exist.
            _ = Window.InnerWidth;
        }
    }

    public ManualClock Clock { get; }

    public ManualSynchronizationContext Host { get; }

    public RecordingConsole Console { get; }

    public OneRenderLayoutFactory Factory { get; }

    public MutableDocument MutableDocument { get; }

    public ScriptingContext Page { get; }

    public Document Document { get; }

    public Window Window => Page.WindowObject;

    public Element Id(string id) => Document.GetElementById(id)!;

    /// <summary>One frame: the host's rendering opportunity, then every task it queued.</summary>
    public void Frame()
    {
        Clock.Advance(TimeSpan.FromMilliseconds(16));
        Clock.RunFrame();
        Host.RunUntilEmpty();
    }

    /// <summary>Runs <paramref name="steps"/> as a task, with its checkpoint and commit.</summary>
    public void Task(Action steps)
    {
        Page.Loop.QueueTask(TaskSource.DomManipulation, steps);
        Host.RunUntilEmpty();
    }

    public sealed class Listener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event e) => handler(e);
    }
}

public sealed class LayoutQueryTests
{
    private const string Boxes = """
        <!doctype html><html><head><style>
        html,body{margin:0;padding:0}
        #a{margin:10px;padding:5px;border:2px solid #000;width:100px;height:50px}
        #pos{position:relative;left:7px;top:3px;width:40px;height:20px}
        #inner{position:absolute;left:4px;top:6px;width:10px;height:10px}
        </style></head><body>
        <div id=a></div>
        <div id=pos><div id=inner></div></div>
        </body></html>
        """;

    [Fact(Skip = "Needs a OneRender later than 1.9.0, which can scroll only when needed and centre; on 1.9.0 the element is scrolled the least distance into view.")]
    public void Scroll_into_view_if_needed_leaves_what_is_in_sight_and_centres_what_is_not()
    {
        var env = new LayoutEnv("<body style='margin:0'><div id=s style='height:200px;overflow:hidden'><div id=a style='height:40px'></div><div style='height:460px'></div><div id=b style='height:40px'></div><div style='height:500px'></div></div></body>");
        Element scroller = env.Id("s");
        env.Page.RunClassicScript("document.getElementById('a').scrollIntoViewIfNeeded()", "test.js");
        Assert.Equal(0, scroller.ScrollTop);
        env.Page.RunClassicScript("document.getElementById('b').scrollIntoViewIfNeeded()", "test.js");
        Assert.Equal(420, scroller.ScrollTop);
    }

    [Fact]
    public void Rectangles_and_offset_client_metrics_follow_the_box_model()
    {
        var env = new LayoutEnv(Boxes);
        Element a = env.Id("a");
        DOMRect r = a.GetBoundingClientRect();
        Assert.Equal((10, 10, 114, 64), (r.X, r.Y, r.Width, r.Height));
        Assert.Equal((124, 74), (r.Right, r.Bottom));
        DOMRectList list = a.GetClientRects();
        Assert.Equal(1u, list.Length);
        Assert.Equal(114, list[0]!.Width);
        var h = (HTMLElement)a;
        Assert.Equal((114, 64, 10, 10), (h.OffsetWidth, h.OffsetHeight, h.OffsetLeft, h.OffsetTop));
        Assert.Equal((110, 60, 2, 2), (a.ClientWidth, a.ClientHeight, a.ClientLeft, a.ClientTop));
        Assert.Equal((110, 60), (a.ScrollWidth, a.ScrollHeight));
        Assert.Equal(1.0, a.CurrentCSSZoom);
        Assert.Same(env.Document.Body, h.OffsetParent);
    }

    [Fact]
    public void Current_css_zoom_is_the_product_of_the_zoom_of_the_element_and_its_ancestors()
    {
        var env = new LayoutEnv("<!doctype html><body style='margin:0'><div id=a style='zoom:2;width:50px;height:10px'><div id=b style='zoom:1.5;width:10px;height:10px'></div></div><div id=n style='display:none'></div></body>");
        Assert.Equal("2", env.Window.GetComputedStyle(env.Id("a")).GetPropertyValue("zoom"));
        Assert.Equal(2.0, env.Id("a").CurrentCSSZoom);
        Assert.Equal(3.0, env.Id("b").CurrentCSSZoom);
        // CSSOM View: an element without a box reports 1.
        Assert.Equal(1.0, env.Id("n").CurrentCSSZoom);
    }

    [Fact]
    public void A_positioned_ancestor_is_the_offset_parent_and_offsets_are_relative_to_its_padding_edge()
    {
        var env = new LayoutEnv(Boxes);
        var inner = (HTMLElement)env.Id("inner");
        Assert.Same(env.Id("pos"), inner.OffsetParent);
        Assert.Equal((4, 6), (inner.OffsetLeft, inner.OffsetTop));
        var pos = (HTMLElement)env.Id("pos");
        Assert.Equal((7, 3 + 84), (pos.OffsetLeft, pos.OffsetTop));
    }

    [Fact]
    public void A_query_sees_edits_made_before_it_without_waiting_for_the_task_to_end()
    {
        var env = new LayoutEnv(Boxes);
        Element a = env.Id("a");
        int before = ((HTMLElement)a).OffsetWidth;
        env.Task(() =>
        {
            a.SetAttribute("style", "width:300px");
            Assert.Equal(314, ((HTMLElement)a).OffsetWidth);
            a.SetAttribute("style", "display:none");
            Assert.Equal(0, ((HTMLElement)a).OffsetWidth);
            Assert.Equal(0u, a.GetClientRects().Length);
            Assert.Null(((HTMLElement)a).OffsetParent);
            Assert.False(a.CheckVisibility(null));
        });
        Assert.Equal(114, before);
    }

    [Fact]
    public void A_document_with_no_layout_provider_answers_as_one_that_is_not_rendered()
    {
        var env = new LayoutEnv(Boxes, layout: false);
        Element a = env.Id("a");
        DOMRect r = a.GetBoundingClientRect();
        Assert.Equal((0, 0, 0, 0), (r.X, r.Y, r.Width, r.Height));
        Assert.Equal(0u, a.GetClientRects().Length);
        Assert.Equal(0, ((HTMLElement)a).OffsetWidth);
        Assert.Equal(0, a.ClientWidth);
        Assert.Equal(0, env.Window.InnerWidth);
        Assert.Null(env.Document.ElementFromPoint(5, 5));
        Assert.Empty(env.Document.ElementsFromPoint(5, 5));
        Assert.False(a.CheckVisibility(null));
        a.ScrollTop = 10;
        Assert.Equal(0, a.ScrollTop);
    }

    [Fact]
    public void Hit_testing_finds_the_topmost_element_and_every_element_under_the_point()
    {
        var env = new LayoutEnv(Boxes);
        Assert.Same(env.Id("a"), env.Document.ElementFromPoint(20, 20));
        Assert.Same(env.Id("inner"), env.Document.ElementFromPoint(7 + 4 + 2, 84 + 3 + 6 + 2));
        Assert.Null(env.Document.ElementFromPoint(-1, 5));
        Assert.Null(env.Document.ElementFromPoint(5, 700));
        string[] ids = env.Document.ElementsFromPoint(20, 20).Select(e => e.LocalName == "div" ? e.Id : e.LocalName).ToArray();
        Assert.Equal(["a", "body", "html"], ids);
    }

    [Fact]
    public void Hit_testing_on_a_shadow_root_is_retargeted_against_that_root()
    {
        var env = new LayoutEnv("<body style='margin:0'><div id=h style='width:100px;height:50px'></div></body>");
        Element host = env.Id("h");
        ShadowRoot root = host.AttachShadow(new RecursiveAI.OneWebRuntime.Dom.ShadowRootInit { Mode = ShadowRootMode.Open });
        root.InnerHTML = "<div id=inner style='width:100px;height:50px'></div>";
        Element inner = root.GetElementById("inner")!;
        // CSSOM View section 6.1: the document sees the host, the root its own tree's element.
        Assert.Same(host, env.Document.ElementFromPoint(10, 10));
        Assert.Same(inner, root.ElementFromPoint(10, 10));
    }

    [Fact]
    public void Window_reports_the_viewport_and_the_screen()
    {
        var env = new LayoutEnv(Boxes, 640, 480, 2);
        Window w = env.Window;
        Assert.Equal((640, 480, 640, 480), (w.InnerWidth, w.InnerHeight, w.OuterWidth, w.OuterHeight));
        Assert.Equal(2.0, w.DevicePixelRatio);
        Assert.Equal((640, 480, 24u), (w.Screen.Width, w.Screen.Height, w.Screen.ColorDepth));
        Assert.Equal(env.Document.DocumentElement, env.Document.ScrollingElement);
        Assert.Equal(640, w.VisualViewport!.Width);
    }

    [Fact]
    public void The_media_environment_follows_the_viewport()
    {
        var media = new MediaEnvironment();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var factory = new OneRenderLayoutFactory { ViewportWidth = 321, ViewportHeight = 123, DevicePixelRatio = 2, Media = media };
        var doc = MutableDocument.Parse("<p>x</p>");
        factory.Create(doc, new Uri("https://app.test/"));
        Assert.Equal((321, 123, 2), (media.Features.Width, media.Features.Height, media.Features.DevicePixelRatio));
        _ = clock;
    }
}

public sealed class ScrollingTests
{
    private const string Page = """
        <!doctype html><html><head><style>
        html,body{margin:0}
        #s{width:100px;height:100px;overflow:auto;border:0}
        #tall{width:50px;height:300px;position:relative}
        #deep{position:absolute;top:150px;height:20px;width:20px}
        #spacer{height:1500px}
        #after{height:1000px}
        #t{height:40px;width:60px}
        </style></head><body>
        <div id=s><div id=tall><div id=deep></div></div></div>
        <div id=spacer></div><div id=t></div><div id=after></div>
        </body></html>
        """;

    [Fact]
    public void Scroll_container_metrics_and_scrollTop_clamp()
    {
        var env = new LayoutEnv(Page);
        Element s = env.Id("s");
        Assert.Equal(300, s.ScrollHeight);
        Assert.Equal(85, s.ClientWidth);
        s.ScrollTop = 50;
        Assert.Equal(50, s.ScrollTop);
        s.ScrollTop = 5000;
        Assert.Equal(200, s.ScrollTop);
        s.ScrollTop = -20;
        Assert.Equal(0, s.ScrollTop);
        Assert.Equal(0.0, env.Id("tall").GetBoundingClientRect().Y);
    }

    [Fact]
    public void Scroll_offsets_snap_to_whole_device_pixels_rounding_half_away_from_zero()
    {
        var env = new LayoutEnv(Page);
        Element s = env.Id("s");
        s.ScrollTop = 10.5;
        Assert.Equal(11, s.ScrollTop);
        env.Window.ScrollTo(0, 20.4);
        Assert.Equal(20, env.Window.ScrollY);
        var half = new LayoutEnv(Page, dpr: 2);
        half.Id("s").ScrollTop = 10.6;
        Assert.Equal(10.5, half.Id("s").ScrollTop);
    }

    [Fact]
    public void Scrolling_queues_scroll_then_scrollend_for_the_rendering_update()
    {
        var env = new LayoutEnv(Page);
        Element s = env.Id("s");
        var log = new List<string>();
        s.AddEventListener("scroll", new LayoutEnv.Listener(e => log.Add("scroll:" + e.Bubbles + ":" + ReferenceEquals(e.Target, s))), null);
        s.AddEventListener("scrollend", new LayoutEnv.Listener(_ => log.Add("scrollend")), null);
        env.Document.AddEventListener("scroll", new LayoutEnv.Listener(e => log.Add("doc-scroll:" + e.Bubbles)), null);
        env.Task(() =>
        {
            s.ScrollTop = 30;
            s.ScrollTop = 60;
            log.Add("sync");
        });
        Assert.Equal(["sync"], log);
        env.Frame();
        Assert.Equal(["sync", "scroll:False:True", "scrollend"], log);
        env.Frame();
        Assert.Equal(3, log.Count);
        env.Task(() => s.ScrollTop = 60);
        env.Frame();
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public void Window_scrolling_moves_the_viewport_and_fires_at_the_document_bubbling_to_the_window()
    {
        var env = new LayoutEnv(Page);
        var log = new List<string>();
        env.Document.AddEventListener("scroll", new LayoutEnv.Listener(e => log.Add("scroll:" + e.Bubbles)), null);
        env.Document.AddEventListener("scrollend", new LayoutEnv.Listener(_ => log.Add("scrollend")), null);
        env.Task(() => env.Window.ScrollTo(0, 120));
        Assert.Equal((0, 120), (env.Window.ScrollX, env.Window.ScrollY));
        Assert.Equal(120, env.Window.PageYOffset);
        Assert.Equal(120, env.Document.DocumentElement!.ScrollTop);
        Assert.Equal(-120, env.Id("s").GetBoundingClientRect().Y);
        env.Frame();
        Assert.Equal(["scroll:True", "scrollend"], log);
        env.Task(() => env.Window.ScrollBy(0, 30));
        Assert.Equal(150, env.Window.ScrollY);
        env.Task(() => env.Window.ScrollTo(new ScrollToOptions { Top = 1_000_000 }));
        Assert.Equal(env.Document.DocumentElement.ScrollHeight - 600, env.Window.ScrollY);
    }

    [Fact]
    public void ScrollIntoView_aligns_the_element_by_block_and_inline_position()
    {
        var env = new LayoutEnv(Page);
        Element t = env.Id("t");
        double top = t.GetBoundingClientRect().Y;
        Assert.True(top > 600);
        env.Task(() => t.ScrollIntoView(new Union<bool, ScrollIntoViewOptions>(new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start })));
        Assert.Equal(0, t.GetBoundingClientRect().Y);
        env.Task(() => t.ScrollIntoView(new Union<bool, ScrollIntoViewOptions>(new ScrollIntoViewOptions { Block = ScrollLogicalPosition.End })));
        Assert.Equal(600, t.GetBoundingClientRect().Bottom);
        env.Task(() => t.ScrollIntoView(new Union<bool, ScrollIntoViewOptions>(new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Center })));
        Assert.Equal(280, t.GetBoundingClientRect().Y);
        env.Task(() => t.ScrollIntoView(new Union<bool, ScrollIntoViewOptions>(new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Nearest })));
        Assert.Equal(280, t.GetBoundingClientRect().Y);
    }

    [Fact]
    public void ScrollIntoView_scrolls_the_container_then_the_viewport()
    {
        var env = new LayoutEnv(Page);
        Element s = env.Id("s");
        Element deep = env.Id("deep");
        env.Task(() => deep.ScrollIntoView(new Union<bool, ScrollIntoViewOptions>(true)));
        Assert.Equal(150, s.ScrollTop);
        Assert.Equal(0, deep.GetBoundingClientRect().Y);
        env.Task(() => deep.ScrollIntoView(new Union<bool, ScrollIntoViewOptions>(false)));
        Assert.Equal(100 - 20 - 0, deep.GetBoundingClientRect().Y);
    }
}

public sealed class ResizeObserverTests
{
    private const string Page = """
        <!doctype html><html><head><style>
        html,body{margin:0}
        #a{width:100px;height:50px;padding:4px;border:3px solid #000}
        #b{width:30px;height:30px}
        #hidden{display:none;width:10px}
        </style></head><body><div id=a></div><div id=b></div><div id=hidden></div></body></html>
        """;

    [Fact]
    public void An_observed_element_is_reported_at_the_next_rendering_update_then_only_when_its_size_changes()
    {
        var env = new LayoutEnv(Page);
        var seen = new List<ResizeObserverEntry>();
        var order = new List<string>();
        var ro = new ResizeObserver((entries, _) =>
        {
            seen.AddRange(entries);
            order.Add("ro");
        });
        env.Task(() =>
        {
            ro.Observe(env.Id("a"));
            order.Add("observed");
        });
        Assert.Empty(seen);
        env.Frame();
        Assert.Equal(["observed", "ro"], order);
        ResizeObserverEntry e = Assert.Single(seen);
        Assert.Same(env.Id("a"), e.Target);
        Assert.Equal((100, 50), (e.ContentBoxSize[0].InlineSize, e.ContentBoxSize[0].BlockSize));
        Assert.Equal((114, 64), (e.BorderBoxSize[0].InlineSize, e.BorderBoxSize[0].BlockSize));
        Assert.Equal((4, 4, 100, 50), (e.ContentRect.X, e.ContentRect.Y, e.ContentRect.Width, e.ContentRect.Height));
        env.Frame();
        Assert.Single(seen);
        env.Task(() => env.Id("a").SetAttribute("style", "width:120px"));
        env.Frame();
        Assert.Equal(2, seen.Count);
        Assert.Equal(120, seen[1].ContentBoxSize[0].InlineSize);
        env.Task(() => ro.Unobserve(env.Id("a")));
        env.Task(() => env.Id("a").SetAttribute("style", "width:10px"));
        env.Frame();
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void The_box_option_picks_the_observed_size_and_a_hidden_element_reports_nothing()
    {
        var env = new LayoutEnv(Page, dpr: 1.5);
        var seen = new List<ResizeObserverEntry>();
        var ro = new ResizeObserver((entries, _) => seen.AddRange(entries));
        env.Task(() =>
        {
            ro.Observe(env.Id("a"), new ResizeObserverOptions { Box = ResizeObserverBoxOptions.BorderBox });
            ro.Observe(env.Id("hidden"));
        });
        env.Frame();
        ResizeObserverEntry e = Assert.Single(seen);
        Assert.Equal(150, e.DevicePixelContentBoxSize[0].InlineSize);
        env.Task(() => ro.Observe(env.Id("b"), new ResizeObserverOptions { Box = ResizeObserverBoxOptions.BorderBox }));
        env.Task(ro.Disconnect);
        env.Frame();
        Assert.Single(seen);
    }

    [Fact]
    public void Only_observations_deeper_than_the_last_delivery_are_gathered_in_the_same_update()
    {
        const string html = "<!doctype html><body style='margin:0'><div id=outer style='width:100px;height:10px'><div id=inner style='width:50%;height:10px'></div></div></body>";
        var env = new LayoutEnv(html);
        var log = new List<string>();
        var ro = new ResizeObserver((entries, _) =>
        {
            foreach (ResizeObserverEntry e in entries)
            {
                log.Add(e.Target.Id + "=" + e.ContentRect.Width);
            }
            if (log.Count == 2)
            {
                env.Id("outer").SetAttribute("style", "width:200px;height:10px");
            }
        });
        env.Task(() =>
        {
            ro.Observe(env.Id("outer"));
            ro.Observe(env.Id("inner"));
        });
        env.Frame();
        // Both are delivered together; resizing the outer one changes the deeper inner one, which is gathered again in the same update.
        // The outer one is not deeper than what was just delivered, so it waits, and the loop error says so.
        Assert.Equal(["outer=100", "inner=50", "inner=100"], log);
        Assert.Contains(env.Console.Messages, m => m.Text.Contains("undelivered notifications", StringComparison.Ordinal));
        env.Frame();
        Assert.Equal(["outer=100", "inner=50", "inner=100", "outer=200"], log);
    }

    [Fact]
    public void A_callback_that_resizes_an_observed_element_not_deeper_reports_the_loop_error()
    {
        var env = new LayoutEnv(Page);
        int calls = 0;
        var ro = new ResizeObserver((_, _) =>
        {
            calls++;
            env.Id("a").SetAttribute("style", "width:" + (100 + calls * 10) + "px");
        });
        env.Task(() => ro.Observe(env.Id("a")));
        env.Frame();
        Assert.Equal(1, calls);
        Assert.Contains(env.Console.Messages, m => m.Text == "Uncaught ResizeObserver loop completed with undelivered notifications.");
        // The skipped observation is delivered by the next update.
        env.Frame();
        Assert.Equal(2, calls);
    }
}

public sealed class IntersectionObserverTests
{
    private const string Page = """
        <!doctype html><html><head><style>
        html,body{margin:0}
        #top{height:700px}
        #t{height:100px;width:200px}
        #end{height:2000px}
        #c{width:100px;height:100px;overflow:hidden}
        #cin{height:300px}
        #cx{height:50px;position:relative;top:150px}
        </style></head><body><div id=top></div><div id=t></div><div id=c><div id=cin><div id=cx></div></div></div><div id=end></div></body></html>
        """;

    private static IntersectionObserverEntry[] Drive(LayoutEnv env, IntersectionObserver io, List<IntersectionObserverEntry> seen, Action? act = null)
    {
        int before = seen.Count;
        if (act is not null)
        {
            env.Task(act);
        }
        env.Frame();
        _ = io;
        return seen.Skip(before).ToArray();
    }

    [Fact]
    public void Entries_follow_the_viewport_as_the_target_scrolls_in_and_out()
    {
        var env = new LayoutEnv(Page);
        var seen = new List<IntersectionObserverEntry>();
        var io = new IntersectionObserver((entries, _) => seen.AddRange(entries), new IntersectionObserverInit { Threshold = new Union<double, IReadOnlyList<double>>(new List<double> { 0, 0.5, 1 }) });
        Assert.Equal([0, 0.5, 1], io.Thresholds);
        IntersectionObserverEntry[] first = Drive(env, io, seen, () => io.Observe(env.Id("t")));
        IntersectionObserverEntry e = Assert.Single(first);
        Assert.False(e.IsIntersecting);
        Assert.Equal(0, e.IntersectionRatio);
        Assert.Equal((0, 700, 200, 100), (e.BoundingClientRect.X, e.BoundingClientRect.Y, e.BoundingClientRect.Width, e.BoundingClientRect.Height));
        Assert.Equal((0, 0, 0, 0), (e.IntersectionRect.X, e.IntersectionRect.Y, e.IntersectionRect.Width, e.IntersectionRect.Height));
        Assert.Equal((0, 0, 785, 600), (e.RootBounds!.X, e.RootBounds.Y, e.RootBounds.Width, e.RootBounds.Height));
        Assert.Empty(Drive(env, io, seen));
        IntersectionObserverEntry half = Assert.Single(Drive(env, io, seen, () => env.Window.ScrollTo(0, 150)));
        Assert.True(half.IsIntersecting);
        Assert.Equal(0.5, half.IntersectionRatio);
        IntersectionObserverEntry full = Assert.Single(Drive(env, io, seen, () => env.Window.ScrollTo(0, 400)));
        Assert.Equal(1.0, full.IntersectionRatio);
        IntersectionObserverEntry gone = Assert.Single(Drive(env, io, seen, () => env.Window.ScrollTo(0, 0)));
        Assert.False(gone.IsIntersecting);
    }

    [Fact]
    public void Ratio_and_threshold_crossing_with_partial_visibility()
    {
        var env = new LayoutEnv(Page, 800, 550);
        var seen = new List<IntersectionObserverEntry>();
        var io = new IntersectionObserver((entries, _) => seen.AddRange(entries), new IntersectionObserverInit { Threshold = new Union<double, IReadOnlyList<double>>(new List<double> { 0.25, 0.75 }) });
        Drive(env, io, seen, () => io.Observe(env.Id("t")));
        Assert.False(seen[^1].IsIntersecting);
        // 40 of 100 px visible: past 0.25, not 0.75.
        IntersectionObserverEntry e = Assert.Single(Drive(env, io, seen, () => env.Window.ScrollTo(0, 200)));
        Assert.True(e.IsIntersecting);
        Assert.Equal(0.5, e.IntersectionRatio);
        Assert.Equal((0, 500, 200, 50), (e.IntersectionRect.X, e.IntersectionRect.Y, e.IntersectionRect.Width, e.IntersectionRect.Height));
        Assert.Empty(Drive(env, io, seen, () => env.Window.ScrollTo(0, 210)));
        IntersectionObserverEntry full = Assert.Single(Drive(env, io, seen, () => env.Window.ScrollTo(0, 400)));
        Assert.Equal(1.0, full.IntersectionRatio);
    }

    [Fact]
    public void RootMargin_grows_the_root_so_a_target_just_below_the_fold_intersects()
    {
        var env = new LayoutEnv(Page);
        var seen = new List<IntersectionObserverEntry>();
        var io = new IntersectionObserver((entries, _) => seen.AddRange(entries), new IntersectionObserverInit { RootMargin = "0px 0px 50% 0px" });
        Assert.Equal("0px 0px 50% 0px", io.RootMargin);
        IntersectionObserverEntry e = Assert.Single(Drive(env, io, seen, () => io.Observe(env.Id("t"))));
        Assert.True(e.IsIntersecting);
        Assert.Equal((0, 0, 785, 900), (e.RootBounds!.X, e.RootBounds.Y, e.RootBounds.Width, e.RootBounds.Height));
        Assert.Equal(1.0, e.IntersectionRatio);
    }

    [Fact]
    public void An_ancestor_that_clips_overflow_clips_the_intersection()
    {
        var env = new LayoutEnv(Page);
        var seen = new List<IntersectionObserverEntry>();
        var io = new IntersectionObserver((entries, _) => seen.AddRange(entries));
        env.Task(() => env.Window.ScrollTo(0, 400));
        // #cx sits 150 px down inside the 100 px clip of #c: scrolled into the viewport it is still clipped away.
        IntersectionObserverEntry e = Assert.Single(Drive(env, io, seen, () => io.Observe(env.Id("cx"))));
        Assert.False(e.IsIntersecting);
        env.Task(() => env.Id("c").ScrollTop = 120);
        IntersectionObserverEntry shown = Assert.Single(Drive(env, io, seen));
        Assert.True(shown.IsIntersecting);
        Assert.Equal(1.0, shown.IntersectionRatio);
    }

    [Fact]
    public void An_element_root_is_the_clip_the_target_is_measured_in()
    {
        var env = new LayoutEnv(Page);
        var seen = new List<IntersectionObserverEntry>();
        var io = new IntersectionObserver((entries, _) => seen.AddRange(entries), new IntersectionObserverInit { Root = new Union<Element, Document>(env.Id("c")) });
        env.Task(() => env.Window.ScrollTo(0, 400));
        Assert.Same(env.Id("c"), io.Root!.Value.As1());
        Assert.False(Assert.Single(Drive(env, io, seen, () => io.Observe(env.Id("cx")))).IsIntersecting);
        env.Task(() => env.Id("c").ScrollTop = 100);
        IntersectionObserverEntry e = Assert.Single(Drive(env, io, seen));
        Assert.True(e.IsIntersecting);
        Assert.Equal((0, 100), (e.RootBounds!.X, e.RootBounds.Width));
        // A target that is not inside the root never intersects.
        var other = new IntersectionObserver((entries, _) => seen.AddRange(entries), new IntersectionObserverInit { Root = new Union<Element, Document>(env.Id("c")) });
        int count = seen.Count;
        env.Task(() => other.Observe(env.Id("t")));
        env.Frame();
        Assert.False(seen[count].IsIntersecting);
    }

    [Fact]
    public void Options_are_validated()
    {
        static void Noop(IReadOnlyList<IntersectionObserverEntry> e, IntersectionObserver o)
        {
        }
        Assert.Throws<DomException>(() => new IntersectionObserver(Noop, new IntersectionObserverInit { RootMargin = "10" }));
        Assert.Throws<DomException>(() => new IntersectionObserver(Noop, new IntersectionObserverInit { RootMargin = "1px 2px 3px 4px 5px" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new IntersectionObserver(Noop, new IntersectionObserverInit { Threshold = new Union<double, IReadOnlyList<double>>(1.5) }));
        Assert.Throws<ArgumentException>(() => new IntersectionObserver(Noop, new IntersectionObserverInit { TrackVisibility = true }));
        var io = new IntersectionObserver(Noop, new IntersectionObserverInit { RootMargin = "5px 10%", Threshold = new Union<double, IReadOnlyList<double>>(new List<double> { 1, 0 }) });
        Assert.Equal("5px 10% 5px 10%", io.RootMargin);
        Assert.Equal([0, 1], io.Thresholds);
        Assert.Equal([0], new IntersectionObserver(Noop).Thresholds);
    }
}

/// <summary>Scrolling, visibility, intersection clipping, viewport changes and resolved values on the real loop, through the layout engine's own queries.</summary>
public sealed class LayoutEngineIntegrationTests
{
    private const string Page = """
        <!doctype html><html><head><style>
        html,body{margin:0}
        #s{width:100px;height:100px;overflow:auto}
        #tall{height:400px;width:50px}
        #spacer{height:1500px}
        #pct{width:50%;height:10px}
        #clip{width:100px;height:100px;overflow:hidden}
        #abs{position:absolute;left:300px;top:300px;width:40px;height:40px}
        #dim{opacity:0;height:10px}
        #vis{visibility:hidden;height:10px}
        #none{display:none}
        #hid{content-visibility:hidden}
        #skipped{height:10px}
        #devpx{width:33px;height:10px}
        </style></head><body>
        <div id=s><div id=tall></div></div>
        <div id=pct></div>
        <div id=clip><div id=abs></div></div>
        <div id=dim></div><div id=vis></div><div id=none></div><div id=hid><div id=skipped></div></div>
        <div id=devpx></div>
        <div id=spacer></div>
        </body></html>
        """;

    [Fact]
    public void Scroll_and_scrollend_fire_in_the_rendering_steps_for_script_and_host_scrolls_alike()
    {
        var env = new LayoutEnv(Page);
        var log = new List<string>();
        Element s = env.Id("s");
        s.AddEventListener("scroll", new LayoutEnv.Listener(_ => log.Add("s-scroll")), null);
        s.AddEventListener("scrollend", new LayoutEnv.Listener(_ => log.Add("s-end")), null);
        env.Document.AddEventListener("scroll", new LayoutEnv.Listener(_ => log.Add("doc-scroll")), null);
        env.Document.AddEventListener("scrollend", new LayoutEnv.Listener(_ => log.Add("doc-end")), null);
        env.Task(() =>
        {
            s.ScrollTop = 50;
            env.Window.ScrollTo(0, 40);
            log.Add("sync");
        });
        Assert.Equal(["sync"], log);
        env.Frame();
        Assert.Equal("sync", log[0]);
        Assert.Equal(["doc-end", "doc-scroll", "s-end", "s-scroll"], log.Skip(1).OrderBy(x => x).ToArray());
        Assert.True(log.IndexOf("s-scroll") < log.IndexOf("s-end"));
        Assert.True(log.IndexOf("doc-scroll") < log.IndexOf("doc-end"));
        // A scroll the host makes behind the document's back (a wheel through the page) takes the same path.
        log.Clear();
        env.Factory.Current!.Page.ScrollViewport(new OneRender.Interaction.ScrollToOptions { Top = 200, Behavior = OneRender.Interaction.ScrollBehavior.Instant });
        env.Factory.Current.Touched();
        Assert.Empty(log);
        env.Frame();
        Assert.Equal(["doc-scroll", "doc-end"], log);
    }

    [Fact]
    public void CheckVisibility_honours_its_options()
    {
        var env = new LayoutEnv(Page);
        Assert.True(env.Id("pct").CheckVisibility(null));
        Assert.False(env.Id("none").CheckVisibility(null));
        Assert.False(env.Id("skipped").CheckVisibility(null));
        Assert.True(env.Id("dim").CheckVisibility(null));
        Assert.False(env.Id("dim").CheckVisibility(new CheckVisibilityOptions { CheckOpacity = true }));
        Assert.False(env.Id("dim").CheckVisibility(new CheckVisibilityOptions { OpacityProperty = true }));
        Assert.True(env.Id("vis").CheckVisibility(null));
        Assert.False(env.Id("vis").CheckVisibility(new CheckVisibilityOptions { CheckVisibilityCSS = true }));
        Assert.False(env.Id("vis").CheckVisibility(new CheckVisibilityOptions { VisibilityProperty = true }));
        Assert.False(env.Document.CreateElement("div").CheckVisibility(null));
    }

    [Fact]
    public void A_target_is_clipped_by_containing_block_ancestors_only()
    {
        var env = new LayoutEnv(Page);
        var seen = new List<IntersectionObserverEntry>();
        var io = new IntersectionObserver((entries, _) => seen.AddRange(entries), null);
        // #abs is positioned against the viewport, so the overflow of #clip does not cut it: it is fully visible.
        env.Task(() => io.Observe(env.Id("abs")));
        env.Frame();
        Assert.Single(seen);
        Assert.True(seen[0].IsIntersecting);
        Assert.Equal(1, seen[0].IntersectionRatio);
    }

    [Fact]
    public void A_clipped_target_reports_the_visible_part()
    {
        var env = new LayoutEnv("""
            <!doctype html><html><head><style>html,body{margin:0}
            #c{width:100px;height:100px;overflow:hidden}#in{margin-left:80px;width:40px;height:40px}</style></head>
            <body><div id=c><div id=in></div></div></body></html>
            """);
        var seen = new List<IntersectionObserverEntry>();
        var io = new IntersectionObserver((entries, _) => seen.AddRange(entries), null);
        env.Task(() => io.Observe(env.Id("in")));
        env.Frame();
        Assert.Single(seen);
        Assert.True(seen[0].IsIntersecting);
        Assert.Equal(0.5, seen[0].IntersectionRatio, 3);
        Assert.Equal(20, seen[0].IntersectionRect.Width);
    }

    [Fact]
    public void A_viewport_resize_fires_resize_once_and_updates_the_window_and_matchMedia()
    {
        var env = new LayoutEnv(Page);
        int resizes = 0;
        env.Window.AddEventListener("resize", new LayoutEnv.Listener(_ => resizes++), null);
        MediaQueryList wide = env.Window.MatchMedia("(min-width: 700px)");
        Assert.True(wide.Matches);
        env.Frame();
        Assert.Equal(0, resizes);
        env.Task(() =>
        {
            env.Factory.Current!.Resize(500, 300);
            env.Factory.Current.Resize(400, 300);
        });
        Assert.Equal((400, 300), (env.Window.InnerWidth, env.Window.InnerHeight));
        Assert.False(wide.Matches);
        env.Frame();
        Assert.Equal(1, resizes);
        env.Frame();
        Assert.Equal(1, resizes);
        Assert.Equal("192.5px", env.Window.GetComputedStyle(env.Id("pct")).GetPropertyValue("width"));
    }

    [Fact]
    public void A_device_pixel_ratio_change_reaches_the_window_matchMedia_and_the_device_pixel_box_without_a_resize_event()
    {
        var env = new LayoutEnv(Page);
        int resizes = 0;
        env.Window.AddEventListener("resize", new LayoutEnv.Listener(_ => resizes++), null);
        MediaQueryList dense = env.Window.MatchMedia("(min-resolution: 1.5dppx)");
        Assert.False(dense.Matches);
        var seen = new List<ResizeObserverEntry>();
        var ro = new ResizeObserver((entries, _) => seen.AddRange(entries));
        env.Task(() => ro.Observe(env.Id("devpx"), new ResizeObserverOptions { Box = ResizeObserverBoxOptions.DevicePixelContentBox }));
        env.Frame();
        Assert.Equal(33, seen[^1].DevicePixelContentBoxSize[0].InlineSize);
        env.Task(() => env.Factory.Current!.SetDevicePixelRatio(1.5));
        Assert.Equal(1.5, env.Window.DevicePixelRatio);
        Assert.True(dense.Matches);
        env.Frame();
        Assert.Equal(0, resizes);
        Assert.Equal(2, seen.Count);
        Assert.InRange(seen[^1].DevicePixelContentBoxSize[0].InlineSize, 49, 50);
    }

    [Fact]
    public void Resolved_widths_come_from_layout()
    {
        var env = new LayoutEnv(Page);
        CSSStyleDeclaration cs = env.Window.GetComputedStyle(env.Id("pct"));
        Assert.Equal("392.5px", cs.GetPropertyValue("width"));
        Assert.Equal("10px", cs.GetPropertyValue("height"));
        Assert.Equal("auto", env.Window.GetComputedStyle(env.Id("none")).GetPropertyValue("width"));
    }

    // CSSOM §9: a definite inset resolves to itself, also where the box is over-constrained or its containing block is not the viewport.
    [Fact]
    public void A_definite_inset_resolves_to_itself_when_the_box_is_over_constrained_or_contained_by_a_transform()
    {
        var env = new LayoutEnv("""
            <!doctype html><html><head><style>html,body{margin:0}
            #rel{position:relative;top:1px;bottom:3px;left:2px;right:4px;width:10px;height:10px}
            #box{position:absolute;transform:scale(1);margin:50px;padding:20px;width:100px;height:100px}
            #fix{position:fixed;top:1px;left:2px;bottom:3px;right:4px}
            </style></head><body><div id=rel></div><div id=box><div id=fix></div></div></body></html>
            """);
        CSSStyleDeclaration rel = env.Window.GetComputedStyle(env.Id("rel"));
        Assert.Equal(["1px", "2px", "3px", "4px"], [rel.GetPropertyValue("top"), rel.GetPropertyValue("left"), rel.GetPropertyValue("bottom"), rel.GetPropertyValue("right")]);
        CSSStyleDeclaration fix = env.Window.GetComputedStyle(env.Id("fix"));
        Assert.Equal(["1px", "2px", "3px", "4px"], [fix.GetPropertyValue("top"), fix.GetPropertyValue("left"), fix.GetPropertyValue("bottom"), fix.GetPropertyValue("right")]);
    }

    [Fact]
    public void An_auto_or_percentage_inset_of_a_positioned_box_resolves_to_pixels_from_layout()
    {
        var env = new LayoutEnv("""
            <!doctype html><html><head><style>html,body{margin:0}
            #c{position:relative;width:200px;height:100px;margin:10px}
            #a{position:absolute;width:20px;height:20px;left:50%;top:auto}
            </style></head><body><div id=c><div id=a></div></div></body></html>
            """);
        CSSStyleDeclaration cs = env.Window.GetComputedStyle(env.Id("a"));
        Assert.Equal("100px", cs.GetPropertyValue("left"));
        Assert.Equal("0px", cs.GetPropertyValue("top"));
    }
}
