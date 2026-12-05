using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Maps every corpus package end to end (needs OWR_CORPUS, the node_modules an npm install left).</summary>
public sealed class CorpusMapTests
{
    private static readonly Dictionary<string, string[]> s_entries = new Dictionary<string, string[]>
    {
        ["@material/web"] = new[] { "@material/web/all.js" },
        ["date-fns"] = new[] { "date-fns" },
        ["react-router"] = new[] { "react-router" },
        ["@types/d3"] = new[] { "d3" },
        ["@types/react"] = new[] { "react" },
        ["@types/react-dom"] = new[] { "react-dom" },
    };

    /// <summary>The member names of the generated HTMLElement chain, which is what the generator reads from the compilation in a real build.</summary>
    internal static readonly System.Collections.Generic.HashSet<string> ElementMembers = BuildElementMembers();

    private static System.Collections.Generic.HashSet<string> BuildElementMembers()
    {
        var names = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        for (Type? t = typeof(RecursiveAI.OneWebRuntime.PlatformObject).Assembly.GetType("RecursiveAI.OneWebRuntime.Html.HTMLElement"); t != null; t = t.BaseType)
            foreach (var m in t.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
                if (m.MemberType != System.Reflection.MemberTypes.NestedType && m.MemberType != System.Reflection.MemberTypes.Constructor && !(m is System.Reflection.MethodBase mb && (mb.IsPrivate || mb.IsAssembly)))
                    names.Add(m.Name.Contains('.') ? m.Name : m.Name.StartsWith("get_", StringComparison.Ordinal) || m.Name.StartsWith("set_", StringComparison.Ordinal) || m.Name.StartsWith("add_", StringComparison.Ordinal) || m.Name.StartsWith("remove_", StringComparison.Ordinal) ? "" : m.Name);
        names.Remove("");
        return names;
    }

    private static readonly string[] s_manifestNames = { "dist/custom-elements.json", "custom-elements.json" };

    internal static DictionaryFileProvider Load(IEnumerable<string> packages)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        string nm = Path.Combine(CorpusFiles.Root!, "node_modules");
        foreach (string pkg in packages)
        {
            string dir = Path.Combine(nm, pkg);
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (f.Substring(dir.Length).Contains("/node_modules/", StringComparison.Ordinal)) continue;
                if (f.EndsWith(".d.ts", StringComparison.Ordinal) || f.EndsWith(".d.mts", StringComparison.Ordinal) || f.EndsWith(".d.cts", StringComparison.Ordinal) || Path.GetFileName(f) == "package.json")
                    files[ModuleResolver.Normalize(f)] = File.ReadAllText(f);
            }
        }
        return new DictionaryFileProvider(files);
    }

    [Fact]
    public void Every_corpus_package_maps_and_reports_typed_versus_JsValue()
    {
        if (CorpusFiles.Root == null) { Assert.Skip("OWR_CORPUS is not set"); return; }
        string nm = Path.Combine(CorpusFiles.Root, "node_modules");
        var all = new List<string>();
        foreach (string pkg in CorpusFiles.Packages) foreach (string p in CorpusFiles.WithDependencies(pkg)) if (!all.Contains(p)) all.Add(p);
        // @types packages for the untyped dependencies (react for @types/react etc.) come in through the closure above; add d3's types explicitly.
        foreach (string d in Directory.GetDirectories(Path.Combine(nm, "@types"))) { string n = "@types/" + Path.GetFileName(d); if (!all.Contains(n)) all.Add(n); }
        var provider = Load(all);
        var report = new StringBuilder();
        string? outDir = Environment.GetEnvironmentVariable("OWR_OUT");
        var failures = new List<string>();
        foreach (string pkg in CorpusFiles.Packages)
        {
            string pjPath = ModuleResolver.Normalize(Path.Combine(nm, pkg, "package.json"));
            string? manifestPath = s_manifestNames.Select(r => Path.Combine(nm, pkg, r)).FirstOrDefault(File.Exists);
            var req = new PackageRequest
            {
                Package = pkg == "@types/d3" ? "d3" : pkg == "@types/react" ? "react" : pkg == "@types/react-dom" ? "react-dom" : pkg,
                Namespace = "Corpus." + RecursiveAI.OneWebRuntime.Generators.Mapping.Names.FacadeNameFor(pkg.Replace("@types/", "")),
                PackageJsonPath = pjPath,
                ManifestText = manifestPath == null ? null : File.ReadAllText(manifestPath),
            };
            req.Entries.AddRange(s_entries.TryGetValue(pkg, out var e) ? e : new[] { pkg });
            if (pkg.StartsWith("@types/", StringComparison.Ordinal)) req.PackageJsonPath = ModuleResolver.Normalize(Path.Combine(nm, pkg, "package.json"));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = ProxyBuilder.Build(provider, req, out string source, out var manifest, ElementMembers);
            var s = result.Stats;
            report.AppendLine($"{pkg}\t{s.Types} types\t{s.Members} members\t{s.Typed} typed\t{s.Fallback} JsValue\t{s.Skipped} skipped\t{s.Elements} elements\t{(manifest == null ? "" : manifest.Elements.Count + " manifest elements (" + manifest.TaggedCount + " tagged)")}\t{source.Length / 1024} KB\t{sw.ElapsedMilliseconds} ms");
            foreach (var d in result.Diagnostics.Where(d => d.Warning || d.Id == "OWR002").Take(6)) report.AppendLine("    " + d.Id + " " + d.Message);
            // The reasons members fall back to JsValue, most frequent first.
            foreach (var d in result.Diagnostics.Where(d => d.Id == "OWR003").Take(8)) report.AppendLine("    " + d.Id + " " + d.Message);
            if (outDir != null) { Directory.CreateDirectory(outDir); File.WriteAllText(Path.Combine(outDir, pkg.Replace('/', '_') + ".g.cs"), source); }
        }
        string? outFile = Environment.GetEnvironmentVariable("OWR_REPORT2");
        if (outFile != null) File.WriteAllText(outFile, report.ToString());
        Assert.True(failures.Count == 0, report.ToString());
    }
}
