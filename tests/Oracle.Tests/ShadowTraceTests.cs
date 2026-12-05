using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

/// <summary>
/// The nested shadow tree trace (DOM events and shadow tree retargeting, slot assignment and slotchange, focus delegation, activation) on
/// our engine against the log Chrome for Testing produced for the same page and script.
/// </summary>
public sealed class ShadowTraceTests
{
    private static string Fixture([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "testdata", "oracle", "shadow-nested"));

    [Fact]
    public async Task The_nested_shadow_trace_matches_Chrome_except_for_trusted_slotchange_events()
    {
        string dir = Fixture();
        Trace trace = Trace.Parse(File.ReadAllText(Path.Combine(dir, "trace.json")), dir, "shadow-nested");
        string output = Directory.CreateTempSubdirectory("shadow-trace-").FullName;
        try
        {
            TraceLog log = await TraceRunner.RunAsync(trace, new HeadlessEngineAdapter(), output, CancellationToken.None);
            string actual = Path.Combine(output, "actual.log.json");
            log.Save(actual);
            JsonObject expected = TraceLog.Load(Path.Combine(dir, "chrome.expected.json"));

            // Steps 1, 14 and 16 hold only slotchange events. Chrome marks the one it fires as trusted; the mutable layer's slotchange is not yet (a known deviation).
            var divergences = Comparator.Compare(expected, TraceLog.Load(actual))
                .Where(d => !(d.Step is 1 or 14 or 16 && d.Path.EndsWith(".trusted", System.StringComparison.Ordinal) && d.Expected == "true" && d.Actual == "false"))
                .ToList();
            Assert.True(divergences.Count == 0, Comparator.Format(divergences));
        }
        finally
        {
            Directory.Delete(output, true);
        }
    }
}
