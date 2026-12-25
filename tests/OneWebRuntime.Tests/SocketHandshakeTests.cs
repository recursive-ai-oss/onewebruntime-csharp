using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class SocketHandshakeTests
{
    private sealed class Server : IResourceResolver
    {
        public ConcurrentQueue<string> Seen { get; } = new();

        public string Script = "";

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string path = request.Url.AbsolutePath;
            string body = path == "/doc" ? "<body><script>" + Script + "</script>" : "<p>x</p>";
            return new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { Headers = [new("Content-Type", "text/html")] });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken)
        {
            Seen.Enqueue("url overload");
            throw new ResourceResolverException("no sockets");
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken)
        {
            Seen.Enqueue("handshake " + string.Join(';', handshake.Headers.Select(h => h.Key + "=" + h.Value)) + " for " + Hosting.ScriptingContext.Current?.DocumentUrl.AbsolutePath);
            throw new ResourceResolverException("no sockets");
        }
    }

    private static Server Run(string script)
    {
        var server = new Server { Script = script };
        var console = new RecordingConsole();
        var sync = new ManualSynchronizationContext();
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var navigable = Navigable.Create(new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = sync, Resolver = server, Console = console });
        _ = navigable.NavigateAsync(new Uri("https://app.test/doc"));
        for (int i = 0; i < 100; i++)
        {
            sync.RunUntilEmpty();
            Thread.Sleep(2);
        }

        return server;
    }

    [Fact]
    public void A_document_socket_reaches_the_host_with_its_handshake_and_cookies()
    {
        Server server = Run("document.cookie = 'a=1'; new WebSocket('wss://app.test/s')");
        Assert.Equal(["handshake Cookie=a=1 for /doc"], server.Seen);
    }
}
