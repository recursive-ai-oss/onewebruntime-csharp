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
internal static class ComponentDom
{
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
            await using HeadlessEngineAdapter engine = new();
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
        if (chrome == ours) { return (0, ""); }
        List<string> x = Tokens(chrome), y = Tokens(ours);
        int i = 0;
        while (i < x.Count && i < y.Count && x[i] == y[i]) { i++; }
        int j = 0;
        while (j < x.Count - i && j < y.Count - i && x[x.Count - 1 - j] == y[y.Count - 1 - j]) { j++; }
        int differing = Math.Max(x.Count - i - j, y.Count - i - j);
        string Clip(List<string> t, int count) => string.Join("", t.Skip(i).Take(Math.Min(count, Math.Max(0, t.Count - i - j)))).Replace('\n', ' ');
        string at = Clip(x, 6), here = Clip(y, 6);
        return (Math.Max(1, differing), $"; first at token {i}: chrome «{(at.Length > 240 ? at[..240] : at)}» ours «{(here.Length > 240 ? here[..240] : here)}»");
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
