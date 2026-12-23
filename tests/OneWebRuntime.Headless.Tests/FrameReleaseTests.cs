using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Reads the memory of the whole process, so nothing runs beside it.
[CollectionDefinition(nameof(FrameReleaseTests), DisableParallelization = true)]
#pragma warning disable CA1711 // xunit names these so.
public sealed class FrameReleaseCollection;
#pragma warning restore CA1711

/// <summary>A removed frame that was laid out, painted and focused gives its memory back.</summary>
[Collection(nameof(FrameReleaseTests))]
public sealed class FrameReleaseTests
{
    private sealed class Server : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string body = request.Url.AbsolutePath == "/" ? "<body></body>"
                : "<style>p { color: red }</style><p>child</p><input id=i><script>i.focus(); parent.postMessage(1, '*')</script>";
            return new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { Headers = [new("Content-Type", "text/html")] });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, System.Collections.Generic.IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    [Theory]
    [InlineData("https://app.test/f")]
    [InlineData("https://other.test/f")]
    public void Painted_frames_do_not_add_up(string address)
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions { Resolver = new Server() });
        void Once()
        {
            page.Script.RunClassicScript("window.f = document.createElement('iframe'); f.src = '" + address + "'; document.body.append(f)", "once.js");
            page.RunUntilIdle();
            page.Capture();
            page.Script.RunClassicScript("f.remove(); window.f = null", "once.js");
            page.RunUntilIdle();
            page.Capture();
        }

        long Collect()
        {
            for (int i = 0; i < 2; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return GC.GetTotalMemory(forceFullCollection: true);
        }

        for (int i = 0; i < 10; i++)
        {
            Once();
        }

        long before = Collect();
        for (int i = 0; i < 50; i++)
        {
            Once();
        }

        double each = (Collect() - before) / 50.0 / (1024 * 1024);
        Assert.True(each < 0.1, each.ToString("F3", CultureInfo.InvariantCulture) + " MB each");
    }
}
