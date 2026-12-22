using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;
using Xunit;
using File = RecursiveAI.OneWebRuntime.Files.File;

namespace RecursiveAI.OneWebRuntime.Tests.Net;

public sealed class HeadersTests
{
    private static Request R(string url, RequestInit? init = null) => new(new Union<Request, string>(url), init);

    [Fact]
    public void Names_are_case_insensitive_values_combine_and_iteration_is_sorted_and_lower_cased()
    {
        using var h = new NetHarness();
        var headers = new Headers();
        headers.Append("Content-Type", "text/plain");
        headers.Append("X-B", "1");
        headers.Append("x-b", "2");
        headers.Append("Accept", "*/*");
        Assert.Equal("1, 2", headers.Get("X-B"));
        Assert.True(headers.Has("content-TYPE"));
        Assert.Null(headers.Get("missing"));
        Assert.Equal(["accept: */*", "content-type: text/plain", "x-b: 1, 2"], headers.Select(p => p.Key + ": " + p.Value).ToArray());
        headers.Set("x-b", "3");
        headers.Delete("ACCEPT");
        Assert.Equal(["content-type: text/plain", "x-b: 3"], headers.Select(p => p.Key + ": " + p.Value).ToArray());
    }

    [Fact]
    public void Values_are_normalized_and_invalid_names_and_values_are_type_errors()
    {
        using var h = new NetHarness();
        var headers = new Headers();
        headers.Append("a", "  \t padded \r\n");
        Assert.Equal("padded", headers.Get("a"));
        Assert.IsType<ArgumentException>(Assert.ThrowsAny<ArgumentException>(() => headers.Append("bad name", "x")));
        Assert.ThrowsAny<ArgumentException>(() => headers.Append("a", "line\nbreak"));
        Assert.ThrowsAny<ArgumentException>(() => headers.Append("a", "nul\0"));
        Assert.ThrowsAny<ArgumentException>(() => headers.Append("a", "\u0100"));
        Assert.ThrowsAny<ArgumentException>(() => headers.Get(""));
    }

    [Fact]
    public void Set_cookie_stays_separate_and_get_set_cookie_lists_each()
    {
        using var h = new NetHarness();
        var headers = new Headers();
        headers.Append("Set-Cookie", "a=1");
        headers.Append("set-cookie", "b=2");
        Assert.Equal(["a=1", "b=2"], headers.GetSetCookie());
        Assert.Equal(2, headers.Count(p => p.Key == "set-cookie"));
    }

    [Fact]
    public void Constructor_takes_pairs_or_a_record_and_rejects_bad_pairs()
    {
        using var h = new NetHarness();
        var fromPairs = new Headers(new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>(
            (IReadOnlyList<IReadOnlyList<string>>)new List<IReadOnlyList<string>> { new[] { "a", "1" }, new[] { "A", "2" } }));
        Assert.Equal("1, 2", fromPairs.Get("a"));
        var fromRecord = new Headers(new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>(
            (IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["x"] = "y" }));
        Assert.Equal("y", fromRecord.Get("x"));
        Assert.ThrowsAny<ArgumentException>(() => new Headers(new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>(
            (IReadOnlyList<IReadOnlyList<string>>)new List<IReadOnlyList<string>> { new[] { "only-name" } })));
    }

    [Fact]
    public void Guards_ignore_forbidden_names_and_immutable_headers_throw()
    {
        using var h = new NetHarness();
        var request = R("https://app.test/x");
        request.Headers.Append("Cookie", "a=b");
        request.Headers.Append("Sec-Fetch-Mode", "x");
        request.Headers.Append("Proxy-Authorization", "y");
        request.Headers.Append("X-HTTP-Method-Override", "TRACE");
        Assert.False(request.Headers.Has("cookie"));
        Assert.False(request.Headers.Has("sec-fetch-mode"));
        Assert.False(request.Headers.Has("proxy-authorization"));
        Assert.False(request.Headers.Has("x-http-method-override"));
        request.Headers.Append("X-HTTP-Method-Override", "PUT");
        Assert.True(request.Headers.Has("x-http-method-override"));

        var response = new Response("x");
        response.Headers.Append("Set-Cookie", "a=b");
        Assert.False(response.Headers.Has("set-cookie"));
        Assert.ThrowsAny<ArgumentException>(() => Response.Error().Headers.Append("a", "b"));
        Assert.ThrowsAny<ArgumentException>(() => Response.Redirect("/x").Headers.Delete("location"));
    }

    [Fact]
    public void No_cors_request_headers_accept_only_safelisted_names_and_values()
    {
        using var h = new NetHarness();
        var request = R("https://other.test/x", new RequestInit { Mode = RequestMode.NoCors });
        request.Headers.Append("Accept", "text/html");
        request.Headers.Append("X-Custom", "1");
        request.Headers.Append("Content-Type", "application/json");
        request.Headers.Append("Content-Type", "text/plain");
        Assert.Equal("text/html", request.Headers.Get("accept"));
        Assert.False(request.Headers.Has("x-custom"));
        Assert.Equal("text/plain", request.Headers.Get("content-type"));
    }

    [Fact]
    public void Header_value_lists_split_at_commas_outside_quoted_strings()
    {
        Assert.Equal(["a", "b", "c"], HeaderValueParser.GetDecodeAndSplit("a, b ,c"));
        Assert.Equal(["\"a,b\"", "c"], HeaderValueParser.GetDecodeAndSplit("\"a,b\", c"));
        Assert.Equal(["\"a\\\",b\""], HeaderValueParser.GetDecodeAndSplit("\"a\\\",b\""));
        Assert.Equal([""], HeaderValueParser.GetDecodeAndSplit(""));
        Assert.Equal(["a", ""], HeaderValueParser.GetDecodeAndSplit("a,"));
        Assert.Equal(["\"unterminated, still one"], HeaderValueParser.GetDecodeAndSplit("\"unterminated, still one"));
    }

    [Fact]
    public void Mime_types_parse_serialize_and_extract_like_the_standard()
    {
        Assert.Equal("text/html;charset=utf-8", MimeType.Parse("TEXT/HTML ; Charset=\"utf-8\"")!.ToString());
        Assert.Null(MimeType.Parse("text"));
        Assert.Null(MimeType.Parse("te xt/html"));
        Assert.Equal("a/b;c=\"d e\"", MimeType.Parse("a/b;c=\"d e\"")!.ToString());
        var list = new HeaderList();
        list.Append("Content-Type", "text/html;charset=utf-8");
        list.Append("Content-Type", "text/html");
        Assert.Equal("text/html;charset=utf-8", MimeType.Extract(list)!.ToString());
        list.Append("Content-Type", "*/*");
        Assert.Equal("text/html;charset=utf-8", MimeType.Extract(list)!.ToString());
    }
}

public sealed class FetchTests
{
    private static Request R(string url, RequestInit? init = null) => new(new Union<Request, string>(url), init);

    private static Task<Response> Fetch(string url, RequestInit? init = null) => FetchApi.FetchAsync(new Union<Request, string>(url), init);

    [Fact]
    public void Get_round_trip_reads_text_json_bytes_and_blob()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/a.txt", "héllo", "text/plain;charset=utf-8", 200, ("X-Custom", "yes"), ("Set-Cookie", "k=v"));
        h.Resolver.Text("https://app.test/a.json", "{\"a\":[1,2,{\"b\":null}],\"c\":true}", "application/json");
        Response r = h.Await(Fetch("/a.txt"));
        Assert.Equal(ResponseType.Basic, r.Type);
        Assert.True(r.Ok);
        Assert.Equal(200, r.Status);
        Assert.Equal("OK", r.StatusText);
        Assert.Equal("https://app.test/a.txt", r.Url);
        Assert.False(r.Redirected);
        Assert.Equal("yes", r.Headers.Get("x-custom"));
        Assert.False(r.Headers.Has("set-cookie"));
        Assert.False(r.BodyUsed);
        Assert.Equal("héllo", h.Await(r.Text()));
        Assert.True(r.BodyUsed);
        Assert.IsType<ArgumentException>(Assert.ThrowsAny<ArgumentException>(() => h.Await(r.Text())));
        Assert.Equal("GET", h.Resolver.Seen[0].Request.Method);
        Assert.Equal("*/*", h.Resolver.Seen[0].Header("accept"));
        Assert.Equal("https://app.test", h.Resolver.Seen[0].Request.InitiatorOrigin);

        Response j = h.Await(Fetch("https://app.test/a.json"));
        var value = (Dictionary<string, object?>)h.Await(j.Json())!;
        Assert.Equal(true, value["c"]);
        var list = (List<object?>)value["a"]!;
        Assert.Equal(1.0, list[0]);
        Assert.Null(((Dictionary<string, object?>)list[2]!)["b"]);

        Response b = h.Await(Fetch("/a.txt"));
        Blob blob = h.Await(b.Blob());
        Assert.Equal("text/plain;charset=utf-8", blob.Type);
        Assert.Equal((ulong)6, blob.Size);
        Response bytes = h.Await(Fetch("/a.txt"));
        Assert.Equal(6, h.Await(bytes.ArrayBuffer()).Length);
    }

    [Fact]
    public void Json_with_invalid_text_rejects_with_a_syntax_error()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/bad.json", "{oops", "application/json");
        Response r = h.Await(Fetch("/bad.json"));
        DomException e = Assert.Throws<DomException>(() => h.Await(r.Json()));
        Assert.Equal("SyntaxError", e.Name);
    }

    [Fact]
    public void Post_bodies_carry_their_content_type_and_bytes_to_the_resolver()
    {
        using var h = new NetHarness();
        h.Resolver.Route("https://app.test/echo", s => MemoryResolver.Respond(200, s.BodyText));
        Response text = h.Await(Fetch("/echo", new RequestInit { Method = "post", Body = "plain" }));
        Assert.Equal("plain", h.Await(text.Text()));
        SeenRequest seen = h.Resolver.Seen[^1];
        Assert.Equal("POST", seen.Request.Method);
        Assert.Equal("text/plain;charset=UTF-8", seen.Header("content-type"));
        Assert.Equal("https://app.test", seen.Header("origin"));

        var form = new URLSearchParams(new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>, string>("a=1&b=two"));
        h.Await(Fetch("/echo", new RequestInit { Method = "POST", Body = form }));
        Assert.Equal("a=1&b=two", h.Resolver.Seen[^1].BodyText);
        Assert.Equal("application/x-www-form-urlencoded;charset=UTF-8", h.Resolver.Seen[^1].Header("content-type"));

        var fd = new FormData();
        fd.Append("k", "v\nline");
        fd.Append("f", new Blob(new BlobBytes([1, 2, 3], 0, 3), "application/x-test"), "file.bin");
        h.Await(Fetch("/echo", new RequestInit { Method = "POST", Body = fd }));
        string multipart = System.Text.Encoding.Latin1.GetString(h.Resolver.Seen[^1].Body);
        string contentType = h.Resolver.Seen[^1].Header("content-type")!;
        Assert.StartsWith("multipart/form-data; boundary=", contentType);
        string boundary = contentType[(contentType.IndexOf('=') + 1)..];
        Assert.StartsWith("--" + boundary + "\r\nContent-Disposition: form-data; name=\"k\"\r\n\r\nv\r\nline\r\n--" + boundary + "\r\n", multipart);
        Assert.Contains("name=\"f\"; filename=\"file.bin\"\r\nContent-Type: application/x-test\r\n\r\n\u0001\u0002\u0003\r\n", multipart);
        Assert.EndsWith("--" + boundary + "--\r\n", multipart);

        // The multipart body parses back into the same entries.
        var parsed = Multipart.Parse(h.Resolver.Seen[^1].Body, boundary)!;
        Assert.Equal("v\r\nline", parsed.Get("k")!.Value.As2());
        File file = parsed.Get("f")!.Value.As1();
        Assert.Equal("file.bin", file.Name);
        Assert.Equal("application/x-test", file.Type);
        Assert.Equal([1, 2, 3], file.Bytes_.ToArray());
    }

    [Fact]
    public void A_streaming_request_body_reaches_the_resolver_and_needs_duplex()
    {
        using var h = new NetHarness();
        h.Resolver.Route("https://app.test/up", s => MemoryResolver.Respond(200, "got:" + s.BodyText));
        var chunks = new[] { "ab", "cd", "ef" };
        ReadableStream MakeStream() => ReadableStream.From(Chunks(chunks));
        Assert.ThrowsAny<ArgumentException>(() => R("/up", new RequestInit { Method = "POST", Body = MakeStream() }));
        Response r = h.Await(Fetch("/up", new RequestInit { Method = "POST", Body = MakeStream(), Duplex = RequestDuplex.Half }));
        Assert.Equal("got:abcdef", h.Await(r.Text()));
        Assert.Null(h.Resolver.Seen[^1].Header("content-type"));

        static async IAsyncEnumerable<object?> Chunks(string[] parts)
        {
            foreach (string p in parts)
            {
                yield return (Memory<byte>)System.Text.Encoding.UTF8.GetBytes(p);
                await Task.Yield();
            }
        }
    }

    [Fact]
    public void A_streaming_response_body_can_be_read_chunk_by_chunk()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/s", _ => new ResourceResponse(200, pipe) { Headers = [new KeyValuePair<string, string>("Content-Type", "text/plain")] });
        Response r = h.Await(Fetch("/s"));
        var reader = new ReadableStreamDefaultReader(r.Body!);
        pipe.Push("one");
        Task<ReadableStreamReadResult> first = reader.Read();
        Assert.Equal("one", System.Text.Encoding.UTF8.GetString(Bytes(h.Await(first).Value)));
        Task<ReadableStreamReadResult> second = reader.Read();
        h.Pump(5);
        Assert.False(second.IsCompleted);
        pipe.Push("two");
        Assert.Equal("two", System.Text.Encoding.UTF8.GetString(Bytes(h.Await(second).Value)));
        pipe.Complete();
        Assert.True(h.Await(reader.Read()).Done);
    }

    private static byte[] Bytes(object? chunk) => chunk switch
    {
        Memory<byte> m => m.ToArray(),
        byte[] a => a,
        ByteView v => v.Memory.ToArray(),
        _ => throw new InvalidOperationException("not bytes: " + chunk),
    };

    [Fact]
    public void Redirects_are_followed_with_the_url_list_and_the_303_and_post_rules()
    {
        using var h = new NetHarness();
        h.Resolver.Redirect("https://app.test/r1", "/r2", 301).Redirect("https://app.test/r2", "https://app.test/final", 302);
        h.Resolver.Text("https://app.test/final", "done");
        Response r = h.Await(Fetch("/r1"));
        Assert.True(r.Redirected);
        Assert.Equal("https://app.test/final", r.Url);
        Assert.Equal(3, h.Resolver.Seen.Count);
        Assert.All(h.Resolver.Seen, s => Assert.Equal("manual", s.Request.Redirect));

        h.Resolver.Seen.Clear();
        h.Resolver.Redirect("https://app.test/post303", "/final", 303);
        Response p = h.Await(Fetch("/post303", new RequestInit { Method = "POST", Body = "payload" }));
        Assert.Equal("done", h.Await(p.Text()));
        Assert.Equal("POST", h.Resolver.Seen[0].Request.Method);
        Assert.Equal("GET", h.Resolver.Seen[1].Request.Method);
        Assert.Empty(h.Resolver.Seen[1].Body);
        Assert.Null(h.Resolver.Seen[1].Header("content-type"));

        h.Resolver.Seen.Clear();
        h.Resolver.Redirect("https://app.test/post307", "/echo7", 307);
        h.Resolver.Route("https://app.test/echo7", s => MemoryResolver.Respond(200, s.Request.Method + ":" + s.BodyText));
        Response p7 = h.Await(Fetch("/post307", new RequestInit { Method = "POST", Body = "payload" }));
        Assert.Equal("POST:payload", h.Await(p7.Text()));
    }

    [Fact]
    public void Redirect_modes_error_and_manual_and_the_limit_of_twenty()
    {
        using var h = new NetHarness();
        h.Resolver.Redirect("https://app.test/r", "/final");
        h.Resolver.Text("https://app.test/final", "done");
        Assert.IsType<ArgumentException>(Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("/r", new RequestInit { Redirect = RequestRedirect.Error }))));

        h.Resolver.Seen.Clear();
        Response manual = h.Await(Fetch("/r", new RequestInit { Redirect = RequestRedirect.Manual }));
        Assert.Equal(ResponseType.Opaqueredirect, manual.Type);
        Assert.Equal(0, manual.Status);
        Assert.Equal("https://app.test/r", manual.Url);
        Assert.Null(manual.Body);
        Assert.Single(h.Resolver.Seen);

        h.Resolver.Redirect("https://app.test/loop", "/loop");
        h.Resolver.Seen.Clear();
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("/loop")));
        Assert.Equal(21, h.Resolver.Seen.Count);

        h.Resolver.Seen.Clear();
        for (int i = 0; i < 20; i++)
        {
            h.Resolver.Redirect("https://app.test/c" + i, "/c" + (i + 1));
        }

        h.Resolver.Text("https://app.test/c20", "ok");
        Assert.Equal("ok", h.Await(h.Await(Fetch("/c0")).Text()));
    }

    [Fact]
    public void A_stream_body_cannot_be_resent_after_a_307_but_a_303_drops_it()
    {
        using var h = new NetHarness();
        h.Resolver.Redirect("https://app.test/r307", "/ok", 307).Redirect("https://app.test/r303", "/ok", 303);
        h.Resolver.Text("https://app.test/ok", "ok");
        static ReadableStream One() => ReadableStream.From(Once());
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("/r307", new RequestInit { Method = "POST", Body = One(), Duplex = RequestDuplex.Half })));
        Assert.Equal("ok", h.Await(h.Await(Fetch("/r303", new RequestInit { Method = "POST", Body = One(), Duplex = RequestDuplex.Half })).Text()));

        static async IAsyncEnumerable<object?> Once()
        {
            await Task.Yield();
            yield return (Memory<byte>)new byte[] { 65 };
        }
    }

    [Fact]
    public void A_network_error_rejects_with_a_type_error_and_a_signal_that_already_aborted_rejects_with_its_reason()
    {
        using var h = new NetHarness();
        ArgumentException e = Assert.IsType<ArgumentException>(Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("/missing"))));
        Assert.StartsWith("Failed to fetch", e.Message);

        h.Resolver.Seen.Clear();
        AbortSignal aborted = AbortSignal.Abort(null);
        Exception reason = h.AwaitFault(Fetch("/missing", new RequestInit { Signal = aborted }));
        Assert.Equal("AbortError", Assert.IsType<DomException>(reason).Name);
        Assert.Empty(h.Resolver.Seen);
    }

    [Fact]
    public void Aborting_before_the_response_rejects_the_promise_with_the_reason_and_cancels_the_resolver()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/held", "never");
        TaskCompletionSource hold = h.Resolver.Hold("https://app.test/held");
        var controller = new AbortController();
        Task<Response> task = Fetch("/held", new RequestInit { Signal = controller.Signal });
        h.PumpUntil(() => h.Resolver.Seen.Count == 1);
        Assert.False(task.IsCompleted);
        controller.Abort("because");
        Exception e = h.AwaitFault(task);
        Assert.Equal("because", Assert.IsType<AbortReasonException>(e).Reason);
        Assert.False(h.Resolver.Cancelled("https://app.test/held") is false);
        hold.TrySetResult();
    }

    [Fact]
    public void Aborting_mid_body_errors_the_body_stream_with_the_reason_and_closes_the_source()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/body", _ => new ResourceResponse(200, pipe));
        var controller = new AbortController();
        Response r = h.Await(Fetch("/body", new RequestInit { Signal = controller.Signal }));
        pipe.Push("partial");
        var reader = new ReadableStreamDefaultReader(r.Body!);
        Assert.Equal("partial", System.Text.Encoding.UTF8.GetString(Bytes(h.Await(reader.Read()).Value)));
        Task<ReadableStreamReadResult> pending = reader.Read();
        h.Pump(5);
        Assert.False(pending.IsCompleted);
        controller.Abort(new DomException("stop", "AbortError"));
        Exception e = h.AwaitFault(pending);
        Assert.Equal("AbortError", Assert.IsType<DomException>(e).Name);
        Assert.True(pipe.Disposed);
    }

    [Fact]
    public void Data_urls_decode_with_their_mime_type_and_base64()
    {
        using var h = new NetHarness();
        Response plain = h.Await(Fetch("data:text/plain;charset=utf-8,hello%20w%C3%B6rld"));
        Assert.Equal("hello wörld", h.Await(plain.Text()));
        Assert.Equal("text/plain;charset=utf-8", plain.Headers.Get("content-type"));
        Assert.Equal(ResponseType.Basic, plain.Type);

        Response b64 = h.Await(Fetch("data:application/json;base64,eyJhIjoxfQ=="));
        Assert.Equal(1.0, ((Dictionary<string, object?>)h.Await(b64.Json())!)["a"]);

        Response bare = h.Await(Fetch("data:,x"));
        Assert.Equal("text/plain;charset=us-ascii", bare.Headers.Get("content-type"));
        Response upper = h.Await(Fetch("data:text/plain;charset=US-ASCII,hi"));
        Assert.Equal("text/plain;charset=us-ascii", upper.Headers.Get("content-type"));
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("data:text/plain;base64,@@@")));
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("data:nocomma")));
        Assert.Empty(h.Resolver.Seen);
    }

    [Fact]
    public void Blob_urls_come_from_the_blob_store_and_only_with_get()
    {
        using var h = new NetHarness();
        var blob = new Blob(new BlobBytes(System.Text.Encoding.UTF8.GetBytes("blob body"), 0, 9), "text/x-test");
        string url = h.Context.BlobUrls.Create(blob);
        Assert.StartsWith("blob:https://app.test/", url);
        Response r = h.Await(Fetch(url));
        Assert.Equal("blob body", h.Await(r.Text()));
        Assert.Equal("text/x-test", r.Headers.Get("content-type"));
        Assert.Equal("9", r.Headers.Get("content-length"));
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch(url, new RequestInit { Method = "POST", Body = "x" })));
        h.Context.BlobUrls.Revoke(url);
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch(url)));
        Assert.Empty(h.Resolver.Seen);
    }

    [Fact]
    public void About_blank_is_an_empty_html_response_in_no_cors_mode_and_a_network_error_in_cors_mode()
    {
        using var h = new NetHarness();
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("about:blank")));
        Response r = h.Await(Fetch("about:blank", new RequestInit { Mode = RequestMode.NoCors }));
        Assert.Equal(ResponseType.Opaque, r.Type);
    }

    [Fact]
    public void Tainting_sets_basic_cors_and_opaque_responses_and_same_origin_mode_refuses_other_origins()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://other.test/x", "cross", "text/plain", 200, ("X-Secret", "1"), ("Access-Control-Allow-Origin", "*"), ("Access-Control-Expose-Headers", "X-Shown"), ("X-Shown", "2"), ("Cache-Control", "no-cache"));
        Response cors = h.Await(Fetch("https://other.test/x"));
        Assert.Equal(ResponseType.Cors, cors.Type);
        Assert.Equal("cross", h.Await(cors.Text()));
        Assert.Null(cors.Headers.Get("x-secret"));
        Assert.Equal("2", cors.Headers.Get("x-shown"));
        Assert.Equal("no-cache", cors.Headers.Get("cache-control"));
        Assert.Equal("https://app.test", h.Resolver.Seen[0].Header("origin"));

        Response opaque = h.Await(Fetch("https://other.test/x", new RequestInit { Mode = RequestMode.NoCors }));
        Assert.Equal(ResponseType.Opaque, opaque.Type);
        Assert.Equal(0, opaque.Status);
        Assert.Equal("", opaque.Url);
        Assert.Null(opaque.Body);
        Assert.Empty(opaque.Headers);

        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("https://other.test/x", new RequestInit { Mode = RequestMode.SameOrigin })));
        Assert.Equal(2, h.Resolver.Seen.Count);
    }

    [Fact]
    public void A_cross_origin_redirect_drops_authorization_and_the_credentials_in_the_target_are_refused()
    {
        using var h = new NetHarness();
        h.Resolver.Redirect("https://app.test/r", "https://other.test/t");
        h.Resolver.Text("https://other.test/t", "t", "text/plain", 200, ("Access-Control-Allow-Origin", "*"), ("Access-Control-Allow-Headers", "x-keep"));
        var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer x", ["X-Keep"] = "1" };
        h.Await(Fetch("/r", new RequestInit { Headers = new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>((IReadOnlyDictionary<string, string>)headers) }));
        Assert.Equal("Bearer x", h.Resolver.Seen[0].Header("authorization"));
        // Seen[1] is the preflight the added header needs.
        Assert.Equal("OPTIONS", h.Resolver.Seen[1].Request.Method);
        Assert.Null(h.Resolver.Seen[2].Header("authorization"));
        Assert.Equal("1", h.Resolver.Seen[2].Header("x-keep"));

        h.Resolver.Redirect("https://app.test/cred", "https://u:p@other.test/t");
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("/cred")));
    }

    [Fact]
    public void Integrity_metadata_is_checked_against_the_whole_body()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/i", "abc");
        string good = "sha256-" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("abc"u8));
        Assert.Equal("abc", h.Await(h.Await(Fetch("/i", new RequestInit { Integrity = good })).Text()));
        Assert.ThrowsAny<ArgumentException>(() => h.Await(Fetch("/i", new RequestInit { Integrity = "sha256-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=" })));
    }

    [Fact]
    public void Response_clone_tees_a_streaming_body_so_both_halves_read_everything()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/t", _ => new ResourceResponse(200, pipe) { Headers = [new KeyValuePair<string, string>("Content-Type", "text/plain")] });
        Response r = h.Await(Fetch("/t"));
        Response copy = r.Clone();
        pipe.Push("abc");
        pipe.Push("def");
        pipe.Complete();
        Task<string> a = r.Text();
        Task<string> b = copy.Text();
        Assert.Equal("abcdef", h.Await(a));
        Assert.Equal("abcdef", h.Await(b));
        Assert.ThrowsAny<ArgumentException>(() => r.Clone());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Cloned_streaming_bodies_deliver_everything_to_both_branches_whatever_thread_feeds_them(int order)
    {
        // order 0: read the original first; 1: read the clone first; 2: read one branch, pump, then the other (clone read much later).
        for (int i = 0; i < 300; i++)
        {
            using var h = new NetHarness();
            var pipe = new PipeStream();
            h.Resolver.Route("https://app.test/t", _ => new ResourceResponse(200, pipe));
            Response r = h.Await(Fetch("/t"));
            Response copy = r.Clone();
            Task producer = Task.Run(() =>
            {
                for (int k = 0; k < 6; k++)
                {
                    pipe.Push("ab");
                    if ((k + i) % 3 == 0)
                    {
                        Thread.Yield();
                    }
                }

                pipe.Complete();
            });
            Task<string> first = order == 1 ? copy.Text() : r.Text();
            if (order == 2)
            {
                Assert.Equal("abababababab", h.Await(first));
                h.Pump(2);
            }

            Task<string> second = order == 1 ? r.Text() : copy.Text();
            if (order != 2)
            {
                Assert.Equal("abababababab", h.Await(first));
            }

            Assert.Equal("abababababab", h.Await(second));
            h.Await(producer);
        }
    }

    [Fact]
    public void Clone_of_a_used_or_locked_body_is_a_type_error_and_bytes_bodies_clone_cheaply()
    {
        using var h = new NetHarness();
        var r = new Response("payload");
        Response copy = r.Clone();
        Assert.Equal("payload", h.Await(r.Text()));
        Assert.Equal("payload", h.Await(copy.Text()));
        Assert.ThrowsAny<ArgumentException>(() => r.Clone());
        var locked = new Response("x");
        _ = new ReadableStreamDefaultReader(locked.Body!);
        Assert.ThrowsAny<ArgumentException>(() => locked.Clone());
        Assert.ThrowsAny<ArgumentException>(() => h.Await(locked.Text()));
    }

    [Fact]
    public void Response_constructor_checks_status_status_text_and_null_body_statuses()
    {
        using var h = new NetHarness();
        Assert.IsType<ArgumentOutOfRangeException>(Assert.ThrowsAny<ArgumentException>(() => new Response("x", new ResponseInit { Status = 199 })));
        Assert.IsType<ArgumentOutOfRangeException>(Assert.ThrowsAny<ArgumentException>(() => new Response("x", new ResponseInit { Status = 600 })));
        Assert.ThrowsAny<ArgumentException>(() => new Response("x", new ResponseInit { StatusText = "bad\nreason" }));
        Assert.ThrowsAny<ArgumentException>(() => new Response("x", new ResponseInit { Status = 204 }));
        Assert.Null(new Response(null, new ResponseInit { Status = 204 }).Body);
        var ok = new Response("hi", new ResponseInit { Status = 201, StatusText = "Made" });
        Assert.Equal(ResponseType.Default, ok.Type);
        Assert.Equal("text/plain;charset=UTF-8", ok.Headers.Get("content-type"));
        Assert.True(ok.Ok);
        Assert.Equal("", ok.Url);
        var keep = new Response("hi", new ResponseInit { Headers = new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>((IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["content-type"] = "x/y" }) });
        Assert.Equal("x/y", keep.Headers.Get("content-type"));
    }

    [Fact]
    public void Response_static_error_redirect_and_json()
    {
        using var h = new NetHarness();
        Response error = Response.Error();
        Assert.Equal(ResponseType.Error, error.Type);
        Assert.Equal(0, error.Status);
        Response redirect = Response.Redirect("/where", 301);
        Assert.Equal(301, redirect.Status);
        Assert.Equal("https://app.test/where", redirect.Headers.Get("location"));
        Assert.IsType<ArgumentOutOfRangeException>(Assert.ThrowsAny<ArgumentException>(() => Response.Redirect("/x", 200)));
        Assert.IsType<ArgumentException>(Assert.ThrowsAny<ArgumentException>(() => Response.Redirect("http://[bad", 301)));
        Response json = Response.Json(new Dictionary<string, object?> { ["a"] = 1, ["b"] = new List<object?> { "x", null, true, 1.5 } });
        Assert.Equal("application/json", json.Headers.Get("content-type"));
        Assert.Equal("{\"a\":1,\"b\":[\"x\",null,true,1.5]}", h.Await(json.Text()));
    }

    [Fact]
    public void Request_constructor_normalizes_validates_and_copies()
    {
        using var h = new NetHarness();
        var r = R("/path?q=1#frag", new RequestInit { Method = "put", Body = "b", Headers = new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>((IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["X-A"] = "1" }) });
        Assert.Equal("PUT", r.Method);
        Assert.Equal("https://app.test/path?q=1#frag", r.Url);
        Assert.Equal("about:client", r.Referrer);
        Assert.Equal(RequestMode.Cors, r.Mode);
        Assert.Equal(RequestCredentials.SameOrigin, r.Credentials);
        Assert.Equal("1", r.Headers.Get("x-a"));
        Assert.Equal("text/plain;charset=UTF-8", r.Headers.Get("content-type"));
        Assert.Equal("patch", R("/x", new RequestInit { Method = "patch" }).Method, ignoreCase: false);
        Assert.ThrowsAny<ArgumentException>(() => R("/x", new RequestInit { Method = "get", Body = "b" }));
        Assert.ThrowsAny<ArgumentException>(() => R("/x", new RequestInit { Method = "TRACE" }));
        Assert.ThrowsAny<ArgumentException>(() => R("/x", new RequestInit { Method = "bad method" }));
        Assert.ThrowsAny<ArgumentException>(() => R("http://u:p@x.test/"));
        Assert.ThrowsAny<ArgumentException>(() => R("/x", new RequestInit { Mode = RequestMode.Navigate }));
        Assert.ThrowsAny<ArgumentException>(() => R("/x", new RequestInit { Cache = RequestCache.OnlyIfCached }));
        Assert.ThrowsAny<ArgumentException>(() => R("http://[bad"));

        var copy = new Request(new Union<Request, string>(r), new RequestInit { Method = "POST" });
        Assert.Equal("POST", copy.Method);
        Assert.Equal("https://app.test/path?q=1#frag", copy.Url);
        // The body moved to the copy: the original is now unusable.
        Assert.True(r.BodyUsed);
        Assert.ThrowsAny<ArgumentException>(() => new Request(new Union<Request, string>(r)));
        Assert.Equal("b", h.Await(copy.Text()));
    }

    [Fact]
    public void Request_signal_follows_the_signal_it_was_given_and_clone_follows_the_original()
    {
        using var h = new NetHarness();
        var controller = new AbortController();
        var r = R("/x", new RequestInit { Signal = controller.Signal });
        Request clone = r.Clone();
        Assert.False(r.Signal.Aborted);
        Assert.NotSame(controller.Signal, r.Signal);
        controller.Abort("why");
        Assert.True(r.Signal.Aborted);
        Assert.True(clone.Signal.Aborted);
        Assert.Equal("why", r.Signal.Reason);
    }

    [Fact]
    public void Form_data_bodies_parse_from_urlencoded_and_multipart_responses()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/u", "a=1&a=2&b=%C3%A9", "application/x-www-form-urlencoded");
        FormData fd = h.Await(h.Await(Fetch("/u")).FormData());
        Assert.Equal(["1", "2"], fd.GetAll("a").Select(v => v.As2()).ToArray());
        Assert.Equal("é", fd.Get("b")!.Value.As2());
        h.Resolver.Text("https://app.test/n", "x", "text/plain");
        Assert.ThrowsAny<ArgumentException>(() => h.Await(h.Await(Fetch("/n")).FormData()));
        h.Resolver.Text("https://app.test/bad", "--B\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\nno end", "multipart/form-data; boundary=B");
        Assert.ThrowsAny<ArgumentException>(() => h.Await(h.Await(Fetch("/bad")).FormData()));
    }

    [Fact]
    public void Resolver_receives_the_request_fields_and_a_referrer_by_the_default_policy()
    {
        using var h = new NetHarness();
        h.Resolver.Text("https://app.test/same", "s");
        h.Resolver.Text("https://other.test/cross", "c", "text/plain", 200, ("Access-Control-Allow-Origin", "*"));
        h.Await(Fetch("/same", new RequestInit { Credentials = RequestCredentials.Include, Cache = RequestCache.NoStore, Keepalive = true }));
        ResourceRequest same = h.Resolver.Seen[0].Request;
        Assert.Equal("cors", same.Mode);
        Assert.Equal("include", same.Credentials);
        Assert.Equal("no-store", same.Cache);
        Assert.True(same.Keepalive);
        Assert.Equal(ResourceKind.Fetch, same.Kind);
        Assert.Equal("https://app.test/page/index.html", same.Referrer!.AbsoluteUri);
        h.Await(Fetch("https://other.test/cross"));
        Assert.Equal("https://app.test/", h.Resolver.Seen[1].Request.Referrer!.AbsoluteUri);
        h.Await(Fetch("/same", new RequestInit { Referrer = "" }));
        Assert.Null(h.Resolver.Seen[2].Request.Referrer);
    }
}
