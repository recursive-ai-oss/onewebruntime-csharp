using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Media of unknown length, as a live radio stream: read as it arrives, never gathered, and let go of with the element's load.</summary>
public sealed class MediaLiveStreamTests
{
    // A body without end, or of Left bytes; while silent it sends nothing more.
    private sealed class Body : Stream
    {
        private long _sent;
        public long Sent => Interlocked.Read(ref _sent);
        public long Left = long.MaxValue;
        public int LargestRead;
        public bool Silent;
        public volatile bool Closed;
        public CancellationToken Request { get; set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Silent)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            ObjectDisposedException.ThrowIf(Closed, this);
            LargestRead = Math.Max(LargestRead, buffer.Length);
            int take = (int)Math.Min(Left, buffer.Length);
            Left -= take;
            Interlocked.Add(ref _sent, take);
            return take;
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Radio(MapResolver files, params (string Name, string Value)[] headers) : IResourceResolver
    {
        // The body of the last request, and how long the next one is.
        public Body Body { get; private set; } = new();
        public long Length = long.MaxValue;
        public int Requests;
        public string? AcceptEncoding;

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            if (request.Url.AbsolutePath != "/live.mp3")
            {
                return files.FetchAsync(request, cancellationToken);
            }

            Body = new Body { Left = Length, Request = cancellationToken };
            AcceptEncoding = request.Headers.FirstOrDefault(h => h.Key == "Accept-Encoding").Value;
            Interlocked.Increment(ref Requests);
            return new(new ResourceResponse(200, Body) { FinalUrl = request.Url, Headers = [.. headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value))] });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            files.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    private const string Play =
        "window.log = []; window.a = new Audio(); for (const t of ['durationchange','loadedmetadata','playing','pause','ended','error']) a.addEventListener(t, () => log.push(t));" +
        "a.muted = true; a.src = 'live.mp3'; a.play().then(() => log.push('resolved'), e => log.push(e.name));";

    private static (HeadlessPage, Radio, MediaElementTests.Playback) Open(bool unbounded = true, params (string, string)[] headers)
    {
        var files = new MapResolver().Add("/index.html", "<body>").Add("/a.webm", "media").Add("/next.html", "next");
        var radio = new Radio(files, headers);
        var playback = new MediaElementTests.Playback { Unbounded = unbounded };
        var page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = radio, Playback = playback });
        page.RunUntilIdle();
        return (page, radio, playback);
    }

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    // The body and the player run on threads of their own, so virtual time is moved on until they have got there.
    private static void Until(HeadlessPage page, Func<bool> done, double step = 20)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "not reached");
            page.AdvanceTime(step);
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void An_endless_stream_plays_with_an_infinite_duration_and_only_one_chunk_is_held()
    {
        var (page, radio, playback) = Open();
        using HeadlessPage _ = page;
        Eval(page, Play);
        Until(page, () => Eval(page, "log.includes('resolved')") == "true");
        Assert.Equal("durationchange,loadedmetadata,playing,resolved", Eval(page, "log.join()"));
        Assert.Equal("Infinity 1 0 Infinity 2 false", Eval(page, "[a.duration, a.seekable.length, a.seekable.start(0), a.seekable.end(0), a.networkState, a.paused].join(' ')"));

        MediaElementTests.Player player = Assert.Single(playback.Players);
        Until(page, () => player.PlayedBytes > 1024 * 1024);
        Assert.Equal("true", Eval(page, "a.currentTime > 60"));

        // Nothing is read ahead of the player: at most the one chunk the library holds.
        Eval(page, "a.pause()");
        Until(page, () => player.Reading is null && player.Consumed - player.PlayedBytes >= MediaElementTests.Player.ReadAhead);
        Assert.InRange(radio.Body.Sent - Interlocked.Read(ref player.Consumed), 0, 64 * 1024);
        Assert.InRange(radio.Body.LargestRead, 1, 64 * 1024);

        // Paused, or out of the document, the request stays; play goes on with it.
        long before = Interlocked.Read(ref player.Consumed);
        Eval(page, "document.body.append(a); a.remove()");
        page.AdvanceTime(5000);
        Assert.False(radio.Body.Closed);
        Eval(page, "a.play()");
        Until(page, () => Interlocked.Read(ref player.Consumed) > before + 65536);
        Assert.False(radio.Body.Request.IsCancellationRequested);
    }

    [Theory]
    [InlineData("a.src = 'a.webm'")]
    [InlineData("a.load()")]
    [InlineData("a.removeAttribute('src'); a.load()")]
    [InlineData(null)]
    [InlineData("location.href = 'next.html'")]
    public async Task A_new_load_navigation_and_closing_the_page_end_the_request(string? script)
    {
        var (page, radio, playback) = Open();
        using HeadlessPage _ = page;
        Eval(page, Play);
        Until(page, () => Eval(page, "log.includes('resolved')") == "true");
        Body body = radio.Body;
        CancellationToken request = body.Request;
        Assert.False(body.Closed);

        // A reader waiting for the network is woken too.
        body.Silent = true;
        MediaElementTests.Player player = playback.Players[0];
        Until(page, () => player.Reading is { IsCompleted: false });
        Task waiting = player.Reading!;
        if (script is null)
        {
            page.Dispose();
        }
        else
        {
            Eval(page, script);
            if (script != "a.load()")
            {
                Until(page, () => request.IsCancellationRequested);
            }
        }

        Assert.True(request.IsCancellationRequested);
        Assert.True(body.Closed);
        await waiting.ContinueWith(_ => { }, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void A_body_without_a_length_that_ends_is_read_to_its_end()
    {
        var (page, radio, playback) = Open();
        using HeadlessPage _ = page;
        radio.Length = 100_000;
        Eval(page, Play);
        Until(page, () => playback.Players.Count == 1 && playback.Players[0].SourceEnded);
        Assert.Equal(100_000, playback.Players[0].Consumed);
    }

    [Fact]
    public void A_broadcast_fails_at_once_for_a_player_that_takes_no_such_stream()
    {
        var (page, radio, _) = Open(unbounded: false, ("icy-br", "128"));
        using HeadlessPage disposed = page;
        Eval(page, Play);
        Until(page, () => Eval(page, "log.includes('error')") == "true");
        Assert.Equal("4 0", Eval(page, "a.error.code + ' ' + a.readyState"));
        Assert.Equal(0, radio.Body.Sent);
        Assert.True(radio.Body.Closed);
        Assert.Contains(page.Console, m => m.Text.Contains("live media stream", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Content-Length", "5")]
    [InlineData("Accept-Ranges", "bytes")]
    [InlineData("Content-Encoding", "gzip")]
    public void A_response_with_a_length_or_ranges_is_read_whole_as_before(string header, string value)
    {
        var (page, radio, playback) = Open(unbounded: true, (header, value));
        using HeadlessPage _ = page;
        radio.Length = 5;
        Eval(page, Play);
        Until(page, () => playback.Players.Count == 1 && playback.Players[0].Source is not null);
        Assert.IsType<MemoryStream>(playback.Players[0].Source);
        Assert.Equal("identity", radio.AcceptEncoding);
    }

    [Fact]
    public void A_body_that_can_seek_is_of_known_length_without_the_header()
    {
        var files = new MapResolver().Add("/index.html", "<body>");
        var playback = new MediaElementTests.Playback { Unbounded = true };
        using var page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = new Bare(files), Playback = playback });
        page.RunUntilIdle();
        Eval(page, Play);
        Until(page, () => playback.Players.Count == 1 && playback.Players[0].Source is not null);
        Assert.IsType<MemoryStream>(playback.Players[0].Source);
    }

    // Answers as a host's own files may: a body in memory and no headers.
    private sealed class Bare(MapResolver files) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            request.Url.AbsolutePath == "/live.mp3"
                ? new(new ResourceResponse(200, new MemoryStream("media"u8.ToArray())))
                : files.FetchAsync(request, cancellationToken);

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            files.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    [Theory]
    [InlineData("a.play()", false)]
    [InlineData("a.currentTime = 0", true)]
    [InlineData("a.currentTime = 0; a.play()", false)]
    public void A_clip_that_has_ended_is_asked_for_again(string script, bool paused)
    {
        var (page, radio, playback) = Open();
        using HeadlessPage _ = page;
        radio.Length = 100_000;
        Eval(page, Play);
        Until(page, () => Eval(page, "log.includes('ended')") == "true");
        Assert.Equal(1, radio.Requests);
        Assert.Equal("6.25 0 true", Eval(page, "[a.duration, a.seekable.length, a.ended].join(' ')"));
        Eval(page, "log.length = 0; " + script);
        MediaElementTests.Player player = Assert.Single(playback.Players);
        Until(page, () => radio.Requests == 2 && player.ReadyState == 4);
        if (paused)
        {
            page.AdvanceTime(1000);
            Assert.Equal("true", Eval(page, "a.paused"));
        }
        else
        {
            Until(page, () => Eval(page, "log.includes('ended')") == "true");
            Assert.Equal(100_000, player.Consumed);
        }
    }

    [Fact]
    public void A_looping_clip_is_asked_for_again_and_does_not_end()
    {
        var (page, radio, playback) = Open();
        using HeadlessPage _ = page;
        radio.Length = 100_000;
        Eval(page, "window.ends = 0;" + Play + "a.loop = true; a.addEventListener('ended', () => ends++);");
        Until(page, () => radio.Requests >= 3);
        Assert.Equal("0 false", Eval(page, "ends + ' ' + a.paused"));
        Assert.False(Assert.Single(playback.Players).Loop);
    }

    // Moves virtual time on, giving the body's and the player's threads their turn.
    private static void Run(HeadlessPage page, double milliseconds)
    {
        for (double t = 0; t < milliseconds; t += 20)
        {
            page.AdvanceTime(20);
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void A_loop_over_a_short_clip_asks_once_a_second_and_keeps_how_it_plays()
    {
        var (page, radio, playback) = Open();
        using HeadlessPage _ = page;
        radio.Length = 3200;
        Eval(page, Play + "a.loop = true; a.playbackRate = 2; a.volume = 0.5; a.preservesPitch = false;");
        Run(page, 5000);
        Assert.InRange(radio.Requests, 3, 6);
        MediaElementTests.Player player = Assert.Single(playback.Players);
        Assert.Equal("2 0.5 true false false", Eval(page, "[a.playbackRate, a.volume, a.muted, a.preservesPitch, a.ended].join(' ')"));
        Assert.Equal((2, 0.5, true, false), (player.PlaybackRate, player.Volume, player.Muted, player.PreservesPitch));
    }

    [Fact]
    public void A_loop_over_a_stream_with_nothing_to_play_ends()
    {
        var (page, radio, _) = Open();
        using HeadlessPage used = page;
        radio.Length = 0;
        Eval(page, Play + "a.loop = true;");
        Run(page, 5000);
        Assert.Equal(1, radio.Requests);
        Assert.Equal("true true true", Eval(page, "[log.includes('ended'), a.ended, a.paused].join(' ')"));

        // Asked for by script, it is requested at once.
        Eval(page, "a.play()");
        Run(page, 100);
        Assert.Equal(2, radio.Requests);
    }

    [Theory]
    [InlineData("a.play()", 2)]
    [InlineData("a.currentTime = 0", 2)]
    [InlineData("a.pause()", 1)]
    public void Script_does_not_wait_for_a_loop_to_start_over_and_can_stop_it(string script, int requests)
    {
        var (page, radio, _) = Open();
        using HeadlessPage used = page;
        radio.Length = 3200;
        Eval(page, Play + "a.loop = true; a.playbackRate = 2;");

        // The clip is over well within the second the loop waits.
        Run(page, 300);
        Assert.Equal(1, radio.Requests);
        Eval(page, script);
        Run(page, 100);
        Assert.Equal(requests, radio.Requests);
        Assert.Equal("2", Eval(page, "a.playbackRate"));
        if (requests == 1)
        {
            Run(page, 3000);
            Assert.Equal(1, radio.Requests);
        }
    }

    [Fact]
    public void A_stream_nobody_reads_is_suspended_and_a_silent_one_stalls()
    {
        var (page, radio, playback) = Open();
        using HeadlessPage _ = page;
        Eval(page, Play + "for (const t of ['suspend','stalled']) a.addEventListener(t, () => log.push(t));");
        Until(page, () => Eval(page, "log.includes('resolved')") == "true");
        MediaElementTests.Player player = playback.Players[0];
        Eval(page, "a.pause()");
        Until(page, () => player.Reading is null && player.Consumed - player.PlayedBytes >= MediaElementTests.Player.ReadAhead);
        Until(page, () => Eval(page, "log.includes('suspend')") == "true", 500);
        Assert.Equal("1 false", Eval(page, "a.networkState + ' ' + log.includes('stalled')"));

        radio.Body.Silent = true;
        Eval(page, "a.play()");
        Until(page, () => Eval(page, "log.includes('stalled')") == "true", 500);
        Assert.Equal("2", Eval(page, "a.networkState"));
    }
}
