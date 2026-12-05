using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Compiles the proxies generated for each corpus package (run CorpusMapTests first with OWR_OUT set; the files are read from there).</summary>
public sealed class CorpusCompileTests
{
    [Fact]
    public void Generated_proxies_for_every_corpus_package_compile_without_warnings()
    {
        string? dir = Environment.GetEnvironmentVariable("OWR_OUT");
        if (dir == null || !Directory.Exists(dir)) { Assert.Skip("OWR_OUT is not set"); return; }
        var report = new StringBuilder();
        int bad = 0;
        foreach (string f in Directory.GetFiles(dir, "*.g.cs").OrderBy(x => x, StringComparer.Ordinal))
        {
            var diags = Compilation.Compile(new[] { File.ReadAllText(f) }, out _);
            report.AppendLine(Path.GetFileName(f) + ": " + diags.Count + " diagnostics");
            foreach (var d in diags.Take(8)) report.AppendLine("    " + d.Id + " " + d.GetMessage() + " @" + d.Location.GetLineSpan().StartLinePosition.Line);
            if (diags.Count > 0) bad++;
        }
        string? o = Environment.GetEnvironmentVariable("OWR_REPORT3");
        if (o != null) File.WriteAllText(o, report.ToString());
        Assert.True(bad == 0, report.ToString());
    }
}
