using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Finds the corpus packages an <c>npm install</c> left in the directory named by OWR_CORPUS (its node_modules).</summary>
internal static class CorpusFiles
{
    public static string? Root => Environment.GetEnvironmentVariable("OWR_CORPUS");

    public static readonly string[] Packages =
    {
        "lit", "@shoelace-style/shoelace", "@awesome.me/webawesome", "@material/web", "chart.js", "@types/d3", "date-fns", "zod",
        "react-router", "@types/react", "@types/react-dom", "@codemirror/view", "@codemirror/state", "vue", "svelte", "solid-js",
    };

    /// <summary>The package and everything its package.json lists under dependencies, transitively (the files a proxy build resolves).</summary>
    public static List<string> WithDependencies(string package)
    {
        var seen = new List<string>();
        Collect(package, seen);
        return seen;
    }

    private static void Collect(string package, List<string> seen)
    {
        if (seen.Contains(package)) return;
        string manifest = Path.Combine(Root!, "node_modules", package, "package.json");
        if (!File.Exists(manifest)) return;
        seen.Add(package);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
        foreach (string section in new[] { "dependencies", "peerDependencies" })
        {
            if (doc.RootElement.TryGetProperty(section, out var deps))
                foreach (var d in deps.EnumerateObject()) Collect(d.Name, seen);
        }
    }

    /// <summary>All declaration files shipped in one package directory, excluding nested node_modules.</summary>
    public static List<string> DeclarationFiles(string package)
    {
        string dir = Path.Combine(Root!, "node_modules", package);
        var result = new List<string>();
        Walk(dir, result);
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static void Walk(string dir, List<string> result)
    {
        foreach (string f in Directory.GetFiles(dir))
        {
            string n = f;
            if (n.EndsWith(".d.ts", StringComparison.Ordinal) || n.EndsWith(".d.mts", StringComparison.Ordinal) || n.EndsWith(".d.cts", StringComparison.Ordinal)) result.Add(f);
        }
        foreach (string d in Directory.GetDirectories(dir))
        {
            if (Path.GetFileName(d) == "node_modules") continue;
            Walk(d, result);
        }
    }
}
