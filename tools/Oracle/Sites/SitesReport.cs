using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RecursiveAI.OneWebRuntime.Oracle.Sites;

/// <summary>How far one load is from a reference load of the same recording.</summary>
internal sealed record SiteDiff(
    double Text, double Present, double Geometry, double Sizes, double Pixels, int NewErrors,
    IReadOnlyDictionary<string, int> Styles, string FirstStyle, string FirstWidth, string FirstHeight)
{
    public bool Matches => NewErrors == 0 && Text >= 0.98 && Geometry >= 0.95;
}

/// <summary>Compares the loads of each page and writes <c>report.md</c> and <c>report.tsv</c> with the causes ranked by pages affected.</summary>
internal static partial class SitesReport
{
    public static void Write(string output, IReadOnlyList<string> ids)
    {
        StringBuilder md = new("# Pages against Chrome\n\nText: share of Chrome's rendered words we render. Present: share of Chrome's elements in our tree. Geometry: share of Chrome's boxes we place within max(1 px, 0.5%); size: the same ignoring position. First width: the topmost element whose width differs. First height: the first element whose height differs while its children's sizes agree. Pixels: share of differing pixels. Noise is Chrome against itself.\n\n");
        md.AppendLine("| page | ours | ms | new errors | missing req (chrome/ours) | text | present | geometry | size | pixels | noise text/geometry/pixels | first width | first height | first style |");
        md.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        StringBuilder tsv = new("page\tstatus\tnewErrors\ttext\tpresent\tgeometry\tpixels\tnoiseText\tnoiseGeometry\n");
        Dictionary<string, List<string>> errors = new(StringComparer.Ordinal), styles = new(StringComparer.Ordinal), statuses = new(StringComparer.Ordinal);
        int matches = 0, noiseMatches = 0, noiseRun = 0;
        List<string> excused = [];
        foreach (string id in ids)
        {
            string dir = Path.Combine(output, id);
            SiteResult chrome = SiteResult.Load(Path.Combine(dir, "chrome.json"));
            SiteResult again = SiteResult.Load(Path.Combine(dir, "chrome2.json"));
            SiteResult ours = SiteResult.Load(Path.Combine(dir, "owr.json"));
            if (chrome.Facts is null)
            {
                // Without Chrome's answer there is nothing to compare with: the page does not match, and no figure says anything about ours.
                string why = Normalize(chrome.Detail.Split('\n')[0]);
                Add(statuses, "no-chrome: " + chrome.Status + " " + why, id);
                md.AppendLine(CultureInfo.InvariantCulture, $"| {id} | no-chrome (ours {ours.Status}) | {ours.Milliseconds} | - | {chrome.Missing.Count}/{ours.Missing.Count} | - | - | - | - | - | - | | | {Cell(chrome.Status + " " + why)} |");
                // "nan" parses as a number that meets no threshold.
                tsv.AppendLine(CultureInfo.InvariantCulture, $"{id}\tno-chrome\t-\tnan\tnan\tnan\tnan\t\t");
                continue;
            }
            SiteDiff diff = Compare(chrome, ours, Path.Combine(dir, "chrome.png"), Path.Combine(dir, "owr.png"), again);
            int second = NewErrors(chrome, ours).Count() - diff.NewErrors;
            if (second > 0)
            {
                excused.Add(string.Create(CultureInfo.InvariantCulture, $"{id} {second}"));
            }
            SiteDiff? noise = again.Facts is null ? null : Compare(chrome, again, Path.Combine(dir, "chrome.png"), Path.Combine(dir, "chrome2.png"));
            if (ours.Status != "ok")
            {
                Add(statuses, ours.Status + ": " + Normalize(ours.Detail.Split('\n')[0]), id);
            }
            else if (diff.Matches)
            {
                matches++;
            }
            if (noise is not null)
            {
                noiseRun++;
                noiseMatches += noise.Matches ? 1 : 0;
            }
            foreach (string message in NewErrors(chrome, ours, again).Select(e => Normalize(e["message"]!.GetValue<string>())).Distinct(StringComparer.Ordinal))
            {
                Add(errors, message, id);
            }
            // A property counts for a page when more than a few elements differ in it, or the first divergence is in it.
            foreach (KeyValuePair<string, int> s in diff.Styles.Where(s => s.Value >= 3))
            {
                Add(styles, s.Key, id);
            }
            md.AppendLine(CultureInfo.InvariantCulture, $"| {id} | {ours.Status} | {ours.Milliseconds} | {diff.NewErrors} | {chrome.Missing.Count}/{ours.Missing.Count} | {diff.Text:P0} | {diff.Present:P0} | {diff.Geometry:P0} | {diff.Sizes:P0} | {diff.Pixels:P0} | {(noise is null ? "-" : string.Create(CultureInfo.InvariantCulture, $"{noise.Text:P0}/{noise.Geometry:P0}/{noise.Pixels:P1}"))} | {Cell(diff.FirstWidth)} | {Cell(diff.FirstHeight)} | {Cell(diff.FirstStyle)} |");
            tsv.AppendLine(CultureInfo.InvariantCulture, $"{id}\t{ours.Status}\t{diff.NewErrors}\t{diff.Text:F3}\t{diff.Present:F3}\t{diff.Geometry:F3}\t{diff.Pixels:F3}\t{noise?.Text:F3}\t{noise?.Geometry:F3}");
        }
        md.AppendLine(CultureInfo.InvariantCulture, $"\n{ids.Count} pages; {matches} match (ok, no new error, text >= 98%, geometry >= 95%); Chrome matches itself on {noiseMatches} of {noiseRun}.\n");
        md.AppendLine(CultureInfo.InvariantCulture, $"Errors excused only by Chrome's second load (page and count): {(excused.Count == 0 ? "none" : string.Join(", ", excused))}.\n");
        Rank(md, "Loads that did not finish", statuses);
        Rank(md, "Uncaught errors Chrome does not have", errors);
        Rank(md, "Computed values that differ (3 or more elements)", styles);
        File.WriteAllText(Path.Combine(output, "report.md"), md.ToString());
        File.WriteAllText(Path.Combine(output, "report.tsv"), tsv.ToString());
        System.Console.WriteLine(Path.Combine(output, "report.md"));
    }

    private static string Cell(string text) => text.Replace("|", "/", StringComparison.Ordinal);

    private static void Add(Dictionary<string, List<string>> into, string key, string id)
    {
        if (!into.TryGetValue(key, out List<string>? list))
        {
            into[key] = list = [];
        }
        list.Add(id);
    }

    private static void Rank(StringBuilder md, string title, Dictionary<string, List<string>> causes)
    {
        md.AppendLine("## " + title + "\n");
        foreach (KeyValuePair<string, List<string>> c in causes.OrderByDescending(c => c.Value.Count).ThenBy(c => c.Key, StringComparer.Ordinal).Take(60))
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- {c.Value.Count}: {c.Key} ({string.Join(", ", c.Value.Take(5))})");
        }
        md.AppendLine();
    }

    private static string Normalize(string message)
    {
        string text = Numbers().Replace(Addresses().Replace(message, "<url>"), "N");
        return text.Length > 200 ? text[..200] : text;
    }

    [GeneratedRegex(@"(https?|blob|data):[^\s'"")]+")]
    private static partial Regex Addresses();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Numbers();

    // Errors of ours that none of Chrome's accounts for.
    internal static IEnumerable<JsonNode> NewErrors(SiteResult chrome, SiteResult ours, SiteResult? second = null)
    {
        if (second is not null)
        {
            // A page may raise an error on one load and not the next. What the second load adds to the first counts once for each time it is
            // raised more often there, so an error both loads raise once accounts for one of ours.
            SiteResult either = new();
            either.Errors.AddRange(chrome.Errors);
            either.Errors.AddRange(NewErrors(chrome, second));
            chrome = either;
        }
        HashSet<string> theirs = [.. chrome.Errors.Select(Place)];
        HashSet<string> theirTexts = [.. chrome.Errors.Select(Text)];
        // A rejection reported to us without a script position can only be told apart by its text.
        List<JsonNode> unmatched = [.. ours.Errors.Where(e => e["source"]!.GetValue<string>().Length == 0 ? !theirTexts.Contains(Text(e)) : !theirs.Contains(Place(e)))];

        // The engines do not always name the same position in a script (an inline script's lines, an error thrown again): the same type and
        // message in the same script is the same error. Each of Chrome's errors excuses one of ours at most, and one that matched by place is used.
        HashSet<string> places = [.. ours.Errors.Select(Place)];
        List<JsonNode> spare = [.. chrome.Errors.Where(e => !places.Contains(Place(e)))];
        return unmatched.Where(e =>
        {
            int i = Script(e).Length == 0 ? -1 : spare.FindIndex(c => Script(c) == Script(e) && Message(c) == Message(e));
            if (i < 0)
            {
                return true;
            }
            spare.RemoveAt(i);
            return false;
        }).ToList();

        // By script and line, or for an error without them by its text.
        static string Place(JsonNode e)
        {
            string source = e["source"]!.GetValue<string>();
            return source.Length > 0 && source != "<anonymous>" ? source + ":" + e["line"]!.GetValue<int>().ToString(CultureInfo.InvariantCulture) : Text(e);
        }

        static string Text(JsonNode e) => Normalize(Message(e));

        // Without the prefix the engines word differently.
        static string Message(JsonNode e) => e["message"]!.GetValue<string>()
            .Replace("Uncaught (in promise) ", "", StringComparison.Ordinal).Replace("Uncaught ", "", StringComparison.Ordinal);

        // The script an error is in; an inline script, which we name by a fragment on its document's address, is in the document.
        static string Script(JsonNode e)
        {
            string source = e["source"]!.GetValue<string>();
            int inline = source.IndexOf("#inline-", StringComparison.Ordinal);
            return source == "<anonymous>" ? "" : inline < 0 ? source : source[..inline];
        }
    }

    public static SiteDiff Compare(SiteResult reference, SiteResult other, string referencePng, string otherPng, SiteResult? again = null)
    {
        int newErrors = NewErrors(reference, other, again).Count();
        if (reference.Facts is null || other.Facts is null)
        {
            return new SiteDiff(0, 0, 0, 0, 1, newErrors, new Dictionary<string, int>(), other.Status == "ok" ? "no facts" : other.Status, "", "");
        }

        Dictionary<string, int> words = new(StringComparer.Ordinal);
        foreach (JsonNode? w in other.Facts["words"]!.AsArray())
        {
            string word = w!.GetValue<string>();
            words[word] = words.GetValueOrDefault(word) + 1;
        }
        int all = 0, found = 0;
        foreach (JsonNode? w in reference.Facts["words"]!.AsArray())
        {
            all++;
            string word = w!.GetValue<string>();
            if (words.GetValueOrDefault(word) > 0)
            {
                words[word]--;
                found++;
            }
        }

        string[] properties = [.. reference.Facts["properties"]!.AsArray().Select(p => p!.GetValue<string>())];
        Dictionary<string, JsonNode> mine = new(StringComparer.Ordinal);
        foreach (JsonNode? e in other.Facts["elements"]!.AsArray())
        {
            mine[e!["path"]!.GetValue<string>()] = e;
        }
        Dictionary<string, int> styles = new(StringComparer.Ordinal);
        int elements = 0, present = 0, boxes = 0, placed = 0, sized = 0;
        string firstStyle = "", firstWidth = "", firstHeight = "";
        // Paths of elements with a descendant of another size: their height difference comes from below.
        HashSet<string> below = new(StringComparer.Ordinal);
        List<(string Path, string Text)> heights = [];
        foreach (JsonNode? node in reference.Facts["elements"]!.AsArray())
        {
            elements++;
            string path = node!["path"]!.GetValue<string>();
            JsonArray? box = node["rect"]?.AsArray();
            boxes += box is null ? 0 : 1;
            if (!mine.TryGetValue(path, out JsonNode? match))
            {
                if (firstStyle.Length == 0 && box is not null)
                {
                    firstStyle = "missing " + node["name"]!.GetValue<string>();
                }
                continue;
            }
            present++;
            JsonArray a = node["style"]!.AsArray(), b = match["style"]!.AsArray();
            // Width and height (3, 4) are results of layout, covered by the boxes.
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                if (i is 3 or 4 || Same(properties[i], a[i]!.GetValue<string>(), b[i]!.GetValue<string>()))
                {
                    continue;
                }
                // An empty or missing value is a property the engine does not report, not a different computed value.
                bool unreported = b[i]!.GetValue<string>() is "" or "undefined";
                string key = unreported ? properties[i] + " (not reported)" : properties[i];
                styles[key] = styles.GetValueOrDefault(key) + 1;
                if (firstStyle.Length == 0 && box is not null && !unreported)
                {
                    firstStyle = string.Create(CultureInfo.InvariantCulture, $"{node["name"]!.GetValue<string>()} {properties[i]}: {Short(a[i]!)} / {Short(b[i]!)}");
                }
            }
            if (box is null)
            {
                continue;
            }
            JsonArray? got = match["rect"]?.AsArray();
            if (got is not null && Within(box, got))
            {
                placed++;
            }
            if (got is not null && SizeWithin(box, got))
            {
                sized++;
                continue;
            }
            for (int slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                below.Add(path[..slash]);
            }
            string text = node["name"]!.GetValue<string>() + " " + box.ToJsonString() + " / " + (got?.ToJsonString() ?? "none")
                + " (" + Short(a[0]!) + " in " + Short(a[1]!) + ")";
            if (firstWidth.Length == 0 && (got is null || Math.Abs(got[2]!.GetValue<double>() - box[2]!.GetValue<double>()) > Allow(box[2]!)))
            {
                firstWidth = text;
            }
            if (got is null || Math.Abs(got[3]!.GetValue<double>() - box[3]!.GetValue<double>()) > Allow(box[3]!))
            {
                heights.Add((path, text));
            }
        }
        firstHeight = heights.Find(h => !below.Contains(h.Path)).Text ?? "";

        double pixels = 1;
        if (File.Exists(referencePng) && File.Exists(otherPng))
        {
            PixelDiffResult d = PixelDiff.Compare(Png.Decode(File.ReadAllBytes(referencePng)), Png.Decode(File.ReadAllBytes(otherPng)), 8);
            pixels = (double)d.DifferingPixels / (ChromeSide.Width * ChromeSide.Height);
        }
        return new SiteDiff(
            all == 0 ? 1 : (double)found / all, elements == 0 ? 1 : (double)present / elements, boxes == 0 ? 1 : (double)placed / boxes, boxes == 0 ? 1 : (double)sized / boxes,
            pixels, newErrors, styles, firstStyle, firstWidth, firstHeight);
    }

    // Two serializations our getComputedStyle writes differently from Chrome are not differences of the cascade: min-height auto
    // (CSSOM resolved value 0px) and quotes around family names.
    private static bool Same(string property, string chrome, string ours) =>
        chrome == ours
        || (property == "minHeight" && chrome == "0px" && ours == "auto")
        || (property == "fontFamily" && chrome.Replace("\"", "", StringComparison.Ordinal) == ours);

    private static string Short(JsonNode value)
    {
        string s = value.GetValue<string>();
        return s.Length > 40 ? s[..40] : s;
    }

    private static double Allow(JsonNode extent) => Math.Max(1, 0.005 * Math.Abs(extent.GetValue<double>()));

    private static bool SizeWithin(JsonArray chrome, JsonArray ours) =>
        Math.Abs(ours[2]!.GetValue<double>() - chrome[2]!.GetValue<double>()) <= Allow(chrome[2]!)
        && Math.Abs(ours[3]!.GetValue<double>() - chrome[3]!.GetValue<double>()) <= Allow(chrome[3]!);

    private static bool Within(JsonArray chrome, JsonArray ours) =>
        SizeWithin(chrome, ours)
        && Math.Abs(ours[0]!.GetValue<double>() - chrome[0]!.GetValue<double>()) <= Allow(chrome[2]!)
        && Math.Abs(ours[1]!.GetValue<double>() - chrome[1]!.GetValue<double>()) <= Allow(chrome[3]!);
}
