using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Net;

public sealed class XhrTests
{
    private static readonly string[] s_events = ["readystatechange", "loadstart", "progress", "load", "loadend", "error", "abort", "timeout"];

    // Logs every XHR event as "type" (readystatechange as "rs:<state>", progress events with loaded/total) so a test reads the whole order.
    private static List<string> Record(XMLHttpRequest x, bool upload = false)
    {
        List<string> log = [];
        EventTarget target = upload ? x.Upload : x;
        string prefix = upload ? "up." : "";
        foreach (string type in s_events)
        {
            if (upload && type == "readystatechange")
            {
                continue;
            }

            target.On(type, e =>
            {
                if (type == "readystatechange")
                {
                    log.Add("rs:" + x.ReadyState);
                }
                else
                {
                    var p = (ProgressEvent)e;
                    log.Add(prefix + type + ":" + p.Loaded + "/" + p.Total);
                }
            });
        }

        return log;
    }

    [Fact]
    public void A_get_fires_the_events_in_the_standard_order_and_exposes_the_response()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/data", _ => new ResourceResponse(200, pipe)
        {
            Headers = [new("Content-Type", "text/plain"), new("Content-Length", "10"), new("X-Two", "a"), new("x-two", "b")],
            StatusText = "OK",
        });
        var x = new XMLHttpRequest();
        List<string> log = Record(x);
        x.Open("GET", "/data");
        Assert.Equal(["rs:1"], log);
        Assert.Equal(XMLHttpRequest.Opened, x.ReadyState);
        x.Send();
        Assert.Equal(["rs:1", "loadstart:0/0"], log);
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.HeadersReceived);
        Assert.Equal(200, x.Status);
        Assert.Equal("OK", x.StatusText);
        Assert.Equal("https://app.test/data", x.ResponseURL);
        Assert.Equal("a, b", x.GetResponseHeader("X-TWO"));
        pipe.Push("12345");
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Loading);
        Assert.Equal("12345", x.ResponseText);
        pipe.Push("67890");
        pipe.Complete();
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        h.Pump(5);
        Assert.Equal(
            ["rs:1", "loadstart:0/0", "rs:2", "rs:3", "progress:5/10", "progress:10/10", "progress:10/10", "rs:4", "load:10/10", "loadend:10/10"],
            log);
        Assert.Equal("1234567890", x.ResponseText);
        Assert.Equal("1234567890", x.Response);
    }

    [Fact]
    public void A_post_body_fires_the_upload_events_before_the_response_and_sets_the_content_type()
    {
        using var h = new NetHarness();
        h.Resolver.Route("https://app.test/post", s => MemoryResolver.Respond(200, "echo:" + s.BodyText));
        var x = new XMLHttpRequest();
        List<string> log = Record(x);
        List<string> upload = Record(x, upload: true);
        x.Open("POST", "/post");
        x.SetRequestHeader("X-Test", "1");
        x.Send("hello");
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        Assert.Equal(["up.loadstart:0/5", "up.progress:5/5", "up.load:5/5", "up.loadend:5/5"], upload);
        Assert.Equal("loadstart:0/0", log[1]);
        Assert.Equal(["rs:1", "loadstart:0/0", "rs:2", "rs:3", "progress:10/0", "progress:10/0", "rs:4", "load:10/0", "loadend:10/0"], log);
        Assert.Equal("echo:hello", x.ResponseText);
        SeenRequest seen = h.Resolver.Seen[0];
        Assert.Equal("text/plain;charset=UTF-8", seen.Header("content-type"));
        Assert.Equal("1", seen.Header("x-test"));
        Assert.Equal("https://app.test", seen.Header("origin"));
        Assert.Equal(ResourceKind.Xhr, seen.Request.Kind);
    }

    [Fact]
    public void A_get_has_no_upload_events_and_a_network_error_fires_error_after_state_four()
    {
        using var h = new NetHarness();
        var x = new XMLHttpRequest();
        List<string> log = Record(x);
        List<string> upload = Record(x, upload: true);
        x.Open("POST", "/nowhere");
        x.Send("body");
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        Assert.Equal(["rs:1", "loadstart:0/0", "rs:4", "error:0/0", "loadend:0/0"], log);
        Assert.Equal(["up.loadstart:0/4", "up.error:0/0", "up.loadend:0/0"], upload);
        Assert.Equal(0, x.Status);
        Assert.Equal("", x.ResponseText);
        Assert.Equal("", x.GetAllResponseHeaders());
    }

    [Fact]
    public void Abort_in_flight_fires_state_four_abort_loadend_and_returns_to_unsent_after_a_finished_request()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/slow", _ => new ResourceResponse(200, pipe));
        var x = new XMLHttpRequest();
        List<string> log = Record(x);
        x.Open("GET", "/slow");
        x.Send();
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.HeadersReceived);
        x.Abort_();
        Assert.Equal(["rs:1", "loadstart:0/0", "rs:2", "rs:4", "abort:0/0", "loadend:0/0"], log);
        // XHR §4.5 abort(): the request error steps leave the state DONE, and abort() then returns it to UNSENT without an event.
        Assert.Equal(XMLHttpRequest.Unsent, x.ReadyState);
        Assert.Equal(0, x.Status);
        h.Pump(10);
        Assert.Equal(6, log.Count);
        Assert.True(pipe.Disposed);
        x.Abort_();
        Assert.Equal(XMLHttpRequest.Unsent, x.ReadyState);
        Assert.Equal(6, log.Count);

        // A finished request goes back to UNSENT too.
        h.Resolver.Text("https://app.test/fin", "x");
        x.Open("GET", "/fin");
        x.Send();
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        int before = log.Count;
        x.Abort_();
        Assert.Equal(XMLHttpRequest.Unsent, x.ReadyState);
        Assert.Equal(before, log.Count);
    }

    [Fact]
    public void Calling_abort_from_loadstart_stops_the_request_before_it_is_sent()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/x", "x");
        var x = new XMLHttpRequest();
        List<string> log = Record(x);
        x.On("loadstart", _ => x.Abort_());
        x.Open("GET", "/x");
        x.Send();
        h.Pump(20);
        Assert.Equal(["rs:1", "loadstart:0/0", "rs:4", "abort:0/0", "loadend:0/0"], log);
        Assert.Empty(h.Resolver.Seen);
    }

    [Fact]
    public void A_timeout_aborts_with_a_timeout_event_using_the_clock_seam()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/hang", _ => new ResourceResponse(200, pipe));
        var x = new XMLHttpRequest { TimeoutMilliseconds = 500 };
        List<string> log = Record(x);
        x.Open("GET", "/hang");
        x.Send();
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.HeadersReceived);
        h.Clock.Advance(TimeSpan.FromMilliseconds(499));
        h.Pump(5);
        Assert.Equal(XMLHttpRequest.HeadersReceived, x.ReadyState);
        h.Clock.Advance(TimeSpan.FromMilliseconds(2));
        h.Pump(5);
        Assert.Equal(["rs:1", "loadstart:0/0", "rs:2", "rs:4", "timeout:0/0", "loadend:0/0"], log);
    }

    [Fact]
    public void Response_types_convert_the_body()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/j", "{\"a\":[1,2]}", "application/json");
        h.Resolver.Text("https://app.test/b", "bytes", "image/x-test");
        h.Resolver.Text("https://app.test/d", "<!doctype html><title>t</title><p id=x>hi</p>", "text/html;charset=utf-8");
        h.Resolver.Text("https://app.test/bad", "{nope", "application/json");

        XMLHttpRequest Run(string url, XMLHttpRequestResponseType type)
        {
            var x = new XMLHttpRequest();
            x.Open("GET", url);
            x.ResponseType = type;
            x.Send();
            h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
            return x;
        }

        XMLHttpRequest json = Run("/j", XMLHttpRequestResponseType.Json);
        Assert.Equal([1.0, 2.0], (List<object?>)((Dictionary<string, object?>)json.Response!)["a"]!);
        Assert.Throws<WebDomException>(() => json.ResponseText);
        Assert.Null(Run("/bad", XMLHttpRequestResponseType.Json).Response);

        XMLHttpRequest buffer = Run("/b", XMLHttpRequestResponseType.Arraybuffer);
        Assert.Equal("bytes", System.Text.Encoding.UTF8.GetString(((Memory<byte>)buffer.Response!).Span));

        XMLHttpRequest blob = Run("/b", XMLHttpRequestResponseType.Blob);
        Assert.Equal("image/x-test", ((Blob)blob.Response!).Type);
        Assert.Equal((ulong)5, ((Blob)blob.Response!).Size);

        XMLHttpRequest doc = Run("/d", XMLHttpRequestResponseType.Document);
        Document document = Assert.IsAssignableFrom<Document>(doc.Response);
        Assert.Same(document, doc.ResponseXML);
        Assert.Equal("t", document.Title);
        Assert.Equal("hi", document.GetElementById("x")!.TextContent);
        Assert.Null(Run("/j", XMLHttpRequestResponseType.Document).Response);
    }

    [Fact]
    public void The_response_is_empty_before_loading_and_response_type_cannot_change_late()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/t", "text");
        var x = new XMLHttpRequest();
        Assert.Equal("", x.ResponseText);
        Assert.Equal("", x.Response);
        x.Open("GET", "/t");
        x.ResponseType = XMLHttpRequestResponseType.Arraybuffer;
        x.Send();
        Assert.Null(x.Response);
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        WebDomException e = Assert.Throws<WebDomException>(() => x.ResponseType = XMLHttpRequestResponseType.Text);
        Assert.Equal("InvalidStateError", e.Name);
    }

    [Fact]
    public void Response_headers_are_sorted_lower_cased_and_combined_and_cookies_are_hidden()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/h", "x", "text/plain", 200, ("Zed", "1"), ("Alpha", "a"), ("alpha", "b"), ("Set-Cookie", "no"));
        var x = new XMLHttpRequest();
        Assert.Null(x.GetResponseHeader("alpha"));
        x.Open("GET", "/h");
        x.Send();
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        Assert.Equal("alpha: a, b\r\ncontent-type: text/plain\r\nzed: 1\r\n", x.GetAllResponseHeaders());
        Assert.Null(x.GetResponseHeader("set-cookie"));
        Assert.Null(x.GetResponseHeader("not a token"));
        Assert.Equal("text/plain", x.GetResponseHeader("Content-Type"));
    }

    [Fact]
    public void Methods_urls_headers_and_states_are_checked_with_the_standards_exceptions()
    {
        using var h = new NetHarness();
        var x = new XMLHttpRequest();
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => x.Open("bad method", "/x")).Name);
        Assert.Equal("SecurityError", Assert.Throws<WebDomException>(() => x.Open("TRACE", "/x")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => x.Open("GET", "http://[bad")).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<WebDomException>(() => x.Send()).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<WebDomException>(() => x.SetRequestHeader("a", "b")).Name);
        h.Resolver.Text("https://app.test/ok", "ok");
        x.Open("GET", "/ok");
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => x.SetRequestHeader("bad name", "b")).Name);
        x.SetRequestHeader("Cookie", "ignored");
        x.SetRequestHeader("X-Multi", "a");
        x.SetRequestHeader("x-multi", "b");
        x.Send();
        Assert.Equal("InvalidStateError", Assert.Throws<WebDomException>(() => x.Send()).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<WebDomException>(() => x.SetRequestHeader("a", "b")).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<WebDomException>(() => x.WithCredentials = true).Name);
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        Assert.Null(h.Resolver.Seen[0].Header("cookie"));
        Assert.Equal("a, b", h.Resolver.Seen[0].Header("x-multi"));
        Assert.Equal("InvalidStateError", Assert.Throws<WebDomException>(() => x.OverrideMimeType("text/plain")).Name);
    }

    [Fact]
    public void Reopening_resets_the_request_and_a_get_ignores_its_body_and_credentials_follow_with_credentials()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/a", "A");
        h.Resolver.Text("https://app.test/b", "B");
        var x = new XMLHttpRequest { WithCredentials = true };
        x.Open("GET", "/a");
        x.Open("GET", "/b");
        x.Send("ignored body");
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        Assert.Equal("B", x.ResponseText);
        Assert.Single(h.Resolver.Seen);
        Assert.Empty(h.Resolver.Seen[0].Body);
        Assert.Equal("include", h.Resolver.Seen[0].Request.Credentials);
    }

    [Fact]
    public void Redirects_are_followed_and_the_final_url_is_reported_and_override_mime_type_picks_the_charset()
    {
        using var h = new NetHarness();
        h.Resolver.Redirect("https://app.test/r", "/final#frag");
        h.Resolver.Route("https://app.test/final", _ => new ResourceResponse(200, new System.IO.MemoryStream([0xE9])) { Headers = [new("Content-Type", "text/plain; charset=utf-8")] });
        var x = new XMLHttpRequest();
        x.Open("GET", "/r");
        x.OverrideMimeType("text/plain; charset=iso-8859-1");
        x.Send();
        h.PumpUntil(() => x.ReadyState == XMLHttpRequest.Done);
        Assert.Equal("https://app.test/final", x.ResponseURL);
        Assert.Equal("\u00e9", x.ResponseText);
    }

    [Fact]
    public void Synchronous_requests_block_for_the_response_and_fire_only_the_end_events()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/s", "sync body");
        var x = new XMLHttpRequest();
        List<string> log = Record(x);
        x.Open("GET", "/s", false);
        x.Send();
        Assert.Equal(XMLHttpRequest.Done, x.ReadyState);
        Assert.Equal("sync body", x.ResponseText);
        Assert.Equal(["rs:1", "rs:4", "load:9/0", "loadend:9/0"], log);

        var failing = new XMLHttpRequest();
        List<string> failLog = Record(failing);
        failing.Open("GET", "/nope", false);
        WebDomException e = Assert.Throws<WebDomException>(() => failing.Send());
        Assert.Equal("NetworkError", e.Name);
        Assert.Equal(["rs:1", "rs:4", "error:0/0", "loadend:0/0"], failLog);
    }

    [Fact]
    public void Synchronous_requests_refuse_a_timeout_credentials_and_a_response_type()
    {
        using var h = new NetHarness();
        var x = new XMLHttpRequest { TimeoutMilliseconds = 10 };
        Assert.Equal("InvalidAccessError", Assert.Throws<WebDomException>(() => x.Open("GET", "/x", false)).Name);
        var y = new XMLHttpRequest();
        y.Open("GET", "/x", false);
        Assert.Equal("InvalidAccessError", Assert.Throws<WebDomException>(() => y.ResponseType = XMLHttpRequestResponseType.Json).Name);
        Assert.Equal("InvalidAccessError", Assert.Throws<WebDomException>(() => y.TimeoutMilliseconds = 5).Name);
    }
}

public sealed class WebSocketTests
{
    private static List<string> Record(WebSocket ws)
    {
        List<string> log = [];
        ws.On("open", _ => log.Add("open:" + ws.ReadyState));
        ws.On("message", e => log.Add("message:" + ((RecursiveAI.OneWebRuntime.Html.MessageEvent)e).Data));
        ws.On("error", _ => log.Add("error"));
        ws.On("close", e => log.Add("close:" + ((CloseEvent)e).Code + ":" + ((CloseEvent)e).WasClean + ":" + ((CloseEvent)e).Reason));
        return log;
    }

    private static WebSocket Make(NetHarness h, MemorySocket socket, string url = "wss://sock.test/chat", params string[] protocols)
    {
        h.Resolver.SocketFactory = (_, _) => socket;
        return new WebSocket(url, protocols.Length == 0 ? null : new Union<string, IReadOnlyList<string>>((IReadOnlyList<string>)protocols));
    }

    [Fact]
    public void Open_message_and_a_clean_close_fire_in_order_and_send_goes_through_the_channel()
    {
        using var h = new NetHarness();
        var socket = new MemorySocket { Protocol = "v2" };
        WebSocket ws = Make(h, socket, "wss://sock.test/chat", "v1", "v2");
        List<string> log = Record(ws);
        Assert.Equal(WebSocket.Connecting, ws.ReadyState);
        Assert.Equal("wss://sock.test/chat", ws.Url);
        Assert.Equal("InvalidStateError", WebErrorKindOf(() => ws.Send("early")));
        h.PumpUntil(() => ws.ReadyState == WebSocket.Open);
        Assert.Equal(["open:1"], log);
        Assert.Equal("v2", ws.Protocol);
        Assert.Equal(["v1", "v2"], h.Resolver.SocketRequests[0].Protocols);
        Assert.Equal("https://app.test", h.Resolver.SocketRequests[0].Origin);

        socket.Receive("one");
        socket.Receive("two");
        h.PumpUntil(() => log.Count == 3);
        Assert.Equal(["open:1", "message:one", "message:two"], log);

        ws.Send("out");
        ws.Send(new byte[] { 1, 2 });
        Assert.Equal((ulong)5, ws.BufferedAmount);
        h.PumpUntil(() => ws.BufferedAmount == 0);
        Assert.Equal([true, false], socket.Sent.Select(m => m.IsText).ToArray());
        Assert.Equal("out", System.Text.Encoding.UTF8.GetString(socket.Sent[0].Data.Span));

        ws.Close_(1000, "bye");
        Assert.Equal(WebSocket.Closing, ws.ReadyState);
        h.PumpUntil(() => ws.ReadyState == WebSocket.Closed);
        Assert.Equal(["open:1", "message:one", "message:two", "close:1000:True:bye"], log);
        Assert.Equal((ushort)1000, socket.ClosedWith);
        Assert.True(socket.Disposed);
    }

    private static string WebErrorKindOf(Action a) => Assert.Throws<WebDomException>(a).Name;

    [Fact]
    public void Binary_messages_arrive_as_blob_or_array_buffer_by_binary_type()
    {
        using var h = new NetHarness();
        var socket = new MemorySocket();
        WebSocket ws = Make(h, socket);
        var seen = new List<object?>();
        ws.On("message", e => seen.Add(((RecursiveAI.OneWebRuntime.Html.MessageEvent)e).Data));
        h.PumpUntil(() => ws.ReadyState == WebSocket.Open);
        socket.Receive([1, 2, 3]);
        h.PumpUntil(() => seen.Count == 1);
        Assert.Equal((ulong)3, Assert.IsType<Blob>(seen[0]).Size);
        ws.BinaryType = BinaryType.Arraybuffer;
        socket.Receive([4, 5]);
        h.PumpUntil(() => seen.Count == 2);
        Assert.Equal([4, 5], ((Memory<byte>)seen[1]!).ToArray());
    }

    [Fact]
    public void A_server_close_fires_close_with_its_code_and_a_dropped_connection_fires_error_then_close_1006()
    {
        using var h = new NetHarness();
        var socket = new MemorySocket();
        WebSocket ws = Make(h, socket);
        List<string> log = Record(ws);
        h.PumpUntil(() => ws.ReadyState == WebSocket.Open);
        socket.ServerClose(4001, "go away");
        h.PumpUntil(() => ws.ReadyState == WebSocket.Closed);
        Assert.Equal(["open:1", "close:4001:True:go away"], log);

        h.Resolver.SocketFactory = null;
        var failing = new WebSocket("wss://nowhere.test/");
        List<string> failLog = Record(failing);
        h.PumpUntil(() => failing.ReadyState == WebSocket.Closed);
        Assert.Equal(["error", "close:1006:False:"], failLog);
    }

    [Fact]
    public void Close_while_connecting_fails_the_connection_and_close_arguments_are_checked()
    {
        using var h = new NetHarness();
        var socket = new MemorySocket();
        WebSocket ws = Make(h, socket);
        List<string> log = Record(ws);
        Assert.Equal("InvalidAccessError", Assert.Throws<WebDomException>(() => ws.Close_(1001)).Name);
        Assert.Equal("InvalidAccessError", Assert.Throws<WebDomException>(() => ws.Close_(2999)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => ws.Close_(1000, new string('x', 124))).Name);
        ws.Close_();
        Assert.Equal(WebSocket.Closing, ws.ReadyState);
        h.PumpUntil(() => ws.ReadyState == WebSocket.Closed);
        Assert.Equal(["error", "close:1006:False:"], log);
        ws.Close_();
        ws.Send("after close");
        Assert.Equal((ulong)11, ws.BufferedAmount);
    }

    [Fact]
    public void The_constructor_validates_the_url_and_protocols_and_maps_http_to_ws()
    {
        using var h = new NetHarness();
        h.Resolver.SocketFactory = (_, _) => new MemorySocket();
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => new WebSocket("ftp://x/")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => new WebSocket("wss://x/#frag")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => new WebSocket("http://[bad")).Name);
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => new WebSocket("wss://x/", new Union<string, IReadOnlyList<string>>("bad protocol"))).Name);
        Assert.Equal("SyntaxError", Assert.Throws<WebDomException>(() => new WebSocket("wss://x/", new Union<string, IReadOnlyList<string>>((IReadOnlyList<string>)new[] { "a", "a" }))).Name);
        Assert.Equal("wss://app.test/rel", new WebSocket("https://app.test/rel").Url);
        Assert.Equal("wss://app.test/page/rel", new WebSocket("rel").Url);
    }

    [Fact]
    public void Messages_sent_before_close_go_out_before_the_close_frame()
    {
        using var h = new NetHarness();
        var socket = new MemorySocket { EchoClose = true };
        WebSocket ws = Make(h, socket);
        h.PumpUntil(() => ws.ReadyState == WebSocket.Open);
        ws.Send("a");
        ws.Send("b");
        ws.Close_(1000);
        h.PumpUntil(() => ws.ReadyState == WebSocket.Closed);
        Assert.Equal(2, socket.Sent.Count);
        Assert.Equal((ushort)1000, socket.ClosedWith);
        Assert.Equal((ulong)0, ws.BufferedAmount);
    }
}
