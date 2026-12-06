using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Linq;

namespace RecursiveAI.OneWebRuntime.Bench;

/// <summary>
/// <c>--self ROW [N] [--alloc]</c>: runs one row N times (default 15) on fresh documents on one engine and prints the median and minimum wall time and
/// the allocation per run; with <c>--alloc</c> it also lists the types the runtime's allocation sampling attributes the bytes to. For tuning one row without
/// the full benchmark harness; the numbers are indicative.
/// </summary>
internal static class SelfProbe
{
    public static int Run(string[] args)
    {
        string rowName = args[1];
        int count = args.Length > 2 && int.TryParse(args[2], out int c) ? c : 15;
        bool alloc = args.Contains("--alloc");
        string engineName = args.Contains("--anglesharp") ? "AngleSharp" : "OneWebRuntime";
        Corpus.Row row = System.IO.File.Exists(rowName) ? new(rowName, System.IO.File.ReadAllText(rowName)) : Corpus.Rows.First(r => r.Name == rowName);
        string html = Corpus.Html();
        var times = new List<double>();
        long bytes = 0;
        using var listener = alloc ? new AllocListener() : null;
        for (int i = -3; i < count; i++)
        {
            using IRowEngine engine = Engines.Create(engineName);
            engine.Load(html, row.Script);
            GC.Collect();
            if (i == 0) { listener?.Reset(); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            engine.Run();
            double ms = watch.Elapsed.TotalMilliseconds;
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            if (i >= 0)
            {
                times.Add(ms);
                bytes = used;
            }
        }

        times.Sort();
        Console.WriteLine($"{engineName} {rowName}: median {times[times.Count / 2]:0.0} ms, min {times[0]:0.0} ms, allocated {bytes / 1024} KB per run");
        listener?.Print(count);
        return 0;
    }

    private sealed class AllocListener : EventListener
    {
        private readonly Dictionary<string, long> _bytes = new();

        public void Reset()
        {
            lock (_bytes) { _bytes.Clear(); }
        }

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) != true || e.Payload is null)
            {
                return;
            }

            string type = "?";
            long amount = 100_000;
            for (int i = 0; i < e.PayloadNames!.Count; i++)
            {
                if (e.PayloadNames[i] == "TypeName") { type = e.Payload[i]?.ToString() ?? "?"; }
                else if (e.PayloadNames[i] == "AllocationAmount64") { amount = Convert.ToInt64(e.Payload[i], System.Globalization.CultureInfo.InvariantCulture); }
            }

            lock (_bytes)
            {
                _bytes[type] = _bytes.GetValueOrDefault(type) + amount;
            }
        }

        public void Print(int runs)
        {
            lock (_bytes)
            {
                foreach (var kv in _bytes.OrderByDescending(k => k.Value).Take(25))
                {
                    Console.WriteLine($"  {kv.Value / runs / 1024,8} KB/run  {kv.Key}");
                }
            }
        }
    }
}
