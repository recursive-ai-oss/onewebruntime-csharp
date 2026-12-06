using System;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.NoEmit;

namespace RecursiveAI.OneWebRuntime.Bench;

/// <summary>
/// <c>dotnet run -c Release --project bench/OneWebRuntime.Bench -- --filter '*Rows*'</c> runs the speed rows (any BenchmarkDotNet argument works);
/// <c>--verify</c> runs every row once on both engines and prints what each answered, with no timing; <c>--probe FILE [KB]</c> times one run
/// of the script in FILE (it defines <c>run()</c>) on each engine, over a document of KB kilobytes (default 100).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--verify")
        {
            bool agree = true;
            foreach (var (row, ours, theirs) in Engines.Verify())
            {
                Console.WriteLine($"{row,-24} ours={ours}  angleSharp={theirs}");
                agree &= ours == theirs;
            }

            return agree ? 0 : 1;
        }

        if (args.Length == 1 && args[0] == "--ecma")
        {
            return EcmaProbe.Run();
        }

        if (args.Length >= 1 && args[0] == "--rows")
        {
            return RowsRunner.Run(args);
        }

        if (args.Length >= 2 && args[0] == "--self")
        {
            return SelfProbe.Run(args);
        }

        if (args.Length >= 2 && args[0] == "--probe")
        {
            // One run of the script in the file (it defines run()) on each engine, wall time only: for finding what a slow row spends its time on.
            string script = System.IO.File.ReadAllText(args[1]);
            foreach (string name in new[] { "OneWebRuntime", "AngleSharp" })
            {
                using IRowEngine engine = Engines.Create(name);
                engine.Load(Corpus.Html(args.Length > 2 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) * 1000 : 100_000), script);
                int thrown = 0;
                AppDomain.CurrentDomain.FirstChanceException += (_, _) => thrown++;
                long before = GC.GetAllocatedBytesForCurrentThread();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                double result = engine.Run();
                Console.WriteLine($"{name,-14} {watch.Elapsed.TotalMilliseconds,9:0.0} ms  result {result}  first-chance exceptions {thrown}  allocated {(GC.GetAllocatedBytesForCurrentThread() - before) / 1024} KB");
            }

            return 0;
        }

        // Every iteration builds a fresh document, so each invocation is one run of a row (Monitoring), after ten warm-up iterations (enough for
        // the hot paths to reach their final JIT tier at these run lengths) and a full collection outside the timing.
        // The benchmarks run in this process: the rows are not worth a generated project per row, and the comparator packages restore here.
        Job job = Job.Default
            .WithStrategy(RunStrategy.Monitoring)
            .WithLaunchCount(1)
            .WithWarmupCount(10)
            .WithIterationCount(15)
            .WithToolchain(InProcessNoEmitToolchain.Instance);
        IConfig config = DefaultConfig.Instance.AddJob(job);
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
        return 0;
    }
}
