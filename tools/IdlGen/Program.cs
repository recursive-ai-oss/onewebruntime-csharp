using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// Entry point of the Web IDL tool.
/// <code>idlgen surface --idl idl --files idl/app-tier.txt --src src/RecursiveAI.OneWebRuntime [--check]</code>
/// writes (or with <c>--check</c>, verifies) the generated C# surface under <c>&lt;src&gt;/Generated</c>.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length > 1 && args[0] == "implemented")
        {
            foreach (string key in ImplementedScanner.ScanDirectory(args[1]).Order(StringComparer.Ordinal))
            {
                Console.WriteLine(key);
            }
            return 0;
        }
        if (args.Length == 0 || args[0] != "surface")
        {
            Console.Error.WriteLine("usage: idlgen surface --idl <dir> --files <tier file> --src <project dir> [--check]");
            return 2;
        }
        string idl = Arg(args, "--idl") ?? "idl";
        string filesList = Arg(args, "--files") ?? Path.Combine(idl, "app-tier.txt");
        string src = Arg(args, "--src") ?? Path.Combine("src", "RecursiveAI.OneWebRuntime");
        bool check = args.Contains("--check");
        var files = new HashSet<string>(StringComparer.Ordinal);
        var only = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var excluded = new List<string>();
        foreach (string line in File.ReadAllLines(filesList))
        {
            // "file.idl" takes every definition of the file; "file.idl: Name Name" takes only those; "!..." leaves something out.
            string entry = line.Split('#')[0].Trim();
            if (entry.StartsWith('!'))
            {
                excluded.Add(entry.Substring(1));
                continue;
            }

            string[] parts = entry.Split(':');
            string t = parts[0].Trim();
            if (t.Length > 0)
            {
                string file = t.EndsWith(".idl", StringComparison.Ordinal) ? t : t + ".idl";
                files.Add(file);
                if (parts.Length > 1)
                {
                    only[file] = new HashSet<string>(parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
                }
            }
        }
        var model = IdlModel.LoadDirectory(idl, only);
        if (model.Diagnostics.Count > 0)
        {
            foreach (string d in model.Diagnostics)
            {
                Console.Error.WriteLine(d);
            }
            return 1;
        }
        foreach (string name in excluded)
        {
            model.Exclude(name);
        }
        var classes = new HandWritten();
        var implemented = ImplementedScanner.ScanDirectory(src, classes);
        bool browser = Arg(args, "--backend") == "browser";
        var emitter = new SurfaceEmitter(model, files, implemented, browser, classes);
        emitter.Emit();
        var output = new SortedDictionary<string, string>(emitter.Output, StringComparer.Ordinal)
        {
            ["COVERAGE.md"] = Coverage(emitter),
            ["dropped.txt"] = string.Join('\n', emitter.Dropped.Order(StringComparer.Ordinal)) + "\n",
        };
        if (!browser)
        {
            output["binding-omitted.txt"] = string.Join('\n', emitter.Omitted.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) + "\n";
            output["binding-gaps.txt"] = string.Join('\n', emitter.BindingGaps.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) + "\n";
        }
        string outDir = Path.Combine(src, "Generated");
        var stale = new List<string>();
        int changed = 0;
        foreach (var kv in output)
        {
            string path = Path.Combine(outDir, kv.Key);
            if (!File.Exists(path) || File.ReadAllText(path) != kv.Value)
            {
                changed++;
                if (!check)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, kv.Value, new UTF8Encoding(false));
                }
            }
        }
        if (Directory.Exists(outDir))
        {
            foreach (string existing in Directory.EnumerateFiles(outDir, "*.g.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(outDir, existing).Replace('\\', '/');
                if (!output.ContainsKey(rel))
                {
                    stale.Add(existing);
                    if (!check)
                    {
                        File.Delete(existing);
                    }
                }
            }
        }
        Console.WriteLine((check ? "checked " : "wrote ") + output.Count + " files; " + changed + " changed, " + stale.Count + " stale");
        return check && (changed > 0 || stale.Count > 0) ? 1 : 0;
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string Coverage(SurfaceEmitter e)
    {
        var sb = new StringBuilder();
        sb.Append("# Generated surface coverage\n\nCounts per spec group namespace. Members are the generated members (attributes, operations, constants, events, indexers, constructors); stubs are members still without behaviour. `dropped.txt` lists what could not be emitted and why; `binding-gaps.txt` lists the script-side members that have no binding yet; `binding-omitted.txt` lists what script does not see because nothing implements it.\n\n");
        sb.Append("| Namespace | Interfaces | Dictionaries | Enums | Callbacks | Namespaces | Members | Stubs |\n|---|---|---|---|---|---|---|---|\n");
        foreach (var kv in e.Counts)
        {
            sb.Append("| ").Append(kv.Key).Append(" | ").Append(string.Join(" | ", kv.Value)).Append(" |\n");
        }
        sb.Append("\nDefault values the generator could not express (the parameter or member is nullable instead): ").Append(e.UnsupportedDefaults).Append(".\n");
        return sb.ToString();
    }
}
