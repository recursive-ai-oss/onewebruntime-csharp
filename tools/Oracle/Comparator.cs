using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>One place where two logs disagree.</summary>
/// <param name="Step">Step index, or -1 for the log as a whole.</param>
/// <param name="Op">The step's operation.</param>
/// <param name="Path">Where in the entry, for example <c>events[2].path[0]</c> or <c>rects.#a.width</c>.</param>
/// <param name="Expected">The oracle's value (JSON text, or "absent").</param>
/// <param name="Actual">The other side's value.</param>
public sealed record Divergence(int Step, string Op, string Path, string Expected, string Actual)
{
    /// <summary>One line naming the divergence.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"step {Step} ({Op}) {Path}: expected {Expected}, got {Actual}");
}

/// <summary>How strictly logs are compared.</summary>
public sealed class CompareOptions
{
    /// <summary>Allowed absolute difference, in CSS pixels, for numbers under <c>rects</c> and <c>point</c> (layout differs by sub-pixel amounts between engines). Default 0.5.</summary>
    public double LengthTolerance { get; init; } = 0.5;
    /// <summary>Entry fields that are not compared. Default: <c>pixels</c> (captures are compared by <see cref="PixelDiff"/>).</summary>
    public IReadOnlyCollection<string> IgnoredFields { get; init; } = ["pixels"];
}

/// <summary>Diffs two trace logs step by step.</summary>
public static class Comparator
{
    /// <summary>Compares two logs (as loaded from JSON); the engine label is ignored. Returns every divergence, in step order.</summary>
    public static List<Divergence> Compare(JsonObject expected, JsonObject actual, CompareOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        options ??= new CompareOptions();
        List<Divergence> result = [];
        JsonArray e = expected["entries"] as JsonArray ?? [], a = actual["entries"] as JsonArray ?? [];
        if (e.Count != a.Count) { result.Add(new Divergence(-1, "log", "entries.length", e.Count.ToString(CultureInfo.InvariantCulture), a.Count.ToString(CultureInfo.InvariantCulture))); }
        for (int i = 0; i < Math.Min(e.Count, a.Count); i++)
        {
            string op = e[i]?["op"]?.GetValue<string>() ?? "?";
            JsonObject eo = e[i] as JsonObject ?? [], ao = a[i] as JsonObject ?? [];
            foreach (string key in eo.Select(k => k.Key).Union(ao.Select(k => k.Key)).Where(k => !options.IgnoredFields.Contains(k)))
            {
                JsonNode? ev = eo[key], av = ao[key];
                if (key == "dom" && ev is JsonArray ed && av is JsonArray ad) { DiffLines(i, op, ed, ad, result); }
                else { Walk(i, op, key, ev, av, options, result); }
            }
        }
        return result;
    }

    /// <summary>A report, one divergence per line, or "identical".</summary>
    public static string Format(IReadOnlyCollection<Divergence> d) => d.Count == 0 ? "identical" : string.Join("\n", d.Select(x => x.ToString()));

    private static void Walk(int step, string op, string path, JsonNode? e, JsonNode? a, CompareOptions opt, List<Divergence> r)
    {
        if (e is null && a is null) { return; }
        if (e is JsonObject eo && a is JsonObject ao)
        {
            foreach (string k in eo.Select(x => x.Key).Union(ao.Select(x => x.Key))) { Walk(step, op, path + "." + k, eo[k], ao[k], opt, r); }
            return;
        }
        if (e is JsonArray ea && a is JsonArray aa)
        {
            if (ea.Count != aa.Count) { r.Add(new Divergence(step, op, path + ".length", ea.Count.ToString(CultureInfo.InvariantCulture), aa.Count.ToString(CultureInfo.InvariantCulture))); }
            for (int i = 0; i < Math.Min(ea.Count, aa.Count); i++) { Walk(step, op, path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", ea[i], aa[i], opt, r); }
            return;
        }
        if (e is JsonValue ev && a is JsonValue av && ev.TryGetValue(out double ed) && av.TryGetValue(out double ad)
            && (path.StartsWith("rects", StringComparison.Ordinal) || path.StartsWith("point", StringComparison.Ordinal)) && Math.Abs(ed - ad) <= opt.LengthTolerance)
        {
            return;
        }
        string es = e?.ToJsonString() ?? "absent", s = a?.ToJsonString() ?? "absent";
        if (es != s) { r.Add(new Divergence(step, op, path, es, s)); }
    }

    // Line diff by longest common subsequence, so one inserted node is one divergence, not a cascade.
    private static void DiffLines(int step, string op, JsonArray e, JsonArray a, List<Divergence> r)
    {
        string[] x = [.. e.Select(n => n?.GetValue<string>() ?? "")], y = [.. a.Select(n => n?.GetValue<string>() ?? "")];
        if (x.Length * (long)y.Length > 25_000_000) { Walk(step, op, "dom", e, a, new CompareOptions(), r); return; }
        int[,] l = new int[x.Length + 1, y.Length + 1];
        for (int i = x.Length - 1; i >= 0; i--)
        {
            for (int j = y.Length - 1; j >= 0; j--) { l[i, j] = x[i] == y[j] ? l[i + 1, j + 1] + 1 : Math.Max(l[i + 1, j], l[i, j + 1]); }
        }
        int p = 0, q = 0;
        while (p < x.Length || q < y.Length)
        {
            if (p < x.Length && q < y.Length && x[p] == y[q]) { p++; q++; }
            else if (q < y.Length && (p == x.Length || l[p, q + 1] >= l[p + 1, q]))
            {
                r.Add(new Divergence(step, op, $"dom[+{q}]", "absent", Quote(y[q]))); q++;
            }
            else
            {
                r.Add(new Divergence(step, op, $"dom[-{p}]", Quote(x[p]), "absent")); p++;
            }
        }
    }

    private static string Quote(string s) => new StringBuilder().Append('"').Append(s).Append('"').ToString();
}
