using System;
using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed partial class MediaElementTests
{
    private const string Controlled =
        "document.body.style.margin = 0; window.v = watch(document.createElement('video')); v.id = 'v'; v.controls = true; v.style.cssText = 'display:block;width:400px;height:300px';"
        + "v.addEventListener('seeked', () => log.push('seeked')); v.src = 'a.webm'; document.body.append(v);";

    private static MediaControlInfo Control(HeadlessPage page, MediaControlKind kind)
    {
        MediaControlInfo? found = null;
        page.RunOnLoop(() =>
        {
            found = page.View.GetMediaControls(page.View.NodeOf(page.Document.GetElementById("v")!)).Single(c => c.Kind == kind);
            return string.Empty;
        });
        return found!.Value;
    }

    private static void Click(HeadlessPage page, double x, double y)
    {
        page.Interact(input => input.ClickAt(x, y));
        page.RunUntilIdle(100);
    }

    private static void Press(HeadlessPage page, MediaControlKind kind)
    {
        var bounds = Control(page, kind).Bounds;
        Click(page, bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
    }

    private sealed class Following : INavigationPolicy
    {
        public int Asked { get; private set; }

        public NavigationDecision Decide(NavigationRequest request)
        {
            Asked++;
            return NavigationDecision.Cancel;
        }
    }

    // As Chrome does: the picture follows the link, the control panel along the bottom (buttons and the gaps between them) does not.
    [Fact]
    public void A_click_on_the_controls_of_a_video_in_a_link_does_not_follow_it()
    {
        var policy = new Following();
        var files = new MapResolver()
            .Add("/index.html", "<body><script>window.log = []; function watch(v) { return v; }" + Controlled + "const a = document.createElement('a'); a.href = '/dest'; document.body.append(a); a.append(v);</script>")
            .Add("/a.webm", "media");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = new Playback(), NavigationPolicy = policy });
        page.RunUntilIdle();
        foreach (MediaControlKind kind in new[] { MediaControlKind.PlayPause, MediaControlKind.Mute })
        {
            Press(page, kind);
        }

        var play = Control(page, MediaControlKind.PlayPause).Bounds;
        Click(page, 390, play.Y + 1);
        Assert.Equal(0, policy.Asked);
        Click(page, 200, 100);
        Assert.Equal(1, policy.Asked);
        Eval(page, "v.click()");
        page.RunUntilIdle(100);
        Assert.Equal(2, policy.Asked);
    }

    [Fact]
    public void Controls_of_a_playing_video_stay_under_the_pointer_long_after_the_clock_started()
    {
        // A clock that has run for an hour, as a real one has: input and frames still count from the same origin.
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        clock.Advance(TimeSpan.FromHours(1));
        var files = new MapResolver()
            .Add("/index.html", "<body><script>window.log = []; function watch(v) { return v; }" + Controlled + "</script>")
            .Add("/a.webm", "media");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = new Playback(), Clock = clock });
        FinishLoads(page);
        Assert.Equal("true", Eval(page, "String(Math.abs(document.timeline.currentTime - performance.now()) < 100)"));
        Click(page, 200, 100);
        page.RunUntilIdle(5000);

        var mute = Control(page, MediaControlKind.Mute).Bounds;
        page.Interact(input => input.MoveTo(mute.X + (mute.Width / 2), mute.Y + (mute.Height / 2)));
        page.RunUntilIdle(500);
        Press(page, MediaControlKind.Mute);
        Assert.Equal("true false", Eval(page, "v.muted + ' ' + v.paused"));
    }

    [Fact]
    public void The_full_screen_button_is_the_engines_own_whatever_the_page_cancels()
    {
        using HeadlessPage page = Open(Controlled + "for (const t of ['click', 'mousedown', 'mouseup', 'pointerdown', 'pointerup']) addEventListener(t, e => { e.preventDefault(); e.stopImmediatePropagation(); }, true);", new Playback());
        page.RunUntilIdle(100);
        Press(page, MediaControlKind.Fullscreen);
        Assert.True(page.Navigable.IsFullscreen);
        Assert.Equal("true 800 600", Eval(page, "const r = v.getBoundingClientRect(); [document.fullscreenElement === v, r.width, r.height].join(' ')"));
        // The renderer's media element is told, which its controls show.
        bool Told() => page.RunOnLoop(() => page.View.GetMedia(page.View.NodeOfEventNode(
            Hosting.ScriptingContext.MutableNodeOf((Dom.Node)page.Script.DocumentObject!.QuerySelector("video")!)))!.Fullscreen);
        page.RunUntilIdle(100);
        Assert.True(Told());
        Press(page, MediaControlKind.Fullscreen);
        Assert.False(page.Navigable.IsFullscreen);
        page.RunUntilIdle(100);
        Assert.False(Told());
    }

    [Fact]
    public void The_built_in_controls_drive_the_element_and_the_page_hears_only_the_elements_events()
    {
        var playback = new Playback();
        using HeadlessPage page = Open(Controlled, playback);
        page.RunUntilIdle(100);
        Run(page, "log.length = 0");
        Assert.Equal("play", Control(page, MediaControlKind.PlayPause).Name);
        Assert.False(Control(page, MediaControlKind.PlayPause).Disabled);

        // A click on the picture plays, one on the button pauses.
        Click(page, 200, 100);
        Assert.Equal("false play,playing", Eval(page, "v.paused + ' ' + log"));
        Assert.Equal("pause", Control(page, MediaControlKind.PlayPause).Name);
        Press(page, MediaControlKind.PlayPause);
        Assert.Equal("true play,playing,pause", Eval(page, "v.paused + ' ' + log"));

        Run(page, "log.length = 0");
        byte[] unmuted = page.Capture().Pixels.ToArray();
        Press(page, MediaControlKind.Mute);
        Assert.Equal("true", Eval(page, "String(v.muted)"));

        // The picture of the controls follows.
        Assert.False(unmuted.AsSpan().SequenceEqual(page.Capture().Pixels.ToArray()));

        // Three quarters along the bar of a four second resource.
        var bar = Control(page, MediaControlKind.Timeline).Bounds;
        Click(page, bar.X + (bar.Width * 0.75), bar.Y + (bar.Height / 2));
        Assert.Equal("3", Eval(page, "Math.round(v.currentTime)"));

        // With the focus on the player, the space bar plays and pauses.
        Run(page, "v.focus()");
        page.Interact(input => input.PressKey(" "));
        page.RunUntilIdle(100);
        Assert.Equal("false", Eval(page, "String(v.paused)"));
        page.Interact(input => input.PressKey(" "));
        page.RunUntilIdle(100);
        Assert.Equal("true", Eval(page, "String(v.paused)"));

        // What script does shows on the controls.
        Run(page, "v.muted = false; v.play()");
        Assert.Equal("pause", Control(page, MediaControlKind.PlayPause).Name);
        Assert.Equal("mute", Control(page, MediaControlKind.Mute).Name);
    }

    [Fact]
    public void PreservesPitch_reaches_the_player()
    {
        var playback = new Playback();
        using HeadlessPage page = Open(Controlled + "v.preservesPitch = false;", playback);
        Assert.False(Assert.Single(playback.Players).PreservesPitch);
        Run(page, "v.preservesPitch = true");
        Assert.True(playback.Players[0].PreservesPitch);
    }

    [Theory]
    [InlineData("v.src = 'a.webm';")]
    [InlineData("const s = document.createElement('source'); s.src = 'a.webm'; s.type = 'video/webm'; v.append(s);")]
    public void With_preload_none_the_source_is_chosen_and_fetched_only_to_play(string source)
    {
        var playback = new Playback();
        using HeadlessPage page = Open("window.v = watch(document.createElement('video')); v.preload = 'none'; v.muted = true; document.body.append(v);" + source, playback);
        Assert.Equal("true 1 0", Eval(page, "v.currentSrc.endsWith('/a.webm') + ' ' + v.networkState + ' ' + v.readyState"));
        Run(page, "v.play()");
        page.RunUntilIdle(100);
        Assert.Equal("4 false", Eval(page, "v.readyState + ' ' + v.paused"));
    }

    [Fact]
    public void A_showing_cue_is_drawn_over_the_picture()
    {
        var playback = new Playback();
        using HeadlessPage page = Open(
            "document.body.style.margin = 0; window.v = document.createElement('video'); v.muted = true; v.style.cssText = 'display:block;width:2px;height:2px';"
            + "v.src = 'a.webm'; document.body.append(v); window.t = v.addTextTrack('captions'); t.mode = 'showing';",
            playback);
        Assert.Equal((255, 0, 0), Pixel(page, 1, 1));

        // The picture is two pixels wide, so the cue's background covers it.
        Run(page, "const c = new VTTCue(0, 4, 'words'); c.snapToLines = false; c.line = 0; t.addCue(c)");
        page.RunUntilIdle(100);
        Assert.NotEqual((255, 0, 0), Pixel(page, 1, 1));

        Run(page, "t.mode = 'hidden'");
        page.RunUntilIdle(100);
        Assert.Equal((255, 0, 0), Pixel(page, 1, 1));
    }

    // The capture listeners are the page's own, added before there is any media element.
    [Theory]
    [InlineData("const root = document.body;", "window")]
    [InlineData("const d = document.createElement('div'); document.body.append(d); const root = d.attachShadow({ mode: 'open' });", "root")]
    public void A_listener_in_the_capture_phase_hears_only_the_elements_events(string setup, string target)
    {
        var playback = new Playback();
        using HeadlessPage page = Open(
            "document.body.style.margin = 0; " + setup + "window.seen = []; const on = " + target + ";"
            + "for (const t of ['play','playing','pause']) on.addEventListener(t, e => { seen.push(t); if (window.stop) e.stopImmediatePropagation(); }, true);"
            + "window.v = watch(document.createElement('video')); v.id = 'v'; v.controls = true; v.muted = true; v.style.cssText = 'display:block;width:400px;height:300px';"
            + "v.src = 'a.webm'; root.append(v);",
            playback);
        page.RunUntilIdle(100);
        Click(page, 200, 100);
        Click(page, 200, 100);
        Assert.Equal("true|play,playing,pause", Eval(page, "v.paused + '|' + seen"));

        // Stopped on its way, an event reaches no one further; the controls still follow the element.
        Run(page, "log.length = seen.length = 0; window.stop = true; v.play()");
        page.RunUntilIdle(100);
        Assert.Equal("play,playing|", Eval(page, "seen + '|' + log"));

        // Events that script makes are the page's business.
        Run(page, "window.stop = false; seen.length = 0; v.dispatchEvent(new Event('pause'))");
        Assert.Equal("pause|pause", Eval(page, "seen + '|' + log"));
    }
}
