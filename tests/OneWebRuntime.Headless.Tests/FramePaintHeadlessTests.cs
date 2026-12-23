using System;
using System.IO;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>What is inside a frame is painted in the frame's box and takes the pointer and the keys.</summary>
public sealed class FramePaintHeadlessTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    private static HeadlessPage Open(MapResolver files, string html)
    {
        HeadlessPage page = Pages.Open(files, html);
        page.RunUntilIdle();
        return page;
    }

    private static (int, int, int) Pixel(HeadlessPage page, int x, int y)
    {
        var image = page.Capture();
        if (Environment.GetEnvironmentVariable("FRAME_SHOT") is { } path)
        {
            using var file = File.Create(path);
            file.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {image.Width} {image.Height} 255\n"));
            for (int p = 0; p < image.Pixels.Length; p += 4)
            {
                file.Write(image.Pixels.AsSpan(p, 3));
            }
        }

        int i = ((y * image.Width) + x) * 4;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    // A button over a text field, each reporting what reaches it.
    private static string Widget(string name, string extra = "") =>
        "<link rel=stylesheet href=look.css><body>" + extra + "<button onclick=\"console.log('" + name + " click ' + event.clientX + ' ' + event.clientY + ' ' + (event.target === this))\">" + name + "</button>"
        + "<input oninput=\"console.log('" + name + " ' + this.value)\">";

    private static string Look(string color) =>
        "body { margin: 0; background: " + color + "; font: 14px sans-serif } button { display: block; width: 100px; height: 20px } input { display: block; box-sizing: border-box; width: 100px; height: 20px }";

    private const string Box = "<style>body{margin:0} iframe{position:absolute;border:0;width:150px;height:80px}</style>";

    [Fact]
    public void Frames_of_every_kind_are_painted_and_take_clicks_and_typing()
    {
        var files = new MapResolver()
            .Add("/same/a.html", Widget("same")).Add("/same/look.css", Look("#f00"), "text/css")
            .Add("/far/b.html", Widget("other")).Add("/far/look.css", Look("#0f0"), "text/css")
            .Add("/boxed/c.html", Widget("boxed")).Add("/boxed/look.css", Look("#00f"), "text/css")
            .Add("/nest/outer.html", "<body style='margin:0;background:#ff0'><iframe src=https://third.test/third/in.html style='border:0;margin:10px;width:120px;height:60px'></iframe>")
            .Add("/third/in.html", Widget("nested")).Add("/third/look.css", Look("#0ff"), "text/css");
        using HeadlessPage page = Open(files, Box
            + "<iframe id=a src=same/a.html style='left:0;top:0'></iframe><iframe id=b src=https://other.test/far/b.html style='left:200px;top:0'></iframe>"
            + "<iframe id=c sandbox=allow-scripts src=boxed/c.html style='left:0;top:100px'></iframe><iframe id=d src=https://other.test/nest/outer.html style='left:200px;top:100px'></iframe>"
            + "<iframe id=e srcdoc=\"<body style='margin:0;background:#f0f'>\" style='left:400px;top:0'></iframe>");

        Assert.Equal((255, 0, 0), Pixel(page, 140, 70));
        Assert.Equal((0, 255, 0), Pixel(page, 340, 70));
        Assert.Equal((0, 0, 255), Pixel(page, 140, 170));
        Assert.Equal((255, 255, 0), Pixel(page, 205, 105));
        Assert.Equal((0, 255, 255), Pixel(page, 320, 165));
        Assert.Equal((255, 0, 255), Pixel(page, 540, 70));
        Assert.Equal((255, 255, 255), Pixel(page, 175, 70));

        foreach ((int x, int y, string text) in new[] { (0, 0, "s"), (200, 0, "o"), (0, 100, "b"), (210, 110, "n") })
        {
            page.Interact(input => input.ClickAt(x + 50, y + 10));
            page.RunUntilIdle();
            page.Interact(input => input.ClickAt(x + 50, y + 30));
            page.Interact(input => input.TypeText(text));
            page.RunUntilIdle();
        }

        Assert.Equal("same click 50 10 true,same s,other click 50 10 true,other o,boxed click 50 10 true,boxed b,nested click 50 10 true,nested n", Log(page));
        Assert.Equal("d", Eval(page, "document.activeElement.id"));

        // Tab goes on from a frame into the next one.
        page.Interact(input => input.ClickAt(50, 30));
        page.Interact(input => input.PressKey("Tab"));
        page.Interact(input => input.TypeText("!"));
        page.RunUntilIdle();
        Assert.Equal("b", Eval(page, "document.activeElement.id"));
    }

    [Fact]
    public void A_frame_follows_its_element_its_scrolling_and_its_changes()
    {
        var files = new MapResolver().Add("/a.html",
            "<body style='margin:0'><div id=d style='height:40px;background:#f00'></div><div style='height:400px;background:#00f'></div>"
            + "<script>addEventListener('resize', () => parent.console.log('resize ' + innerWidth)); addEventListener('scroll', () => parent.console.log('scroll ' + scrollY));"
            + "addEventListener('mousemove', e => parent.console.log('move ' + e.clientX + ' ' + e.clientY), { once: true })</script>");
        using HeadlessPage page = Open(files, Box + "<iframe id=f scrolling=no src=a.html style='left:10px;top:10px'></iframe>");
        Assert.Equal((255, 0, 0), Pixel(page, 159, 20));
        Assert.Equal((255, 255, 255), Pixel(page, 165, 20));
        Assert.Equal("", Log(page));

        page.Interact(input => input.MoveTo(30, 30));
        page.Interact(input => input.Wheel(30, 30, 0, 40));
        page.RunUntilIdle();
        Assert.Equal((0, 0, 255), Pixel(page, 20, 20));
        Assert.Equal("move 20 20,scroll 40", Log(page));

        // The frame's own script changes what is shown.
        Eval(page, "const w = f.contentWindow; w.scrollTo(0, 0); w.document.getElementById('d').style.background = '#0f0'");
        page.RunUntilIdle();
        Assert.Equal((0, 255, 0), Pixel(page, 20, 20));

        Eval(page, "f.style.width = '200px'");
        page.RunUntilIdle();
        Assert.Equal((0, 255, 0), Pixel(page, 200, 20));
        page.RunUntilIdle();
        Assert.EndsWith("resize 200", Log(page), StringComparison.Ordinal);

        // Another document in the frame.
        files.Add("/b.html", "<body style='background:#ff0'>");
        Eval(page, "f.src = 'b.html'");
        page.RunUntilIdle();
        Assert.Equal((255, 255, 0), Pixel(page, 20, 20));

        Eval(page, "f.remove()");
        page.RunUntilIdle();
        Assert.Equal((255, 255, 255), Pixel(page, 20, 20));
    }

    [Fact]
    public void A_frame_that_may_not_be_shown_is_left_empty()
    {
        var files = new MapResolver().Add("/a.html", "<body style='background:#f00'>");
        using HeadlessPage page = Open(files, Box + "<iframe src=a.html style='left:0;top:0'></iframe>"
            + "<script>document.querySelector('iframe').contentDocument</script>"
            + "<div style='position:absolute;left:200px;top:0'><iframe sandbox srcdoc=\"<body style='background:#0f0'><script>console.log('ran')</script>\"></iframe></div>");
        Assert.Equal((255, 0, 0), Pixel(page, 50, 50));
        Assert.Equal((0, 255, 0), Pixel(page, 210, 50));
        Assert.DoesNotContain("ran", Log(page), StringComparison.Ordinal);
    }

    [Fact]
    public void Images_in_a_frame_resolve_against_the_frames_own_address()
    {
        var files = new MapResolver()
            .Add("/sub/a.html", "<body style='margin:0'><img src=g.png width=50 height=50>")
            .Add("/sub/s.html", "<body style='margin:0'><iframe style='border:0;width:100px;height:60px' srcdoc=\"<body style='margin:0'><img src=g.png width=50 height=50>\"></iframe>")
            .AddBytes("/sub/g.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgaGAAAAEEAIFw9selAAAAAElFTkSuQmCC"), "image/png");
        using HeadlessPage page = Open(files, Box + "<iframe src=sub/a.html style='left:0;top:0'></iframe><iframe src=sub/s.html style='left:200px;top:0'></iframe>");
        Assert.Equal((0, 128, 0), Pixel(page, 25, 25));
        Assert.Equal((0, 128, 0), Pixel(page, 225, 25));
    }

    [Fact]
    public void A_canvas_in_a_frame_is_drawn_from_the_start_and_when_added_later()
    {
        const string draw = "<body style='margin:0'><canvas width=40 height=40></canvas><script>"
            + "const paint = (c, color) => { const g = c.getContext('2d'); g.fillStyle = color; g.fillRect(0, 0, 40, 40) };"
            + "paint(document.querySelector('canvas'), '#f00');"
            + "addEventListener('message', () => { const c = document.body.appendChild(document.createElement('canvas')); c.width = c.height = 40; paint(c, '#00f') })</script>";
        var files = new MapResolver().Add("/a.html", draw).Add("/far/b.html", draw);
        using HeadlessPage page = Open(files, Box + "<iframe id=a src=a.html style='left:0;top:0'></iframe><iframe id=b src=https://other.test/far/b.html style='left:200px;top:0'></iframe>");
        Assert.Equal((255, 0, 0), Pixel(page, 20, 20));
        Assert.Equal((255, 0, 0), Pixel(page, 220, 20));
        Eval(page, "a.contentWindow.postMessage(1, '*'); b.contentWindow.postMessage(1, '*')");
        page.RunUntilIdle();
        Assert.Equal((0, 0, 255), Pixel(page, 60, 20));
        Assert.Equal((0, 0, 255), Pixel(page, 260, 20));
    }

    [Fact]
    public void A_frames_own_focus_takes_the_next_keys()
    {
        var files = new MapResolver().Add("/a.html",
            "<input id=i oninput=\"parent.console.log('frame ' + this.value)\"><script>addEventListener('message', () => i.focus())</script>")
            .Add("/far/b.html", "<input id=i><script>addEventListener('message', () => { i.focus(); parent.postMessage(document.activeElement.id || 'refused', '*') })</script>");
        using HeadlessPage page = Open(files, "<input id=p oninput=\"console.log('page ' + this.value)\"><iframe id=a src=a.html></iframe><iframe id=b src=https://other.test/far/b.html></iframe>"
            + "<script>addEventListener('message', e => console.log(e.data))</script>");
        Eval(page, "a.contentWindow.postMessage(1, '*')");
        page.RunUntilIdle();
        page.Interact(input => input.TypeText("x"));
        page.RunUntilIdle();
        Assert.Equal("a", Eval(page, "document.activeElement.id"));

        // The page takes the keys back; a frame of another origin cannot take them from it.
        Eval(page, "p.focus()");
        page.Interact(input => input.TypeText("y"));
        page.RunUntilIdle();
        Eval(page, "b.contentWindow.postMessage(1, '*')");
        page.RunUntilIdle();
        page.Interact(input => input.TypeText("z"));
        page.RunUntilIdle();
        Assert.Equal("frame x,page y,refused,page yz", Log(page));

        // focus() on the frame element gives its document the keys.
        Eval(page, "a.focus()");
        Eval(page, "a.contentDocument.getElementById('i').focus()");
        page.Interact(input => input.TypeText("w"));
        page.RunUntilIdle();
        Assert.EndsWith(",frame xw", Log(page), StringComparison.Ordinal);
    }

    [Fact]
    public void A_frames_media_queries_and_image_choices_are_its_own()
    {
        var files = new MapResolver()
            .Add("/sub/a.html", "<style>body{margin:0;background:#f00} @media (max-width:200px){body{background:#00f}}</style>"
                + "<picture><source media='(max-width:200px)' srcset='g.png 2x'><img src=none.png style='display:block'></picture>")
            .AddBytes("/sub/g.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgaGAAAAEEAIFw9selAAAAAElFTkSuQmCC"), "image/png");
        files.Add("/index.html", Box + "<iframe src=sub/a.html style='left:0;top:0'></iframe>");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, LoadImages = true });
        page.RunUntilIdle();
        // The 1 by 1 picture at twice the density covers no whole pixel; the blue is the frame's own media query.
        Assert.Equal((0, 0, 255), Pixel(page, 20, 20));
        Assert.Equal("0.5 true", Eval(page, "const i = document.querySelector('iframe').contentDocument.querySelector('img'); [i.getBoundingClientRect().width, i.currentSrc.endsWith('/sub/g.png')].join(' ')"));
    }

    [Fact]
    public void A_key_keeps_the_code_it_was_given()
    {
        using HeadlessPage page = Open(new MapResolver(), "<input id=i><script>i.focus(); onkeydown = onkeyup = e => console.log(e.type + ' ' + e.key + ' ' + e.code)</script>");
        page.Interact(input => input.PressKey("a", "KeyQ"));
        page.Interact(input => input.PressKey("Enter", ""));
        page.RunUntilIdle();
        Assert.Equal("keydown a KeyQ,keyup a KeyQ,keydown Enter ,keyup Enter ", Log(page));
    }
}
