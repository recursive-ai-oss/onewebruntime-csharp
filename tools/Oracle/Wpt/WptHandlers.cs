using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using HostRequest = RecursiveAI.OneWebRuntime.Host.ResourceRequest;
using HostResponse = RecursiveAI.OneWebRuntime.Host.ResourceResponse;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>A test server's own answers: requests a file cannot answer (it depends on the method, headers or body) and sockets.</summary>
public interface IServerHandlers
{
    /// <summary>The answer to a request, or null to serve it as a file.</summary>
    HostResponse? Handle(HostRequest request);

    /// <summary>The socket the server offers at a URL, or null for none.</summary>
    IWebSocketChannel? Connect(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin);
}

/// <summary>
/// The web-platform-tests Python handlers the fetch, XHR, EventSource and WebSocket tests use, answered in process. Delays are
/// skipped: pages run on virtual time. Handlers for cross-origin behaviour are not here.
/// </summary>
internal sealed class WptHandlers
{
    private readonly Dictionary<string, string> _stash = new(StringComparer.Ordinal);
    // common/dispatcher: a queue of messages per id, how one test document hands work to another.
    private readonly Dictionary<string, Queue<byte[]>> _queues = new(StringComparer.Ordinal);

    public HostResponse? Handle(HostRequest request)
    {
        string path = request.Url.AbsolutePath;
        if (!path.EndsWith(".py", StringComparison.Ordinal))
        {
            return null;
        }
        Dictionary<string, string> query = Query(request.Url.Query);
        string Get(string name, string otherwise = "") => query.TryGetValue(name, out string? v) ? v : otherwise;
        string Header(string name) => string.Join(", ", request.Headers.Where(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value));
        string HeaderOr(string name, string otherwise) => Header(name) is { Length: > 0 } v ? v : otherwise;
        byte[] body = request.Body.ToArray();
        if (request.BodyStream is { } stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            body = copy.ToArray();
        }

        switch (path[(path.LastIndexOf('/') + 1)..])
        {
            case "dispatcher.py":
                if (!_queues.TryGetValue(Get("uuid"), out Queue<byte[]>? queue))
                {
                    _queues[Get("uuid")] = queue = new Queue<byte[]>();
                }
                byte[] reply = [];
                if (request.Method == "POST")
                {
                    queue.Enqueue(body);
                    reply = Latin("done");
                }
                else if (request.Method != "OPTIONS")
                {
                    reply = queue.TryDequeue(out byte[]? next) ? next : Latin("not ready");
                }
                return Answer(request, 200, reply, ("Cache-Control", "no-cache, no-store, must-revalidate"), ("Access-Control-Allow-Credentials", "true"),
                    ("Access-Control-Allow-Methods", "OPTIONS, GET, POST"), ("Access-Control-Allow-Headers", "Content-Type"), ("Access-Control-Allow-Origin", HeaderOr("Origin", "*")));
            case "content.py":
                return Answer(request, 200, query.ContainsKey("content") ? Latin(Get("content")) : body,
                    ("Content-Type", "text/plain" + (query.ContainsKey("response_charset_label") ? ";charset=" + Get("response_charset_label") : "")),
                    ("X-Request-Method", request.Method),
                    ("X-Request-Query", request.Url.Query.Length > 1 ? request.Url.Query[1..] : "NO"),
                    ("X-Request-Content-Length", HeaderOr("Content-Length", request.Method is "GET" or "HEAD" ? "NO" : body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                    ("X-Request-Content-Type", HeaderOr("Content-Type", "NO")));
            case "redirect.py":
            {
                var headers = new List<(string, string)> { ("Content-Type", "text/plain"), ("Cache-Control", "no-cache") };
                if (request.Method == "OPTIONS")
                {
                    return Answer(request, 200, [], [.. headers]);
                }
                int status = Number(Get("redirect_status"), 302);
                if (query.ContainsKey("location"))
                {
                    headers.Add(("Location", Get("location")));
                }
                return Answer(request, status, [], [.. headers]);
            }
            case "fetch-status.py":
                return Answer(request, Number(Get("status"), 200), []);
            case "vary.py":
                return Answer(request, 200, Latin("vary response"), Get("vary") is { Length: > 0 } vary ? [("Vary", vary)] : []);
            case "status.py":
                return Answer(request, Number(Get("code"), 200), Latin(Get("content")), Get("text", "OMG"), ("Content-Type", Get("type")), ("X-Request-Method", request.Method));
            case "message.py":
                return Answer(request, 200, Latin(Get("message", "data: data") + (Get("newline") == "none" ? "" : "\n\n") + "\n"), ("Content-Type", Get("mime", "text/event-stream")));
            case "message2.py":
                return Answer(request, 200, Latin("data:msg\ndata: msg\n\n:\nfalsefield:msg\n\nfalsefield:msg\nData:data\n\ndata\n\ndata:end\n\n"), ("Content-Type", "text/event-stream"));
            case "last-event-id.py":
            {
                string last = Header("Last-Event-ID");
                return Answer(request, 200, Latin(last.Length > 0 ? "data: " + last + "\n\n" : "id: " + Get("idvalue", "\u00e2\u0080\u00a6") + "\nretry: 200\ndata: hello\n\n"), ("Content-Type", "text/event-stream"));
            }
            case "status-reconnect.py":
            {
                string wanted = Get("status", "204"), id = "status " + Get("id", wanted);
                (string, string)[] type = [("Content-Type", "text/event-stream")];
                if (_stash.Remove(id))
                {
                    return Answer(request, 200, Latin("data: data\n\n"), type);
                }
                _stash[id] = wanted;
                return Answer(request, Number(wanted, 204), Latin(query.ContainsKey("ok_first") ? "retry: 2\ndata: ok\n\n" : "retry: 2\n"), "TEST", type);
            }
            case "inspect-headers.py":
            {
                var found = new StringBuilder();
                string value = Get("filter_value"), name = Get("filter_name").ToLowerInvariant();
                foreach ((string key, string held) in request.Headers)
                {
                    if (value.Length > 0 && held == value)
                    {
                        found.Append(key).Append(',');
                    }
                    else if (value.Length == 0 && key.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Append(key).Append(": ").Append(held).Append('\n');
                    }
                }
                return Answer(request, 200, Latin(found.ToString()), ("Content-Type", "text/plain"));
            }
            case "trickle.py":
                int count = Number(Get("count"), 50);
                return Answer(request, 200, Latin(string.Concat(Enumerable.Repeat("TEST_TRICKLE\n", Math.Clamp(count, 0, 1000)))),
                    query.ContainsKey("notype") ? [] : [("Content-Type", "text/plain")]);
            case "delay.py":
                return Answer(request, 200, Latin("TEST_DELAY"), ("Content-Type", "text/plain"));
            case "headers.py":
                return Answer(request, 200, [], ("Content-Type", "text/plain"), ("X-Custom-Header", "test"), ("Set-Cookie", "test"), ("Set-Cookie2", "test"),
                    ("X-Custom-Header-Empty", ""), ("X-Custom-Header-Comma", "1"), ("X-Custom-Header-Comma", "2"), ("X-Custom-Header-Bytes", "\u00e2\u0080\u00a6"));
            case "parse-headers.py":
                return Answer(request, 200, [], query.ContainsKey("my-custom-header") ? [("My-Custom-Header", Get("my-custom-header"))] : []);
            case "echo-headers.py":
                return Answer(request, 200, Latin(string.Concat(request.Headers.Select(h => h.Key + ": " + h.Value + "\r\n"))), ("Content-Type", "text/plain"));
            case "echo-content.py" or "echo-content.h2.py":
                return Answer(request, 200, body, ("Content-Type", "text/plain"), ("X-Request-Method", request.Method),
                    ("X-Request-Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("X-Request-Content-Type", HeaderOr("Content-Type", "NO")));
            case "method.py":
                return Answer(request, 200, body, ("x-request-method", request.Method), ("x-request-content-type", HeaderOr("Content-Type", "NO")),
                    ("x-request-content-length", HeaderOr("Content-Length", "NO")));
            case "requri.py":
                return Answer(request, 200, Latin(request.Url.AbsoluteUri), ("Content-Type", "text/plain"));
            case "stash-put.py":
                _stash[Get("key")] = Get("value");
                return Answer(request, 200, Latin("done"), ("Content-Type", "text/plain"));
            case "stash-take.py":
                _stash.Remove(Get("key"), out string? taken);
                return Answer(request, 200, Latin(taken is null ? "null" : "\"" + taken + "\""), ("Content-Type", "application/json"));
            case "clean-stash.py":
                return Answer(request, 200, Latin(_stash.Remove(Get("token")) ? "1" : "0"), ("Content-Type", "text/plain"));
            default:
                return null;
        }
    }

    public static IWebSocketChannel? Connect(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin)
    {
        string handler = url.AbsolutePath.Trim('/');
        return handler switch
        {
            "echo" or "echo_raw" or "echo_close_data" or "echo_exit" => new ScriptedSocket(protocols.Count > 0 ? protocols[0] : ""),
            "protocol" => new ScriptedSocket(protocols.Count > 0 ? protocols[0] : "", string.Join(", ", protocols)),
            "protocol_array" => new ScriptedSocket(protocols.Count > 0 ? protocols[0] : "", protocols.Count > 0 ? protocols[0] : ""),
            "empty-message" => new ScriptedSocket("", ""),
            "origin" => new ScriptedSocket("", initiatorOrigin ?? ""),
            "echo-query" or "echo-query_v13" => new ScriptedSocket("", url.Query.TrimStart('?')),
            _ => null,
        };
    }

    // Echoes what it is sent, as echo_wsh.py does, after an optional greeting.
    private sealed class ScriptedSocket : IWebSocketChannel
    {
        private readonly Channel<WebSocketMessage> _incoming = Channel.CreateUnbounded<WebSocketMessage>();
        private ushort? _code;
        private string _reason = "";

        public ScriptedSocket(string protocol, string? greeting = null)
        {
            Protocol = protocol;
            if (greeting is not null)
            {
                _incoming.Writer.TryWrite(new WebSocketMessage(true, System.Text.Encoding.UTF8.GetBytes(greeting)));
            }
        }

        public string Protocol { get; }

        public ushort? CloseCode => _code;

        public string CloseReason => _reason;

        public async ValueTask<WebSocketMessage?> ReceiveAsync(CancellationToken cancellationToken)
        {
            while (await _incoming.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_incoming.Reader.TryRead(out WebSocketMessage message))
                {
                    return message;
                }
            }
            return null;
        }

        public ValueTask SendAsync(WebSocketMessage message, CancellationToken cancellationToken)
        {
            if (message.IsText && message.Data.Span.SequenceEqual("Goodbye"u8))
            {
                _code = 1000;
                _incoming.Writer.TryWrite(message);
                _incoming.Writer.TryComplete();
            }
            else
            {
                _incoming.Writer.TryWrite(new WebSocketMessage(message.IsText, message.Data.ToArray()));
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask CloseAsync(ushort code, string reason, CancellationToken cancellationToken)
        {
            _code = code;
            _reason = reason;
            _incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private static int Number(string text, int otherwise) =>
        int.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : otherwise;

    private static byte[] Latin(string s) => System.Text.Encoding.Latin1.GetBytes(s);

    // Percent-encoded bytes are kept as bytes (one char each), as the Python handlers see them.
    private static Dictionary<string, string> Query(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=', StringComparison.Ordinal);
            result.TryAdd(Unescape(eq < 0 ? pair : pair[..eq]), eq < 0 ? "" : Unescape(pair[(eq + 1)..]));
        }
        return result;
    }

    private static string Unescape(string s)
    {
        var bytes = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
            {
                bytes.Add((byte)(Uri.FromHex(s[i + 1]) * 16 + Uri.FromHex(s[i + 2])));
                i += 2;
            }
            else
            {
                bytes.Add(s[i] == '+' ? (byte)' ' : (byte)s[i]);
            }
        }
        return System.Text.Encoding.Latin1.GetString(bytes.ToArray());
    }

    private static HostResponse Answer(HostRequest request, int status, byte[] body, params (string Name, string Value)[] headers) =>
        Answer(request, status, body, "", headers);

    private static HostResponse Answer(HostRequest request, int status, byte[] body, string statusText, params (string Name, string Value)[] headers) =>
        new(status, new MemoryStream(body, writable: false))
        {
            StatusText = statusText,
            FinalUrl = request.Url,
            Headers = [.. headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value))],
        };
}
