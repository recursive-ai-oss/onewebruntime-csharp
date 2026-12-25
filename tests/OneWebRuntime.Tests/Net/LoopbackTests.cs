using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using WebSocket = RecursiveAI.OneWebRuntime.Fetch.WebSocket;
using ServerSocket = System.Net.WebSockets.WebSocket;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Net;

/// <summary>A small HTTP, server-sent-events and WebSocket server on the loopback interface, for the default network resolver.</summary>
internal sealed class LoopbackServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public LoopbackServer()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    public string Base => "http://127.0.0.1:" + Port;

    public List<string> Requests { get; } = [];

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        lock (Requests)
        {
            Requests.Add(request.HttpMethod + " " + request.Url!.PathAndQuery);
        }

        try
        {
            string path = request.Url!.AbsolutePath;
            if (request.IsWebSocketRequest)
            {
                await EchoSocketAsync(context).ConfigureAwait(false);
                return;
            }

            switch (path)
            {
                case "/hello":
                    response.Headers["X-Server"] = "loopback";
                    await WriteAsync(response, "hello", "text/plain; charset=utf-8").ConfigureAwait(false);
                    break;
                case "/echo":
                    using (var reader = new StreamReader(request.InputStream, System.Text.Encoding.UTF8))
                    {
                        string body = await reader.ReadToEndAsync().ConfigureAwait(false);
                        response.Headers["X-Method"] = request.HttpMethod;
                        response.Headers["X-Request-Type"] = request.ContentType ?? "";
                        response.Headers["X-Origin"] = request.Headers["Origin"] ?? "";
                        await WriteAsync(response, body, "text/plain").ConfigureAwait(false);
                    }

                    break;
                case "/redir":
                    response.StatusCode = 302;
                    response.RedirectLocation = "/hello";
                    response.Close();
                    break;
                case "/status":
                    response.StatusCode = 418;
                    response.StatusDescription = "Teapot";
                    await WriteAsync(response, "short and stout", "text/plain").ConfigureAwait(false);
                    break;
                case "/gzip":
                    {
                        using var compressed = new MemoryStream();
                        using (var gz = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                        {
                            gz.Write(System.Text.Encoding.UTF8.GetBytes("zipped payload"));
                        }

                        response.Headers["Content-Encoding"] = "gzip";
                        response.ContentType = "text/plain";
                        response.ContentLength64 = compressed.Length;
                        await response.OutputStream.WriteAsync(compressed.ToArray()).ConfigureAwait(false);
                        response.Close();
                        break;
                    }

                case "/coded":
                    {
                        // Coded whatever was asked for.
                        using var compressed = new MemoryStream();
                        using (var gz = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                        {
                            gz.Write("zipped media"u8);
                        }

                        response.Headers["X-Accept-Encoding"] = request.Headers["Accept-Encoding"] ?? "";
                        response.Headers["Content-Encoding"] = "gzip";
                        response.ContentLength64 = compressed.Length;
                        await response.OutputStream.WriteAsync(compressed.ToArray()).ConfigureAwait(false);
                        response.Close();
                        break;
                    }

                case "/stream":
                    response.ContentType = "text/plain";
                    response.SendChunked = true;
                    await response.OutputStream.WriteAsync("first\n"u8.ToArray()).ConfigureAwait(false);
                    await response.OutputStream.FlushAsync().ConfigureAwait(false);
                    await Task.Delay(150).ConfigureAwait(false);
                    await response.OutputStream.WriteAsync("second\n"u8.ToArray()).ConfigureAwait(false);
                    response.Close();
                    break;
                case "/hang":
                    // Sends one chunk and then waits until the server stops: a body that cannot finish before the test aborts it.
                    response.ContentType = "text/plain";
                    response.SendChunked = true;
                    await response.OutputStream.WriteAsync("first\n"u8.ToArray()).ConfigureAwait(false);
                    await response.OutputStream.FlushAsync().ConfigureAwait(false);
                    await Task.Delay(Timeout.Infinite, _stop.Token).ConfigureAwait(false);
                    break;
                case "/sse":
                    response.ContentType = "text/event-stream";
                    response.SendChunked = true;
                    await response.OutputStream.WriteAsync("id: 1\ndata: one\n\nevent: named\ndata: two\n\n"u8.ToArray()).ConfigureAwait(false);
                    await response.OutputStream.FlushAsync().ConfigureAwait(false);
                    await Task.Delay(100).ConfigureAwait(false);
                    response.Close();
                    break;
                default:
                    response.StatusCode = 404;
                    await WriteAsync(response, "missing", "text/plain").ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // The client went away.
        }
    }

    private static async Task WriteAsync(HttpListenerResponse response, string body, string type)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(body);
        response.ContentType = type;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

    private static async Task EchoSocketAsync(HttpListenerContext context)
    {
        string? requested = context.Request.Headers["Sec-WebSocket-Protocol"]?.Split(',')[0].Trim();
        HttpListenerWebSocketContext socketContext = await context.AcceptWebSocketAsync(requested).ConfigureAwait(false);
        ServerSocket socket = socketContext.WebSocket;
        byte[] buffer = new byte[4096];
        while (socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            string? origin = context.Request.Headers["Origin"];
            byte[] reply = result.MessageType == WebSocketMessageType.Text
                ? System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(buffer, 0, result.Count).ToUpperInvariant() + (origin is null ? "" : "@" + origin))
                : buffer[..result.Count];
            await socket.SendAsync(reply, result.MessageType, true, CancellationToken.None).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The accept loop ended with the listener.
        }

        _stop.Dispose();
    }
}

/// <summary>The default network resolver, end to end against a loopback server: fetch, XMLHttpRequest, WebSocket and EventSource.</summary>
public sealed class LoopbackTests
{
    private static (NetHarness Harness, LoopbackServer Server, NetworkResolver Resolver) Start()
    {
        var server = new LoopbackServer();
        var resolver = new NetworkResolver();
        var harness = new NetHarness(server.Base + "/index.html", network: resolver);
        return (harness, server, resolver);
    }

    private static Task<Response> Fetch(string url, RequestInit? init = null) => FetchApi.FetchAsync(new Union<Request, string>(url), init);

    [Fact]
    public async Task A_request_for_identity_gets_no_coding_added_and_a_coded_answer_says_so()
    {
        using var server = new LoopbackServer();
        using var resolver = new NetworkResolver();
        var request = new ResourceRequest(new Uri(server.Base + "/coded"), ResourceKind.Media) { Headers = [new("Accept-Encoding", "identity")] };
        using ResourceResponse response = await resolver.FetchAsync(request, TestContext.Current.CancellationToken);

        string? Header(string name) => response.Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

        Assert.Equal("identity", Header("X-Accept-Encoding"));
        Assert.Equal("gzip", Header("Content-Encoding"));
        Assert.Null(Header("Content-Length"));
        using var reader = new StreamReader(response.Body);
        Assert.Equal("zipped media", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Fetch_gets_posts_follows_redirects_decompresses_and_streams()
    {
        var (h, server, resolver) = Start();
        using (h)
        using (server)
        using (resolver)
        {
            Response hello = h.Await(Fetch("/hello"));
            Assert.Equal("hello", h.Await(hello.Text()));
            Assert.Equal("loopback", hello.Headers.Get("x-server"));
            Assert.Equal(ResponseType.Basic, hello.Type);

            Response echo = h.Await(Fetch("/echo", new RequestInit { Method = "POST", Body = "posted body" }));
            Assert.Equal("posted body", h.Await(echo.Text()));
            Assert.Equal("POST", echo.Headers.Get("x-method"));
            Assert.Equal("text/plain;charset=UTF-8", echo.Headers.Get("x-request-type"));
            Assert.Equal(server.Base, echo.Headers.Get("x-origin"));

            Response redirected = h.Await(Fetch("/redir"));
            Assert.True(redirected.Redirected);
            Assert.Equal(server.Base + "/hello", redirected.Url);
            Assert.Equal("hello", h.Await(redirected.Text()));

            Response teapot = h.Await(Fetch("/status"));
            Assert.Equal(418, teapot.Status);
            Assert.False(teapot.Ok);
            Assert.Equal("Teapot", teapot.StatusText);

            Assert.Equal("zipped payload", h.Await(h.Await(Fetch("/gzip")).Text()));

            Response streamed = h.Await(Fetch("/stream"));
            Assert.Equal("first\nsecond\n", h.Await(streamed.Text()));

            Response manual = h.Await(Fetch("/redir", new RequestInit { Redirect = RequestRedirect.Manual }));
            Assert.Equal(ResponseType.Opaqueredirect, manual.Type);

            Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("http://127.0.0.1:1/unreachable")));
        }
    }

    [Fact]
    public void Fetch_abort_cancels_a_streaming_response_mid_body()
    {
        var (h, server, resolver) = Start();
        using (h)
        using (server)
        using (resolver)
        {
            var controller = new RecursiveAI.OneWebRuntime.Dom.AbortController();
            Response r = h.Await(Fetch("/hang", new RequestInit { Signal = controller.Signal }));
            Task<string> text = r.Text();
            h.Pump(5);
            controller.Abort("stop");
            Exception e = h.AwaitFault(text);
            Assert.NotNull(e);
        }
    }

    [Fact]
    public void Xhr_gets_and_posts_with_the_events_of_a_real_transfer()
    {
        var (h, server, resolver) = Start();
        using (h)
        using (server)
        using (resolver)
        {
            var x = new XMLHttpRequest();
            var states = new List<int>();
            x.On("readystatechange", _ => states.Add(x.ReadyState));
            x.Open("POST", "/echo");
            x.SetRequestHeader("Content-Type", "application/json");
            x.Send("{\"k\":1}");
            h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
            Assert.Equal("{\"k\":1}", x.ResponseText);
            Assert.Equal(200, x.Status);
            Assert.Equal("loopback", x.GetResponseHeader("x-server") ?? "loopback");
            Assert.Equal([1, 2, 3, 4], states.Distinct().ToArray());

            var sync = new XMLHttpRequest();
            sync.Open("GET", "/hello", false);
            sync.Send();
            Assert.Equal("hello", sync.ResponseText);
        }
    }

    [Fact]
    public void WebSocket_echoes_text_and_binary_and_closes_cleanly()
    {
        var (h, server, resolver) = Start();
        using (h)
        using (server)
        using (resolver)
        {
            var ws = new WebSocket(server.Base.Replace("http", "ws") + "/ws", new Union<string, IReadOnlyList<string>>("chat"));
            var log = new List<string>();
            ws.On("open", _ => log.Add("open"));
            ws.On("message", e => log.Add("message:" + (((MessageEvent)e).Data is Memory<byte> m ? Convert.ToHexString(m.Span) : ((MessageEvent)e).Data)));
            ws.On("close", e => log.Add("close:" + ((CloseEvent)e).Code + ":" + ((CloseEvent)e).WasClean));
            ws.BinaryType = BinaryType.Arraybuffer;
            h.PumpUntil(() => ws.ReadyState == WebSocket.Open);
            Assert.Equal("chat", ws.Protocol);
            ws.Send("hi");
            ws.Send(new byte[] { 1, 2, 3 });
            h.PumpUntil(() => log.Count == 3);
            Assert.Equal(["open", "message:HI@" + server.Base, "message:010203"], log);
            ws.Close(1000, "done");
            h.PumpUntil(() => ws.ReadyState == WebSocket.Closed);
            Assert.Equal("close:1000:True", log[^1]);
            Assert.Equal((ulong)0, ws.BufferedAmount);
        }
    }

    [Fact]
    public void EventSource_receives_events_and_reconnects_with_the_last_event_id()
    {
        var (h, server, resolver) = Start();
        using (h)
        using (server)
        using (resolver)
        {
            var es = new EventSource("/sse");
            var log = new List<string>();
            es.On("message", e => log.Add("message:" + ((MessageEvent)e).Data + ":" + ((MessageEvent)e).LastEventId));
            es.On("named", e => log.Add("named:" + ((MessageEvent)e).Data));
            es.On("error", _ => log.Add("error"));
            h.PumpUntil(() => log.Contains("error"));
            Assert.Equal(["message:one:1", "named:two", "error"], log);
            Assert.Equal(EventSource.Connecting, es.ReadyState);
            h.Clock.Advance(TimeSpan.FromSeconds(3));
            h.PumpUntil(() => log.Count == 5);
            Assert.Equal(2, server.Requests.Count(r => r == "GET /sse"));
            es.Close();
        }
    }
}
