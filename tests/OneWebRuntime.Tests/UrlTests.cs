using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using RecursiveAI.OneWebRuntime.Url;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>URL parser, host parser, setters and URLSearchParams, against hand-picked cases and (when a checkout is given) the web-platform-tests data files.</summary>
public sealed class UrlTests
{
    private static string? WptDir()
    {
        string? root = Environment.GetEnvironmentVariable("ONEWEBRUNTIME_WPT");
        return root is null ? null : Path.Combine(root, "url", "resources");
    }

    [Theory]
    [InlineData("http://example.com/a/../b?x#y", null, "http://example.com/b?x#y")]
    [InlineData("HTTP://EXAMPLE.com:80/", null, "http://example.com/")]
    [InlineData("../c", "http://h/a/b/", "http://h/a/c")]
    [InlineData("//other/p", "https://h/a", "https://other/p")]
    [InlineData("file:///C|/x", null, "file:///C:/x")]
    [InlineData("http://[::1]:8080/", null, "http://[::1]:8080/")]
    [InlineData("http://0x7f.1/", null, "http://127.0.0.1/")]
    [InlineData("data:text/plain,a b", null, "data:text/plain,a b")]
    [InlineData("a:/.//x", null, "a:/.//x")]
    [InlineData("http://\u00e9x\u00e4mple.com/", null, "http://xn--xmple-gra7a.com/")]
    [InlineData("http://B\u00dcCHER.de/", null, "http://xn--bcher-kva.de/")]
    [InlineData("http://fa\u00df.de/", null, "http://xn--fa-hia.de/")]
    public void Parses_and_serializes(string input, string? baseUrl, string expected)
    {
        UrlRecord? b = baseUrl is null ? null : UrlParser.Parse(baseUrl, null);
        Assert.Equal(expected, UrlParser.Parse(input, b)?.Serialize());
    }

    [Theory]
    [InlineData("http://")]
    [InlineData("http://a b/")]
    [InlineData("http://[::1/")]
    [InlineData("http://example.com:65536/")]
    [InlineData("http://256.1.1.1/")]
    [InlineData("relative")]
    [InlineData("http://xn--a\u00e9.\u00df/")]
    public void Rejects(string input) => Assert.Null(UrlParser.Parse(input, null));

    [Fact]
    public void Setters_follow_the_state_override_rules()
    {
        UrlObject u = UrlObject.Create("http://user:pw@example.com:8080/p?q#f");
        u.Port = "80";
        Assert.Equal("", u.Port);
        u.Protocol = "https";
        Assert.Equal("https://user:pw@example.com/p?q#f", u.Href);
        u.Host = "other.org:444";
        Assert.Equal("other.org:444", u.Host);
        u.Pathname = "/a b/../c";
        Assert.Equal("/c", u.Pathname);
        u.Search = "?x=1&y=2";
        Assert.Equal("1", u.SearchParams.Get("x"));
        u.SearchParams.Set("x", "a b");
        Assert.Equal("?x=a+b&y=2", u.Search);
        u.Hash = "";
        Assert.Equal("", u.Hash);
        Assert.Equal("https://other.org:444", u.Origin);
    }

    [Fact]
    public void SearchParams_keeps_order_and_serializes_form_encoding()
    {
        UrlSearchParamsData p = UrlSearchParamsData.FromString("?b=2&a=1&b=3&c=%F0%9F%98%80+x");
        Assert.Equal(["2", "3"], p.GetAll("b"));
        p.Sort();
        Assert.Equal("a=1&b=2&b=3&c=%F0%9F%98%80+x", p.ToString());
        p.Set("b", "z*");
        Assert.Equal("a=1&b=z*&c=%F0%9F%98%80+x", p.ToString());
        p.Delete("b", "nope");
        Assert.True(p.Has("b"));
        Assert.Equal("%EF%BF%BD", FormUrlEncoded.SerializeString("\ud800"));
    }

    [Fact]
    public void Idna_maps_validates_and_encodes()
    {
        Assert.Equal("xn--nxasmm1c", Idna.DomainToAscii("\u03b2\u03cc\u03bb\u03bf\u03c2", false));
        Assert.Equal("xn--bcher-kva.example", Idna.DomainToAscii("B\u00fccher.example", false));
        Assert.Null(Idna.DomainToAscii("xn--a.\u00df", false));
        Assert.Equal("xn--a", Idna.DomainToAscii("XN--A", false));
        Assert.Equal("a.b", Idna.DomainToAscii("a\u3002b", false));
        Assert.Equal("\u00e9"[0], Nfc_Compose());
    }

    private static char Nfc_Compose()
    {
        var cps = Nfc.Normalize([0x65, 0x301]);
        Assert.Single(cps);
        return (char)cps[0];
    }

    [Fact]
    public void Wpt_urltestdata()
    {
        string? dir = WptDir();
        if (dir is null)
        {
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "urltestdata.json")));
        List<string> failures = [];
        int total = 0;
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            total++;
            string input = e.GetProperty("input").GetString()!;
            string? baseStr = e.TryGetProperty("base", out JsonElement be) && be.ValueKind == JsonValueKind.String ? be.GetString() : null;
            bool failure = e.TryGetProperty("failure", out JsonElement fe) && fe.GetBoolean();
            UrlObject? u = UrlObject.TryCreate(input, baseStr);
            if (failure)
            {
                if (u is not null)
                {
                    failures.Add($"should fail: {input} base={baseStr} got {u.Href}");
                }

                continue;
            }

            if (u is null)
            {
                failures.Add($"unexpected failure: {input} base={baseStr}");
                continue;
            }

            (string, string)[] checks =
            [
                ("href", u.Href), ("protocol", u.Protocol), ("username", u.Username), ("password", u.Password), ("host", u.Host),
                ("hostname", u.Hostname), ("port", u.Port), ("pathname", u.Pathname), ("search", u.Search), ("hash", u.Hash),
            ];
            foreach ((string name, string actual) in checks)
            {
                if (e.TryGetProperty(name, out JsonElement exp) && exp.GetString() != actual)
                {
                    failures.Add($"{input} base={baseStr} {name}: expected '{exp.GetString()}' got '{actual}'");
                }
            }

            if (e.TryGetProperty("origin", out JsonElement oe) && oe.GetString() != u.Origin)
            {
                failures.Add($"{input} origin: expected '{oe.GetString()}' got '{u.Origin}'");
            }
        }

        Report("urltestdata", total, failures);
    }

    [Fact]
    public void Wpt_setters_tests()
    {
        string? dir = WptDir();
        if (dir is null)
        {
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "setters_tests.json")));
        List<string> failures = [];
        int total = 0;
        foreach (JsonProperty group in doc.RootElement.EnumerateObject())
        {
            if (group.Name == "comment")
            {
                continue;
            }

            foreach (JsonElement c in group.Value.EnumerateArray())
            {
                total++;
                string href = c.GetProperty("href").GetString()!;
                string value = c.GetProperty("new_value").GetString()!;
                UrlObject? u = UrlObject.TryCreate(href);
                if (u is null)
                {
                    failures.Add("setup failed " + href);
                    continue;
                }

                switch (group.Name)
                {
                    case "protocol": u.Protocol = value; break;
                    case "username": u.Username = value; break;
                    case "password": u.Password = value; break;
                    case "host": u.Host = value; break;
                    case "hostname": u.Hostname = value; break;
                    case "port": u.Port = value; break;
                    case "pathname": u.Pathname = value; break;
                    case "search": u.Search = value; break;
                    case "hash": u.Hash = value; break;
                    case "href":
                        try
                        {
                            u.Href = value;
                        }
                        catch (ArgumentException)
                        {
                        }

                        break;
                }

                foreach (JsonProperty exp in c.GetProperty("expected").EnumerateObject())
                {
                    string actual = exp.Name switch
                    {
                        "href" => u.Href, "protocol" => u.Protocol, "username" => u.Username, "password" => u.Password, "host" => u.Host,
                        "hostname" => u.Hostname, "port" => u.Port, "pathname" => u.Pathname, "search" => u.Search, "hash" => u.Hash,
                        "origin" => u.Origin, _ => "?",
                    };
                    if (actual != exp.Value.GetString())
                    {
                        failures.Add($"{group.Name} {href} <- '{value}' {exp.Name}: expected '{exp.Value.GetString()}' got '{actual}'");
                    }
                }
            }
        }

        Report("setters_tests", total, failures);
    }

    [Fact]
    public void Wpt_toascii()
    {
        string? dir = WptDir();
        if (dir is null)
        {
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "toascii.json")));
        List<string> failures = [];
        int total = 0;
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            total++;
            string input = e.GetProperty("input").GetString()!;
            JsonElement output = e.GetProperty("output");
            UrlObject? u = UrlObject.TryCreate("https://" + input + "/x");
            if (output.ValueKind == JsonValueKind.Null)
            {
                if (u is not null)
                {
                    failures.Add($"should fail: {Escape(input)} got {u.Hostname}");
                }
            }
            else if (u is null || u.Hostname != output.GetString())
            {
                failures.Add($"{Escape(input)}: expected '{output.GetString()}' got '{u?.Hostname}'");
            }
        }

        Report("toascii", total, failures);
    }

    private static string Escape(string s)
    {
        StringBuilder sb = new();
        foreach (char c in s)
        {
            sb.Append(c is < ' ' or > '~' ? $"\\u{(int)c:x4}" : c.ToString());
        }

        return sb.ToString();
    }

    // Megabytes in one state of the parser: a pass that copies what it has for each code point would not end in time.
    [Fact]
    public void Long_urls_are_parsed_in_linear_time()
    {
        string body = new('a', 4_000_000);
        UrlRecord opaque = UrlParser.Parse("data:text/plain," + body + " ?q#" + body, null)!;
        Assert.Equal("text/plain," + body + "%20", opaque.OpaquePath);
        Assert.Equal(body, opaque.Fragment);

        UrlRecord credentials = UrlParser.Parse("http://u:p" + new string('@', 200_000) + "host/#" + body, null)!;
        Assert.Equal("host", credentials.Host);
        Assert.Equal("u", credentials.Username);
        Assert.StartsWith("p%40%40", credentials.Password);
        Assert.Equal(body, credentials.Fragment);
    }

    private static void Report(string name, int total, List<string> failures)
    {
        string path = Environment.GetEnvironmentVariable("ONEWEBRUNTIME_WPT_REPORT") ?? "";
        if (path.Length > 0)
        {
            File.AppendAllText(Path.Combine(path, name + ".txt"), $"{total} cases, {failures.Count} failures\n" + string.Join("\n", failures) + "\n");
        }

        Assert.True(failures.Count == 0, $"{name}: {failures.Count}/{total} failed\n" + string.Join("\n", failures.GetRange(0, Math.Min(25, failures.Count))));
    }
}
