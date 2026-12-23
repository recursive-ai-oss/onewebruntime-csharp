using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle.Sites;

internal sealed record SiteOptions(string Home, string Chrome, string? FontConfig, string Work)
{
    /// <summary>The user agent a recording is made with; null for the browser's own.</summary>
    public string? UserAgent { get; init; }
}

/// <summary>What one load of one page produced, in either engine.</summary>
internal sealed class SiteResult
{
    public string Status { get; set; } = "";
    public string Detail { get; set; } = "";
    public long Milliseconds { get; set; }
    public List<JsonNode> Errors { get; } = [];
    public List<string> Console { get; } = [];
    public int Served { get; set; }
    public List<string> Missing { get; } = [];
    public JsonNode? Facts { get; set; }
    public JsonNode? Timing { get; set; }

    public static JsonObject Error(string message, string source, int line, int column, string? stack = null) =>
        new() { ["message"] = message, ["source"] = source, ["line"] = line, ["column"] = column, ["stack"] = stack };

    public void Save(string path)
    {
        JsonObject o = new()
        {
            ["status"] = Status,
            ["detail"] = Detail,
            ["milliseconds"] = Milliseconds,
            ["errors"] = new JsonArray([.. Errors.Take(100).Select(e => e.DeepClone())]),
            ["console"] = new JsonArray([.. Console.Take(100).Select(c => (JsonNode)c)]),
            ["served"] = Served,
            ["missing"] = new JsonArray([.. Missing.Take(200).Select(c => (JsonNode)c)]),
            ["timing"] = Timing?.DeepClone(),
            ["facts"] = Facts?.DeepClone(),
        };
        File.WriteAllText(path, o.ToJsonString(new JsonSerializerOptions { MaxDepth = 64 }));
    }

    public static SiteResult Load(string path)
    {
        if (!File.Exists(path))
        {
            return new SiteResult { Status = "not-run" };
        }
        JsonNode o = JsonNode.Parse(File.ReadAllText(path))!;
        SiteResult r = new()
        {
            Status = o["status"]!.GetValue<string>(),
            Detail = o["detail"]!.GetValue<string>(),
            Milliseconds = o["milliseconds"]!.GetValue<long>(),
            Served = o["served"]!.GetValue<int>(),
            Facts = o["facts"],
            Timing = o["timing"],
        };
        r.Errors.AddRange(o["errors"]!.AsArray().Select(e => e!));
        r.Console.AddRange(o["console"]!.AsArray().Select(e => e!.GetValue<string>()));
        r.Missing.AddRange(o["missing"]!.AsArray().Select(e => e!.GetValue<string>()));
        return r;
    }
}

/// <summary>The <c>sites</c> commands: record pages, load the recordings in both engines, compare and report.</summary>
internal static class SitesCommand
{
    private const int EngineTimeoutSeconds = 120;
    private static readonly string[] Loads = ["chrome", "chrome2"];

    public static async Task<int> RunAsync(Args a, CancellationToken ct)
    {
        string verb = a.Words.Length > 1 ? a.Words[1] : "";
        if (verb == "engine")
        {
            EngineSide.Run(a.Words[2], a.Words[3], a.Opt("--user-agent"));
            return 0;
        }
        string runtime = Environment.GetEnvironmentVariable("ONEWEBRUNTIME_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "onewebruntime");
        string home = a.Opt("--home") ?? Path.Combine(runtime, "sites");
        string fonts = Path.Combine(runtime, "fonts.conf");
        SiteOptions o = new(
            home,
            a.Opt("--chrome") ?? Path.Combine(runtime, "pins", "chrome-for-testing-156.0.8078.47", "chrome-linux64", "chrome"),
            a.Opt("--fontconfig") ?? (File.Exists(fonts) ? fonts : null),
            Path.Combine(home, "work"))
        {
            UserAgent = a.Opt("--user-agent"),
        };
        Directory.CreateDirectory(o.Work);
        HashSet<string>? only = a.Opt("--only")?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        int jobs = int.Parse(a.Opt("--jobs") ?? "1", CultureInfo.InvariantCulture);
        string pages = Path.Combine(home, "pages");
        string output = a.Opt("--out") ?? Path.Combine(home, "runs", "latest");
        switch (verb)
        {
            case "record":
                await RecordAsync(o, a.Req("--list"), pages, only, jobs, ct).ConfigureAwait(false);
                return 0;
            case "run":
                List<string> ids = [.. Directory.EnumerateDirectories(pages).Where(d => File.Exists(Path.Combine(d, "index.json")) && !File.Exists(Path.Combine(d, "refused.txt")))
                    .Select(d => Path.GetFileName(d)).Where(id => only?.Contains(id) != false).Order(StringComparer.Ordinal)];
                bool engineOnly = a.Flag("--engine-only");
                await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = jobs, CancellationToken = ct }, async (id, token) =>
                {
                    string recording = Path.Combine(pages, id);
                    string into = Path.Combine(output, id);
                    Directory.CreateDirectory(into);
                    if (!engineOnly)
                    {
                        foreach (string name in Loads[..(a.Flag("--no-noise") ? 1 : 2)])
                        {
                            try
                            {
                                await ChromeSide.ReplayAsync(o, recording, into, name, token).ConfigureAwait(false);
                            }
                            catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException)
                            {
                                new SiteResult { Status = "harness", Detail = e.Message }.Save(Path.Combine(into, name + ".json"));
                            }
                        }
                    }
                    await EngineAsync(recording, into, o.UserAgent, token).ConfigureAwait(false);
                    System.Console.WriteLine("ran " + id);
                }).ConfigureAwait(false);
                SitesReport.Write(output, ids);
                return 0;
            case "report":
                SitesReport.Write(output, [.. Directory.EnumerateDirectories(output).Select(d => Path.GetFileName(d)).Where(id => only?.Contains(id) != false).Order(StringComparer.Ordinal)]);
                return 0;
            default:
                System.Console.Error.WriteLine("sites record --list <id<TAB>url file> [--user-agent <string>] | run | report  [--only a,b] [--jobs n] [--home dir] [--out dir]");
                return 2;
        }
    }

    // Each page is visited once: what is already recorded or was refused is left alone.
    private static async Task RecordAsync(SiteOptions o, string list, string pages, HashSet<string>? only, int jobs, CancellationToken ct)
    {
        List<string[]> rows = [.. (await File.ReadAllLinesAsync(list, ct).ConfigureAwait(false))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t', StringSplitOptions.RemoveEmptyEntries))
            .Where(r => r.Length >= 2 && only?.Contains(r[0]) != false)];
        await Parallel.ForEachAsync(rows, new ParallelOptions { MaxDegreeOfParallelism = jobs, CancellationToken = ct }, async (row, token) =>
        {
            string directory = Path.Combine(pages, row[0]);
            if (File.Exists(Path.Combine(directory, "index.json")) || File.Exists(Path.Combine(directory, "refused.txt")))
            {
                return;
            }
            string? refused;
            try
            {
                refused = await ChromeSide.RecordAsync(o, row[1], directory, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException)
            {
                refused = "recording failed: " + e.Message;
            }
            if (refused is not null)
            {
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, "refused.txt"), refused, token).ConfigureAwait(false);
            }
            System.Console.WriteLine(row[0] + ": " + (refused ?? "recorded"));
        }).ConfigureAwait(false);
    }

    private static async Task EngineAsync(string recording, string output, string? userAgent, CancellationToken ct)
    {
        string result = Path.Combine(output, "owr.json");
        File.Delete(result);
        File.Delete(Path.Combine(output, "owr.png"));
        string host = Environment.ProcessPath!;
        ProcessStartInfo psi = new(host) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            psi.ArgumentList.Add(typeof(SitesCommand).Assembly.GetName().Name + ".dll");
            psi.WorkingDirectory = AppContext.BaseDirectory;
        }
        foreach (string arg in new[] { "sites", "engine", Path.GetFullPath(recording), Path.GetFullPath(output) })
        {
            psi.ArgumentList.Add(arg);
        }
        if (userAgent is not null)
        {
            psi.ArgumentList.Add("--user-agent");
            psi.ArgumentList.Add(userAgent);
        }
        // A page that needs more than this has hit a limit of the engine.
        psi.Environment["DOTNET_GCHeapHardLimit"] = "0x100000000";
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("the engine process did not start");
        string stage = "start";
        List<string> error = [];
        p.OutputDataReceived += (_, e) => { if (e.Data?.StartsWith("stage ", StringComparison.Ordinal) == true) { stage = e.Data[6..]; } };
        // The head of a stack overflow report names the recursing frames.
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null && error.Count < 20) { error.Add(e.Data); } };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(EngineTimeoutSeconds));
        try
        {
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            new SiteResult { Status = "hang", Detail = "no result after " + EngineTimeoutSeconds.ToString(CultureInfo.InvariantCulture) + " s, in " + stage, Milliseconds = EngineTimeoutSeconds * 1000 }.Save(result);
            return;
        }
        if (!File.Exists(result))
        {
            new SiteResult { Status = "crash", Detail = "exit " + p.ExitCode.ToString(CultureInfo.InvariantCulture) + " in " + stage + "\n" + string.Join('\n', error) }.Save(result);
        }
    }
}
