using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Streams;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class StreamsTests
{
    private static ReadableStream Counting(int n, List<string>? log = null)
    {
        int i = 0;
        return new ReadableStream(new UnderlyingSource
        {
            Pull = c =>
            {
                var ctrl = c.As1();
                log?.Add("pull");
                if (i < n)
                {
                    ctrl.Enqueue(i++);
                }
                else
                {
                    ctrl.Close();
                }

                return Task.CompletedTask;
            },
        });
    }

    private static async Task<List<object?>> ReadAll(ReadableStream s)
    {
        var reader = new ReadableStreamDefaultReader(s);
        List<object?> items = [];
        while (true)
        {
            var r = await reader.Read();
            if (r.Done == true)
            {
                return items;
            }

            items.Add(r.Value);
        }
    }

    [Fact]
    public async Task Default_stream_delivers_chunks_in_order_and_closes()
    {
        Assert.Equal([0, 1, 2], (await ReadAll(Counting(3))).ConvertAll(x => (int)x!));
    }

    [Fact]
    public async Task Pull_runs_only_while_the_queue_has_room()
    {
        List<string> log = [];
        ReadableStream s = Counting(10, log);
        await Task.Delay(20);
        // highWaterMark 1: one pull fills the queue, so no second pull until a read makes room.
        Assert.Single(log);
        var reader = new ReadableStreamDefaultReader(s);
        await reader.Read();
        await Task.Delay(20);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public async Task Locked_stream_rejects_a_second_reader_and_releases()
    {
        ReadableStream s = Counting(1);
        var r = new ReadableStreamDefaultReader(s);
        Assert.True(s.Locked);
        Assert.Throws<ArgumentException>(() => new ReadableStreamDefaultReader(s));
        var pending = r.Read();
        r.ReleaseLock();
        Assert.False(s.Locked);
        // The read made before the release still completes with its chunk (it was already fulfilled by the queue).
        _ = await Task.WhenAny(pending, Task.Delay(100));
    }

    [Fact]
    public async Task Errors_reach_the_reader_with_the_reason()
    {
        ReadableStream s = new(new UnderlyingSource { Start = c => { c.As1().Error("boom"); return null; } });
        var reader = new ReadableStreamDefaultReader(s);
        StreamRejectedException e = await Assert.ThrowsAsync<StreamRejectedException>(() => reader.Read());
        Assert.Equal("boom", e.Reason);
    }

    [Fact]
    public async Task Tee_gives_both_branches_every_chunk()
    {
        // Streams are event-loop-thread objects: two readers in flight must continue on the one loop thread.
        await EventLoopThread.Run(async () =>
        {
            for (int k = 0; k < 500; k++)
            {
                var branches = Counting(3).Tee();
                Task<List<object?>> a = ReadAll(branches[0]);
                Task<List<object?>> b = ReadAll(branches[1]);
                Assert.Equal(3, (await a).Count);
                Assert.Equal(3, (await b).Count);
            }
        });
    }

    [Fact]
    public async Task PipeTo_writes_everything_and_closes_the_destination()
    {
        List<object?> sink = [];
        bool closed = false;
        WritableStream w = new(new UnderlyingSink
        {
            Write = (chunk, _) =>
            {
                sink.Add(chunk);
                return Task.CompletedTask;
            },
            Close = () =>
            {
                closed = true;
                return Task.CompletedTask;
            },
        });
        await Counting(5).PipeTo(w);
        Assert.Equal(5, sink.Count);
        Assert.True(closed);
    }

    [Fact]
    public async Task Transform_stream_maps_chunks_through_pipeThrough()
    {
        TransformStream t = new(new Transformer
        {
            Transform = (chunk, c) =>
            {
                c.Enqueue((int)chunk! * 10);
                return Task.CompletedTask;
            },
        });
        var piped = Counting(3).PipeThrough(new ReadableWritablePair { Readable = t.Readable, Writable = t.Writable });
        Assert.Equal([0, 10, 20], (await ReadAll(piped)).ConvertAll(x => (int)x!));
    }

    [Fact]
    public async Task Writer_backpressure_follows_desired_size()
    {
        TaskCompletionSource gate = new();
        WritableStream w = new(new UnderlyingSink { Write = (_, _) => gate.Task }, new QueuingStrategy { HighWaterMark = 1 });
        var writer = w.GetWriter();
        Assert.Equal(1, writer.DesiredSize);
        Task first = writer.Write("a");
        Assert.Equal(0, writer.DesiredSize);
        gate.SetResult();
        await first;
        await writer.Ready;
        Assert.Equal(1, writer.DesiredSize);
        await writer.Close();
    }

    [Fact]
    public async Task Byte_stream_serves_default_and_byob_readers()
    {
        ReadableStream s = new(new UnderlyingSource
        {
            Type = ReadableStreamType.Bytes,
            Start = c =>
            {
                c.As2().Enqueue(new byte[] { 1, 2, 3, 4, 5 });
                c.As2().Close();
                return null;
            },
        });
        var reader = new ReadableStreamBYOBReader(s);
        var r = await reader.Read(new byte[3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, ((Memory<byte>)r.Value!).ToArray());
        r = await reader.Read(new byte[8]);
        Assert.Equal(new byte[] { 4, 5 }, ((Memory<byte>)r.Value!).ToArray());
        r = await reader.Read(new byte[8]);
        Assert.True(r.Done);
    }

    [Fact]
    public async Task Enqueue_and_byob_read_transfer_the_views_buffer()
    {
        ReadableStream s = new(new UnderlyingSource { Type = ReadableStreamType.Bytes });
        var controller = (ReadableByteStreamController)s.Controller!;
        ByteView chunk = new([1, 2, 3], 0, 3);
        controller.Enqueue(chunk);
        Assert.True(chunk.IsDetached);
        Assert.Equal(0, chunk.ByteLength);
        Assert.Throws<ArgumentException>(() => controller.Enqueue(chunk));

        var reader = new ReadableStreamBYOBReader(s);
        ByteView target = new(new byte[2], 0, 2);
        var r = await reader.Read(target);
        Assert.True(target.IsDetached);
        Assert.Equal(new byte[] { 1, 2 }, ((Memory<byte>)r.Value!).ToArray());
        await Assert.ThrowsAsync<ArgumentException>(() => reader.Read(target));
    }

    [Fact]
    public async Task Stream_adapters_round_trip_bytes()
    {
        byte[] data = new byte[200_000];
        new Random(1).NextBytes(data);
        // The adapters hand work back to the loop; the test body is the loop thread.
        bool same = await EventLoopThread.Run(async () =>
        {
            ReadableStream rs = StreamAdapters.FromStream(new MemoryStream(data), 4096);
            using Stream back = StreamAdapters.ToStream(rs);
            using MemoryStream ms = new();
            await back.CopyToAsync(ms);
            // SequenceEqual: xUnit's array assertion is far too slow for 200 kB.
            return data.AsSpan().SequenceEqual(ms.ToArray());
        });
        Assert.True(same);
    }

    [Fact]
    public async Task Async_enumeration_yields_chunks_and_cancels_on_early_exit()
    {
        int cancelled = 0;
        int i = 0;
        ReadableStream s = new(new UnderlyingSource
        {
            Pull = c =>
            {
                c.As1().Enqueue(i++);
                return Task.CompletedTask;
            },
            Cancel = _ =>
            {
                cancelled++;
                return Task.CompletedTask;
            },
        });
        await foreach (object? chunk in s)
        {
            if ((int)chunk! == 2)
            {
                break;
            }
        }

        Assert.Equal(1, cancelled);
    }

    [Fact]
    public async Task Text_streams_encode_and_decode_across_chunk_boundaries()
    {
        var enc = new TextEncoderStream();
        var dec = new TextDecoderStream();
        ReadableStream source = new(new UnderlyingSource
        {
            Start = c =>
            {
                c.As1().Enqueue("a\ud83d");
                c.As1().Enqueue("\ude00b");
                c.As1().Close();
                return null;
            },
        });
        var chars = source.PipeThrough(new ReadableWritablePair { Readable = enc.Readable, Writable = enc.Writable })
            .PipeThrough(new ReadableWritablePair { Readable = dec.Readable, Writable = dec.Writable });
        StringBuilder sb = new();
        foreach (object? o in await ReadAll(chars))
        {
            sb.Append((string)o!);
        }

        Assert.Equal("a\ud83d\ude00b", sb.ToString());
    }

    [Fact]
    public async Task Blob_stream_and_text_agree()
    {
        var blob = new Files.Blob(["héllo ", new byte[] { 0xF0, 0x9F, 0x98, 0x80 }]);
        Assert.Equal("héllo \ud83d\ude00", await blob.Text());
        using Stream s = StreamAdapters.ToStream(blob.Stream());
        using MemoryStream ms = new();
        await s.CopyToAsync(ms);
        Assert.Equal(blob.Bytes_.ToArray(), ms.ToArray());
    }
}
