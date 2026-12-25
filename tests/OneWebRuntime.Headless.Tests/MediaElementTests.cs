using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>The media element over a host player: selection, fetching, promises, autoplay, tainting and release.</summary>
public sealed partial class MediaElementTests
{
    // Reads "media" as playable and anything else as not; events arrive on Update, as the seam asks.
    internal sealed class Player : IMediaPlayer
    {
        private readonly Queue<string> _events = new();

        public event Action<string>? Event;

        public bool Disposed;
        public long FrameId = 1;
        public bool Green;
        public int ReadyState { get; private set; }

        // While set, a seek leaves the frame at the new position still to come: metadata only, and the last frame still there.
        public bool SeeksSlowly;
        private double _time;
        public int NetworkState { get; private set; }
        public bool Paused { get; private set; } = true;
        public bool Seeking => false;
        public bool Ended { get; private set; }
        public int ErrorCode { get; private set; }
        public string ErrorMessage => string.Empty;
        public double CurrentTime
        {
            get => Source is { CanSeek: false } ? PlayedBytes / 16000.0 : _time;
            set
            {
                // A position of a stream of unknown length is clamped into what is held, which starts where playback is.
                _time = value;
                if (SeeksSlowly)
                {
                    ReadyState = 1;
                    _events.Enqueue("seeking");
                }
            }
        }
        public double Duration => ReadyState == 0 ? double.NaN : Source is not { CanSeek: false } ? 4 : SourceEnded ? Consumed / 16000.0 : double.NaN;
        public double PlaybackRate { get; set; } = 1;
        public double DefaultPlaybackRate { get; set; } = 1;
        public double Volume { get; set; } = 1;
        public bool Muted { get; set; }
        public bool Loop { get; set; }
        public bool PreservesPitch { get; set; } = true;
        public int VideoWidth => ReadyState > 0 ? 2 : 0;
        public int VideoHeight => VideoWidth;
        public IReadOnlyList<MediaRange> Buffered => ReadyState == 0 ? [] : Source is not { CanSeek: false } ? [new(0, 4)]
            : PlayedBytes < Consumed ? [new(PlayedBytes / 16000.0, Consumed / 16000.0)] : [];
        public IReadOnlyList<MediaRange> Seekable => Buffered;
        public IReadOnlyList<MediaRange> Played => [];
        public (long Total, long Dropped, long Corrupted) FrameCounts => default;

        // With ranges, opening reads the start and, as for an index kept there, the end, on a thread of its own.
        public bool Streams { get; init; }
        public Stream? Source { get; private set; }
        private Task<string>? _opening;

        public bool CanStream => Streams;

        // A stream of unknown length is read on a thread of its own, up to 30 seconds ahead of the position, playing or not; 16,000 bytes
        // are a second, and each Update plays one. What was played is dropped, so it cannot be gone back to or played again.
        public bool Unbounded { get; init; }
        public bool CanStreamUnbounded => Unbounded;
        public long Consumed;
        public long PlayedBytes;
        public bool SourceEnded;
        public const int ReadAhead = 30 * 16000;
        public Task? Reading { get; private set; }

        private void Pull()
        {
            Stream stream = Source!;
            Reading = Task.Run(() =>
            {
                byte[] buffer = new byte[16000];
                int read = stream.Read(buffer, 0, buffer.Length);
                Interlocked.Add(ref Consumed, read);
                SourceEnded |= read == 0;
            });
        }

        private void Advance()
        {
            if (Reading is { IsCompleted: true } read)
            {
                Reading = null;
                if (!read.IsCompletedSuccessfully)
                {
                    return;
                }

                if (ReadyState == 0)
                {
                    Opened("media");
                }

                if (SourceEnded)
                {
                    _events.Enqueue("durationchange");
                }
            }

            if (ReadyState == 0)
            {
                return;
            }

            if (!Paused && !Ended)
            {
                PlayedBytes = Math.Min(Interlocked.Read(ref Consumed), PlayedBytes + 16000);
                if (SourceEnded && Reading is null && PlayedBytes == Consumed)
                {
                    Ended = Paused = true;
                    _events.Enqueue("pause");
                    _events.Enqueue("ended");
                }
            }

            if (Reading is null && !SourceEnded && Interlocked.Read(ref Consumed) - PlayedBytes < ReadAhead)
            {
                Pull();
            }
        }

        // While set, what was opened stays unread, as with a slow network: no event, readyState 0.
        public bool Hold { get; set; }
        private string? _held;

        private static string Head(Stream stream)
        {
            if (stream.Length < 5)
            {
                return new StreamReader(stream).ReadToEnd();
            }

            byte[] head = new byte[5];
            stream.Position = 0;
            stream.ReadExactly(head);
            stream.Position = stream.Length - 5;
            stream.ReadExactly(new byte[5]);
            return System.Text.Encoding.ASCII.GetString(head);
        }

        public void Open(Stream stream)
        {
            Source = stream;
            SourceEnded = false;
            Reading = null;
            Consumed = 0;
            PlayedBytes = 0;
            if (!stream.CanSeek)
            {
                NetworkState = 2;
                Pull();
            }
            else if (Hold)
            {
                _held = Head(stream);
            }
            else if (!Streams || stream is MemoryStream)
            {
                Opened(Head(stream));
            }
            else
            {
                NetworkState = 2;
                _opening = Task.Run(() => Head(stream));
            }
        }

        private void Opened(string text)
        {
            if (text == "media")
            {
                ReadyState = 4;
                NetworkState = 1;
                _events.Enqueue("loadedmetadata");
                if (!Paused)
                {
                    _events.Enqueue("playing");
                }

                _events.Enqueue("canplaythrough");
            }
            else
            {
                ErrorCode = 4;
                NetworkState = 3;
                _events.Enqueue("error");
            }
        }

        public IMediaSourceBackend? Attached { get; private set; }

        public void Open(IMediaSourceBackend source) => Attached = source;

        public void Close()
        {
            ReadyState = NetworkState = ErrorCode = 0;
            _time = 0;
            Paused = true;
            Ended = false;
            _events.Clear();
            _events.Enqueue("emptied");
        }

        public void Play()
        {
            if (Ended && Source is { CanSeek: false })
            {
                // Nothing to play again: it waits, for ever.
                Paused = false;
                _events.Enqueue("play");
                _events.Enqueue("waiting");
                return;
            }

            if (Paused)
            {
                Paused = false;
                _events.Enqueue("play");
                if (ReadyState == 4)
                {
                    _events.Enqueue("playing");
                }
            }
        }

        public void Pause()
        {
            if (!Paused)
            {
                Paused = true;
                _events.Enqueue("pause");
            }
        }

        public void FastSeek(double time) => CurrentTime = time;

        public void Update()
        {
            if (_opening is { IsCompleted: true } done)
            {
                _opening = null;
                Opened(done.IsCompletedSuccessfully ? done.Result : "");
            }

            if (Source is { CanSeek: false } && ErrorCode == 0)
            {
                Advance();
            }

            if (!Hold && _held is { } held)
            {
                _held = null;
                Opened(held);
            }

            while (_events.TryDequeue(out string? name))
            {
                Event?.Invoke(name);
            }
        }

        public bool TryGetFrame(out MediaFrame frame)
        {
            frame = new Solid(FrameId, Green);
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class Solid(long id, bool green) : MediaFrame
    {
        public override long Id => id;
        public override int Width => 2;
        public override int Height => 2;

        public override void CopyRgba(Span<byte> rgba)
        {
            rgba.Clear();
            for (int i = 0; i < 16; i += 4)
            {
                rgba[i + (green ? 1 : 0)] = rgba[i + 3] = 255;
            }
        }
    }

    private sealed class Source : IMediaSourceBackend
    {
        public event Action<string>? Event { add { } remove { } }
        public event Action<bool, string>? ListEvent { add { } remove { } }
        public event Action? TaskQueued { add { } remove { } }
        public string ReadyState => "closed";
        public double Duration { get; set; }
        public IReadOnlyList<ISourceBufferBackend> SourceBuffers => [];
        public IReadOnlyList<ISourceBufferBackend> ActiveSourceBuffers => [];
        public ISourceBufferBackend AddSourceBuffer(string type) => throw new NotSupportedException();
        public void RemoveSourceBuffer(ISourceBufferBackend buffer) { }
        public void EndOfStream(string? error) { }
        public void SetLiveSeekableRange(double start, double end) { }
        public void ClearLiveSeekableRange() { }
        public void Dispose() { }
    }

    internal sealed class Playback : IMediaPlayback
    {
        public List<Player> Players { get; } = [];
        public bool Streams { get; init; }
        public bool Holds { get; init; }
        public bool Unbounded { get; init; }

        public IMediaPlayer CreatePlayer(IClock clock)
        {
            var player = new Player { Streams = Streams, Hold = Holds, Unbounded = Unbounded };
            Players.Add(player);
            return player;
        }

        public IMediaSourceBackend CreateMediaSource() => new Source();
        public string CanPlayType(string type) => type.StartsWith("video/webm", StringComparison.Ordinal) ? "maybe" : "";
        public bool IsTypeSupported(string type) => false;
        public MediaDecodingSupport DecodingInfo(MediaDecodingQuery query) => default;
    }

    private static HeadlessPage Open(string script, Playback? playback)
    {
        var files = new MapResolver()
            .Add("/index.html", "<body><script>window.log = []; function watch(v) { for (const t of ['loadstart','emptied','loadedmetadata','canplaythrough','play','playing','pause','error']) v.addEventListener(t, () => log.push(t)); return v; }\n" + script + "</script>")
            .Add("/a.webm", "media")
            .Add("/bad.webm", "junk");
        var page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = playback });
        FinishLoads(page);
        return page;
    }

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    private static void Run(HeadlessPage page, string script)
    {
        Eval(page, script);
        FinishLoads(page);
    }

    // Runs until nothing is queued and no load is in flight. RunUntilIdle alone waits a quarter of a second for work on other threads, which
    // a busy machine can take longer for.
    private static void FinishLoads(HeadlessPage page)
    {
        page.RunUntilIdle();
        for (int i = 0; i < 1000 && page.Script.Loop.ExternalOperations > 0; i++)
        {
            System.Threading.Thread.Sleep(10);
            page.RunUntilIdle();
        }

        // A load queues its last task before it stops counting.
        page.RunUntilIdle(0);
    }

    private static (int, int, int) Pixel(HeadlessPage page, int x, int y)
    {
        var image = page.Capture();
        int i = ((y * image.Width) + x) * 4;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    [Fact]
    public void The_current_frame_is_drawn_and_follows_playback()
    {
        var playback = new Playback();
        using HeadlessPage page = Open(
            "document.body.style.margin = 0; window.v = document.createElement('video'); v.style.cssText = 'display:block;width:100px;height:100px';"
            + "v.muted = true; v.src = 'a.webm'; document.body.append(v);",
            playback);
        Assert.Equal((255, 0, 0), Pixel(page, 50, 50));

        Eval(page, "v.play()");
        page.RunUntilIdle(100);
        Player player = Assert.Single(playback.Players);
        (player.FrameId, player.Green) = (2, true);
        page.RunUntilIdle(100);
        Assert.Equal((0, 255, 0), Pixel(page, 50, 50));

        Run(page, "v.pause(); v.removeAttribute('src'); v.load()");
        Assert.Equal((255, 255, 255), Pixel(page, 50, 50));
    }

    [Fact]
    public void A_seeking_video_keeps_its_last_picture_and_gives_a_canvas_none()
    {
        var files = new MapResolver()
            .Add("/index.html", "<body style='margin:0'><video muted src=a.webm poster=blue.svg style='display:block;width:100px;height:100px'></video>")
            .Add("/blue.svg", "<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100'><rect width='100' height='100' fill='blue'/></svg>", "image/svg+xml")
            .Add("/a.webm", "media");
        var playback = new Playback();
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = playback });
        page.RunUntilIdle();
        Assert.Equal((0, 0, 255), Pixel(page, 50, 50));
        Eval(page, "window.v = document.querySelector('video'); v.play()");
        page.RunUntilIdle(100);
        Assert.Equal((255, 0, 0), Pixel(page, 50, 50));
        Run(page, "v.pause()");

        Assert.Single(playback.Players).SeeksSlowly = true;
        Run(page, "v.currentTime = 2; v.currentTime = 3");
        Assert.Equal("1", Eval(page, "v.readyState"));
        Assert.Equal((255, 0, 0), Pixel(page, 50, 50));

        // HTML "check the usability of the image argument": bad at HAVE_METADATA.
        Run(page, "const c = document.createElement('canvas'); window.g = c.getContext('2d'); g.drawImage(v, 0, 0); window.pattern = g.createPattern(v, 'repeat');"
            + "createImageBitmap(v).then(() => window.bitmap = 'made', e => window.bitmap = e.name)");
        Assert.Equal("0,null,InvalidStateError", Eval(page, "[g.getImageData(0, 0, 1, 1).data[3], String(pattern), bitmap].join()"));

        Run(page, "v.removeAttribute('src'); v.load()");
        Assert.Equal((0, 0, 255), Pixel(page, 50, 50));
    }

    [Theory]
    [InlineData("v.currentTime = 2; v.src = 'a.webm';")]
    [InlineData("v.src = 'a.webm'; v.currentTime = 2;")]
    public void A_start_position_set_before_loading_is_used_once(string load)
    {
        var playback = new Playback();
        using HeadlessPage page = Open("window.v = document.createElement('video'); v.muted = true; " + load, playback);
        Player player = Assert.Single(playback.Players);
        Assert.Equal(2, player.CurrentTime);
        Assert.Equal("2", Eval(page, "v.currentTime"));

        Run(page, "v.src = 'a.webm?next'");
        Assert.Equal(0, player.CurrentTime);
        Assert.Equal("0", Eval(page, "v.currentTime"));
    }

    [Theory]
    [InlineData("v.currentTime = 3")]
    [InlineData("v.fastSeek(3)")]
    public void A_seek_of_a_loaded_video_does_not_move_where_the_next_source_starts(string seek)
    {
        var playback = new Playback();
        using HeadlessPage page = Open("window.v = document.createElement('video'); v.muted = true; v.src = 'a.webm';", playback);
        Run(page, seek);
        Player player = Assert.Single(playback.Players);
        Assert.Equal(3, player.CurrentTime);

        Run(page, "v.src = 'a.webm?next'");
        Assert.Equal(0, player.CurrentTime);
        Assert.Equal("0", Eval(page, "v.currentTime"));
    }

    [Fact]
    public void A_video_in_a_frame_is_drawn_and_a_poster_stands_until_playback()
    {
        var files = new MapResolver()
            .Add("/index.html", "<body style='margin:0'><iframe src=f.html style='display:block;border:0;width:100px;height:100px'></iframe>")
            .Add("/f.html", "<body style='margin:0'><video muted src=a.webm poster=none.png style='display:block;width:100px;height:100px'></video>")
            .Add("/a.webm", "media");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = new Playback() });
        FinishLoads(page);
        Assert.Equal((255, 255, 255), Pixel(page, 50, 50));
        Eval(page, "document.querySelector('iframe').contentDocument.querySelector('video').play()");
        page.RunUntilIdle(100);
        Assert.Equal((255, 0, 0), Pixel(page, 50, 50));
    }

    [Fact]
    public void A_player_that_is_ready_long_after_the_last_event_is_still_heard()
    {
        var playback = new Playback { Holds = true };
        using HeadlessPage page = Open("window.v = watch(document.createElement('video')); v.muted = true; v.src = 'a.webm';", playback);
        // The stalled player does not keep the page busy, and is still asked while time passes.
        Assert.Equal(StopReason.Idle, page.RunUntilIdle(10_000).Reason);
        Assert.Single(playback.Players).Hold = false;
        page.AdvanceTime(1000);
        Assert.Equal("loadstart,loadedmetadata,canplaythrough", Eval(page, "log.join()"));
    }

    [Fact]
    public void A_src_loads_and_plays_and_the_promise_resolves()
    {
        var playback = new Playback();
        HeadlessPage page = Open("window.v = watch(document.createElement('video')); v.muted = true; v.src = 'a.webm'; v.play().then(() => log.push('resolved'));", playback);
        using (page)
        {
            Assert.Equal("play,loadstart,loadedmetadata,playing,canplaythrough,resolved", Eval(page, "log.join()"));
            Assert.Equal("4,4,2,false,https://headless.test/a.webm", Eval(page, "[v.duration, v.readyState, v.videoWidth, v.paused, v.currentSrc].join()"));
            Run(page, "log.length = 0; v.pause()");
            Assert.Equal("pause", Eval(page, "log.join()"));
        }

        Assert.All(playback.Players, p => Assert.True(p.Disposed));
    }

    [Fact]
    public void Play_with_sound_needs_a_gesture_and_a_new_load_aborts_a_pending_play()
    {
        using HeadlessPage page = Open(
            """
            window.v = document.createElement('video'); v.src = 'a.webm';
            v.play().catch(e => log.push(e.name));
            const w = document.createElement('video'); w.muted = true; w.src = 'a.webm';
            w.play().catch(e => log.push(e.name)); w.load();
            """,
            new Playback());
        Assert.Equal("NotAllowedError,AbortError", Eval(page, "log.join()"));
    }

    [Fact]
    public void Sources_are_tried_in_order_and_a_bad_src_is_an_element_error()
    {
        using HeadlessPage page = Open(
            """
            window.v = watch(document.createElement('video'));
            for (const [src, type] of [['a.webm', 'video/x-none'], ['missing.webm', ''], ['bad.webm', ''], ['a.webm', 'video/webm']]) {
              const s = document.createElement('source'); s.src = src; if (type) s.type = type;
              s.onerror = () => log.push('source-error'); v.append(s);
            }
            """,
            new Playback());
        Assert.Equal("loadstart,source-error,source-error,source-error,loadedmetadata,canplaythrough", Eval(page, "log.join()"));
        Run(page, "log.length = 0; v.innerHTML = ''; v.src = 'bad.webm'; v.muted = true; v.play().catch(e => log.push(e.name))");
        Assert.Equal("emptied,play,loadstart,error,NotSupportedError", Eval(page, "log.join()"));
        Assert.Equal("4,3", Eval(page, "[v.error.code, v.networkState].join()"));
    }

    [Fact]
    public void Cross_origin_media_taints_a_canvas_and_needs_the_servers_consent_with_crossorigin()
    {
        var files = new MapResolver()
            .Add("/index.html", "<body><script>window.draw = async (src, cors) => { window.result = undefined; const v = document.createElement('video'); if (cors) v.crossOrigin = 'anonymous'; v.src = src;"
                + " await new Promise(r => { v.oncanplaythrough = r; v.onerror = r; }); if (v.error) return window.result = 'error';"
                + " const c = document.createElement('canvas'); const g = c.getContext('2d'); g.drawImage(v, 0, 0);"
                + " try { window.result = g.getImageData(0, 0, 1, 1).data.join(); } catch (e) { window.result = e.name; } };</script>")
            .Add("/a.webm", "media");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = new Playback() });
        Run(page, "draw('a.webm')");
        Assert.Equal("255,0,0,255", Eval(page, "result"));
        Run(page, "draw('https://other.test/a.webm')");
        Assert.Equal("SecurityError", Eval(page, "result"));
        Run(page, "draw('https://other.test/a.webm', true)");
        Assert.Equal("error", Eval(page, "result"));
    }

    [Fact]
    public void Navigating_away_releases_the_players()
    {
        var playback = new Playback();
        using HeadlessPage page = Open("window.v = document.createElement('video'); v.src = 'a.webm';", playback);
        Player player = Assert.Single(playback.Players);
        Assert.False(player.Disposed);
        Run(page, "location.href = 'bad.webm'");
        Assert.True(player.Disposed);
    }

    [Fact]
    public void Without_a_player_nothing_can_be_played()
    {
        using HeadlessPage page = Open("window.v = document.createElement('video'); v.src = 'a.webm'; v.muted = true; v.play().catch(e => log.push(e.name));", null);
        Assert.Equal("NotSupportedError|3||false", Eval(page, "[log.join(), v.networkState, v.canPlayType('video/webm'), MediaSource.isTypeSupported('video/webm')].join('|')"));
    }

    [Fact]
    public void A_hosts_own_picture_shows_in_a_video_that_cannot_be_played_until_the_host_takes_it_away()
    {
        using HeadlessPage page = Open("document.body.innerHTML = \"<video style='position:absolute;left:0;top:0;width:100px;height:100px' src='/a.webm'></video>\";", playback: null);
        void Show(MediaFrame? picture) => page.RunOnLoop(() =>
        {
            var video = Hosting.ScriptingContext.MutableNodeOf((Dom.Node)page.Script.DocumentObject!.QuerySelector("video")!);
            page.Layout.ShowVideoPicture(video, picture);
            return true;
        });
        Show(new Solid(1, green: true));
        page.RunUntilIdle(100);
        Assert.Equal((0, 255, 0), Pixel(page, 50, 50));
        Show(null);
        page.RunUntilIdle(100);
        Assert.Equal((255, 255, 255), Pixel(page, 50, 50));
    }

    [Fact]
    public void A_MediaSource_is_attached_to_the_player_although_preload_is_none()
    {
        var playback = new Playback();
        using HeadlessPage page = Open("window.v = document.createElement('video'); v.preload = 'none'; document.body.append(v); v.src = URL.createObjectURL(new MediaSource());", playback);
        page.RunUntilIdle(100);
        Assert.NotNull(Assert.Single(playback.Players).Attached);
    }
}
