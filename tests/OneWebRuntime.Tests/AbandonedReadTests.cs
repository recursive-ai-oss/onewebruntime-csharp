using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class AbandonedReadTests
{
    // A body whose read is still under way when its document goes away, as a socket read that ignores cancellation is.
    private sealed class LateBody : Stream
    {
        public TaskCompletionSource<int> Pending { get; } = new();
        public Memory<byte> Into;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Into = buffer;
            return new(Pending.Task);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    private sealed class One(Stream body) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            new(new ResourceResponse(200, body) { Headers = [new("Content-Type", "text/javascript")] });

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) => throw new ResourceResolverException("no");
    }

    [Fact]
    public async Task A_buffer_a_read_still_writes_to_is_not_given_back_to_the_pool()
    {
        var body = new LateBody();
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var lifetime = new LifetimeResolver(new One(body), new ScriptingContext(new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = new ManualSynchronizationContext() }, new Uri("https://app.test/")));
        Task<FetchedText> fetch = ScriptFetcher.FetchTextAsync(lifetime, new ResourceRequest(new Uri("https://app.test/a.js"), ResourceKind.Script), CancellationToken.None).AsTask();
        Assert.True(MemoryMarshal.TryGetArray<byte>(body.Into, out ArraySegment<byte> lent));
        lifetime.End();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
        var rented = Enumerable.Range(0, 64).Select(_ => ArrayPool<byte>.Shared.Rent(lent.Array!.Length)).ToList();
        bool again = rented.Any(a => ReferenceEquals(a, lent.Array));
        rented.ForEach(a => ArrayPool<byte>.Shared.Return(a));
        body.Pending.SetResult(0);
        Assert.False(again, "someone else can rent the array the read under way writes to");
    }
}
