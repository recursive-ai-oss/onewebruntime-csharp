using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

public sealed class CorpusParseTests
{
    [Fact]
    public void Every_shipped_declaration_file_of_the_corpus_parses_without_errors()
    {
        if (CorpusFiles.Root == null) { Assert.Skip("OWR_CORPUS is not set"); return; }
        var report = new StringBuilder();
        var failures = new List<string>();
        foreach (string pkg in CorpusFiles.Packages)
        {
            var packages = CorpusFiles.WithDependencies(pkg);
            int files = 0, decls = 0, errors = 0;
            foreach (string p in packages)
            {
                foreach (string f in CorpusFiles.DeclarationFiles(p))
                {
                    var sf = Parser.ParseFile(f, File.ReadAllText(f));
                    files++;
                    decls += sf.DeclarationCount;
                    errors += sf.Errors.Count;
                    foreach (string e in sf.Errors) failures.Add(e);
                }
            }
            report.AppendLine(pkg + " (+" + (packages.Count - 1) + " dependencies)\t" + files + " files\t" + decls + " declarations\t" + errors + " errors");
        }
        string? outFile = Environment.GetEnvironmentVariable("OWR_REPORT");
        if (outFile != null) File.WriteAllText(outFile, report.ToString());
        Assert.True(failures.Count == 0, report + string.Join("\n", failures.GetRange(0, Math.Min(failures.Count, 40))));
    }
}
