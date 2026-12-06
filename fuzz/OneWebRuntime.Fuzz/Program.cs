using System;
using System.Diagnostics;
using System.IO;

namespace RecursiveAI.OneWebRuntime.Fuzz;

/// <summary>
/// Fuzz targets. <c>libfuzzer</c> runs the event-loop target under SharpFuzz's libFuzzer driver (the assembly must be instrumented with
/// the <c>sharpfuzz</c> tool first); <c>smoke SECONDS SEED</c> feeds seeded random programs without coverage guidance; <c>run FILE</c>
/// replays one input, which is how a saved crash becomes a test.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: libfuzzer | smoke SECONDS SEED | run FILE | bindings SECONDS SEED | url-libfuzzer | url-mutate SECONDS SEED [SEEDDIR] | url-run FILE | events-libfuzzer | events-mutate SECONDS SEED | header-libfuzzer | header-mutate SECONDS SEED | modules-libfuzzer | modules-mutate SECONDS SEED [SEEDDIR] | modules-run FILE");
            return 2;
        }
        switch (args[0])
        {
            case "url-libfuzzer":
                SharpFuzz.Fuzzer.LibFuzzer.Run(span => Targets.Url(span));
                return 0;
            case "url-run":
                Targets.Url(File.ReadAllBytes(args[1]));
                return 0;
            case "url-mutate":
                return UrlFuzz.Mutate(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), args.Length > 3 ? args[3] : null);
            case "events-libfuzzer":
                SharpFuzz.Fuzzer.LibFuzzer.Run(span => NetTargets.EventStream(span));
                return 0;
            case "events-mutate":
                return UrlFuzz.Mutate(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), null, NetTargets.EventStreamSeeds, b => NetTargets.EventStream(b));
            case "header-libfuzzer":
                SharpFuzz.Fuzzer.LibFuzzer.Run(span => NetTargets.HeaderValue(span));
                return 0;
            case "header-mutate":
                return UrlFuzz.Mutate(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), null, NetTargets.HeaderSeeds, b => NetTargets.HeaderValue(b));
            case "modules-libfuzzer":
                SharpFuzz.Fuzzer.LibFuzzer.Run(span => ModuleModel.Run(span));
                return 0;
            case "modules-run":
                ModuleModel.Run(File.ReadAllBytes(args[1]));
                return 0;
            case "modules-mutate":
                return UrlFuzz.Mutate(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), args.Length > 3 ? args[3] : null, ModuleModel.Seeds, b => ModuleModel.Run(b));
            case "libfuzzer":
                SharpFuzz.Fuzzer.LibFuzzer.Run(span => Target(span));
                return 0;
            case "bindings":
                // Arbitrary values through the generated bindings over a real document: bindings SECONDS SEED.
                return Bindings(double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
            case "run":
                Target(File.ReadAllBytes(args[1]));
                return 0;
            case "smoke":
                return Smoke(double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
            default:
                return 2;
        }
    }

    /// <summary>The event-loop target: any bytes are a program; an invariant that breaks throws.</summary>
    internal static void Target(ReadOnlySpan<byte> data)
    {
        byte[] bytes = data.Length > 4096 ? data[..4096].ToArray() : data.ToArray();
        new EventLoopModel(bytes).Execute();
    }

    private static int Bindings(double seconds, int seed)
    {
        var random = new Random(seed);
        var model = new BindingModel();
        var watch = Stopwatch.StartNew();
        long runs = 0;
        string crashDirectory = Path.Combine(AppContext.BaseDirectory, "crashes");
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            byte[] input = new byte[random.Next(6, 120)];
            random.NextBytes(input);
            try
            {
                model.Execute(input);
            }
            catch (Exception e)
            {
                Directory.CreateDirectory(crashDirectory);
                string file = Path.Combine(crashDirectory, "bindings-" + runs + ".bin");
                File.WriteAllBytes(file, input);
                Console.WriteLine("crash after " + runs + " inputs: " + e.GetType().Name + ": " + e.Message + " -> " + file);
                return 1;
            }
            runs++;
        }
        Console.WriteLine("inputs: " + runs + " in " + watch.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s, no crash");
        return 0;
    }

    private static int Smoke(double seconds, int seed)
    {
        var random = new Random(seed);
        var watch = Stopwatch.StartNew();
        long runs = 0;
        string crashDirectory = Path.Combine(AppContext.BaseDirectory, "crashes");
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            byte[] input = new byte[random.Next(1, 600)];
            random.NextBytes(input);
            try
            {
                Target(input);
            }
            catch (Exception e)
            {
                Directory.CreateDirectory(crashDirectory);
                string file = Path.Combine(crashDirectory, "crash-" + runs + ".bin");
                File.WriteAllBytes(file, input);
                Console.WriteLine("crash after " + runs + " inputs: " + e.GetType().Name + ": " + e.Message + " -> " + file);
                return 1;
            }
            runs++;
        }
        Console.WriteLine("inputs: " + runs + " in " + watch.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s, no crash");
        return 0;
    }
}
