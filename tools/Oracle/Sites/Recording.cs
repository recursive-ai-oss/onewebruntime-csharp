using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RecursiveAI.OneWebRuntime.Oracle.Sites;

/// <summary>One recorded answer.</summary>
internal sealed record Recorded(int Status, List<KeyValuePair<string, string>> Headers, byte[] Body);

/// <summary>
/// Every response one page load received, so that both engines can load the same bytes with the network off. A request is matched by
/// method, address and body; failing that, with long digit runs in the query (timestamps, cache busters) ignored. Repeated requests get
/// the recorded answers in order, then the last one again. Anything else is missing, which each side turns into a network error.
/// </summary>
internal sealed partial class Recording
{
    private const int MaxBodyBytes = 16 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Recorded>> _exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Recorded>> _loose = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _next = new(StringComparer.Ordinal);
    private readonly JsonArray _entries = [];
    private readonly string _directory;

    private Recording(string directory) => _directory = directory;

    /// <summary>The address of the document after redirects; both engines navigate here.</summary>
    public string Url { get; set; } = "";

    /// <summary>When the page was recorded, in milliseconds since the epoch: the clock of both replays starts here.</summary>
    public long Time { get; set; }

    public HashSet<string> Missing { get; } = new(StringComparer.Ordinal);

    public int Served { get; private set; }

    public static Recording Create(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "bodies"));
        return new Recording(directory);
    }

    public static Recording Load(string directory)
    {
        JsonNode index = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "index.json")))!;
        Recording r = new(directory) { Url = index["url"]!.GetValue<string>(), Time = index["time"]!.GetValue<long>() };
        foreach (JsonNode? e in index["entries"]!.AsArray())
        {
            List<KeyValuePair<string, string>> headers = [.. e!["headers"]!.AsArray().Select(h => KeyValuePair.Create(h![0]!.GetValue<string>(), h[1]!.GetValue<string>()))];
            byte[] body = e["body"] is JsonNode file ? File.ReadAllBytes(Path.Combine(directory, "bodies", file.GetValue<string>())) : [];
            r.Index(e["method"]!.GetValue<string>(), e["url"]!.GetValue<string>(), e["post"]?.GetValue<string>(), new Recorded(e["status"]!.GetValue<int>(), headers, body));
        }
        return r;
    }

    /// <summary>The one recorded answer to a GET of an address that starts and ends so; null when there is none or more than one.</summary>
    public Recorded? Only(string start, string end)
    {
        lock (_gate)
        {
            string prefix = Key("GET", start, null);
            string[] found = [.. _exact.Keys.Where(k => k.StartsWith(prefix.TrimEnd(), StringComparison.Ordinal) && k.TrimEnd().EndsWith(end, StringComparison.Ordinal)).Take(2)];
            return found.Length == 1 ? _exact[found[0]][0] : null;
        }
    }

    public void Add(string method, string url, string? post, int status, IEnumerable<KeyValuePair<string, string>> headers, byte[] body)
    {
        // The recorded body is already decoded, so what described its encoding and length on the wire no longer holds.
        List<KeyValuePair<string, string>> kept = [.. headers.Where(h => !h.Key.Equals("content-encoding", StringComparison.OrdinalIgnoreCase)
            && !h.Key.Equals("content-length", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("transfer-encoding", StringComparison.OrdinalIgnoreCase))];
        if (body.Length > MaxBodyBytes)
        {
            return;
        }
        string? file = null;
        if (body.Length > 0)
        {
            file = Convert.ToHexStringLower(SHA256.HashData(body));
        }
        lock (_gate)
        {
            if (file is not null)
            {
                File.WriteAllBytes(Path.Combine(_directory, "bodies", file), body);
            }
            _entries.Add(new JsonObject
            {
                ["method"] = method,
                ["url"] = url,
                ["post"] = post is null ? null : Hash(post),
                ["status"] = status,
                ["headers"] = new JsonArray([.. kept.Select(h => (JsonNode)new JsonArray(h.Key, h.Value))]),
                ["body"] = file,
            });
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            JsonObject index = new() { ["url"] = Url, ["time"] = Time, ["entries"] = _entries.DeepClone() };
            File.WriteAllText(Path.Combine(_directory, "index.json"), index.ToJsonString());
        }
    }

    public bool Has(string url) => _exact.ContainsKey(Key("GET", url, null));

    public Recorded? Find(string method, string url, string? postText)
    {
        lock (_gate)
        {
            string key = Key(method, url, postText is null ? null : Hash(postText));
            string table = "exact ";
            if (!_exact.TryGetValue(key, out List<Recorded>? answers))
            {
                table = "loose ";
                key = Key(method, Loosen(url), null);
                _loose.TryGetValue(key, out answers);
            }
            if (answers is null)
            {
                Missing.Add(method + " " + url);
                return null;
            }
            _next.TryGetValue(table + key, out int i);
            _next[table + key] = i + 1;
            Served++;
            return answers[Math.Min(i, answers.Count - 1)];
        }
    }

    private void Index(string method, string url, string? postHash, Recorded answer)
    {
        Append(_exact, Key(method, url, postHash), answer);
        Append(_loose, Key(method, Loosen(url), null), answer);
    }

    private static void Append(Dictionary<string, List<Recorded>> table, string key, Recorded answer)
    {
        if (!table.TryGetValue(key, out List<Recorded>? list))
        {
            table[key] = list = [];
        }
        list.Add(answer);
    }

    private static string Key(string method, string url, string? postHash)
    {
        int fragment = url.IndexOf('#', StringComparison.Ordinal);
        return method + " " + (fragment < 0 ? url : url[..fragment]) + " " + postHash;
    }

    private static string Hash(string post) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(post)));

    private static string Loosen(string url)
    {
        int query = url.IndexOf('?', StringComparison.Ordinal);
        return query < 0 ? url : url[..query] + LongDigits().Replace(url[query..], "#");
    }

    [GeneratedRegex(@"\d{6,}(\.\d+)?|0\.\d{6,}")]
    private static partial Regex LongDigits();
}
