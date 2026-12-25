using System;
using System.Linq;
using System.Threading.Tasks;
using OneRender.Image;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// HTML §4.8.3 (the img element), §4.8.4.3 (update the image data, srcset, sizes, picture) on the real event loop and the OneRender decoder.
public sealed class ImageTests
{
    private static byte[] Png(int w, int h)
    {
        byte[] px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = 200;
            px[i + 1] = 30;
            px[i + 2] = 30;
            px[i + 3] = 255;
        }

        return new RgbaImage(w, h, px).ToPng();
    }

    private static MapResolver Files() => new MapResolver()
        .AddBytes("/a.png", Png(4, 2), "image/png")
        .AddBytes("/b.png", Png(8, 4), "image/png")
        .AddBytes("/c.png", Png(16, 8), "image/png")
        .AddBytes("/bad.png", [1, 2, 3, 4, 5], "image/png");

    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private static HeadlessPage Open(MapResolver files, string html, double dpr = 1, int width = 800, bool waitForImages = true)
    {
        files.Add("/index.html", html);
        HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, DevicePixelRatio = dpr, Width = width });
        if (waitForImages)
        {
            WaitUntil(page, () => ImagesSettled(page));
        }

        return page;
    }

    private static bool ImagesSettled(HeadlessPage page)
    {
        for (uint i = 0; i < page.DomDocument.Images.Length; i++)
        {
            if (page.DomDocument.Images[i] is RecursiveAI.OneWebRuntime.Html.HTMLImageElement { Complete: false })
            {
                return false;
            }
        }

        return true;
    }

    // The headless idle wait gives pending work a bounded stretch of wall-clock time per run, and other tests running in parallel can use it up
    // before a fetch has come back. A test that needs the outcome asks again until it is there (bounded), so it waits on the work, not on time.
    private static void WaitUntil(HeadlessPage page, Func<bool> done)
    {
        for (int i = 0; i < 100 && !done(); i++)
        {
            page.RunUntilIdle();
        }
    }

    // CSS Images 3 §5.3: a background picture with a ratio and no size of its own is contained in the area. CSS Backgrounds 3 §3.9 draws it
    // at that size, not at the size its viewBox is written in.
    [Fact]
    public void A_background_vector_with_only_a_view_box_is_contained_in_its_box()
    {
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 400 200'><rect width='400' height='200' fill='red'/></svg>";
        const string html = "<body style='margin:0'><div style='width:40px;height:40px;background:url(v.svg) no-repeat'></div>";
        using HeadlessPage page = Open(Files().Add("/v.svg", svg, "image/svg+xml"), html);
        page.Capture();
        page.RunUntilIdle();
        RgbaImage shown = page.Capture();
        int At(int x, int y) => shown.Pixels[(((y * shown.Width) + x) * 4) + 1];
        Assert.Equal(0, At(30, 10));
        Assert.Equal(255, At(30, 30));
    }

    // Two 1 x 1 frames, red then green, 100 ms each, looping.
    private static readonly byte[] BlinkingGif =
    [
        .. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 255, 0, 0, 0, 255, 0,
        0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0,
        0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0,
        0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x4C, 0x01, 0,
        0x3B,
    ];

    [Fact]
    public void An_animated_image_moves_with_the_page_clock()
    {
        const string html = "<body style='margin:0'><img src=g.gif width=10 height=10>";
        using HeadlessPage page = Open(Files().AddBytes("/g.gif", BlinkingGif, "image/gif"), html);
        var seen = new System.Collections.Generic.HashSet<(byte, byte)>();
        for (int i = 0; i < 6; i++)
        {
            page.AdvanceTime(70);
            RgbaImage shown = page.Capture();
            int at = ((5 * shown.Width) + 5) * 4;
            seen.Add((shown.Pixels[at], shown.Pixels[at + 1]));
        }

        Assert.Contains(((byte)255, (byte)0), seen);
        Assert.Contains(((byte)0, (byte)255), seen);
    }

    [Fact]
    public void A_loaded_image_fires_load_before_the_window_load_and_reports_its_size()
    {
        const string html = "<img id=i src=a.png onload=\"console.log('img', this.complete, this.naturalWidth, this.naturalHeight, this.currentSrc)\">" +
            "<script>window.onload = () => console.log('window', document.getElementById('i').complete)</script>";
        using HeadlessPage page = Open(Files(), html);
        Assert.Equal("img true 4 2 https://headless.test/a.png,window true", Log(page));
    }

    [Fact]
    public void The_window_load_comes_after_every_image_event()
    {
        const string html = "<img src=a.png onload=\"console.log('a')\"><img src=b.png onload=\"console.log('b')\"><img src=missing.png onerror=\"console.log('m')\">" +
            "<script>window.onload = () => console.log('window'); document.addEventListener('DOMContentLoaded', () => console.log('dcl'))</script>";
        using HeadlessPage page = Open(Files(), html);
        string[] log = Log(page).Split(',');
        Assert.Equal("window", log[^1]);
        Assert.Equal(["a", "b", "dcl", "m"], log[..^1].OrderBy(x => x).ToArray());
    }

    [Fact]
    public void A_missing_or_undecodable_image_fires_error_and_is_complete_with_no_size()
    {
        const string html = "<img id=m src=missing.png onerror=\"console.log('m', this.complete, this.naturalWidth)\">" +
            "<img id=b src=bad.png onerror=\"console.log('b', this.complete, this.naturalWidth)\" onload=\"console.log('wrong')\">";
        using HeadlessPage page = Open(Files(), html);
        Assert.Equal("m true 0,b true 0", Log(page));
    }

    [Fact]
    public void An_empty_src_fires_error_and_an_absent_one_nothing()
    {
        const string html = "<img src=\"\" onerror=\"console.log('empty', this.complete)\"><img onerror=\"console.log('none')\" onload=\"console.log('none-load')\"><script>console.log(document.images[1].complete)</script>";
        using HeadlessPage page = Open(Files(), html);
        Assert.Equal("true,empty true", Log(page));
    }

    [Fact]
    public void A_scripted_image_loads_when_src_is_set_and_complete_is_false_until_then()
    {
        const string html = "<script>var i = new Image(); i.onload = () => console.log('load', i.width, i.height, i.naturalWidth);" +
            "i.src = 'b.png'; console.log('after set', i.complete, i.naturalWidth); Promise.resolve().then(() => console.log('micro', i.complete));</script>";
        using HeadlessPage page = Open(Files(), html);
        Assert.Equal("after set false 0,micro false,load 8 4 8", Log(page));
    }

    [Fact]
    public void Setting_src_again_replaces_the_image_and_the_old_request_never_fires()
    {
        const string html = "<img id=i src=a.png onload=\"console.log('load', this.currentSrc.split('/').pop())\" onerror=\"console.log('error')\">" +
            "<script>document.getElementById('i').src = 'b.png';</script>";
        using HeadlessPage page = Open(Files(), html);
        Assert.Equal("load b.png", Log(page));
    }

    [Fact]
    public void Srcset_with_pixel_densities_picks_the_one_matching_the_device()
    {
        const string html = "<img id=i srcset=\"a.png 1x, b.png 2x, c.png 4x\" onload=\"console.log(this.currentSrc.split('/').pop(), this.naturalWidth)\">";
        using HeadlessPage one = Open(Files(), html);
        Assert.Equal("a.png 4", Log(one));
        using HeadlessPage two = Open(Files(), html, dpr: 2);
        Assert.Equal("b.png 4", Log(two)); // 8 px wide at 2x is 4 CSS px
        using HeadlessPage three = Open(Files(), html, dpr: 3);
        Assert.Equal("c.png 4", Log(three));
    }

    [Fact]
    public void Srcset_with_widths_and_sizes_picks_by_the_slot_the_image_fills()
    {
        const string html = "<img srcset=\"a.png 400w, b.png 800w, c.png 1600w\" sizes=\"(min-width: 700px) 800px, 400px\" onload=\"console.log(this.currentSrc.split('/').pop(), this.naturalWidth)\">";
        using HeadlessPage wide = Open(Files(), html, width: 900);
        Assert.Equal("b.png 8", Log(wide));
        using HeadlessPage narrow = Open(Files(), html, width: 500);
        Assert.Equal("a.png 4", Log(narrow));
    }

    [Fact]
    public void A_picture_takes_the_first_source_whose_media_and_type_fit()
    {
        const string html = "<picture><source media=\"(min-width: 1000px)\" srcset=c.png><source type=\"image/unknown\" srcset=b.png><source media=\"(min-width: 600px)\" srcset=\"b.png\"><img src=a.png onload=\"console.log(this.currentSrc.split('/').pop())\"></picture>";
        using HeadlessPage mid = Open(Files(), html, width: 800);
        Assert.Equal("b.png", Log(mid));
        using HeadlessPage small = Open(Files(), html, width: 300);
        Assert.Equal("a.png", Log(small));
    }

    [Fact]
    public void Decode_resolves_for_a_loaded_image_and_rejects_for_a_broken_one()
    {
        const string html = "<img id=g src=a.png><img id=x src=bad.png><script>" +
            "document.getElementById('g').decode().then(() => console.log('ok'), e => console.log('g', e.name));" +
            "document.getElementById('x').decode().then(() => console.log('wrong'), e => console.log('x', e.name));</script>";
        using HeadlessPage page = Open(Files(), html);
        // The wall-clock grace of the idle wait can end before the first decode when other tests keep the pool busy, so wait for the outcome.
        WaitUntil(page, () => page.Console.Count >= 2);
        // HTML img.decode(): each promise settles when its own image's decode finishes; two images have no order between them.
        Assert.Equal(["ok", "x EncodingError"], Log(page).Split(',').Order().ToArray());
    }

    [Fact]
    public void A_lazy_image_far_below_the_viewport_stays_unloaded_and_one_in_view_loads()
    {
        const string html = "<img id=near loading=lazy src=a.png width=10 height=10 onload=\"console.log('near')\">" +
            "<div style=\"height: 5000px\"></div><img id=far loading=lazy src=b.png width=10 height=10 onload=\"console.log('far')\">" +
            "<script>window.onload = () => { console.log('window', document.getElementById('far').complete); setTimeout(() => window.scrollTo(0, 4500), 100); };</script>";
        using HeadlessPage page = Open(Files(), html, waitForImages: false);
        page.AdvanceTime(500);
        page.RunUntilIdle();
        // A lazy image does not delay the load event: window load comes first, then the image near the viewport loads at the next rendering update.
        Assert.Equal("window false,near,far", Log(page));
    }

    // Adds an image to an element the way frameworks do, src before loading, and lays the page out before the image loader's microtask.
    private const string AddAndMeasure = "function add(to, markup, inside) { const i = new Image(); i.width = 10; i.height = 10;"
        + " if (inside) { const p = document.createElement('picture'); p.innerHTML = inside; p.append(i); document.getElementById(to).append(p); }"
        + " else { document.getElementById(to).append(i); } for (const [k, v] of markup) i.setAttribute(k, v); document.body.offsetHeight; return i; }";

    private const string TopAndFarBelow = "<div id=top></div><div style='height:9000px'></div><div id=low></div>";

    [Fact]
    public void A_layout_forced_by_script_does_not_fetch_a_lazy_image_far_away_until_it_turns_eager()
    {
        const string html = TopAndFarBelow + "<script>" + AddAndMeasure
            + "const far = add('low', [['src', 'a.png'], ['loading', 'lazy']]);"
            + "add('low', [['src', 'a.png?stays'], ['loading', 'lazy']]);"
            + "add('low', [['srcset', 'b.png 1x, c.png 2x'], ['loading', 'lazy']]);"
            + "add('low', [['src', 'b.png'], ['loading', 'lazy']], '<source srcset=c.png type=image/png>');"
            + "onload = () => setTimeout(() => { console.log('loaded', far.complete); far.onload = () => console.log('far', far.naturalWidth);"
            + " far.loading = 'eager'; }, 100)</script>";
        MapResolver files = Files();
        using HeadlessPage page = Open(files, html, waitForImages: false);
        WaitUntil(page, () => page.Console.Count >= 2);

        Assert.Equal("loaded false,far 4", Log(page));
        // The host is asked once for the image's bytes and once more for layout's own copy.
        Assert.Equal(["/a.png"], files.Requests.Where(r => r.Contains(".png", StringComparison.Ordinal)).Distinct());
    }

    [Fact]
    public void A_lazy_image_in_view_loads_the_one_source_chosen_when_script_forces_layout()
    {
        const string html = TopAndFarBelow + "<script>" + AddAndMeasure
            + "add('top', [['src', 'a.png'], ['loading', 'lazy']]);"
            + "add('top', [['src', 'bad.png'], ['srcset', 'b.png 1x, a.png?2x 2x'], ['loading', 'lazy']]);"
            + "add('top', [['src', 'bad.png?fallback'], ['loading', 'lazy']], '<source srcset=c.png type=image/png>');"
            + "const made = new Image(); made.src = 'a.png?made'; made.decode().then(() => console.log('decoded', made.naturalWidth));</script>";
        MapResolver files = Files().AddBytes("/a.png?made", Png(4, 2), "image/png");
        using HeadlessPage page = Open(files, html, waitForImages: false);
        WaitUntil(page, () => page.Console.Count >= 1 && ImagesSettled(page));

        Assert.Equal("decoded 4", Log(page));
        Assert.Equal(["/a.png", "/a.png?made", "/b.png", "/c.png"], files.Requests.Where(r => r.Contains(".png", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Images_do_not_load_when_the_page_opts_out()
    {
        MapResolver files = Files().Add("/index.html", "<img src=a.png onload=\"console.log('load')\"><script>console.log(document.images[0].complete)</script>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, LoadImages = false });
        Assert.Equal("false", Log(page));
    }

    [Fact]
    public void An_unsized_image_takes_its_natural_size_in_layout()
    {
        const string html = "<img id=i src=a.png onload=\"var i = this; setTimeout(() => console.log(i.offsetWidth, i.offsetHeight), 0)\">";
        using HeadlessPage page = Open(Files(), html);
        WaitUntil(page, () => page.Console.Count >= 1);
        Assert.Equal("4 2", Log(page));
    }

    [Fact]
    public void With_width_descriptors_the_src_attribute_is_no_candidate()
    {
        // At a 300px slot a.png is 1.33x; src, taken as a 1x candidate, would be nearer the screen's density and win.
        using HeadlessPage page = Open(Files(), "<img src=c.png srcset=\"a.png 400w\" sizes=300px onload=\"console.log(this.currentSrc.split('/').pop())\">");
        Assert.Equal("a.png", Log(page));
    }

    [Fact]
    public void Layout_follows_the_srcset_and_picture_choice()
    {
        // a.png is 4x2, b.png 8x4, c.png 16x8.
        const string html = "<img id=x2 srcset=\"b.png 2x\">" +
            "<img id=w srcset=\"a.png 400w, b.png 800w\" sizes=\"800px\">" +
            "<picture><source type=\"image/png\" srcset=\"c.png\"><img id=pic src=a.png></picture>" +
            "<img id=plain src=a.png>" +
            "<script>window.onload = () => console.log([...document.images].map(i => i.id + ':' + i.offsetWidth + 'x' + i.offsetHeight).join(' '))</script>";
        using HeadlessPage page = Open(Files(), html);
        WaitUntil(page, () => page.Console.Count >= 1);
        Assert.Equal("x2:4x2 w:8x4 pic:16x8 plain:4x2", Log(page));
    }

    [Fact]
    public void A_srcset_image_keeps_its_box_when_another_image_arrives_after_edits_that_cancel_out()
    {
        // src is only the fallback and does not exist: a box that lost the chosen source would show the alt text instead.
        const string html = "<div id=d><img id=i src=missing.png srcset=\"a.png 1x\" alt=none></div>" +
            "<script>window.onload = () => setTimeout(() => { var i = document.getElementById('i'), d = document.getElementById('d');" +
            "i.offsetWidth; var s = document.createElement('span'); d.appendChild(s); s.remove(); i.offsetWidth; var n = new Image();" +
            "n.onload = () => setTimeout(() => console.log(i.offsetWidth, i.offsetHeight, getComputedStyle(i).display), 50); n.srcset = 'b.png 1x'; }, 0)</script>";
        using HeadlessPage page = Open(Files(), html);
        WaitUntil(page, () => page.Console.Count >= 1);
        Assert.Equal("4 2 inline", Log(page));
    }
}
