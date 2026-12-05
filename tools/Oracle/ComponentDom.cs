using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>
/// <c>component-dom</c>: loads component pages that Chrome captured (accessibility tree, snapshot, serialized DOM) in our engine with their
/// scripts running, serializes the result the way the capture did, and compares it with Chrome's serialized DOM. A page whose serialization
/// is identical gives the same accessibility tree to any reader of the markup, so the comparison of the tree Chrome reported stands for
/// ours; where it differs the report shows the first differences. The captures written to <c>--out</c> are Chrome's with <c>dom.json.gz</c>
/// replaced by ours, so a reader that compares a capture's tree with its DOM can be run on them too.
/// </summary>
internal static partial class ComponentDom
{
    [System.Text.RegularExpressions.GeneratedRegex(@"lit\$\d+\$")]
    private static partial System.Text.RegularExpressions.Regex LitMarker();

    internal static async Task<int> RunAsync(Args a, CancellationToken ct)
    {
        string site = a.Req("--site"), captures = a.Req("--captures"), outDir = a.Req("--out");
        string viewport = a.Opt("--viewport") ?? "1280x800";
        string[] size = viewport.Split('x');
        int w = int.Parse(size[0], System.Globalization.CultureInfo.InvariantCulture), h = int.Parse(size[1], System.Globalization.CultureInfo.InvariantCulture);
        string root = Directory.Exists(Path.Combine(captures, "captures")) ? Path.Combine(captures, "captures") : captures;
        string patch = Script("component-patch.js"), ready = Script("component-ready.js"), dom = Script("component-dom.js");
        string? only = a.Opt("--pages");
        HashSet<string>? wanted = only?.Split(',').Select(p => Path.GetFileNameWithoutExtension(p)).ToHashSet(StringComparer.Ordinal);
        int pages = 0, identical = 0;
        List<string> report = [];
        foreach (string pageDir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(pageDir);
            string cap = Path.Combine(pageDir, viewport);
            if ((wanted is not null && !wanted.Contains(name)) || !File.Exists(Path.Combine(cap, "dom.json.gz")))
            {
                continue;
            }
            pages++;
            JsonNode chrome = ReadGz(Path.Combine(cap, "dom.json.gz"));
            string chromeHtml = chrome["outerHTML"]!.GetValue<string>();

            PageSpec spec = new(new DirectoryResolver(site), "/" + name + ".html", w, h, 1, [patch]);
            // Chrome run headless draws no scrollbars, so the page lays out at the full width there.
            await using HeadlessEngineAdapter engine = new() { Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };
            IEnginePage page = await engine.OpenPageAsync(spec, ct).ConfigureAwait(false);
            string line;
            await using (page.ConfigureAwait(false))
            {
                JsonNode? readyInfo = JsonNode.Parse((await page.EvaluateAsync(ready, ct).ConfigureAwait(false))!.GetValue<string>());
                JsonNode ours = JsonNode.Parse((await page.EvaluateAsync(dom, ct).ConfigureAwait(false))!.GetValue<string>())!;
                string html = ours["html"]!.GetValue<string>();
                string outCap = Path.Combine(outDir, "captures", name, viewport);
                Directory.CreateDirectory(outCap);
                foreach (string f in Directory.GetFiles(cap))
                {
                    if (Path.GetFileName(f) != "dom.json.gz") { File.Copy(f, Path.Combine(outCap, Path.GetFileName(f)), true); }
                }
                WriteGz(Path.Combine(outCap, "dom.json.gz"), new JsonObject
                {
                    ["schema"] = chrome["schema"]?.DeepClone(),
                    ["doctype"] = ours["doctype"]?.DeepClone(),
                    ["outerHTML"] = html,
                });
                (int differing, string detail) = Compare(chromeHtml, html);
                if (differing == 0) { identical++; }
                line = $"{name}: chrome {chromeHtml.Length} chars, ours {html.Length} chars, roots {readyInfo?["roots"]}, undefined {readyInfo?["undefined"]?.AsArray().Count}, adopted sheets written {ours["sheets"]}, "
                    + (differing == 0 ? "IDENTICAL" : differing + " differing markup tokens" + detail);
            }
            Console.Out.WriteLine(line);
            report.Add(line);
        }
        File.WriteAllLines(Path.Combine(Directory.CreateDirectory(outDir).FullName, "component-dom.txt"), report);
        Console.Out.WriteLine($"pages: {pages}, identical: {identical}");
        return pages > 0 && identical == pages ? 0 : 1;
    }

    // Markup tokens: tags and the text between them. The first few differences are shown with a little context.
    private static (int, string) Compare(string chrome, string ours)
    {
        // Lit marks its templates with comments that carry a random number per page load; they are the same marker in both pages.
        chrome = LitMarker().Replace(chrome, "lit$#$");
        ours = LitMarker().Replace(ours, "lit$#$");
        if (chrome == ours) { return (0, ""); }
        List<string> x = Tokens(chrome), y = Tokens(ours);
        // Walk both token lists; at a mismatch look ahead for the next place three tokens agree again, and report the region between.
        int i = 0, j = 0, regions = 0, tokens = 0;
        var report = new System.Text.StringBuilder();
        while (i < x.Count && j < y.Count)
        {
            if (x[i] == y[j]) { i++; j++; continue; }
            int bi = -1, bj = -1;
            for (int d = 1; d <= 200 && bi < 0; d++)
            {
                for (int k = 0; k <= d; k++)
                {
                    int ci = i + k, cj = j + (d - k);
                    if (ci + 2 < x.Count && cj + 2 < y.Count && x[ci] == y[cj] && x[ci + 1] == y[cj + 1] && x[ci + 2] == y[cj + 2]) { bi = ci; bj = cj; break; }
                }
            }
            if (bi < 0) { bi = x.Count; bj = y.Count; }
            regions++;
            tokens += Math.Max(bi - i, bj - j);
            if (regions <= 6)
            {
                string at = string.Join("", x.Skip(i).Take(Math.Min(bi - i, 6))).Replace('\n', ' '), here = string.Join("", y.Skip(j).Take(Math.Min(bj - j, 6))).Replace('\n', ' ');
                report.Append($"\n    at token {i}: chrome «{(at.Length > 200 ? at[..200] : at)}» ours «{(here.Length > 200 ? here[..200] : here)}»");
            }
            i = bi; j = bj;
        }
        if (i < x.Count || j < y.Count) { regions++; tokens += Math.Max(x.Count - i, y.Count - j); }
        return (Math.Max(1, tokens), $" in {regions} regions{report}");
    }

    private static List<string> Tokens(string html)
    {
        List<string> t = [];
        int p = 0;
        while (p < html.Length)
        {
            int e = html[p] == '<' ? html.IndexOf('>', p) + 1 : html.IndexOf('<', p);
            if (e <= p) { e = html.Length; }
            t.Add(html[p..e]);
            p = e;
        }
        return t;
    }

    private static string Script(string name)
    {
        using Stream s = typeof(ComponentDom).Assembly.GetManifestResourceStream("Oracle." + name) ?? throw new InvalidOperationException("missing script " + name);
        using StreamReader r = new(s);
        return r.ReadToEnd();
    }

    private static JsonNode ReadGz(string path)
    {
        using GZipStream z = new(File.OpenRead(path), CompressionMode.Decompress);
        return JsonNode.Parse(z)!;
    }

    private static void WriteGz(string path, JsonNode node)
    {
        using GZipStream z = new(File.Create(path), CompressionLevel.Optimal);
        using Utf8JsonWriter w = new(z);
        node.WriteTo(w);
    }
}
