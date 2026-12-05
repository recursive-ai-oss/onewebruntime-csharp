using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Fuzz;

/// <summary>
/// Fuzz targets for parsers of untrusted input. Run under libFuzzer through SharpFuzz (no arguments, or <c>libfuzzer</c>), or with
/// <c>mutate &lt;seconds&gt; &lt;seed&gt; [seed-dir]</c> to drive the same targets from a built-in mutator when no instrumentation tools are
/// available (no coverage feedback in that mode). A violated invariant throws, which both drivers report as a crash.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "mutate")
        {
            return Mutate(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), args.Length > 3 ? args[3] : null);
        }

        if (args.Length == 2 && args[0] == "file")
        {
            Targets.Url(File.ReadAllBytes(args[1]));
            return 0;
        }

        SharpFuzz.Fuzzer.LibFuzzer.Run(span => Targets.Url(span));
        return 0;
    }

    private static readonly string[] SeedStrings =
    [
        "http://example.com/a/../b?x#y", "file:///C:/x/../y", "http://[::1]:80/", "http://0x7f.1/\0http://base/", "a:/.//x",
        "http://\u00e9x\u00e4mple.com/", "http://xn--/", "data:text/plain,a b?c#d", "https://user:pa%40ss@host:443/p", "../x\0http://h/a/b/",
        "http://\u0645\u062b\u0627\u0644.\u0625\u062e\u062a\u0628\u0627\u0631/", "blob:https://example.com/uuid", "//h\\p\\q?x", "http://1.2.3.4.5/", "http://999999999999/",
    ];

    private static readonly byte[] Interesting = "/\\?#@:[]%.\t\n -~\0\u00ff"u8.ToArray();

    private static int Mutate(int seconds, int seed, string? seedDir)
    {
        List<byte[]> corpus =
        [
            .. SeedStrings.Select(s => System.Text.Encoding.UTF8.GetBytes(s)),
        ];
        if (seedDir is not null)
        {
            foreach (string f in Directory.GetFiles(seedDir))
            {
                corpus.Add(File.ReadAllBytes(f));
            }
        }

        Random rng = new(seed);
        Stopwatch sw = Stopwatch.StartNew();
        long runs = 0;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            byte[] input = [.. corpus[rng.Next(corpus.Count)]];
            int mutations = 1 + rng.Next(6);
            for (int m = 0; m < mutations; m++)
            {
                List<byte> list = [.. input];
                int pos = list.Count == 0 ? 0 : rng.Next(list.Count);
                switch (rng.Next(6))
                {
                    case 0 when list.Count > 0:
                        list[pos] ^= (byte)(1 << rng.Next(8));
                        break;
                    case 1:
                        list.Insert(pos, Interesting[rng.Next(Interesting.Length)]);
                        break;
                    case 2 when list.Count > 0:
                        list.RemoveAt(pos);
                        break;
                    case 3:
                        list.Insert(pos, (byte)rng.Next(256));
                        break;
                    case 4:
                        byte[] other = corpus[rng.Next(corpus.Count)];
                        list.InsertRange(pos, other.AsSpan(0, rng.Next(other.Length + 1)).ToArray());
                        break;
                    default:
                        if (list.Count > 2)
                        {
                            int len = rng.Next(1, Math.Min(8, list.Count - pos) + 1);
                            list.InsertRange(pos, list.GetRange(pos, len));
                        }

                        break;
                }

                input = [.. list.Take(4096)];
            }

            try
            {
                Targets.Url(input);
            }
            catch (Exception e)
            {
                string path = Path.Combine(Path.GetTempPath(), "crash-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input))[..16]);
                File.WriteAllBytes(path, input);
                Console.Error.WriteLine("CRASH " + path + "\n" + e);
                return 1;
            }

            runs++;
            if (rng.Next(50) == 0 && corpus.Count < 5000)
            {
                corpus.Add(input);
            }
        }

        Console.WriteLine($"executions={runs} seconds={seconds} corpus={corpus.Count} crashes=0");
        return 0;
    }
}

/// <summary>The fuzz targets.</summary>
internal static class Targets
{
    /// <summary>
    /// URL parser, setters, search params and host parser on one input. The input is split at the first NUL into the URL and its base.
    /// Invariants: parsing never throws; a parsed URL's href parses again to the same href; origin and the setters never throw.
    /// </summary>
    internal static void Url(ReadOnlySpan<byte> data)
    {
        if (data.Length > 8192)
        {
            data = data[..8192];
        }

        string text = System.Text.Encoding.UTF8.GetString(data);
        int nul = text.IndexOf('\0');
        string input = nul < 0 ? text : text[..nul];
        string? baseText = nul < 0 ? null : text[(nul + 1)..];
        UrlRecord? baseUrl = baseText is null ? null : UrlParser.Parse(baseText, null);
        UrlRecord? parsed = UrlParser.Parse(input, baseUrl);
        if (parsed is not null)
        {
            string href = parsed.Serialize();
            UrlRecord? again = UrlParser.Parse(href, null);
            if (again is null || again.Serialize() != href)
            {
                throw new InvalidOperationException("href does not round-trip: " + href);
            }

            _ = parsed.SerializeOrigin();
            UrlObject obj = UrlObject.Create(href);
            obj.Host = input;
            obj.Port = input;
            obj.Pathname = input;
            obj.Search = input;
            obj.Hash = input;
            obj.Protocol = input;
            obj.Username = input;
            _ = obj.Href;
            string reparsed = obj.Href;
            if (UrlParser.Parse(reparsed, null)?.Serialize() != reparsed)
            {
                throw new InvalidOperationException("href after setters does not round-trip: " + reparsed);
            }
        }

        UrlSearchParamsData p = UrlSearchParamsData.FromString(input);
        string s = p.ToString();
        if (UrlSearchParamsData.FromString(s).ToString() != s)
        {
            throw new InvalidOperationException("search params do not round-trip: " + s);
        }

        _ = HostParser.Parse(input, false);
        _ = HostParser.Parse(input, true);
    }
}
