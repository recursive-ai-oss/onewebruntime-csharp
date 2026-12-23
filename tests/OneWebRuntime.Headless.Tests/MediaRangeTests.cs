using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Media read by byte ranges.</summary>
public sealed partial class MediaElementTests
{
    private const int Segment = 2 * 1024 * 1024;

    // One large video, served by ranges.
    private sealed class Ranges : IResourceResolver
    {
        private readonly Lock _gate = new();

        public byte[] Data { get; } = Make(40 * 1024 * 1024);
        public List<string> Asked { get; } = [];

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return Asked.Count;
                }
            }
        }
        public bool Serves { get; init; } = true;
        public bool Holds { get; set; }
        public string? MovedTo { get; set; }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private static byte[] Make(int size)
        {
            byte[] data = new byte[size];
            new Random(1).NextBytes(data);
            "media"u8.CopyTo(data);
            return data;
        }

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            if (request.Url.AbsolutePath == "/index.html")
            {
                return new(new ResourceResponse(200, new MemoryStream("<body>"u8.ToArray())) { Headers = [new("Content-Type", "text/html")] });
            }

            string? range = request.Headers.FirstOrDefault(h => h.Key == "Range").Value;
            lock (_gate)
            {
                Asked.Add(request.Url.Host + " " + (range is null ? "all" : string.Join('-', range[6..].Split('-').Select(n => long.Parse(n, System.Globalization.CultureInfo.InvariantCulture) / Segment))));
            }

            if (MovedTo is { } location && request.Url.Host != "elsewhere.test")
            {
                return new(new ResourceResponse(302, Stream.Null) { Headers = [new("Location", location)] });
            }

            if (range is null || !Serves)
            {
                return new(new ResourceResponse(200, new MemoryStream(Data, writable: false)));
            }

            string[] ends = range[6..].Split('-');
            int first = int.Parse(ends[0], System.Globalization.CultureInfo.InvariantCulture);
            int last = Math.Min(Data.Length - 1, int.Parse(ends[1], System.Globalization.CultureInfo.InvariantCulture));
            Stream body = Holds ? new Never() : new MemoryStream(Data, first, last - first + 1, writable: false);
            return new(new ResourceResponse(206, body)
            {
                Headers = [new("Content-Range", $"bytes {first}-{last}/{Data.Length}")],
            });
        }
    }

    // A body that brings nothing until the request is canceled.
    private sealed class Never : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    private static HeadlessPage OpenLarge(Ranges server, Playback playback, string attributes = "preload=metadata")
    {
        var page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = server, Playback = playback });
        page.RunUntilIdle();
        Run(page, $"document.body.innerHTML = '<video muted {attributes} src=big.webm></video>'; window.v = document.querySelector('video'); window.log = [];"
            + "for (const t of ['loadedmetadata','progress','suspend','error']) v.addEventListener(t, () => log.push(t));");
        return page;
    }

    // As a decoding thread reads: off the loop, which makes the requests.
    private static byte[] ReadAt(HeadlessPage page, Stream stream, long position, int count)
    {
        Task<byte[]> read = Task.Run(() =>
        {
            byte[] bytes = new byte[count];
            stream.Position = position;
            stream.ReadExactly(bytes);
            return bytes;
        });
        return Pump(page, read);
    }

    private static T Pump<T>(HeadlessPage page, Task<T> task)
    {
        for (int i = 0; i < 5000 && !task.IsCompleted; i++)
        {
            page.AdvanceTime(1);
            Thread.Sleep(1);
        }

        Assert.True(task.IsCompleted, "the read did not finish");
        return task.GetAwaiter().GetResult();
    }

    // Requests and the player's reads run on the thread pool: wait for their outcome, however busy the machine is.
    private static void Until(HeadlessPage page, Func<bool> done)
    {
        // The clock creeps: the host stops asking a player that says nothing for some seconds of page time.
        for (int i = 0; i < 2000 && !done(); i++)
        {
            page.AdvanceTime(2);
            Thread.Sleep(10);
        }
    }

    private static void Settle(HeadlessPage page)
    {
        for (int i = 0; i < 8; i++)
        {
            page.AdvanceTime(100);
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void A_large_file_opens_from_its_ends_and_a_seek_fetches_what_it_needs()
    {
        var server = new Ranges();
        var playback = new Playback { Streams = true };
        using HeadlessPage page = OpenLarge(server, playback);
        Until(page, () => Eval(page, "log.join()").EndsWith("suspend", StringComparison.Ordinal));
        Player player = Assert.Single(playback.Players);
        Stream stream = player.Source!;
        Assert.Equal(4, player.ReadyState);
        Assert.Equal(["headless.test 0-0", "headless.test 19-19"], server.Asked);
        // Bytes may be reported before the metadata is known, the download's end only after.
        Assert.Matches("^(progress,)*loadedmetadata,(progress,)?suspend$", Eval(page, "log.join()"));
        Assert.Equal("2:0-0.2,3.8-4|1", Eval(page, "[...Array(v.buffered.length).keys()].map(i => +v.buffered.start(i).toFixed(2) + '-' + +v.buffered.end(i).toFixed(2)).reduce((a, r) => a + r + ',', v.buffered.length + ':').slice(0, -1) + '|' + v.networkState"));

        // A seek: the segment wanted, and on play what follows it.
        server.Asked.Clear();
        Assert.Equal(server.Data.AsSpan((10 * Segment) - 3, 10).ToArray(), ReadAt(page, stream, (10 * Segment) - 3, 10));
        Settle(page);
        Assert.Equal(["headless.test 9-9", "headless.test 10-10"], server.Asked);
        server.Asked.Clear();
        Run(page, "v.play()");
        Until(page, () => server.Count >= 4);
        Settle(page);
        Assert.Equal(["headless.test 11-11", "headless.test 12-12", "headless.test 13-13", "headless.test 14-14"], server.Asked.Order());

        // Read through: never more than the cache holds, and every byte right.
        byte[] all = ReadAt(page, stream, 0, server.Data.Length);
        Assert.True(all.AsSpan().SequenceEqual(server.Data));
        Assert.StartsWith("1:0.8", Eval(page, "v.buffered.length + ':' + v.buffered.start(0).toFixed(1)"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_server_without_ranges_sends_it_all()
    {
        var server = new Ranges { Serves = false };
        using HeadlessPage page = OpenLarge(server, new Playback { Streams = true });
        Assert.Equal("loadedmetadata", Eval(page, "log.join()"));
        Assert.Equal(["headless.test 0-0"], server.Asked);
    }

    [Fact]
    public void A_source_that_fails_after_open_has_returned_gives_way_to_the_next()
    {
        var server = new Ranges();
        server.Data[0] = 0;
        var playback = new Playback { Streams = true };
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = server, Playback = playback });
        page.RunUntilIdle();
        Run(page, "window.v = document.createElement('video'); window.log = []; v.onerror = () => log.push('element');"
            + "for (const src of ['big.webm', 'other.webm']) { const s = document.createElement('source'); s.src = src; s.onerror = () => log.push(src); v.append(s); }");
        Until(page, () => Eval(page, "log.length + ' ' + v.networkState") == "2 3");
        Assert.Equal("big.webm,other.webm|3", Eval(page, "log.join() + '|' + v.networkState"));
    }

    [Fact]
    public void A_later_range_may_not_come_from_another_origin_and_leaving_wakes_a_waiting_reader()
    {
        var server = new Ranges();
        var playback = new Playback { Streams = true };
        using HeadlessPage page = OpenLarge(server, playback);
        Stream stream = Assert.Single(playback.Players).Source!;
        server.MovedTo = "https://elsewhere.test/big.webm";
        server.Asked.Clear();
        Assert.Throws<IOException>(() => ReadAt(page, stream, 5 * Segment, 10));
        Assert.DoesNotContain(server.Asked, a => a.StartsWith("elsewhere", StringComparison.Ordinal));

        server.MovedTo = null;
        server.Holds = true;
        server.Asked.Clear();
        Task<int> waiting = Task.Run(() =>
        {
            stream.Position = 7 * Segment;
            return stream.Read(new byte[10]);
        });
        for (int i = 0; i < 100 && server.Asked.Count == 0; i++)
        {
            page.AdvanceTime(1);
            Thread.Sleep(10);
        }

        Assert.Equal(["headless.test 7-7"], server.Asked);
        Assert.False(waiting.IsCompleted);
        Run(page, "v.src = ''");
        Assert.ThrowsAny<Exception>(() => Pump(page, waiting));
    }
}
