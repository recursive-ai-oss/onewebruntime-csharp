using System;
using System.Globalization;
using System.Text.Json;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Js;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bench;

/// <summary>A document with script on one engine, ready to run a row's <c>run()</c>.</summary>
internal interface IRowEngine : IDisposable
{
    /// <summary>Loads <paramref name="html"/> as the page, then defines <c>HTML</c> (the same text) and the row's script in it.</summary>
    void Load(string html, string rowScript);

    /// <summary>Calls <c>run()</c> and returns its number.</summary>
    double Run();
}

/// <summary>OneWebRuntime: a document with a script environment on a manual clock and host context, as an app window has it.</summary>
internal sealed class OwrEngine : IRowEngine
{
    private ManualSynchronizationContext? _host;
    private ScriptingContext? _page;

    public void Load(string html, string rowScript)
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        _host = new ManualSynchronizationContext();
        var host = new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _host };
        _page = new ScriptingContext(host, new Uri("https://bench.test/"), MutableDocument.Parse(html));
        _page.Engine.Evaluate("globalThis.HTML = " + JsonSerializer.Serialize(html) + ";");
        _page.Engine.Evaluate(rowScript);
    }

    public double Run()
    {
        // The task ends with a microtask checkpoint and one commit to the document, as a page's script task does.
        if (!_page!.RunClassicScript("globalThis.__result = run();", "row"))
        {
            throw new InvalidOperationException("the row threw");
        }

        _host!.RunUntilEmpty();
        return double.Parse(_page.Engine.ToDisplayString(_page.Engine.Evaluate("__result")), CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
    }
}

/// <summary>AngleSharp with its scripting package (Jint), configured the way its documentation shows: <c>Configuration.Default.WithJs()</c>.</summary>
internal sealed class AngleSharpEngine : IRowEngine
{
    private IBrowsingContext? _context;
    private IDocument? _document;

    public void Load(string html, string rowScript)
    {
        _context = BrowsingContext.New(Configuration.Default.WithJs());
        _document = _context.OpenAsync(response => response.Content(html)).GetAwaiter().GetResult();
        _document.ExecuteScript("var HTML = " + JsonSerializer.Serialize(html) + ";");
        _document.ExecuteScript(rowScript);
    }

    public double Run() => Convert.ToDouble(_document!.ExecuteScript("run()"), CultureInfo.InvariantCulture);

    public void Dispose() => _context?.Dispose();
}

internal static class Engines
{
    public static IRowEngine Create(string name) => name switch
    {
        "OneWebRuntime" => new OwrEngine(),
        "AngleSharp" => new AngleSharpEngine(),
        _ => throw new ArgumentException("unknown engine " + name, nameof(name)),
    };

    /// <summary>
    /// Runs every row once on both engines and returns, per row, what each said: a number, or the reason it cannot run. A row the comparator
    /// cannot run is left out of the timings and named in the report; a row whose numbers differ is flagged, because a row that does different
    /// work on the two engines compares nothing.
    /// </summary>
    public static (string Row, string Ours, string Theirs)[] Verify()
    {
        string html = Corpus.Html();
        var results = new (string, string, string)[Corpus.Rows.Length];
        for (int i = 0; i < Corpus.Rows.Length; i++)
        {
            results[i] = (Corpus.Rows[i].Name, Try("OneWebRuntime", html, Corpus.Rows[i]), Try("AngleSharp", html, Corpus.Rows[i]));
        }

        return results;
    }

    private static string Try(string engine, string html, Corpus.Row row)
    {
        try
        {
            using IRowEngine e = Create(engine);
            e.Load(html, row.Script);
            return e.Run().ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            string message = ex.GetBaseException().Message;
            return "cannot run: " + (message.Length > 120 ? message[..120] : message);
        }
    }
}
