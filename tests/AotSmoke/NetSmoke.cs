using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.AotSmoke;

/// <summary>
/// Touches the networking surface on the real event loop with an in-memory resolver: fetch (text, JSON, redirect, tee), XMLHttpRequest,
/// a WebSocket over an in-memory channel, the event-stream parser and header parsing, so a NativeAOT publish checks those paths.
/// </summary>
internal static class NetSmoke
{
    internal static string? Run()
    {
        var sync = new ManualSynchronizationContext();
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var loop = new HtmlEventLoop(sync);
        var context = new WebContext(loop, "https://app.test")
        {
            BaseUrl = new Uri("https://app.test/index.html"),
            Resolver = new Resolver(),
            Scheduler = clock,
            Clock = clock,
        };
        loop.Environment = context;
        using IDisposable scope = WebContext.Enter(context);

        Task<Response> fetch = FetchApi.FetchAsync(new Union<Request, string>("/hello"), null);
        Response response = Await(sync, fetch);
        Response copy = response.Clone();
        if (Await(sync, response.Text()) != "hello" || Await(sync, copy.Text()) != "hello" || response.Status != 200)
        {
            return "fetch text";
        }

        Response moved = Await(sync, FetchApi.FetchAsync(new Union<Request, string>("/moved"), null));
        if (!moved.Redirected || Await(sync, moved.Text()) != "hello")
        {
            return "fetch redirect";
        }

        var xhr = new XMLHttpRequest();
        int loadEnds = 0;
        xhr.AddEventListener("loadend", new Listener(_ => loadEnds++));
        xhr.Open("POST", "/echo");
        xhr.Send("ping");
        Pump(sync, () => loadEnds > 0);
        if (xhr.ResponseText != "echo" || xhr.Status != 200)
        {
            return "xhr";
        }

        var socket = new WebSocket("wss://sock.test/");
        string? received = null;
        socket.AddEventListener("message", new Listener(e => received = (string?)((MessageEvent)e).Data));
        Pump(sync, () => received is not null);
        if (received != "welcome")
        {
            return "websocket";
        }

        var events = new List<EventStreamEvent>();
        var parser = new EventStreamParser(events.Add);
        parser.Feed("event: a\ndata: 1\ndata: 2\n\nid: 5\ndata: x\n\n"u8);
        parser.Finish();
        if (events.Count != 2 || events[0].Data != "1\n2" || parser.LastEventId != "5")
        {
            return "event stream";
        }

        List<string> parts = HeaderValueParser.GetDecodeAndSplit("a, \"b,c\", d");
        if (parts.Count != 3 || parts[1] != "\"b,c\"")
        {
            return "header split";
        }

        return null;
    }

    private static T Await<T>(ManualSynchronizationContext sync, Task<T> task)
    {
        Pump(sync, () => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private static void Pump(ManualSynchronizationContext sync, Func<bool> done)
    {
        for (int i = 0; i < 5000 && !done(); i++)
        {
            if (sync.RunUntilEmpty() == 0)
            {
                Thread.Sleep(1);
            }
        }
    }

    private sealed class Listener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event e) => handler(e);
    }

    private sealed class Resolver : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string path = request.Url.AbsolutePath;
            ResourceResponse r = path switch
            {
                "/moved" => new ResourceResponse(302) { Headers = [new KeyValuePair<string, string>("Location", "/hello")] },
                "/echo" => Text("echo"),
                _ => Text("hello"),
            };
            return new ValueTask<ResourceResponse>(r);
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            new(new Channel());

        private static ResourceResponse Text(string body) => new(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)))
        {
            Headers = [new KeyValuePair<string, string>("Content-Type", "text/plain")],
        };
    }

    private sealed class Channel : IWebSocketChannel
    {
        private bool _sent;

        public string Protocol => "";

        public async ValueTask<WebSocketMessage?> ReceiveAsync(CancellationToken cancellationToken)
        {
            if (!_sent)
            {
                _sent = true;
                await Task.Yield();
                return new WebSocketMessage(true, System.Text.Encoding.UTF8.GetBytes("welcome"));
            }

            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return null;
        }

        public ValueTask SendAsync(WebSocketMessage message, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask CloseAsync(ushort code, string reason, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
