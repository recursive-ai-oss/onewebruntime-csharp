using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using RecursiveAI.OneWebRuntime.Host;
using HostRequest = RecursiveAI.OneWebRuntime.Host.ResourceRequest;
using HostResponse = RecursiveAI.OneWebRuntime.Host.ResourceResponse;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>The few Python handlers of <c>cookies/resources/</c> that tests in one document need, answered without the WPT server.</summary>
internal static class WptCookieHandlers
{
    internal static HostResponse? Answer(HostRequest request)
    {
        const string prefix = "/cookies/resources/";
        string path = request.Url.AbsolutePath;
        string cookie = "";
        foreach (KeyValuePair<string, string> h in request.Headers)
        {
            if (string.Equals(h.Key, "Cookie", StringComparison.OrdinalIgnoreCase))
            {
                cookie = h.Value;
            }
        }

        if (path is "/cookies/path/resources/echo.py")
        {
            return Text(request, cookie);
        }

        if (path is "/cookiestore/resources/cookie_helper.py")
        {
            return Text(request, "cookie=" + Uri.EscapeDataString(cookie));
        }

        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        string query = request.Url.Query.TrimStart('?');
        var headers = new List<KeyValuePair<string, string>> { new("Content-Type", "application/json") };
        string body = "{\"success\": true}";
        int status = 200;
        switch (path[prefix.Length..])
        {
            case "cookie.py":
                if (Parameter(query, "set") is { } set)
                {
                    using JsonDocument json = JsonDocument.Parse(set);
                    if (json.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement one in json.RootElement.EnumerateArray())
                        {
                            headers.Add(new("Set-Cookie", one.GetString()!));
                        }
                    }
                    else
                    {
                        headers.Add(new("Set-Cookie", json.RootElement.GetString()!));
                    }
                }

                if (Parameter(query, "location") is { } location)
                {
                    headers.Add(new("Location", location));
                    status = 302;
                }

                break;
            case "set.py":
                headers.Add(new("Set-Cookie", Uri.UnescapeDataString(query)));
                break;
            case "drop.py":
                headers.Add(new("Set-Cookie", Parameter(query, "name") + "=; max-age=0; path=/" + (request.Url.Scheme == "https" ? "; secure" : "")));
                break;
            case "list.py" or "echo-json.py":
                var cookies = new JsonObject();
                foreach (string pair in cookie.Split("; ", StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=', StringComparison.Ordinal);
                    cookies[eq < 0 ? pair : pair[..eq]] = eq < 0 ? "" : pair[(eq + 1)..];
                }

                body = cookies.ToJsonString();
                break;
            default:
                return null;
        }

        return new HostResponse(status, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { FinalUrl = request.Url, Headers = headers };
    }

    private static HostResponse Text(HostRequest request, string body) =>
        new(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))) { FinalUrl = request.Url, Headers = [new("Content-Type", "text/plain; charset=utf-8")] };

    /// <summary>Fills the server's substitutions in <c>cookie-helper.sub.js</c>; other hosts are served the same files, so their names only have to differ.</summary>
    internal static byte[] Substitute(byte[] script) => System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(script)
        .Replace("{{host}}", "oracle.test", StringComparison.Ordinal)
        .Replace(":{{ports[http][0]}}", "", StringComparison.Ordinal)
        .Replace(":{{ports[https][0]}}", "", StringComparison.Ordinal)
        .Replace("{{hosts[alt][]}}", "alt.test", StringComparison.Ordinal)
        .Replace("{{domains[www1]}}", "www1.oracle.test", StringComparison.Ordinal));

    private static string? Parameter(string query, string name)
    {
        foreach (string pair in query.Split('&'))
        {
            if (pair.StartsWith(name + "=", StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(pair[(name.Length + 1)..].Replace('+', ' '));
            }
        }

        return null;
    }
}
