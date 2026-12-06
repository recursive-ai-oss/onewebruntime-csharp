using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace RecursiveAI.OneWebRuntime.Bench;

/// <summary>
/// <c>--rows [--rounds R] [--runs N] [ROW…]</c>: the speed rows measured warm, on both engines, in one process, for repeatable ratios without
/// the full benchmark harness.
/// <list type="bullet">
/// <item>Every run is one run of the row on a new document and realm, built outside the timing, after a full blocking collection, so a garbage
/// collection of an earlier run's document never lands inside a timed run.</item>
/// <item>Each engine is warmed until it is at steady state: runs continue (at least 10, at most 60) until the median of the last five is within
/// 10% of the median of the five before, so the JIT has moved the hot paths to their final tier. Both engines get the same rule.</item>
/// <item>Then N measured runs (default 20) per engine; the report gives median and minimum time, allocation per run and the ratio of medians
/// (ours over AngleSharp, below 1 is faster). The engine that goes first alternates between rounds.</item>
/// <item>R rounds (default 2) repeat the whole table; the last column is the spread of the ratio across rounds, (max − min) / median.</item>
/// </list>
/// Indicative on a shared machine; a quoted row comes from the BenchmarkDotNet classes on a quiet one.
/// </summary>
internal static class RowsRunner
{
    private const string Ours = "OneWebRuntime";
    private const string Theirs = "AngleSharp";

    public static int Run(string[] args)
    {
        int rounds = Option(args, "--rounds", 2);
        int runs = Option(args, "--runs", 20);
        var filter = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is "--rounds" or "--runs")
            {
                i++;
            }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                filter.Add(args[i]);
            }
        }

        var rows = Corpus.Rows.Where(r => filter.Count == 0 || filter.Contains(r.Name)).ToList();
        string html = Corpus.Html();
        var ratios = rows.ToDictionary(r => r.Name, _ => new List<double>());

        for (int round = 1; round <= rounds; round++)
        {
            Console.WriteLine($"round {round}");
            Console.WriteLine($"{"row",-24} {"ours ms (min)",16} {"AngleSharp ms (min)",21} {"ratio",6}  {"warm-up runs",13}  {"alloc KB ours/theirs",22}");
            foreach (Corpus.Row row in rows)
            {
                bool oursFirst = round % 2 == 1;
                (double Median, double Min, long Bytes, int Warm) ours, theirs;
                if (oursFirst)
                {
                    ours = Measure(Ours, html, row, runs);
                    theirs = Measure(Theirs, html, row, runs);
                }
                else
                {
                    theirs = Measure(Theirs, html, row, runs);
                    ours = Measure(Ours, html, row, runs);
                }

                double ratio = ours.Median / theirs.Median;
                ratios[row.Name].Add(ratio);
                Console.WriteLine($"{row.Name,-24} {ours.Median,9:0.0} ({ours.Min,4:0.0}) {theirs.Median,12:0.0} ({theirs.Min,4:0.0}) {ratio,6:0.00}  {ours.Warm,5}/{theirs.Warm,-5}  {ours.Bytes / 1024,10}/{theirs.Bytes / 1024,-10}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{"row",-24} {"ratio per round",-28} spread");
        foreach (Corpus.Row row in rows)
        {
            List<double> r = ratios[row.Name];
            double spread = r.Count < 2 ? 0 : (r.Max() - r.Min()) / Median(r);
            Console.WriteLine($"{row.Name,-24} {string.Join("  ", r.Select(x => x.ToString("0.00", CultureInfo.InvariantCulture))),-28} {spread:P0}");
        }

        return 0;
    }

    private static int Option(string[] args, string name, int fallback)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int v) ? v : fallback;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }

    private static (double Time, long Bytes) One(string engineName, string html, Corpus.Row row)
    {
        using IRowEngine engine = Engines.Create(engineName);
        engine.Load(html, row.Script);
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        engine.Run();
        double ms = watch.Elapsed.TotalMilliseconds;
        return (ms, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static (double Median, double Min, long Bytes, int Warm) Measure(string engineName, string html, Corpus.Row row, int runs)
    {
        // Warm until steady: the median of the last five runs is within 10% of the five before.
        var warm = new List<double>();
        while (warm.Count < 60)
        {
            warm.Add(One(engineName, html, row).Time);
            if (warm.Count >= 10)
            {
                double last = Median(warm.GetRange(warm.Count - 5, 5)), before = Median(warm.GetRange(warm.Count - 10, 5));
                if (Math.Abs(last - before) <= 0.1 * Math.Min(last, before))
                {
                    break;
                }
            }
        }

        var times = new List<double>();
        long bytes = 0;
        for (int i = 0; i < runs; i++)
        {
            (double t, long used) = One(engineName, html, row);
            times.Add(t);
            bytes = used;
        }

        times.Sort();
        return (times[times.Count / 2], times[0], bytes, warm.Count);
    }
}
