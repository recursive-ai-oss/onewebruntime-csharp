using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Net;

/// <summary>
/// The scenarios of <c>testdata/oracle/net-order/index.html</c> (XMLHttpRequest event order and fetch settlements), run on this engine and
/// compared with the log Chrome for Testing recorded for the same page.
/// </summary>
public sealed class NetOrderTests
{
    private static string TestData([CallerFilePath] string here = "") =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(here)!, "..", "..", "..", "testdata", "oracle", "net-order"));

    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };

    private static readonly string[] s_events = ["readystatechange", "loadstart", "progress", "load", "loadend", "error", "abort", "timeout"];

    private static ResourceResponse File(string name, int status = 200)
    {
        byte[] bytes = System.IO.File.ReadAllBytes(System.IO.Path.Combine(TestData(), name));
        string type = name.EndsWith(".json", StringComparison.Ordinal) ? "application/json" : "text/plain; charset=utf-8";
        return new ResourceResponse(status, new System.IO.MemoryStream(bytes))
        {
            StatusText = status == 200 ? "OK" : "Not Found",
            Headers = [new("Content-Type", type), new("Content-Length", bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))],
        };
    }

    private static string Bool(bool b) => b ? "true" : "false";

    private static void Xhr(NetHarness h, List<string> log, string name, string method, string url, object? body = null, XMLHttpRequestResponseType type = XMLHttpRequestResponseType.Empty, Action<XMLHttpRequest, string>? on = null)
    {
        var x = new XMLHttpRequest();
        bool ended = false;
        foreach (string t in s_events)
        {
            x.On(t, e =>
            {
                log.Add(name + " " + (t == "readystatechange" ? "rs" + x.ReadyState : t + " " + ((ProgressEvent)e).Loaded + "/" + ((ProgressEvent)e).Total + "/" + Bool(((ProgressEvent)e).LengthComputable)));
                if (t == "loadend")
                {
                    ended = true;
                }

                on?.Invoke(x, t == "readystatechange" ? "rs" + x.ReadyState : t);
            });
            if (t != "readystatechange")
            {
                x.Upload.On(t, e => log.Add(name + " up." + t + " " + ((ProgressEvent)e).Loaded + "/" + ((ProgressEvent)e).Total + "/" + Bool(((ProgressEvent)e).LengthComputable)));
            }
        }

        x.Open(method, url);
        if (type != XMLHttpRequestResponseType.Empty)
        {
            x.ResponseType = type;
        }

        log.Add(name + " opened " + x.ReadyState);
        x.Send(body);
        log.Add(name + " sent " + x.ReadyState);
        h.PumpUntil(() => ended);
    }

    private static string Last(string url) => url[(url.LastIndexOf('/') + 1)..];

    private static string ErrorName(Exception e) => e switch
    {
        ArgumentOutOfRangeException => "RangeError",
        ArgumentException => "TypeError",
        WebDomException d => d.Name,
        _ => e.GetType().Name,
    };

    private static List<string> Run(NetHarness h)
    {
        List<string> log = [];
        h.Resolver.Route("https://app.test/page/hello.txt", _ => File("hello.txt"));
        h.Resolver.Route("https://app.test/page/empty.txt", _ => File("empty.txt"));
        h.Resolver.Route("https://app.test/page/data.json", _ => File("data.json"));
        h.Resolver.Route("https://app.test/page/missing.txt", _ => new ResourceResponse(404, new System.IO.MemoryStream([])) { StatusText = "Not Found", Headers = [new("Content-Length", "0")] });

        Xhr(h, log, "get", "GET", "hello.txt");
        Xhr(h, log, "post", "POST", "hello.txt", "payload");
        Xhr(h, log, "empty", "GET", "empty.txt");
        Xhr(h, log, "missing", "GET", "missing.txt");
        Xhr(h, log, "network", "GET", "http://nonexistent.invalid/x");
        Xhr(h, log, "abort2", "GET", "hello.txt", on: (x, e) =>
        {
            if (e == "rs2")
            {
                x.Abort_();
            }
        });
        Xhr(h, log, "json", "GET", "data.json", type: XMLHttpRequestResponseType.Json);

        var sync = new XMLHttpRequest();
        foreach (string t in s_events)
        {
            sync.On(t, e => log.Add("sync " + (t == "readystatechange" ? "rs" + sync.ReadyState : t + " " + ((ProgressEvent)e).Loaded + "/" + ((ProgressEvent)e).Total)));
        }

        sync.Open("GET", "hello.txt", false, null, null);
        sync.Send();
        log.Add("sync after " + sync.ReadyState + " " + sync.Status + " " + sync.ResponseText.Length);

        // fetch()
        Task<Response> p = FetchApi.FetchAsync(new Union<Request, string>("hello.txt"), null);
        log.Add("fetch called");
        Response r = h.Await(p);
        log.Add("fetch response " + r.Status + " " + r.StatusText + " " + r.Type.ToIdlString() + " " + Bool(r.Ok) + " " + Bool(r.Redirected) + " " + Last(r.Url) + " " + r.Headers.Get("content-type"));
        log.Add("fetch text " + JsonSerializerString(h.Await(r.Text())));
        Response missing = h.Await(FetchApi.FetchAsync(new Union<Request, string>("missing.txt"), null));
        log.Add("fetch missing " + missing.Status + " " + Bool(missing.Ok));
        Exception net = h.AwaitFault(FetchApi.FetchAsync(new Union<Request, string>("http://nonexistent.invalid/x"), null));
        log.Add("fetch network " + ErrorName(net) + " " + (net.Message.StartsWith("Failed to fetch", StringComparison.Ordinal) ? "Failed to fetch" : net.Message));
        var controller = new AbortController();
        Task<Response> aborted = FetchApi.FetchAsync(new Union<Request, string>("hello.txt"), new RequestInit { Signal = controller.Signal });
        controller.Abort(null);
        Exception abort = h.AwaitFault(aborted);
        log.Add("fetch abort " + ErrorName(abort) + " " + abort.Message);
        Exception pre = h.AwaitFault(FetchApi.FetchAsync(new Union<Request, string>("hello.txt"), new RequestInit { Signal = AbortSignal.Abort_(null) }));
        log.Add("fetch preaborted " + ErrorName(pre));
        log.Add("fetch data " + h.Await(h.Await(FetchApi.FetchAsync(new Union<Request, string>("data:text/plain;base64,aGk="), null)).Text()));
        string blobUrl = h.Context.BlobUrls.Create(new Blob(new BlobBytes("blob!"u8.ToArray(), 0, 5), "text/x-t"));
        Response blob = h.Await(FetchApi.FetchAsync(new Union<Request, string>(blobUrl), null));
        log.Add("fetch blob " + blob.Headers.Get("content-type") + " " + blob.Headers.Get("content-length"));
        log.Add("fetch blob text " + h.Await(blob.Text()));
        Response original = h.Await(FetchApi.FetchAsync(new Union<Request, string>("hello.txt"), null));
        Response copy = original.Clone();
        string a = h.Await(original.Text());
        string b = h.Await(copy.Text());
        log.Add("fetch clone " + Bool(a == b) + " " + a.Length);
        Response reuse = h.Await(FetchApi.FetchAsync(new Union<Request, string>("hello.txt"), null));
        h.Await(reuse.Text());
        log.Add("fetch reuse " + ErrorName(h.AwaitFault(reuse.Text())));
        log.Add("fetch manual " + h.Await(FetchApi.FetchAsync(new Union<Request, string>("hello.txt"), new RequestInit { Redirect = RequestRedirect.Manual })).Type.ToIdlString());
        log.Add("fetch post " + h.Await(FetchApi.FetchAsync(new Union<Request, string>("hello.txt"), new RequestInit { Method = "POST", Body = new Url.URLSearchParams(new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>, string>("a=1")) })).Status);

        // Headers, Request, Response
        var headers = new Headers(new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>((IReadOnlyList<IReadOnlyList<string>>)new List<IReadOnlyList<string>> { new[] { "B", "2" }, new[] { "a", "1" }, new[] { "b", "3" } }));
        log.Add("headers " + string.Join("&", headers.Select(e => e.Key + "=" + e.Value)));
        try
        {
            headers.Append("bad name", "x");
        }
        catch (Exception e) when (e is ArgumentException)
        {
            log.Add("headers bad " + ErrorName(e));
        }

        var rq = new Request(new Union<Request, string>("hello.txt"), new RequestInit
        {
            Method = "put",
            Headers = new Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>>((IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["X-A"] = "1", ["Cookie"] = "no" }),
            Body = "b",
        });
        log.Add("request " + rq.Method + " " + Last(rq.Url) + " " + rq.Mode.ToIdlString() + " " + rq.Credentials.ToIdlString() + " " + rq.Headers.Get("content-type") + " " + Bool(rq.Headers.Has("cookie")) + " " + rq.Referrer);
        try
        {
            _ = new Request(new Union<Request, string>("x"), new RequestInit { Method = "GET", Body = "b" });
        }
        catch (Exception e) when (e is ArgumentException)
        {
            log.Add("request getbody " + ErrorName(e));
        }

        var rs = new Response("body", new ResponseInit { Status = 201, StatusText = "Made" });
        log.Add("response " + rs.Status + " " + rs.StatusText + " " + rs.Type.ToIdlString() + " " + Bool(rs.Ok) + " " + rs.Headers.Get("content-type") + " [" + rs.Url + "]");
        try
        {
            _ = new Response("x", new ResponseInit { Status = 204 });
        }
        catch (Exception e) when (e is ArgumentException)
        {
            log.Add("response nullbody " + ErrorName(e));
        }

        try
        {
            _ = new Response("x", new ResponseInit { Status = 99 });
        }
        catch (Exception e) when (e is ArgumentException)
        {
            log.Add("response range " + ErrorName(e));
        }

        log.Add("redirect " + Last(Response.Redirect("/x", 301).Headers.Get("location")!) + " " + Response.Redirect("/x", 301).Status);
        log.Add("error " + Response.Error().Type.ToIdlString() + " " + Response.Error().Status);
        log.Add("json " + h.Await(Response.Json(new Dictionary<string, object?> { ["a"] = new List<object?> { 1.0, null } }).Text()));
        return log;
    }

    private static string JsonSerializerString(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

    /// <summary>The recorded Chrome log: <c>net-order.log.json</c> entries with the page's <c>eval</c> value.</summary>
    private static List<string>? ChromeLog()
    {
        string file = System.IO.Path.Combine(TestData(), "chrome.expected.json");
        if (!System.IO.File.Exists(file))
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(System.IO.File.ReadAllText(file));
        return doc.RootElement.EnumerateArray().Select(e => e.GetString()!).ToList();
    }

    [Fact]
    public void Xhr_and_fetch_log_in_the_order_chrome_for_testing_records()
    {
        using var h = new NetHarness("https://app.test/page/index.html");
        List<string> ours = Run(h);
        string dump = System.IO.Path.Combine(Environment.GetEnvironmentVariable("ONEWEBRUNTIME_ARTIFACTS") ?? System.IO.Path.GetTempPath(), "net-order.ours.json");
        System.IO.File.WriteAllText(dump, JsonSerializer.Serialize(ours, s_indented));
        List<string>? expected = ChromeLog();
        if (expected is null)
        {
            // No recorded Chrome log yet: the run above only produced our side.
            return;
        }

        Assert.Equal(expected, ours);
    }
}
