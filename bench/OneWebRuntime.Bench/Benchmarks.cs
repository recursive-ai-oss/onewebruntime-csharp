using System;
using System.Collections.Generic;
using System.Linq;
using AngleSharp.Html.Parser;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Order;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Bench;

/// <summary>
/// The DOM-scripting rows: the same script on a fresh document, on OneWebRuntime and on AngleSharp with its Jint integration. Each iteration
/// gets a new document and realm (made outside the timing); the warm-up iterations before the measured ones warm the .NET JIT and the
/// engines' own caches the way a long-running app would. The ratio column is OneWebRuntime over AngleSharp, so below 1 is faster than the comparator.
/// </summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
[CategoriesColumn]
public class Rows
{
    private IRowEngine? _ours;
    private IRowEngine? _theirs;
    private string _html = "";

    /// <summary>The rows both engines can run (see <see cref="Engines.Verify"/>).</summary>
    [ParamsSource(nameof(RowNames))]
    public string Row { get; set; } = "";

    public static IEnumerable<string> RowNames => Runnable.Value;

    private static readonly Lazy<string[]> Runnable = new(() =>
    {
        var names = new List<string>();
        foreach (var (row, ours, theirs) in Engines.Verify())
        {
            if (ours.StartsWith("cannot", StringComparison.Ordinal) || theirs.StartsWith("cannot", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"row {row} skipped: ours = {ours}; AngleSharp = {theirs}");
                continue;
            }

            if (ours != theirs)
            {
                Console.Error.WriteLine($"row {row} runs but the engines disagree: ours = {ours}; AngleSharp = {theirs}");
            }

            names.Add(row);
        }

        return [.. names];
    });

    private string ScriptOfRow => Corpus.Rows.Single(r => r.Name == Row).Script;

    [GlobalSetup]
    public void Setup() => _html = Corpus.Html();

    [IterationSetup(Target = nameof(AngleSharpJint))]
    public void SetupTheirs()
    {
        _theirs?.Dispose();
        _theirs = Engines.Create("AngleSharp");
        _theirs.Load(_html, ScriptOfRow);
        Quiesce();
    }

    [IterationSetup(Target = nameof(OneWebRuntime))]
    public void SetupOurs()
    {
        _ours?.Dispose();
        _ours = Engines.Create("OneWebRuntime");
        _ours.Load(_html, ScriptOfRow);
        Quiesce();
    }

    // A full blocking collection outside the timing, so the garbage of the previous iteration's document is not collected inside this one.
    private static void Quiesce()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }

    [Benchmark(Baseline = true)]
    public double AngleSharpJint() => _theirs!.Run();

    [Benchmark]
    public double OneWebRuntime() => _ours!.Run();
}

/// <summary>Parsing a document of about 100 KB from C#, with no script: the two parsers' own speed.</summary>
[MemoryDiagnoser]
public class ParseNative
{
    private string _html = "";
    private HtmlParser? _parser;

    [GlobalSetup]
    public void Setup()
    {
        _html = Corpus.Html();
        _parser = new HtmlParser();
    }

    [Benchmark(Baseline = true)]
    public int AngleSharp() => _parser!.ParseDocument(_html).QuerySelectorAll("li").Length;

    [Benchmark]
    public int OneWebRuntime() => MutableDocument.Parse(_html).Root.GetElementsByTagName("li").Count;
}

/// <summary>Making a script environment: a blank document, a realm and the first evaluation. Information; the rows above leave it out.</summary>
[MemoryDiagnoser]
public class Startup
{
    private readonly string _script = "function run() { return document.querySelectorAll('p').length; }";

    [Benchmark(Baseline = true)]
    public double AngleSharpJint()
    {
        using IRowEngine e = Engines.Create("AngleSharp");
        e.Load("<p>x</p>", _script);
        return e.Run();
    }

    [Benchmark]
    public double OneWebRuntime()
    {
        using IRowEngine e = Engines.Create("OneWebRuntime");
        e.Load("<p>x</p>", _script);
        return e.Run();
    }
}
