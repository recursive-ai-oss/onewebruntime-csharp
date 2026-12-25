using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A script's body arrives whole whatever the pieces it comes in and whether its length is known beforehand.</summary>
public sealed class ScriptFetcherBodyTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(16 * 1024, true)]
    [InlineData(100_003, true)]
    [InlineData(100_003, false)]
    public async Task The_text_is_the_body(int length, bool seekable)
    {
        string expected = string.Create(length, 0, static (chars, _) =>
        {
            for (int i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)('a' + i % 23);
            }
        });
        FetchedText text = await Fetch(() => new Pieces(System.Text.Encoding.ASCII.GetBytes(expected), seekable));
        Assert.Equal(expected, text.Text);
    }

    [Fact]
    public async Task A_body_over_the_limit_is_refused() =>
        await Assert.ThrowsAsync<ResourceResolverException>(async () => await Fetch(() => new Pieces(new byte[ScriptFetcher.MaxBodyBytes + 1], seekable: false, piece: 1 << 20)));

    private static ValueTask<FetchedText> Fetch(Func<Stream> body) =>
        ScriptFetcher.FetchTextAsync(new One(body), new ResourceRequest(new Uri("https://example.test/a.js"), ResourceKind.Script), CancellationToken.None);

    private sealed class One(Func<Stream> body) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ResourceResponse(200, body()));

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, System.Collections.Generic.IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("No sockets.");
    }

    private sealed class Pieces(byte[] data, bool seekable, int piece = 1000) : MemoryStream(data)
    {
        public override bool CanSeek => seekable;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, piece)], cancellationToken);
    }
}
