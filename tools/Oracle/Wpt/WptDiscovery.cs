using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RecursiveAI.OneWebRuntime.Oracle.Wpt;

/// <summary>How a testharness.js test file is turned into a page.</summary>
public enum WptKind
{
    /// <summary>An HTML (or XHTML) file that loads testharness.js itself.</summary>
    Html,
    /// <summary>A <c>.any.js</c> or <c>.window.js</c> file the runner wraps in a window page, following the WPT convention.</summary>
    ScriptInWindow,
}

/// <summary>One runnable testharness.js test: a file and, when it declares variants, one query.</summary>
public sealed class WptTest
{
    /// <summary>Id: the URL path plus variant query, e.g. <c>/dom/nodes/Node-cloneNode.html</c> or <c>/dom/x.any.html?y</c>.</summary>
    public required string Id { get; init; }
    /// <summary>Path of the file inside the checkout, with forward slashes.</summary>
    public required string File { get; init; }
    /// <summary>The page to load: the id for HTML tests; the generated <c>.any.html</c> / <c>.window.html</c> wrapper path for scripts.</summary>
    public required string Url { get; init; }
    /// <summary>The directory the file is in, e.g. <c>dom/nodes</c>.</summary>
    public required string Directory { get; init; }
    /// <summary>How the page is made.</summary>
    public required WptKind Kind { get; init; }
    /// <summary>True when the file asks for the long timeout.</summary>
    public bool LongTimeout { get; init; }
    /// <summary>For script tests: extra scripts from <c>META: script=</c> lines, as absolute page paths.</summary>
    public IReadOnlyList<string> MetaScripts { get; init; } = [];
}

/// <summary>What discovery found and what it left out, and why.</summary>
public sealed class WptDiscoveryResult
{
    /// <summary>The tests to run.</summary>
    public List<WptTest> Tests { get; } = [];

    /// <summary>Files that are tests in some form we do not run, by reason: <c>worker-only</c>, <c>needs-server</c>, <c>reftest</c>, <c>manual</c>, <c>not-testharness</c>.</summary>
    public Dictionary<string, int> Skipped { get; } = new(StringComparer.Ordinal);

    /// <summary>Counts as JSON: tests per directory and skip reasons.</summary>
    public JsonObject ToJson()
    {
        JsonObject per = [];
        foreach (IGrouping<string, WptTest> g in Tests.GroupBy(t => t.Directory, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            per[g.Key] = g.Count();
        }
        JsonObject skipped = [];
        foreach (KeyValuePair<string, int> kv in Skipped.OrderBy(k => k.Key, StringComparer.Ordinal)) { skipped[kv.Key] = kv.Value; }
        return new JsonObject { ["tests"] = Tests.Count, ["perDirectory"] = per, ["skipped"] = skipped };
    }
}

/// <summary>
/// Finds the testharness.js tests under chosen directories of a web-platform-tests checkout by reading the files, so no
/// Python manifest tool is needed. Follows the WPT conventions for test types and names (see docs/wpt-runner.md).
/// </summary>
public static partial class WptDiscovery
{
    private static readonly HashSet<string> NonTestDirectories = new(StringComparer.Ordinal) { "resources", "support", "support-files", "tools", "common", "helpers" };

    /// <summary>Discovers tests under <paramref name="directories"/> (paths relative to <paramref name="checkout"/>, e.g. <c>dom/nodes</c>).</summary>
    public static WptDiscoveryResult Discover(string checkout, IEnumerable<string> directories)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        ArgumentNullException.ThrowIfNull(directories);
        WptDiscoveryResult result = new();
        foreach (string dir in directories)
        {
            string abs = Path.GetFullPath(Path.Combine(checkout, dir));
            if (!Directory.Exists(abs)) { throw new DirectoryNotFoundException(dir + " is not in the checkout (fetch it with tools/Oracle/fetch/fetch-wpt.sh)"); }
            foreach (string file in Directory.EnumerateFiles(abs, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                string rel = Path.GetRelativePath(checkout, file).Replace('\\', '/');
                if (rel.Split('/')[..^1].Any(NonTestDirectories.Contains)) { continue; }
                Classify(checkout, rel, result);
            }
        }
        return result;
    }

    private static void Classify(string checkout, string rel, WptDiscoveryResult result)
    {
        string name = rel[(rel.LastIndexOf('/') + 1)..];
        string dirName = rel.Contains('/', StringComparison.Ordinal) ? rel[..rel.LastIndexOf('/')] : "";
        bool html = name.EndsWith(".html", StringComparison.Ordinal) || name.EndsWith(".htm", StringComparison.Ordinal) || name.EndsWith(".xhtml", StringComparison.Ordinal);
        bool windowScript = name.EndsWith(".window.js", StringComparison.Ordinal);
        bool script = windowScript || name.EndsWith(".any.js", StringComparison.Ordinal);
        bool workerScript = name.EndsWith(".worker.js", StringComparison.Ordinal) || name.EndsWith(".serviceworker.js", StringComparison.Ordinal) || name.EndsWith(".sharedworker.js", StringComparison.Ordinal);
        if (workerScript) { Skip(result, "worker-only"); return; }
        if (!html && !script) { return; }
        if (name.Contains("-manual.", StringComparison.Ordinal)) { Skip(result, "manual"); return; }
        if (name.Contains("-ref.", StringComparison.Ordinal) || name.Contains("-notref.", StringComparison.Ordinal)) { return; }
        // Files that need the WPT server's template or handler substitutions cannot be served from a static resolver.
        if (name.Contains(".sub.", StringComparison.Ordinal)) { Skip(result, "needs-server"); return; }
        string text = File.ReadAllText(Path.Combine(checkout, rel), System.Text.Encoding.UTF8);
        if (script)
        {
            List<(string Key, string Value)> metas = [.. MetaLine().Matches(text).Select(m => (m.Groups[1].Value, m.Groups[2].Value.Trim()))];
            string[] globals = [.. metas.Where(m => m.Key == "global").SelectMany(m => m.Value.Split(',', StringSplitOptions.TrimEntries))];
            // A .any.js test runs in every global it lists; the default set includes the window. Only a list without it is worker-only.
            if (!windowScript && globals.Length > 0 && !globals.Contains("window", StringComparer.Ordinal) && !globals.Any(g => g.StartsWith('!')))
            {
                Skip(result, "worker-only"); return;
            }
            string suffix = windowScript ? ".window.js" : ".any.js";
            string stem = name[..^suffix.Length];
            string baseUrl = "/" + (dirName.Length > 0 ? dirName + "/" : "") + stem + (windowScript ? ".window.html" : ".any.html");
            string[] variants = [.. metas.Where(m => m.Key == "variant").Select(m => m.Value)];
            IReadOnlyList<string> extra = [.. metas.Where(m => m.Key == "script").Select(m => Absolute(dirName, m.Value))];
            bool isLong = metas.Any(m => m.Key == "timeout" && m.Value == "long");
            foreach (string v in variants.Length == 0 ? [""] : variants)
            {
                result.Tests.Add(new WptTest { Id = baseUrl + v, File = rel, Url = baseUrl + v, Directory = dirName, Kind = WptKind.ScriptInWindow, LongTimeout = isLong, MetaScripts = extra });
            }
            return;
        }
        if (!text.Contains("testharness.js", StringComparison.Ordinal))
        {
            Skip(result, text.Contains("rel=\"match\"", StringComparison.Ordinal) || text.Contains("rel=match", StringComparison.Ordinal) || text.Contains("rel=\"mismatch\"", StringComparison.Ordinal) ? "reftest" : "not-testharness");
            return;
        }
        bool longTimeout = LongTimeoutMeta().IsMatch(text);
        string[] htmlVariants = [.. VariantMeta().Matches(text).Select(m => m.Groups[1].Value)];
        foreach (string v in htmlVariants.Length == 0 ? [""] : htmlVariants)
        {
            string url = "/" + rel + v;
            result.Tests.Add(new WptTest { Id = url, File = rel, Url = url, Directory = dirName, Kind = WptKind.Html, LongTimeout = longTimeout });
        }
    }

    private static string Absolute(string dir, string src) => src.StartsWith('/') ? src : "/" + (dir.Length > 0 ? dir + "/" : "") + src;

    private static void Skip(WptDiscoveryResult r, string reason) => r.Skipped[reason] = r.Skipped.GetValueOrDefault(reason) + 1;

    [GeneratedRegex(@"^// META: (\w+)=(.*)$", RegexOptions.Multiline)]
    private static partial Regex MetaLine();

    [GeneratedRegex(@"<meta\s+name=[""']?timeout[""']?\s+content=[""']?long", RegexOptions.IgnoreCase)]
    private static partial Regex LongTimeoutMeta();

    [GeneratedRegex(@"<meta\s+name=[""']?variant[""']?\s+content=[""']([^""']*)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex VariantMeta();
}
