using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RecursiveAI.OneWebRuntime.Generators.Mapping;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Compiles generated proxies against the proxy runtime with warnings as errors, supplying stubs for platform types the generated code names.</summary>
internal static class Compilation
{
    private static readonly Lazy<List<MetadataReference>> s_references = new Lazy<List<MetadataReference>>(() =>
    {
        string tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var list = tpa.Split(Path.PathSeparator).Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) == "mscorlib.dll" || Path.GetFileName(p) == "netstandard.dll" || Path.GetFileName(p) is "RecursiveAI.OneEcma.dll" or "RecursiveAI.OneHtml.dll" or "RecursiveAI.OneWebRuntime.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        return list;
    });

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static readonly Regex s_platformName = new Regex(@"global::RecursiveAI\.OneWebRuntime\.(?<ns>[A-Za-z]+)\.(?<name>[A-Za-z0-9_]+)", RegexOptions.Compiled);

    /// <summary>Compiles the sources with warnings as errors. Platform types the generated code names (the generated web API is another unit's) are stubbed; HTMLElement declares every member of the real element chain so hiding is checked honestly.</summary>
    public static List<Diagnostic> Compile(IEnumerable<string> sources, out string stubs)
    {
        var texts = sources.ToList();
        // The proxy runtime is the real one from the OneWebRuntime assembly; the two Dom event types are declared below because the web API surface is generated elsewhere.
        var existing = new HashSet<string>(StringComparer.Ordinal) { "RecursiveAI.OneWebRuntime.Dom.Event", "RecursiveAI.OneWebRuntime.Dom.CustomEvent" };
        var byNs = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (string t in texts)
            foreach (Match m in s_platformName.Matches(t))
            {
                string ns = m.Groups["ns"].Value, name = m.Groups["name"].Value;
                if (ns == "Proxies" || existing.Contains("RecursiveAI.OneWebRuntime." + ns + "." + name)) continue;
                if (!byNs.TryGetValue(ns, out var set)) byNs[ns] = set = new SortedSet<string>(StringComparer.Ordinal);
                set.Add(name);
            }
        var sb = new System.Text.StringBuilder("#nullable enable\n");
        foreach (var kv in byNs)
        {
            sb.Append("namespace RecursiveAI.OneWebRuntime.").Append(kv.Key).Append(" {\n");
            foreach (string n in kv.Value)
            {
                if (kv.Key == "Html" && n == "HTMLElement")
                {
                    sb.Append("public class HTMLElement {");
                    foreach (string member in DomNames.ElementMembers.OrderBy(x => x, StringComparer.Ordinal)) sb.Append(" public object? ").Append(member).Append(" { get; set; }");
                    sb.Append(" }\n");
                }
                else sb.Append("public class ").Append(n).Append(" { }\n");
            }
            sb.Append("}\n");
        }
        stubs = sb.ToString();
        var trees = texts.Select(s => CSharpSyntaxTree.ParseText(s, new CSharpParseOptions(LanguageVersion.Latest))).ToList();
        trees.Add(CSharpSyntaxTree.ParseText("namespace RecursiveAI.OneWebRuntime.Dom { public class Event { } public class CustomEvent : Event { } }", new CSharpParseOptions(LanguageVersion.Latest)));
        trees.Add(CSharpSyntaxTree.ParseText(stubs, new CSharpParseOptions(LanguageVersion.Latest)));
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, generalDiagnosticOption: ReportDiagnostic.Error);
        var compilation = CSharpCompilation.Create("Generated", trees, s_references.Value, options);
        return compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).ToList();
    }
}
